using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using ViModManager.Core;
using Xunit;

namespace ViModManager.Tests;

/// <summary>Offline coverage for read-only install hints and the pre-deploy guard.</summary>
public sealed class TargetIntelligenceTests : IDisposable
{
    private readonly string _root;

    public TargetIntelligenceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-target-intel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup only.
        }
    }

    [Fact]
    public void InjectedProcessInsideTargetBlocksDeployment()
    {
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        string processPath = Path.Combine(target, "application.exe");

        TargetGuardResult result = TargetGuard.Check(target, new[] { processPath });

        Assert.False(result.Allowed);
        Assert.Contains("application.exe", result.Processes);
        Assert.Contains("Close application.exe before deploying — it is running from the target folder.", result.Message);
    }

    [Fact]
    public void InjectedProcessOutsideTargetAllowsDeployment()
    {
        string target = Path.Combine(_root, "target");
        string elsewhere = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(elsewhere);

        TargetGuardResult result = TargetGuard.Check(
            target,
            new[] { Path.Combine(elsewhere, "application.exe") });

        Assert.True(result.Allowed);
        Assert.Empty(result.Processes);
    }

    [Fact]
    public void SiblingWithTargetNamePrefixDoesNotBlockDeployment()
    {
        string target = Path.Combine(_root, "Game");
        string sibling = Path.Combine(_root, "GameOther");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(sibling);

        TargetGuardResult result = TargetGuard.Check(target, new[] { Path.Combine(sibling, "application.exe") });

        Assert.True(result.Allowed);
        Assert.Empty(result.Processes);
    }

    [Fact]
    public void MissingTargetBlocksDeployment()
    {
        string missing = Path.Combine(_root, "no-such-folder");

        TargetGuardResult result = TargetGuard.Check(missing);

        Assert.False(result.Allowed);
        Assert.Contains("does not exist", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(result.Processes);
    }

    [Fact]
    public void ReadOnlyDirectoryBlocksDeployment()
    {
        // ACLs cannot be set on non-Windows hosts (or under restricted accounts).
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string target = Path.Combine(_root, "locked");
        Directory.CreateDirectory(target);
        var info = new DirectoryInfo(target);
        DirectorySecurity? original = null;

        try
        {
            SecurityIdentifier? user = WindowsIdentity.GetCurrent().User;
            if (user is null)
            {
                return;
            }

            original = info.GetAccessControl(AccessControlSections.Access);
            DirectorySecurity locked = info.GetAccessControl(AccessControlSections.Access);
            locked.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Write, AccessControlType.Deny));
            info.SetAccessControl(locked);
        }
        catch (Exception exception) when (exception is PlatformNotSupportedException
            or UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return;
        }

        try
        {
            TargetGuardResult result = TargetGuard.Check(target);

            Assert.False(result.Allowed);
            Assert.Equal("The target folder is read-only or protected. Choose a folder you can write to.", result.Message);
            Assert.Empty(result.Processes);
        }
        finally
        {
            if (original is not null)
            {
                try
                {
                    info.SetAccessControl(original);
                }
                catch (Exception exception) when (exception is PlatformNotSupportedException
                    or UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    // Restore is best effort; Dispose still removes the temp tree when possible.
                }
            }
        }
    }

}
