using System;
using System.IO;
using System.Linq;
using ViModManager.Core;
using ViModManager.Models;
using ViModManager.ViewModels;
using Xunit;

namespace ViModManager.Tests;

/// <summary>
/// Phase 5: saved script sets on top of the file-only .asi control. Every action is an explicit
/// rename of user-supplied files; no loader, process change or script payload is involved.
/// </summary>
public sealed class Phase5Tests : IDisposable
{
    private readonly string _root;

    public Phase5Tests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-phase5-" + Guid.NewGuid().ToString("N"));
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
            // Best-effort cleanup for a temp directory.
        }
    }

    [Fact]
    public void CaptureStoresNamesOnlyAndApplyRestoresThemByRenaming()
    {
        string target = Folder("target");
        File.WriteAllText(Path.Combine(target, "a.asi"), "SENSITIVE_PAYLOAD_A");
        File.WriteAllText(Path.Combine(target, "b.asi.disabled"), "SENSITIVE_PAYLOAD_B");
        JsonStore<ScriptSetDatabase> store = Store();

        ScriptSet set = ScriptSets.Capture(store, "offline", target);

        Assert.Equal(2, set.Files.Count);
        Assert.Contains(set.Files, file => file.Path == "a.asi" && file.Enabled);
        Assert.Contains(set.Files, file => file.Path == "b.asi" && !file.Enabled);
        Assert.DoesNotContain("SENSITIVE_PAYLOAD", File.ReadAllText(store.FilePath), StringComparison.Ordinal);

        // Change the live folder, then reapply the saved names.
        ScriptFiles.SetEnabled(target, "b.asi.disabled", true);
        ScriptSetResult result = ScriptSets.Apply(set, target);
        Assert.Equal(1, result.Applied);
        Assert.Empty(result.Errors);
        Assert.True(File.Exists(Path.Combine(target, "a.asi")));
        Assert.True(File.Exists(Path.Combine(target, "b.asi.disabled")));

        ScriptSetResult again = ScriptSets.Apply(set, target);
        Assert.Equal(0, again.Applied);
        Assert.Equal(0, again.Skipped);
        Assert.Contains("already matches", again.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplySkipsMissingUnsafeAndUnmanagedEntries()
    {
        string target = Folder("target");
        File.WriteAllText(Path.Combine(target, "c.asi"), "c");
        File.WriteAllText(Path.Combine(target, "notes.txt"), "note");
        var set = new ScriptSet
        {
            Name = "mixed",
            Files =
            {
                new ScriptSetEntry { Path = "gone.asi", Enabled = false },
                new ScriptSetEntry { Path = "../escape.asi", Enabled = false },
                new ScriptSetEntry { Path = "notes.txt", Enabled = false },
                new ScriptSetEntry { Path = "c.asi", Enabled = false },
            },
        };

        ScriptSetResult result = ScriptSets.Apply(set, target);

        Assert.Equal(1, result.Applied);
        Assert.Equal(3, result.Skipped);
        Assert.Contains(result.Errors, error => error.Contains("no longer exists", StringComparison.Ordinal));
        Assert.Equal(2, result.Errors.Count(error => error.Contains("not a managed", StringComparison.Ordinal)));
        Assert.True(File.Exists(Path.Combine(target, "c.asi.disabled")));
        Assert.True(File.Exists(Path.Combine(target, "notes.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "escape.asi")));
    }

    [Fact]
    public void DuplicateNamesAndInvalidNamesAreRejected()
    {
        string target = Folder("target");
        JsonStore<ScriptSetDatabase> store = Store();
        _ = ScriptSets.Capture(store, "alpha", target);

        Assert.Throws<PackageException>(() => ScriptSets.Capture(store, "ALPHA", target));
        Assert.Throws<PackageException>(() => ScriptSets.Capture(store, "", target));
        Assert.Throws<PackageException>(() => ScriptSets.Capture(store, "two\nlines", target));
        Assert.Throws<PackageException>(() => ScriptSets.Capture(store, new string('x', 81), target));
        Assert.Single(ScriptSets.List(store));
    }

    [Fact]
    public void ManagerAndViewModelExposeScriptSetsWithLocalHistory()
    {
        string target = Folder("target");
        File.WriteAllText(Path.Combine(target, "d.asi"), "d");
        JsonStore<ScriptSetDatabase> store = Store();
        var manager = new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(_root, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(_root, "history.json")),
            Path.Combine(_root, "mods"),
            Path.Combine(_root, "backups"),
            null,
            store);
        var viewModel = new MainViewModel(new WorkspaceServices(manager));

        Assert.Empty(viewModel.ScriptSets());
        ScriptSet set = viewModel.SaveScriptSet("clean", target);
        Assert.Single(viewModel.ScriptSets());
        ScriptFiles.SetEnabled(target, "d.asi", false);

        ScriptSetResult result = viewModel.ApplyScriptSet(set, target);
        Assert.Equal(1, result.Applied);
        Assert.True(File.Exists(Path.Combine(target, "d.asi")));

        viewModel.DeleteScriptSet(set);
        Assert.Empty(viewModel.ScriptSets());
        Assert.Contains(manager.History.Current.Entries, entry => entry.Action == "Script set saved");
        Assert.Contains(manager.History.Current.Entries, entry => entry.Action == "Script set applied");
        Assert.Contains(manager.History.Current.Entries, entry => entry.Action == "Script set deleted");
    }

    private string Folder(string name)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private JsonStore<ScriptSetDatabase> Store() =>
        new(Path.Combine(_root, "script-sets.json"));
}
