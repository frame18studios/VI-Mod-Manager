using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ViModManager.Core;

/// <summary>One release-checklist gate.</summary>
public sealed record ReleaseChecklistItem(
    string Id,
    string Title,
    bool Satisfied,
    string Detail,
    bool Required = true);

/// <summary>Aggregate result. <see cref="AllSatisfied"/> is true only when every required gate passes.</summary>
public sealed record ReleaseChecklistResult(
    IReadOnlyList<ReleaseChecklistItem> Items,
    bool AllSatisfied,
    bool Blocked,
    IReadOnlyList<string> Failures);

/// <summary>Inputs for evaluating a release checklist against a repository root.</summary>
public sealed record ReleaseChecklistInput(
    string RepoRoot,
    string AppVersion,
    bool BuildSucceeded,
    bool TestsPassed,
    int TestsTotal,
    int TestsFailed,
    string SigningStatus,
    bool NoTelemetry,
    bool NoAutoUpdater,
    bool NoPackageExecution,
    bool NoPrivilegeEscalation,
    bool RequireSignedRelease = false);

/// <summary>
/// Release-checklist enforcement. Every release gate is an explicit, checkable item; a release is
/// <see cref="ReleaseChecklistResult.Blocked"/> while any required gate is unsatisfied. Nothing is
/// inferred silently. Local-only; no "tier" wording; no secrets are read.
/// </summary>
public static class ReleaseChecklist
{
    public const int MinimumTests = 1;

    public static ReleaseChecklistResult Evaluate(ReleaseChecklistInput input)
    {
        string repo = Path.GetFullPath(input.RepoRoot);
        var items = new List<ReleaseChecklistItem>();

        // Build & test (reported by caller; cannot run dotnet from inside the app).
        items.Add(Gate("build", "Release build succeeds", input.BuildSucceeded, "dotnet build -c Release"));
        items.Add(Gate("tests", "Full test suite passes", input.TestsPassed && input.TestsFailed == 0,
            $"{input.TestsTotal} total, {input.TestsFailed} failed"));
        items.Add(Gate("tests-present", "Test suite present", input.TestsTotal >= MinimumTests
            && Directory.Exists(Path.Combine(repo, "tests")), $"{input.TestsTotal} tests"));

        // Versioning.
        items.Add(Gate("version", "App version set", !string.IsNullOrWhiteSpace(input.AppVersion)
            && input.AppVersion != "0.0.0", input.AppVersion));
        items.Add(Gate("schema", "Data schema versioned", DataSchema.CurrentVersion >= 1,
            "schemaVersion " + DataSchema.CurrentVersion));

        // Safety model (non-negotiable).
        items.Add(Gate("no-telemetry", "No telemetry", input.NoTelemetry, ""));
        items.Add(Gate("no-auto-updater", "No auto-updater", input.NoAutoUpdater, ""));
        items.Add(Gate("no-package-execution", "Manager never executes package code", input.NoPackageExecution, ""));
        items.Add(Gate("no-privilege-escalation", "No privilege escalation", input.NoPrivilegeEscalation, ""));

        // Signing honesty. A signed status must explicitly say signed, not "unsigned"/"pending".
        bool actuallySigned = input.SigningStatus.Contains("signed", StringComparison.OrdinalIgnoreCase)
            && !input.SigningStatus.Contains("unsigned", StringComparison.OrdinalIgnoreCase)
            && !input.SigningStatus.Contains("pending", StringComparison.OrdinalIgnoreCase)
            && !input.SigningStatus.Contains("not", StringComparison.OrdinalIgnoreCase);
        bool unsignedHonest = !input.RequireSignedRelease || actuallySigned;
        items.Add(Gate("signing-honesty", "Signing status honest", !string.IsNullOrWhiteSpace(input.SigningStatus),
            input.SigningStatus, required: false));
        items.Add(Gate("signed-release", "Signed release required", unsignedHonest,
            input.SigningStatus, required: input.RequireSignedRelease));

        // Docs present.
        foreach (string doc in RequiredDocs)
        {
            bool exists = File.Exists(Path.Combine(repo, doc));
            items.Add(Gate("doc:" + doc, "Document present: " + doc, exists, doc, required: false));
        }

        // No "tier" labels inside documentation.
        bool noTier = !DocsContainTier(repo);
        items.Add(Gate("no-tier", "No 'tier' labels in docs", noTier, ""));

        // No obvious committed secrets.
        bool noSecrets = !DocsContainSecrets(repo);
        items.Add(Gate("no-secrets", "No committed secrets in docs", noSecrets, "", required: false));

        var failures = items.Where(i => i.Required && !i.Satisfied).Select(i => i.Title).ToList();
        bool allRequired = failures.Count == 0;
        return new ReleaseChecklistResult(items, allRequired, !allRequired, failures);
    }

    public static string Render(ReleaseChecklistResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Release checklist");
        sb.AppendLine();
        foreach (ReleaseChecklistItem item in result.Items)
        {
            sb.Append(item.Satisfied ? "[x] " : "[ ] ");
            sb.Append(item.Title);
            if (!string.IsNullOrWhiteSpace(item.Detail))
            {
                sb.Append(" — ").Append(item.Detail);
            }

            if (!item.Required)
            {
                sb.Append(" (advisory)");
            }

            sb.AppendLine();
        }

        sb.AppendLine();
        sb.AppendLine(result.AllSatisfied ? "**PASS**" : "**BLOCKED**");
        return sb.ToString();
    }

    private static readonly string[] RequiredDocs =
    {
        "README.md",
        "LICENSE",
        "docs/FORMATS.md",
        "docs/RELEASE_SIGNING.md",
        "docs/ROADMAP.md",
        "docs/RELEASE_CHECKLIST.md",
    };

    private static bool DocsContainTier(string repo)
    {
        string docs = Path.Combine(repo, "docs");
        string readme = Path.Combine(repo, "README.md");
        return ContainsWord(readme, "tier") || (Directory.Exists(docs) && DocsUnder(docs).Any(f => ContainsWord(f, "tier")));
    }

    private static bool DocsContainSecrets(string repo)
    {
        // Conservative scan for obvious committed key material in docs.
        string docs = Path.Combine(repo, "docs");
        string[] needles = { "BEGIN PRIVATE KEY", "BEGIN RSA PRIVATE KEY", "AKIA", "-----BEGIN CERTIFICATE-----" };
        IEnumerable<string> files = DocsUnder(docs).Concat(new[] { Path.Combine(repo, "README.md") }.Where(File.Exists));
        return files.Any(f => { string t = File.ReadAllText(f); return needles.Any(n => t.Contains(n, StringComparison.OrdinalIgnoreCase)); });
    }

    private static IEnumerable<string> DocsUnder(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.md", SearchOption.AllDirectories)
            : Enumerable.Empty<string>();

    private static bool ContainsWord(string file, string word) =>
        File.Exists(file) && File.ReadAllText(file).Contains(word, StringComparison.OrdinalIgnoreCase);

    private static ReleaseChecklistItem Gate(string id, string title, bool satisfied, string detail, bool required = true) =>
        new(id, title, satisfied, detail, required);
}
