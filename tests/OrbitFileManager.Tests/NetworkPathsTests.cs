using OrbitFileManager.Utilities;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>The one rule for "is this on the network" (CH6): network locations have no Recycle Bin.</summary>
public sealed class NetworkPathsTests
{
    [Theory]
    [InlineData(@"\\server\share\x", true)]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\\?\UNC\server\share", true)]
    [InlineData(@"\\?\UNC\server\share\x", true)]
    [InlineData(@"\\.\UNC\server\share\x", true)]
    [InlineData(@"\\.\PhysicalDrive0", false)]
    [InlineData(@"relative\path", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void PathsThatNeedNoLookup(string? path, bool expected)
    {
        Assert.Equal(expected, NetworkPaths.IsNetwork(path, _ => throw new InvalidOperationException("no lookup expected")));
    }

    [Fact]
    public void DriveLetters_UseTheDriveType()
    {
        var asked = new List<string>();
        DriveType Lookup(string root)
        {
            asked.Add(root);
            return root.StartsWith("R", StringComparison.OrdinalIgnoreCase) ? DriveType.Network : DriveType.Fixed;
        }

        Assert.True(NetworkPaths.IsNetwork(@"R:\x", Lookup));
        Assert.True(NetworkPaths.IsNetwork(@"\\?\R:\x", Lookup));
        Assert.False(NetworkPaths.IsNetwork(@"C:\x", Lookup));
        Assert.False(NetworkPaths.IsNetwork(@"\\?\C:\x", Lookup));
        Assert.Equal([@"R:\", @"R:\", @"C:\", @"C:\"], asked); // uncached: asked every time, with the drive root

        // The device form of a drive path is that drive.
        Assert.True(NetworkPaths.IsNetwork(@"\\.\R:\x", Lookup));
        Assert.False(NetworkPaths.IsNetwork(@"\\.\C:\x", Lookup));
    }

    [Fact]
    public void AFailingLookup_CountsAsLocal()
    {
        Assert.False(NetworkPaths.IsNetwork(@"R:\x", _ => throw new IOException("drive table unavailable")));
    }

    // USB flash drives and memory cards have no Recycle Bin either: the shell deletes for good after its own prompt,
    // and Orbit used to report that as "Moved to the Recycle Bin". They are not network locations (watchers, tree).
    [Fact]
    public void RemovableDrives_HaveNoRecycleBin_ButAreNotNetwork()
    {
        static DriveType Lookup(string root) => root[0] switch
        {
            'R' => DriveType.Network,
            'U' => DriveType.Removable,
            _ => DriveType.Fixed,
        };

        Assert.True(NetworkPaths.HasNoRecycleBin(@"R:\x", Lookup));
        Assert.True(NetworkPaths.HasNoRecycleBin(@"U:\x", Lookup));
        Assert.True(NetworkPaths.HasNoRecycleBin(@"\\?\U:\x", Lookup));
        Assert.True(NetworkPaths.HasNoRecycleBin(@"\\server\share\x", Lookup));
        Assert.False(NetworkPaths.HasNoRecycleBin(@"C:\x", Lookup));
        Assert.False(NetworkPaths.IsNetwork(@"U:\x", Lookup));

        // A known folder moved there (Documents on an SD card or a share) keeps its Recycle Bin, as in Explorer.
        string[] moved = [@"U:\Docs", @"\\server\share\Pictures"];
        Assert.False(NetworkPaths.HasNoRecycleBin(@"U:\Docs\a.txt", Lookup, moved));
        Assert.False(NetworkPaths.HasNoRecycleBin(@"\\?\U:\Docs\a.txt", Lookup, moved));
        Assert.False(NetworkPaths.HasNoRecycleBin(@"\\server\share\Pictures\b.jpg", Lookup, moved));
        Assert.True(NetworkPaths.HasNoRecycleBin(@"U:\Docs2\a.txt", Lookup, moved));
        Assert.True(NetworkPaths.HasNoRecycleBin(@"\\server\share\x", Lookup, moved));
    }

    [Fact]
    public async Task AnyWithoutRecycleBinAsync_IsTrueForAUncPath_AndFalseForALocalFolder()
    {
        string local = Path.GetTempPath();

        Assert.True(await NetworkPaths.AnyWithoutRecycleBinAsync([local, @"\\server\share\x"]));
        // A generous timeout: a busy machine must not make a local folder look like one without a Recycle Bin.
        Assert.False(await NetworkPaths.AnyWithoutRecycleBinAsync([local], TimeSpan.FromSeconds(30)));
        Assert.False(await NetworkPaths.AnyWithoutRecycleBinAsync([@"\\?\" + local], TimeSpan.FromSeconds(30))); // a long-path form, not a share
        Assert.False(await NetworkPaths.AnyWithoutRecycleBinAsync([]));
    }

    [Fact]
    public async Task AnyWithoutRecycleBinAsync_AsksEveryPath_ShareOnesToo()
    {
        static DriveType Lookup(string root) => root.StartsWith("U", StringComparison.OrdinalIgnoreCase) ? DriveType.Removable : DriveType.Fixed;
        string[] moved = [@"U:\Docs", @"\\server\share\Documents"];
        bool Rule(string path) => NetworkPaths.HasNoRecycleBin(path, Lookup, moved);

        // A known folder moved to a share keeps its Recycle Bin when it is reached by its share path too.
        Assert.False(await NetworkPaths.AnyWithoutRecycleBinAsync([@"\\server\share\Documents\a.txt"], Rule));
        // Two paths on one drive or one server can differ: one without a bin makes the whole delete permanent.
        Assert.True(await NetworkPaths.AnyWithoutRecycleBinAsync([@"U:\Docs\a.jpg", @"U:\Photos\b.jpg"], Rule));
        Assert.True(await NetworkPaths.AnyWithoutRecycleBinAsync([@"\\server\share\Documents\a.txt", @"\\server\share\x"], Rule));
    }

    [Fact]
    public async Task RememberedDriveTypes_AreUsed_AndResetForgetsThem()
    {
        // B: is not used by any test for subst; only run where it is not a real drive here.
        if (Environment.GetLogicalDrives().Any(d => d.StartsWith("B", StringComparison.OrdinalIgnoreCase)))
            return;

        try
        {
            NetworkPaths.Remember(@"B:\", DriveType.Network);
            Assert.True(NetworkPaths.IsNetwork(@"B:\x"));
            Assert.True(await NetworkPaths.AnyWithoutRecycleBinAsync([@"B:\x"]));

            NetworkPaths.Remember(@"B:\", DriveType.Removable);
            Assert.False(NetworkPaths.IsNetwork(@"B:\x"));
            Assert.True(await NetworkPaths.AnyWithoutRecycleBinAsync([@"B:\x"]));

            NetworkPaths.Reset();
            Assert.False(NetworkPaths.IsNetwork(@"B:\x")); // looked up again: no such drive
        }
        finally
        {
            NetworkPaths.Reset();
        }
    }
}
