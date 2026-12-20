using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>Release tooling: diagnostics bundle, performance budget + progress/ETA, release packaging.</summary>
public sealed class ReleaseToolingTests : IDisposable
{
    private readonly string _root;

    public ReleaseToolingTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-release-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // best-effort temp cleanup
        }
    }

    // -------------------------------------------------------- progress

    [Fact]
    public void OperationProgressComputesFractionAndEta()
    {
        var progress = new OperationProgress("op", "p", 1, 4, "x", Elapsed: TimeSpan.FromSeconds(1));
        Assert.Equal(0.25, progress.Fraction, 3);
        Assert.Equal(TimeSpan.FromSeconds(3), OperationProgress.EstimateRemaining(1, 4, TimeSpan.FromSeconds(1)));
        Assert.Equal(TimeSpan.Zero, OperationProgress.EstimateRemaining(4, 4, TimeSpan.FromSeconds(1)));
        Assert.Null(OperationProgress.EstimateRemaining(0, 4, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void PerformanceBudgetFlagsExceeded()
    {
        var measure = new PerformanceMeasure("Deploy", TimeSpan.FromSeconds(100), 999, 999, TimeSpan.FromSeconds(5));
        BudgetCheck check = PerformanceBudgetChecker.Check(measure, maxDeployedBytes: 10, maxFilesPerOperation: 10);
        Assert.False(check.WithinBudget);
        Assert.NotEmpty(check.Exceeded);
        Assert.False(measure.WithinBudget);
    }

    // --------------------------------------------------- diagnostics

    [Fact]
    public void DiagnosticBundleIsLocalOnlyRedactedAndComplete()
    {
        string data = Path.Combine(_root, "data");
        string logs = Path.Combine(data, "logs");
        Directory.CreateDirectory(logs);
        AppLog.Configure(logs);
        AppLog.Info($"user {Environment.UserName} did something; token in url https://x.example/a?secret=ABC123");
        // Ensure a log file exists regardless of static logger state in the test host. Use a
        // separate name: AppLog holds vimm.log open for the life of the process.
        File.WriteAllText(Path.Combine(logs, "fixture.log"),
            $"user {Environment.UserName} did something; token in url https://x.example/a?secret=ABC123\n", Encoding.UTF8);

        var settings = new AppSettings { TargetPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "game"), ConfirmDelete = true };

        string game = Path.Combine(_root, "game");
        Directory.CreateDirectory(Path.Combine(game, "VIMM"));
        File.WriteAllText(Path.Combine(game, "VIMM", "loader.log"), "loaded: plugin.asi" + Environment.NewLine);
        File.WriteAllText(Path.Combine(game, "plugin.asi"), "SECRET-ASI-CONTENT");

        DiagnosticBundleResult result = DiagnosticBundle.Create(
            data, "1.0-test", dataRoot: _root, settings, manager: null, gameFolder: game);

        Assert.True(File.Exists(result.Path));
        Assert.True(result.Bytes > 0);
        Assert.Equal(Path.Combine(data, "diagnostics"), result.Folder);

        using var archive = ZipFile.OpenRead(result.Path);
        string[] names = archive.Entries.Select(e => e.FullName).ToArray();
        Assert.Contains("diagnostic-manifest.json", names);
        Assert.Contains("settings.redacted.json", names);
        Assert.Contains("safety-summary.json", names);

        string manifest = Read(archive, "diagnostic-manifest.json");
        Assert.Contains("\"noTelemetry\": true", manifest, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"noAutoUpdater\": true", manifest, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"noPackageExecution\": true", manifest, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"noPrivilegeEscalation\": true", manifest, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.UserName, manifest, StringComparison.OrdinalIgnoreCase);

        // A log entry is captured but secrets in URL query strings are redacted.
        string? logName = names.FirstOrDefault(n => n.StartsWith("logs/", StringComparison.Ordinal));
        Assert.NotNull(logName);
        string log = Read(archive, logName!);
        Assert.DoesNotContain("secret=ABC123", log);
        Assert.DoesNotContain(Environment.UserName, log, StringComparison.OrdinalIgnoreCase);

        // No package contents are copied.
        Assert.DoesNotContain(names, n => n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

        // Game-side evidence: log + plugin names only, never .asi contents.
        Assert.Contains("game/loader.log", names);
        Assert.Contains("game/asi-files.json", names);
        Assert.Contains("plugin.asi", Read(archive, "game/asi-files.json"));
        foreach (var entry in archive.Entries.Where(e => !e.FullName.EndsWith('/')))
        {
            Assert.DoesNotContain("SECRET-ASI-CONTENT", Read(archive, entry.FullName));
        }
    }

    // ----------------------------------------------------- packaging

    [Fact]
    public void ReleasePackagingProducesVerifiableUnsignedPackage()
    {
        string artifacts = Path.Combine(_root, "artifacts");
        Directory.CreateDirectory(artifacts);
        string exe = Path.Combine(artifacts, "ViModManager.exe");
        string notice = Path.Combine(artifacts, "NOTICE.txt");
        File.WriteAllText(exe, "not a real PE but a file");
        File.WriteAllText(notice, "license");

        string output = Path.Combine(_root, "release");
        ReleasePackageResult result = ReleasePackaging.Pack(
            new[] { exe, notice }, output, "VI Mod Manager", "1.0", ReleaseSigning.UnsignedStatus);

        Assert.True(File.Exists(result.PackagePath));
        Assert.True(File.Exists(result.ChecksumPath));
        Assert.True(File.Exists(result.ManifestPath));
        Assert.Equal(ReleasePackaging.ChecksumFileName, Path.GetFileName(result.ChecksumPath));
        Assert.Equal(ReleasePackaging.ManifestFileName, Path.GetFileName(result.ManifestPath));
        Assert.Equal(ReleaseSigning.UnsignedStatus, result.SigningStatus);

        string checksums = File.ReadAllText(result.ChecksumPath);
        Assert.Contains("ViModManager.exe", checksums);
        Assert.Contains(Path.GetFileName(result.PackagePath), checksums);

        string manifest = File.ReadAllText(result.ManifestPath);
        Assert.Contains("\"signed\": false", manifest, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"noTelemetry\": true", manifest, StringComparison.OrdinalIgnoreCase);

        ReleaseVerifyResult verify = ReleasePackaging.Verify(result.PackagePath, result.ChecksumPath);
        Assert.True(verify.ChecksumsMatch, string.Join("; ", verify.Problems));
        Assert.False(verify.Signed); // not a signed PE

        // Tampering with the package breaks checksum verification.
        File.AppendAllText(result.PackagePath, "x");
        ReleaseVerifyResult tampered = ReleasePackaging.Verify(result.PackagePath, result.ChecksumPath);
        Assert.False(tampered.ChecksumsMatch);
        Assert.NotEmpty(tampered.Problems);
    }

    [Fact]
    public void ReleaseSigningNeverClaimsSignedForPlainFile()
    {
        string f = Path.Combine(_root, "plain.txt");
        File.WriteAllText(f, "hello");
        Assert.False(ReleaseSigning.IsAuthenticodeSigned(f));
        Assert.Contains("unsigned", ReleaseSigning.BuildSigningStatus, StringComparison.OrdinalIgnoreCase);
    }

    // ----------------------------------------------------- progress integration

    [Fact]
    public void LoadAllReportsProgressAndDuration()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        var manager = new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
            Path.Combine(_root, "mods"),
            Path.Combine(_root, "backups"));

        var progress = new System.Progress<OperationProgress>(_ => { });
        // No mods; still completes and reports.
        var summary = manager.LoadAll(target, progress);
        Assert.Empty(summary.Loaded);
        Assert.Empty(summary.Failed);
        Assert.True(summary.Duration >= TimeSpan.Zero);
    }

    private static string Read(ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open(), new UTF8Encoding(false));
        return reader.ReadToEnd();
    }
}
