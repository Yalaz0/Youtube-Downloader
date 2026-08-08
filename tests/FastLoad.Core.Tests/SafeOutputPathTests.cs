using FastLoad.Infrastructure;
using Xunit;

namespace FastLoad.Core.Tests;

public sealed class SafeOutputPathTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FastLoad.SafePathTests", Guid.NewGuid().ToString("N"));
    private readonly string _outside = Path.Combine(Path.GetTempPath(), "FastLoad.SafePathTargets", Guid.NewGuid().ToString("N"));

    [Fact]
    public void PrepareDirectoryRejectsRelativeAndDevicePaths()
    {
        Assert.Throws<ArgumentException>(() => SafeOutputPath.PrepareDirectory("relative-output"));
        Assert.Throws<ArgumentException>(() => SafeOutputPath.PrepareDirectory(@"\\?\C:\FastLoad"));
    }

    [Fact]
    public void EnsureContainedAcceptsOnlyAbsoluteChildren()
    {
        Directory.CreateDirectory(_root);
        var child = Path.Combine(_root, "video.mp4");

        Assert.Equal(child, SafeOutputPath.EnsureContained(_root, child));
        Assert.Throws<InvalidDataException>(() => SafeOutputPath.EnsureContained(_root, Path.Combine(_root, "..", "outside.mp4")));
        Assert.Throws<InvalidDataException>(() => SafeOutputPath.EnsureContained(_root, "relative.mp4"));
    }

    [Fact]
    public void PrepareDirectoryRejectsExistingLinkBeforeCreatingChild()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
        var link = Path.Combine(_root, "linked");
        if (!TryCreateDirectoryLink(link, _outside)) return;

        var child = Path.Combine(link, "must-not-be-created");
        Assert.Throws<IOException>(() => SafeOutputPath.PrepareDirectory(child));
        Assert.False(Directory.Exists(Path.Combine(_outside, "must-not-be-created")));
    }

    [Fact]
    public void EnsureContainedRejectsFinalPathThroughLink()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
        var link = Path.Combine(_root, "linked");
        if (!TryCreateDirectoryLink(link, _outside)) return;
        var outsideFile = Path.Combine(_outside, "video.mp4");
        File.WriteAllText(outsideFile, "test");

        Assert.Throws<IOException>(() => SafeOutputPath.EnsureContained(_root, Path.Combine(link, "video.mp4")));
    }

    private static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        var link = Path.Combine(_root, "linked");
        if (Directory.Exists(link)) Directory.Delete(link);
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_outside)) Directory.Delete(_outside, true);
    }
}
