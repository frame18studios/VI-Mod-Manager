using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager;

/// <summary>
/// Headless commands for scripts, CI and support. Nothing here launches a window, runs package
/// code, or opens a network connection. The GUI path is unchanged when no known command is given.
/// </summary>
internal static class Cli
{
    private static readonly HashSet<string> KnownCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "doctor", "list", "verify", "diagnostics", "plan", "lint", "receipt",
        "storage", "tree", "conflicts", "delta", "collection", "bridge", "release-check", "saves", "help",
    };

    public static bool TryRun(string[] args)
    {
        bool json = HasFlag(args, "--json");
        if (HasFlag(args, "--version") || HasFlag(args, "-v"))
        {
            Console.WriteLine($"{AppInfo.DisplayVersion} ({AppInfo.Channel})");
            return true;
        }

        bool wantsHelp = HasFlag(args, "--help") || HasFlag(args, "-h");
        string? command = args.FirstOrDefault(argument => !argument.StartsWith('-'));

        if (command is null)
        {
            if (!wantsHelp)
            {
                return false;
            }

            command = "help";
        }

        if (!KnownCommands.Contains(command))
        {
            return false;
        }

        if (wantsHelp && !string.Equals(command, "help", StringComparison.OrdinalIgnoreCase))
        {
            command = "help";
        }

        try
        {
            Environment.ExitCode = string.Equals(command, "help", StringComparison.OrdinalIgnoreCase)
                ? Help()
                : RunCommand(command.ToLowerInvariant(), args, json);
        }
        catch (UnsupportedDataSchemaException exception)
        {
            Console.Error.WriteLine("This data root belongs to a newer build and was not changed.");
            Console.Error.WriteLine(exception.Message);
            Environment.ExitCode = 1;
        }
        catch (DataSchemaException exception)
        {
            Console.Error.WriteLine("This data root has an invalid schema marker and was not changed.");
            Console.Error.WriteLine(exception.Message);
            Environment.ExitCode = 1;
        }
        catch (PackageException exception)
        {
            Console.Error.WriteLine(exception.Message);
            Environment.ExitCode = 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine("Command failed: " + exception.Message);
            Environment.ExitCode = 1;
        }

        return true;
    }

    private static int RunCommand(string command, string[] args, bool json)
    {
        // Author/file tooling that needs no library or data root.
        if (command == "lint")
        {
            return Lint(args, json);
        }

        if (command == "delta")
        {
            return Delta(args, json);
        }

        if (command == "release-check")
        {
            return ReleaseCheck(args, json);
        }

        if (command == "bridge")
        {
            return Bridge(args, json);
        }

        if (command == "collection")
        {
            List<string> checkValues = Positional(args);
            if (checkValues.Count > 1
                && string.Equals(checkValues[1], "check", StringComparison.OrdinalIgnoreCase))
            {
                return CollectionCheck(args, json);
            }
        }

        string root = ResolveRoot(args);
        string dataDir = Path.Combine(root, "data");
        if (!File.Exists(Path.Combine(dataDir, "mods.json")))
        {
            Console.Error.WriteLine("No VI Mod Manager library found at " + root);
            Console.Error.WriteLine("Pass --data-root <folder> or set VIMM_DATA_ROOT.");
            return 1;
        }

        if (!DataRootLock.TryAcquire(root, out DataRootLock? handle, out string? reason))
        {
            Console.Error.WriteLine(reason);
            return 3;
        }

        using (handle)
        {
            // A headless read must not prune the recycle bin; only explicit user actions do that.
            var services = new AppServices(root, pruneTrash: false);
            return command switch
            {
                "doctor" => Doctor(services, json),
                "list" => List(services, json),
                "verify" => Verify(services, json),
                "diagnostics" => Diagnostics(services, json),
                "plan" => Plan(services, json),
                "receipt" => Receipt(services, args, json),
                "storage" => Storage(services, json),
                "tree" => Tree(services, args, json),
                "conflicts" => Conflicts(services, json),
                "collection" => CollectionInstall(services, args, json),
                "saves" => Saves(services, args, json),
                _ => Help(),
            };
        }
    }

    private static int Doctor(AppServices services, bool json)
    {
        var mods = services.Manager.ListMods();
        string target = services.Settings.Current.TargetPath.Trim();
        bool targetSet = target.Length > 0;
        bool targetExists = targetSet && Directory.Exists(target);
        int missingArchives = mods.Count(mod => !File.Exists(Path.Combine(services.ModsDir, mod.Package)));
        int conflicts = services.Manager.Conflicts().Count;
        int duplicates = mods
            .Where(mod => mod.Sha256.Length > 0)
            .GroupBy(mod => mod.Sha256, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Sum(group => group.Count() - 1);
        var trash = services.Manager.ListTrash();
        long trashBytes = trash.Sum(entry => entry.Bytes);
        DataSchemaReadResult schema = DataSchema.Read(Path.Combine(services.DataDir, "mods.json"));
        string schemaLabel = schema.Status == DataSchemaStatus.Current
            ? schema.Version + " (current)"
            : schema.Version + " (" + schema.Status.ToString().ToLowerInvariant() + "; migrated on next save)";
        bool journalOk = !services.Manager.HasCorruptJournal;
        bool clean = targetExists && missingArchives == 0 && conflicts == 0 && journalOk;

        if (json)
        {
            WriteJson(new
            {
                app = "VI Mod Manager",
                version = AppInfo.DisplayVersion,
                channel = AppInfo.Channel,
                dataRoot = services.Root,
                schemaVersion = schema.Version,
                schemaStatus = schema.Status.ToString().ToLowerInvariant(),
                target = new { path = target, isSet = targetSet, exists = targetExists },
                packages = new
                {
                    total = mods.Count,
                    enabled = mods.Count(mod => mod.Enabled),
                    deployed = mods.Count(mod => mod.Installed),
                    missingArchives,
                    duplicates,
                },
                overlaps = conflicts,
                trash = new { items = trash.Count, bytes = trashBytes },
                undo = services.Manager.UndoLabel,
                journal = new { ok = journalOk, recoveryWarning = services.Manager.RecoveryWarning },
                clean,
            });
            return clean ? 0 : 1;
        }

        Console.WriteLine($"VI Mod Manager {AppInfo.DisplayVersion} ({AppInfo.Channel})");
        Console.WriteLine("Data root:     " + services.Root);
        Console.WriteLine($"Schema:        {schemaLabel}");
        Console.WriteLine("Target:        " + (targetSet ? (targetExists ? target : target + "  [missing]") : "[not set]"));
        Console.WriteLine($"Packages:      {mods.Count} total | {mods.Count(mod => mod.Enabled)} enabled | {mods.Count(mod => mod.Installed)} deployed");
        if (missingArchives > 0)
        {
            Console.WriteLine($"Archives:      {missingArchives} missing");
        }

        if (duplicates > 0)
        {
            Console.WriteLine($"Duplicates:    {duplicates} package(s) share a SHA-256");
        }

        Console.WriteLine($"Overlaps:      {conflicts}");
        Console.WriteLine($"Recycle bin:   {trash.Count} item(s) | {PackageFetcher.FormatBytes(trashBytes)}");
        Console.WriteLine("Undo:          " + (services.Manager.UndoLabel ?? "nothing to undo"));
        Console.WriteLine("Journal:       " + (journalOk ? "ok" : "unreadable - " + services.Manager.RecoveryWarning));
        if (!journalOk && services.Manager.RecoveryWarning is null)
        {
            Console.WriteLine("               open the app to acknowledge the corrupt transaction record");
        }

        Console.WriteLine(clean ? "Result:        clean" : "Result:        problems found");
        return clean ? 0 : 1;
    }

    private static int List(AppServices services, bool json)
    {
        var mods = services.Manager.LoadOrder();
        if (json)
        {
            WriteJson(mods.Select(mod => new
            {
                id = mod.Id,
                name = mod.Name,
                version = mod.Version,
                kind = mod.Kind,
                enabled = mod.Enabled,
                deployed = mod.Installed,
                sha256 = mod.Sha256,
            }));
            return 0;
        }

        if (mods.Count == 0)
        {
            Console.WriteLine("No packages in the library.");
            return 0;
        }

        Console.WriteLine($"{"ORDER",-5} {"ENABLED",-7} {"DEPLOYED",-8} {"NAME",-32} VERSION");
        int order = 1;
        foreach (var mod in mods)
        {
            Console.WriteLine(
                $"{order++,-5} {(mod.Enabled ? "yes" : "no"),-7} {(mod.Installed ? "yes" : "no"),-8} {Trim(mod.Name, 32),-32} {mod.Version}");
        }

        return 0;
    }

    private static int Verify(AppServices services, bool json)
    {
        var mods = services.Manager.ListMods();
        var failures = new List<(string Name, string Problem)>();
        var results = new List<object>();

        foreach (var mod in mods)
        {
            string package = Path.Combine(services.ModsDir, mod.Package);
            string problem;
            if (!File.Exists(package))
            {
                problem = "package archive is missing";
            }
            else
            {
                string actual = Hashing.Sha256File(package);
                problem = string.Equals(actual, mod.Sha256, StringComparison.OrdinalIgnoreCase)
                    ? ""
                    : "SHA-256 does not match the import record";
            }

            if (problem.Length > 0)
            {
                failures.Add((mod.Name, problem));
            }

            results.Add(new { name = mod.Name, ok = problem.Length == 0, problem });
        }

        if (json)
        {
            WriteJson(new { total = mods.Count, failures = failures.Count, packages = results });
            return failures.Count == 0 ? 0 : 1;
        }

        foreach (var (name, problem) in failures)
        {
            Console.WriteLine($"FAIL  {name} - {problem}");
        }

        Console.WriteLine(failures.Count == 0
            ? $"{mods.Count} package(s) match their SHA-256 records."
            : $"{failures.Count} of {mods.Count} package(s) failed verification.");
        return failures.Count == 0 ? 0 : 1;
    }

    private static int Diagnostics(AppServices services, bool json)
    {
        DiagnosticBundleResult result = DiagnosticBundle.Create(
            services.DataDir,
            AppInfo.Version,
            dataRoot: services.Root,
            settings: services.Settings.Current,
            manager: services.Manager);

        if (json)
        {
            WriteJson(new { path = result.Path, bytes = result.Bytes, included = result.Included });
        }
        else
        {
            Console.WriteLine("Local diagnostics bundle (nothing uploaded):");
            Console.WriteLine(result.Path);
            Console.WriteLine($"{result.Included.Count} file(s) | {PackageFetcher.FormatBytes(result.Bytes)}");
        }

        return 0;
    }

    private static int Plan(AppServices services, bool json)
    {
        string target = services.Settings.Current.TargetPath.Trim();
        if (target.Length == 0 || !Directory.Exists(target))
        {
            Console.Error.WriteLine("No existing target folder is set. Set one in the app first.");
            return 1;
        }

        var plans = services.Manager.BuildPlanAll(target);
        int blocked = plans.Count(item => !item.Plan.CanDeploy);

        if (json)
        {
            WriteJson(new
            {
                target,
                packages = plans.Select(item => new
                {
                    name = item.Mod.Name,
                    add = item.Plan.AddCount,
                    replace = item.Plan.ReplaceCount,
                    replacesExisting = item.Plan.ReplacesExistingCount,
                    scripts = item.Plan.ScriptFileCount,
                    bytesToWrite = item.Plan.BytesToWrite,
                    bytesToBackup = item.Plan.BytesToBackup,
                    canDeploy = item.Plan.CanDeploy,
                    blockers = item.Plan.Blockers,
                    warnings = item.Plan.Warnings,
                }),
                blocked,
            });
            return blocked == 0 ? 0 : 1;
        }

        if (plans.Count == 0)
        {
            Console.WriteLine("No enabled package needs deployment.");
            return 0;
        }

        foreach (var (mod, plan) in plans)
        {
            Console.WriteLine(
                $"{(plan.CanDeploy ? "OK   " : "BLOCK")} {Trim(mod.Name, 36),-36} " +
                $"{plan.AddCount} new, {plan.ReplacesExistingCount} replacing, {plan.ScriptFileCount} script(s), " +
                $"{PackageFetcher.FormatBytes(plan.BytesToWrite)} write");
            foreach (string blocker in plan.Blockers)
            {
                Console.WriteLine("      - " + blocker);
            }
        }

        Console.WriteLine(blocked == 0
            ? $"{plans.Count} package(s) ready to deploy."
            : $"{blocked} of {plans.Count} package(s) are blocked.");
        return blocked == 0 ? 0 : 1;
    }

    private static int Lint(string[] args, bool json)
    {
        List<string> values = Positional(args);
        string? path = values.Count > 1 ? values[1] : null;
        if (path is null)
        {
            Console.Error.WriteLine("Usage: vimm lint <manifest.json | package.zip> [--json]");
            return 2;
        }

        string full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            Console.Error.WriteLine("No such file: " + full);
            return 2;
        }

        JsonObject? manifest;
        try
        {
            if (string.Equals(Path.GetExtension(full), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = ZipFile.OpenRead(full);
                ZipArchiveEntry? entry = archive.GetEntry(Packages.ManifestFileName);
                if (entry is null)
                {
                    Console.Error.WriteLine("That package has no " + Packages.ManifestFileName + ".");
                    return 1;
                }

                using var reader = new StreamReader(entry.Open());
                manifest = JsonNode.Parse(reader.ReadToEnd()) as JsonObject;
            }
            else
            {
                manifest = JsonNode.Parse(File.ReadAllText(full)) as JsonObject;
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or IOException)
        {
            Console.Error.WriteLine("Could not read the manifest: " + exception.Message);
            return 1;
        }

        if (manifest is null)
        {
            Console.Error.WriteLine("The manifest must be a JSON object.");
            return 1;
        }

        IReadOnlyList<LintIssue> issues = ManifestLinter.Lint(manifest);
        bool hasErrors = ManifestLinter.HasErrors(issues);

        if (json)
        {
            WriteJson(new
            {
                path = full,
                errors = issues.Count(issue => issue.Severity == "error"),
                warnings = issues.Count(issue => issue.Severity != "error"),
                issues,
            });
            return hasErrors ? 1 : 0;
        }

        if (issues.Count == 0)
        {
            Console.WriteLine("Manifest is clean.");
            return 0;
        }

        foreach (LintIssue issue in issues)
        {
            Console.WriteLine($"{issue.Severity.ToUpperInvariant(),-7} {issue.Field,-18} {issue.Message}");
        }

        Console.WriteLine(hasErrors
            ? $"{issues.Count} issue(s); fix the errors before packaging."
            : $"{issues.Count} warning(s); no blocking errors.");
        return hasErrors ? 1 : 0;
    }

    private static int Receipt(AppServices services, string[] args, bool json)
    {
        var mods = services.Manager.ListMods()
            .Where(mod => mod.Installed)
            .OrderBy(mod => mod.Priority)
            .ThenBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (json)
        {
            WriteJson(new
            {
                app = "VI Mod Manager",
                version = AppInfo.DisplayVersion,
                generatedAt = DateTimeOffset.UtcNow.ToString("O"),
                target = services.Settings.Current.TargetPath,
                packages = mods.Select(mod => new
                {
                    name = mod.Name,
                    version = mod.Version,
                    sha256 = mod.Sha256,
                    files = mod.InstalledFiles.Select(file => new
                    {
                        destination = file.Destination,
                        installedHash = file.InstalledHash,
                    }),
                }),
            });
            return 0;
        }

        string text = DeploymentReceipt.BuildMarkdown(
            services.Manager,
            services.Settings.Current.TargetPath,
            AppInfo.DisplayVersion,
            AppInfo.Channel);

        string? output = ValueOf(args, "--out");
        if (output is not null)
        {
            string full = Path.GetFullPath(output);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
            Console.WriteLine("Receipt written to " + full);
        }
        else
        {
            Console.Write(text);
        }

        return 0;
    }

    private static int Storage(AppServices services, bool json)
    {
        IReadOnlyList<ModStorageUsage> usage = services.Manager.MeasureModStorage();
        if (json)
        {
            WriteJson(usage.Select(item => new
            {
                id = item.Id,
                name = item.Name,
                archiveBytes = item.ArchiveBytes,
                deployedBytes = item.DeployedBytes,
                backupBytes = item.BackupBytes,
                totalBytes = item.TotalBytes,
            }));
            return 0;
        }

        if (usage.Count == 0)
        {
            Console.WriteLine("No packages in the library.");
            return 0;
        }

        Console.WriteLine($"{"NAME",-32} {"ARCHIVE",10} {"DEPLOYED",10} {"BACKUPS",10} {"TOTAL",10}");
        foreach (ModStorageUsage item in usage)
        {
            Console.WriteLine(
                $"{Trim(item.Name, 32),-32} {PackageFetcher.FormatBytes(item.ArchiveBytes),10} " +
                $"{PackageFetcher.FormatBytes(item.DeployedBytes),10} {PackageFetcher.FormatBytes(item.BackupBytes),10} " +
                $"{PackageFetcher.FormatBytes(item.TotalBytes),10}");
        }

        Console.WriteLine(
            $"Total: {PackageFetcher.FormatBytes(usage.Sum(item => item.TotalBytes))} across {usage.Count} package(s).");
        return 0;
    }

    private static int Tree(AppServices services, string[] args, bool json)
    {
        List<string> values = Positional(args);
        string action = values.Count > 1 ? values[1].ToLowerInvariant() : "verify";
        string target = services.Settings.Current.TargetPath.Trim();
        if (target.Length == 0 || !Directory.Exists(target))
        {
            Console.Error.WriteLine("No existing target folder is set. Set one in the app first.");
            return 1;
        }

        if (action == "capture")
        {
            TreeBaselineRecord record = services.Manager.CaptureTreeBaseline(target);
            if (json)
            {
                WriteJson(new { target, files = record.Files.Count, createdAt = record.CreatedAt });
            }
            else
            {
                Console.WriteLine($"Recorded {record.Files.Count} file(s) as the pristine snapshot for {target}.");
            }

            return 0;
        }

        if (action == "forget")
        {
            services.Manager.RemoveTreeBaseline(target);
            Console.WriteLine("Pristine snapshot removed for " + target + ".");
            return 0;
        }

        TreeBaselineDiff diff = services.Manager.VerifyTreeBaseline(target);
        if (!diff.HasBaseline)
        {
            Console.Error.WriteLine("No pristine snapshot exists for that folder. Run: vimm tree capture");
            return 1;
        }

        if (json)
        {
            WriteJson(new
            {
                target,
                createdAt = diff.CreatedAt,
                unchanged = diff.Unchanged,
                changes = diff.Changes,
            });
            return diff.Changes.Count == 0 ? 0 : 1;
        }

        foreach (TreeBaselineChange change in diff.Changes.Take(100))
        {
            string owner = change.Owner is null ? "" : "  [" + change.Owner + "]";
            Console.WriteLine($"{change.State.ToUpperInvariant(),-8} {change.Path}{owner}");
        }

        Console.WriteLine(diff.Changes.Count == 0
            ? $"Folder matches the snapshot: {diff.Unchanged} unchanged file(s)."
            : $"{diff.Changes.Count} difference(s) from the snapshot; {diff.Unchanged} unchanged.");
        return diff.Changes.Count == 0 ? 0 : 1;
    }

    private static int Conflicts(AppServices services, bool json)
    {
        var explanations = services.Manager.ConflictTree()
            .Select(node => ConflictExplainer.Explain(node, services.Manager))
            .ToList();
        var patchExplanations = services.Manager.PatchConflicts()
            .Select(node => ConflictExplainer.ExplainPatch(node, services.Manager))
            .ToList();
        if (json)
        {
            WriteJson(new
            {
                destinations = explanations.Select(DescribeConflict),
                patches = patchExplanations.Select(DescribeConflict),
            });
            return 0;
        }

        if (explanations.Count == 0 && patchExplanations.Count == 0)
        {
            Console.WriteLine("No destination conflicts.");
            return 0;
        }

        foreach (ConflictExplanation item in explanations.Take(50))
        {
            Console.WriteLine(item.Destination + "  ->  " + item.Winner);
            foreach (string claimant in item.Claimants)
            {
                Console.WriteLine("  " + claimant);
            }

            foreach (string conflict in item.KeyConflicts)
            {
                Console.WriteLine("  KEY CONFLICT  " + conflict);
            }
        }

        if (patchExplanations.Count > 0)
        {
            Console.WriteLine("Patch target conflicts (later package wins shared keys):");
            foreach (ConflictExplanation item in patchExplanations.Take(50))
            {
                Console.WriteLine(item.Destination + "  ->  " + item.Winner);
                foreach (string claimant in item.Claimants)
                {
                    Console.WriteLine("  " + claimant);
                }

                foreach (string conflict in item.KeyConflicts)
                {
                    Console.WriteLine("  KEY CONFLICT  " + conflict);
                }
            }
        }

        Console.WriteLine(
            $"{explanations.Count} shared destination(s), {patchExplanations.Count} shared patch target(s).");
        return 0;
    }

    private static object DescribeConflict(ConflictExplanation item) => new
    {
        destination = item.Destination,
        winner = item.Winner,
        claimants = item.Claimants,
        keyConflicts = item.KeyConflicts,
    };

    private static int Delta(string[] args, bool json)
    {
        List<string> values = Positional(args);
        string action = values.Count > 1 ? values[1].ToLowerInvariant() : "";
        string? output = ValueOf(args, "--out");

        if (action == "build" && values.Count >= 4)
        {
            DeltaDocument document = DeltaUpdate.Build(values[2], values[3]);
            string path = output ?? Path.ChangeExtension(values[3], DeltaUpdate.Extension);
            string saved = DeltaUpdate.Write(path, document);
            int copied = document.Chunks.Count(chunk => chunk.CopyOffset >= 0);
            if (json)
            {
                WriteJson(new
                {
                    path = saved,
                    chunks = document.Chunks.Count,
                    copied,
                    literal = document.Chunks.Count - copied,
                    sourceSha256 = document.SourceSha256,
                    resultSha256 = document.ResultSha256,
                    bytes = new FileInfo(saved).Length,
                });
            }
            else
            {
                Console.WriteLine($"Delta written: {saved}");
                Console.WriteLine($"{copied} reused block(s), {document.Chunks.Count - copied} literal block(s), " +
                                  $"{PackageFetcher.FormatBytes(new FileInfo(saved).Length)}.");
            }

            return 0;
        }

        if (action == "apply" && values.Count >= 4)
        {
            string destination = output ?? Path.ChangeExtension(values[3], null) + ".rebuilt";
            DeltaUpdate.Apply(values[2], values[3], destination);
            if (json)
            {
                WriteJson(new { path = Path.GetFullPath(destination), bytes = new FileInfo(destination).Length });
            }
            else
            {
                Console.WriteLine("Rebuilt and verified: " + Path.GetFullPath(destination));
            }

            return 0;
        }

        Console.Error.WriteLine("Usage: vimm delta build <old> <new> [--out file.vmmdelta]");
        Console.Error.WriteLine("       vimm delta apply <source> <delta.vmmdelta> [--out result]");
        return 2;
    }

    private static int Bridge(string[] args, bool json)
    {
        List<string> values = Positional(args);
        if (values.Count < 3 || !string.Equals(values[1], "mo2", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Usage: vimm bridge mo2 <profile folder | modlist.txt> --out setup.vmmpack");
            return 2;
        }

        string source = values[2];
        ModpackDocument document = ImportBridges.ReadMo2Profile(source);
        string output = ValueOf(args, "--out")
            ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source)) ?? ".", "mo2-import" + ModpackBundles.Extension);
        string saved = ModpackBundles.Write(output, document);

        if (json)
        {
            WriteJson(new { path = saved, entries = document.Entries.Count, warnings = document.Warnings });
        }
        else
        {
            Console.WriteLine($"Read {document.Entries.Count} MO2 entr(ies) into {saved}");
            foreach (string warning in document.Warnings)
            {
                Console.WriteLine("- " + warning);
            }
        }

        return 0;
    }

    private static (ModpackDocument Document, string Folder) ReadCollection(string[] args)
    {
        List<string> values = Positional(args);
        string? path = values.Count > 2 ? values[2] : null;
        string? folder = ValueOf(args, "--folder");
        if (path is null || folder is null)
        {
            throw new PackageException("Usage: vimm collection <check|install> <file.vmmpack> --folder <dir>");
        }

        return (ModpackBundles.Read(path), folder);
    }

    private static int CollectionCheck(string[] args, bool json)
    {
        try
        {
            var (document, folder) = ReadCollection(args);
            CollectionResolution resolution = CollectionResolver.Resolve(document, folder);
            if (json)
            {
                WriteJson(new
                {
                    name = document.Name,
                    present = resolution.PresentCount,
                    missing = resolution.MissingCount,
                    mismatched = resolution.MismatchCount,
                    matches = resolution.Matches,
                    extraFiles = resolution.ExtraFiles,
                    warnings = resolution.Warnings,
                });
                return resolution.MissingCount + resolution.MismatchCount == 0 ? 0 : 1;
            }

            foreach (CollectionMatch match in resolution.Matches)
            {
                Console.WriteLine($"{match.Status.ToUpperInvariant(),-9} {match.Entry.Name}" +
                                  (match.Path.Length > 0 ? "  " + Path.GetFileName(match.Path) : ""));
            }

            Console.WriteLine($"{resolution.PresentCount} present, {resolution.MissingCount} missing, " +
                              $"{resolution.MismatchCount} mismatched, {resolution.ExtraFiles.Count} extra.");
            foreach (string warning in resolution.Warnings)
            {
                Console.WriteLine("- " + warning);
            }

            return resolution.MissingCount + resolution.MismatchCount == 0 ? 0 : 1;
        }
        catch (PackageException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static int CollectionInstall(AppServices services, string[] args, bool json)
    {
        if (!HasFlag(args, "--yes"))
        {
            Console.Error.WriteLine("Refusing to import without --yes. Preview with: vimm collection check ...");
            return 2;
        }

        var (document, folder) = ReadCollection(args);
        CollectionInstallResult result = CollectionResolver.Install(services.Manager, document, folder);
        if (json)
        {
            WriteJson(new
            {
                imported = result.Imported,
                applied = result.Applied,
                missing = result.Missing,
                warnings = result.Warnings,
            });
        }
        else
        {
            Console.WriteLine($"Imported {result.Imported} package(s); applied {result.Applied} entr(ies).");
            if (result.Missing.Count > 0)
            {
                Console.WriteLine("Missing: " + string.Join(", ", result.Missing.Take(12)));
            }

            foreach (string warning in result.Warnings.Take(12))
            {
                Console.WriteLine("- " + warning);
            }
        }

        return result.Missing.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// Per-profile save-folder backups: backup, list, restore. A restore backs up the current
    /// folder first and verifies hashes, so an explicit command is still reversible.
    /// </summary>
    private static int Saves(AppServices services, string[] args, bool json)
    {
        int index = Array.FindIndex(args, argument =>
            string.Equals(argument, "saves", StringComparison.OrdinalIgnoreCase));
        string action = index >= 0
            ? args.Skip(index + 1).FirstOrDefault(argument => !argument.StartsWith('-')) ?? "list"
            : "list";
        string profile = ValueOf(args, "--profile") ?? "default";
        string? folder = ValueOf(args, "--folder");

        var store = services.Manager.SaveGames;
        if (string.Equals(action, "backup", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                Console.Error.WriteLine("saves backup needs --folder <save folder>.");
                return 1;
            }

            SaveBackupInfo info = store.Backup(profile, folder, ValueOf(args, "--label"));
            if (json)
            {
                WriteJson(info);
            }
            else
            {
                Console.WriteLine($"Backed up {info.Files} file(s), {info.Bytes} byte(s) to {info.Folder}");
            }

            return 0;
        }

        if (string.Equals(action, "list", StringComparison.OrdinalIgnoreCase))
        {
            var items = store.List(profile);
            if (json)
            {
                WriteJson(items);
            }
            else
            {
                foreach (SaveBackupInfo item in items)
                {
                    Console.WriteLine($"{item.Id}  {item.Time}  {item.Files} file(s)  {item.Bytes} byte(s)  {item.Label}");
                }

                if (items.Count == 0)
                {
                    Console.WriteLine("No save backups for this profile.");
                }
            }

            return 0;
        }

        if (string.Equals(action, "restore", StringComparison.OrdinalIgnoreCase))
        {
            string? id = ValueOf(args, "--id");
            if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(id))
            {
                Console.Error.WriteLine("saves restore needs --folder <save folder> and --id <backup>.");
                return 1;
            }

            SaveBackupInfo info = store.Restore(profile, id, folder);
            if (json)
            {
                WriteJson(info);
            }
            else
            {
                Console.WriteLine($"Restored {info.Files} file(s) into {info.SourcePath}");
            }

            return 0;
        }

        Console.Error.WriteLine("Unknown saves action. Use backup, list or restore.");
        return 1;
    }

    /// <summary>
    /// Evaluates the release checklist from CI-reported facts. It cannot run dotnet itself, so the
    /// workflow passes --build-ok/--tests-ok and the parsed test totals. Exit code 1 when blocked.
    /// </summary>
    private static int ReleaseCheck(string[] args, bool json)
    {
        string repo = Path.GetFullPath(ValueOf(args, "--repo") ?? Directory.GetCurrentDirectory());
        bool requireSigned = HasFlag(args, "--require-signed");
        bool buildOk = HasFlag(args, "--build-ok");
        bool testsOk = HasFlag(args, "--tests-ok");
        int.TryParse(ValueOf(args, "--tests-total"), out int total);
        int.TryParse(ValueOf(args, "--tests-failed"), out int failed);
        string signing = ValueOf(args, "--signing") ?? AppInfo.SigningStatus;

        var input = new ReleaseChecklistInput(
            repo,
            AppInfo.Version,
            buildOk,
            testsOk,
            total,
            failed,
            signing,
            NoTelemetry: true,
            NoAutoUpdater: true,
            NoPackageExecution: true,
            NoPrivilegeEscalation: true,
            RequireSignedRelease: requireSigned);

        ReleaseChecklistResult result = ReleaseChecklist.Evaluate(input);
        string rendered = ReleaseChecklist.Render(result);
        if (json)
        {
            WriteJson(new
            {
                blocked = result.Blocked,
                allSatisfied = result.AllSatisfied,
                failures = result.Failures,
                items = result.Items.Select(item => new
                {
                    item.Id,
                    item.Title,
                    item.Satisfied,
                    item.Required,
                    item.Detail,
                }),
            });
        }
        else
        {
            Console.Write(rendered);
        }

        string outPath = ValueOf(args, "--out") ?? Path.Combine(repo, "release-checklist.md");
        try
        {
            File.WriteAllText(outPath, rendered);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Could not write the checklist report: " + exception.Message);
        }

        return result.Blocked ? 1 : 0;
    }

    private static int Help()
    {
        Console.WriteLine($"VI Mod Manager {AppInfo.DisplayVersion} - headless commands");
        Console.WriteLine();
        Console.WriteLine("  vimm doctor [--json]       Check data, target, archives, overlaps and the journal");
        Console.WriteLine("  vimm list [--json]         List packages in load order");
        Console.WriteLine("  vimm verify [--json]       Hash every package against its import record");
        Console.WriteLine("  vimm plan [--json]         Show what deploy-all would write, with blockers");
        Console.WriteLine("  vimm lint <file> [--json]  Lint a manifest.json or package.zip");
        Console.WriteLine("  vimm receipt [--out FILE]  Markdown receipt of the current deployment");
        Console.WriteLine("  vimm storage [--json]      Per-package archive, deployed and backup bytes");
        Console.WriteLine("  vimm tree <capture|verify|forget>  Pristine target snapshot and comparison");
        Console.WriteLine("  vimm conflicts [--json]    Explain destination conflicts and key clashes");
        Console.WriteLine("  vimm delta build|apply     Build or apply a .vmmdelta between two files");
        Console.WriteLine("  vimm collection check|install <pack> --folder <dir>");
        Console.WriteLine("  vimm bridge mo2 <profile>  Convert a Mod Organizer 2 list to .vmmpack");
        Console.WriteLine("  vimm diagnostics [--json]  Write a local support ZIP (no upload)");
        Console.WriteLine("  vimm release-check [--repo DIR] [--build-ok] [--tests-ok] [--tests-total N] [--tests-failed N]");
        Console.WriteLine("                             Enforce the release checklist (see docs/RELEASE_CHECKLIST.md)");
        Console.WriteLine("  vimm saves backup|list|restore --folder DIR --profile ID [--id BACKUP]");
        Console.WriteLine("                             Back up or restore a game save folder per profile");
        Console.WriteLine("  vimm --version             Print the version");
        Console.WriteLine();
        Console.WriteLine("Options");
        Console.WriteLine("  --data-root <folder>       Use a specific data root");
        Console.WriteLine("  --json                     Machine-readable output");
        Console.WriteLine();
        Console.WriteLine("Run without a command to open the app.");
        return 0;
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(argument => string.Equals(argument, flag, StringComparison.OrdinalIgnoreCase));

    private static List<string> Positional(string[] args)
    {
        var values = new List<string>();
        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            if (argument.StartsWith('-'))
            {
                if (string.Equals(argument, "--data-root", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(argument, "--out", StringComparison.OrdinalIgnoreCase))
                {
                    index++;
                }

                continue;
            }

            values.Add(argument);
        }

        return values;
    }

    private static string? ValueOf(string[] args, string option)
    {
        int index = Array.FindIndex(args, argument =>
            string.Equals(argument, option, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static string ResolveRoot(string[] args)
    {
        int index = Array.FindIndex(args, argument =>
            string.Equals(argument, "--data-root", StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length
            ? Path.GetFullPath(args[index + 1])
            : AppServices.ResolveRoot();
    }

    private static string Trim(string value, int length) =>
        value.Length <= length ? value : value[..(length - 3)] + "...";

    private static void WriteJson(object value) =>
        Console.WriteLine(JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
}
