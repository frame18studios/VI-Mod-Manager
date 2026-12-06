using System;
using System.IO;
using System.Linq;
using System.Text;
using ViModManager.Core;
using Xunit;

namespace ViModManager.Tests;

public sealed class DeltaUpdateTests : IDisposable
{
    private readonly string _root;

    public DeltaUpdateTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-delta-" + Guid.NewGuid().ToString("N"));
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
            // best-effort cleanup
        }
    }

    [Fact]
    public void DeltaRebuildsTheTargetAndKeepsUnchangedBlocks()
    {
        string source = Path.Combine(_root, "old.bin");
        string target = Path.Combine(_root, "new.bin");
        string delta = Path.Combine(_root, "update.vmmdelta");
        string rebuilt = Path.Combine(_root, "rebuilt.bin");

        byte[] original = Enumerable.Repeat((byte)0x41, 512 * 1024).ToArray();
        byte[] updated = original.ToArray();
        new Random(7).NextBytes(updated.AsSpan(200_000, 4096));
        File.WriteAllBytes(source, original);
        File.WriteAllBytes(target, updated);

        DeltaDocument document = DeltaUpdate.Build(source, target);
        DeltaUpdate.Write(delta, document);
        DeltaUpdate.Apply(source, delta, rebuilt);

        Assert.Equal(updated, File.ReadAllBytes(rebuilt));
        Assert.Contains(document.Chunks, chunk => chunk.CopyOffset >= 0);
        Assert.True(new FileInfo(delta).Length < updated.Length);
    }

    [Fact]
    public void PackageTransferUsesADeltaForChangedBlocks()
    {
        string previous = Path.Combine(_root, "previous.zip");
        string incoming = Path.Combine(_root, "incoming.zip");
        string stored = Path.Combine(_root, "library", "package.zip");

        byte[] original = Enumerable.Range(0, 512 * 1024).Select(index => (byte)(index * 31)).ToArray();
        byte[] updated = original.ToArray();
        new Random(11).NextBytes(updated.AsSpan(100_000, 4096));
        File.WriteAllBytes(previous, original);
        File.WriteAllBytes(incoming, updated);

        PackageTransferResult result = PackageTransfer.Copy(incoming, stored, previous);

        Assert.True(result.UsedDelta);
        Assert.Null(result.Fallback);
        Assert.True(result.CopiedChunks > 0);
        Assert.True(result.LiteralChunks > 0);
        Assert.True(result.BytesTransferred < result.FullBytes);
        Assert.Equal(updated, File.ReadAllBytes(stored));
        Assert.Equal(Hashing.Sha256File(incoming), Hashing.Sha256File(stored));
    }

    [Fact]
    public void PackageTransferFallsBackToAVerifiedFullCopy()
    {
        string previous = Path.Combine(_root, "previous.zip");
        string incoming = Path.Combine(_root, "incoming.zip");
        string stored = Path.Combine(_root, "library", "package.zip");

        File.WriteAllBytes(previous, Enumerable.Repeat((byte)0x11, 1024).ToArray());
        byte[] payload = Encoding.UTF8.GetBytes("a tiny new package");
        File.WriteAllBytes(incoming, payload);

        PackageTransferResult result = PackageTransfer.Copy(incoming, stored, previous);

        Assert.False(result.UsedDelta);
        Assert.NotNull(result.Fallback);
        Assert.Equal(payload.Length, result.BytesTransferred);
        Assert.Equal(result.FullBytes, result.BytesTransferred);
        Assert.Equal(payload, File.ReadAllBytes(stored));
        Assert.Equal(Hashing.Sha256File(incoming), Hashing.Sha256File(stored));
    }

    [Fact]
    public void PackageTransferFallsBackWhenThereIsNoEarlierArchive()
    {
        string incoming = Path.Combine(_root, "incoming.zip");
        string stored = Path.Combine(_root, "library", "package.zip");
        File.WriteAllBytes(incoming, Encoding.UTF8.GetBytes("first version"));

        PackageTransferResult result = PackageTransfer.Copy(incoming, stored);

        Assert.False(result.UsedDelta);
        Assert.Equal("No earlier package archive was available.", result.Fallback);
        Assert.Equal("first version", File.ReadAllText(stored));
    }

    [Fact]
    public void DeltaRefusesASourceThatDoesNotMatch()
    {
        string source = Path.Combine(_root, "source.bin");
        string target = Path.Combine(_root, "target.bin");
        string delta = Path.Combine(_root, "x.vmmdelta");
        File.WriteAllBytes(source, Encoding.UTF8.GetBytes("the real source"));
        File.WriteAllBytes(target, Encoding.UTF8.GetBytes("the new result"));
        DeltaUpdate.Write(delta, DeltaUpdate.Build(source, target));

        File.WriteAllBytes(source, Encoding.UTF8.GetBytes("tampered bytes!!"));
        Assert.Throws<PackageException>(() =>
            DeltaUpdate.Apply(source, delta, Path.Combine(_root, "out.bin")));
    }
}
