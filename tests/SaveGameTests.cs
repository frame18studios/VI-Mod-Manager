using System;
using System.IO;
using ViModManager.Core;
using Xunit;

namespace ViModManager.Tests;

public sealed class SaveGameTests : IDisposable
{
    private readonly string _root;

    public SaveGameTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-saves-" + Guid.NewGuid().ToString("N"));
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
            // best-effort
        }
    }

    private string SaveFolder(string name)
    {
        string folder = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(folder, "slot1"));
        File.WriteAllText(Path.Combine(folder, "slot1", "save.dat"), "save-" + name);
        File.WriteAllText(Path.Combine(folder, "profile.json"), "{\"x\":1}");
        return folder;
    }

    [Fact]
    public void BackupAndRestoreRoundTripKeepsProfilesSeparate()
    {
        string data = Path.Combine(_root, "data");
        var store = new SaveGameStore(data);
        string save = SaveFolder("saves");

        SaveBackupInfo backup = store.Backup("profile-a", save, "before mods");
        Assert.Equal(2, backup.Files);
        Assert.True(backup.Bytes > 0);
        Assert.Single(store.List("profile-a"));
        Assert.Empty(store.List("profile-b"));

        File.WriteAllText(Path.Combine(save, "slot1", "save.dat"), "changed");
        SaveBackupInfo restored = store.Restore("profile-a", backup.Id, save);

        Assert.Equal("save-saves", File.ReadAllText(Path.Combine(save, "slot1", "save.dat")));
        Assert.Contains("previous folder backed up", restored.Label, StringComparison.OrdinalIgnoreCase);
        // The pre-restore state is itself backed up.
        Assert.Equal(2, store.List("profile-a").Count);
    }

    [Fact]
    public void RestoreRefusesADamagedBackup()
    {
        var store = new SaveGameStore(Path.Combine(_root, "data"));
        string save = SaveFolder("saves");
        SaveBackupInfo backup = store.Backup("p", save);

        File.WriteAllText(Path.Combine(backup.Folder, "slot1", "save.dat"), "tampered");
        Assert.Throws<InvalidDataException>(() => store.Restore("p", backup.Id, save));
    }

    [Fact]
    public void BackupRefusesTheBackupFolderItself()
    {
        string data = Path.Combine(_root, "data");
        var store = new SaveGameStore(data);
        Directory.CreateDirectory(store.BackupRoot);
        Assert.Throws<InvalidOperationException>(() => store.Backup("p", store.BackupRoot));
    }
}
