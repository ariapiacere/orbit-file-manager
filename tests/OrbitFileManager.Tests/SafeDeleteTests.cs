using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.Settings;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>
/// Permanent deletes finish what they start (hidden, system and read-only items included) and remove a link without
/// touching what it points to (DA6). Recycle Bin deletes are only exercised on paths that are refused before the shell.
/// </summary>
public sealed class SafeDeleteTests : IDisposable
{
    private readonly string _root = TestDisk.NewRoot("OrbitSafeDelete");
    private readonly StructuredLogger _logger;

    public SafeDeleteTests()
    {
        _logger = new StructuredLogger(new AppPathsService(Path.Combine(_root, "_app")));
    }

    public void Dispose() => TestDisk.DeleteTree(_root);

    private FileOperationService Service() => new(_logger, hasNoRecycleBin: _ => false);

    // A file held open without delete sharing stops a folder delete halfway: what went before it is gone for good,
    // and the message must say so instead of reading as if nothing happened.
    [Fact]
    public async Task PermanentDelete_StoppedByAnOpenFile_SaysTheFolderWasPartlyDeleted()
    {
        string folder = Path.Combine(_root, "half");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a_first.txt"), "a");
        string held = Path.Combine(folder, "b_held.txt");
        File.WriteAllText(held, "b");

        FileOperationResult result;
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
            result = await Service().DeleteItemsAsync([folder], permanent: true);

        string error = Assert.Single(result.Errors);
        Assert.Contains("'half' was only partly deleted (1 item inside is gone for good)", error);
        Assert.DoesNotContain(@"\\?\", error);
        Assert.Equal(["half"], result.PartlyDeletedNames);
        Assert.Equal(0, result.SucceededCount);
        Assert.Equal("No items were fully deleted", DeleteSummary.Describe(result, "item"));
        Assert.False(File.Exists(Path.Combine(folder, "a_first.txt")));
        Assert.True(File.Exists(held));
    }

    [Fact]
    public async Task PermanentDelete_OfARepository_RemovesHiddenSystemAndReadOnlyItems()
    {
        string repo = Path.Combine(_root, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        File.WriteAllText(Path.Combine(repo, "a.txt"), "a");
        File.WriteAllText(Path.Combine(repo, "src", "b.txt"), "b");

        string objects = Path.Combine(repo, ".git", "objects", "ab");
        Directory.CreateDirectory(objects);
        string blob = Path.Combine(objects, "cdef01");
        File.WriteAllText(blob, "blob");
        File.SetAttributes(blob, FileAttributes.ReadOnly);
        File.SetAttributes(Path.Combine(repo, ".git"), FileAttributes.Directory | FileAttributes.Hidden);

        string desktopIni = Path.Combine(repo, "desktop.ini");
        File.WriteAllText(desktopIni, "[.ShellClassInfo]");
        File.SetAttributes(desktopIni, FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);

        string locked = Path.Combine(repo, "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "inside.txt"), "inside");
        File.SetAttributes(locked, FileAttributes.Directory | FileAttributes.ReadOnly);

        FileOperationResult result = await Service().DeleteItemsAsync([repo], permanent: true);

        Assert.True(result.IsFullSuccess, string.Join("; ", result.Errors));
        Assert.False(Directory.Exists(repo));
        Assert.Equal([repo], result.RemovedPaths);
    }

    [Fact]
    public async Task PermanentDelete_OfAFolderHoldingAJunction_LeavesTheJunctionTargetAlone()
    {
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        string keep = Path.Combine(outside, "keep.txt");
        File.WriteAllText(keep, "keep");
        File.SetAttributes(keep, FileAttributes.ReadOnly);

        string folder = Path.Combine(_root, "folder");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "own.txt"), "own");
        TestDisk.MakeJunction(Path.Combine(folder, "link"), outside);

        FileOperationResult result = await Service().DeleteItemsAsync([folder], permanent: true);

        Assert.True(result.IsFullSuccess, string.Join("; ", result.Errors));
        Assert.False(Directory.Exists(folder));
        Assert.Equal("keep", File.ReadAllText(keep));
        Assert.True(File.GetAttributes(keep).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public async Task PermanentDelete_OfAJunctionAndABrokenJunction_RemovesOnlyTheLinks()
    {
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(Path.Combine(target, "sub"));
        File.WriteAllText(Path.Combine(target, "t.txt"), "t");
        File.WriteAllText(Path.Combine(target, "sub", "deep.txt"), "deep");
        string link = Path.Combine(_root, "link");
        string broken = Path.Combine(_root, "broken");
        TestDisk.MakeJunction(link, target);
        TestDisk.MakeBrokenJunction(broken, Path.Combine(_root, "gone"));

        FileOperationResult result = await Service().DeleteItemsAsync([link, broken], permanent: true);

        Assert.True(result.IsFullSuccess, string.Join("; ", result.Errors));
        Assert.False(Directory.Exists(link));
        Assert.False(Directory.Exists(broken));
        Assert.Equal("t", File.ReadAllText(Path.Combine(target, "t.txt")));
        Assert.Equal("deep", File.ReadAllText(Path.Combine(target, "sub", "deep.txt")));
        Assert.Equal(2, result.PermanentlyDeletedCount);
    }

    [Fact]
    public async Task RecycleDelete_OfAJunction_RemovesTheLinkOnly_AndCountsItAsPermanent()
    {
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "t.txt"), "t");
        string link = Path.Combine(_root, "link");
        TestDisk.MakeJunction(link, target);

        // A link never goes to the shell: it is removed as a link, so the status line must not say "Recycle Bin".
        FileOperationResult result = await Service().DeleteItemsAsync([link], permanent: false);

        Assert.True(result.IsFullSuccess, string.Join("; ", result.Errors));
        Assert.False(Directory.Exists(link));
        Assert.Equal("t", File.ReadAllText(Path.Combine(target, "t.txt")));
        Assert.Equal(1, result.PermanentlyDeletedCount);
        Assert.Equal(0, result.RecycledCount);
    }

    [Fact]
    public async Task PermanentDelete_OfANonLinkReparseFolder_DeletesItsContent()
    {
        string cloud = Path.Combine(_root, "cloud");
        Directory.CreateDirectory(Path.Combine(cloud, "sub"));
        string readOnly = Path.Combine(cloud, "ro.txt");
        File.WriteAllText(readOnly, "ro");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        File.WriteAllText(Path.Combine(cloud, "sub", "s.txt"), "s");
        TestDisk.SetReparseTag(cloud, TestDisk.NonLinkTag);

        FileOperationResult result = await Service().DeleteItemsAsync([cloud], permanent: true);

        Assert.True(result.IsFullSuccess, string.Join("; ", result.Errors));
        Assert.False(Directory.Exists(cloud));
        Assert.Equal(1, result.PermanentlyDeletedCount);
    }

    [Fact]
    public void DeleteTree_OnAJunctionRoot_RemovesOnlyTheLink()
    {
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "t.txt"), "t");
        string link = Path.Combine(_root, "link");
        TestDisk.MakeJunction(link, target);

        FileDeleter.DeleteTree(link);

        Assert.False(Directory.Exists(link));
        Assert.Equal("t", File.ReadAllText(Path.Combine(target, "t.txt")));
    }

    [Fact]
    public void DeleteTree_WithACancelledToken_ThrowsAndDeletesNothing()
    {
        string folder = Path.Combine(_root, "folder");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => FileDeleter.DeleteTree(folder, cts.Token));
        Assert.True(File.Exists(Path.Combine(folder, "a.txt")));
    }

    [Fact]
    public void DeleteFile_RemovesAReadOnlyFile()
    {
        string file = Path.Combine(_root, "ro.txt");
        File.WriteAllText(file, "ro");
        File.SetAttributes(file, FileAttributes.ReadOnly);

        FileDeleter.DeleteFile(file);

        Assert.False(File.Exists(file));
    }

    // ─── CH6: what a delete reports ─────────────────────────────────────────────

    [Fact]
    public async Task PermanentDelete_OfTwoFilesAndAJunction_CountsThreePermanentDeletes()
    {
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "t.txt"), "t");
        string one = Path.Combine(_root, "one.txt");
        string two = Path.Combine(_root, "two.txt");
        string link = Path.Combine(_root, "link");
        File.WriteAllText(one, "1");
        File.WriteAllText(two, "2");
        TestDisk.MakeJunction(link, target);

        FileOperationResult result = await Service().DeleteItemsAsync([one, two, link], permanent: true);

        Assert.True(result.IsFullSuccess, string.Join("; ", result.Errors));
        Assert.Equal(3, result.SucceededCount);
        Assert.Equal(3, result.PermanentlyDeletedCount);
        Assert.Equal(0, result.RecycledCount);
        Assert.Equal([one, two, link], result.RemovedPaths);
        Assert.True(File.Exists(Path.Combine(target, "t.txt")));
        Assert.Equal("Permanently deleted 3 items", DeleteSummary.Describe(result, "item"));
    }

    [Fact]
    public async Task RecycleDelete_OnANetworkLocation_IsRefusedAndDeletesNothing()
    {
        string share = Path.Combine(_root, "share");
        Directory.CreateDirectory(share);
        string file = Path.Combine(share, "shot.exr");
        File.WriteAllText(file, "frame");
        var service = new FileOperationService(_logger, hasNoRecycleBin: p => p.StartsWith(share, StringComparison.OrdinalIgnoreCase));

        FileOperationResult result = await service.DeleteItemsAsync([file], permanent: false);

        string error = Assert.Single(result.Errors);
        Assert.Contains("shot.exr", error);
        Assert.Contains("network", error, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(file));
        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(0, result.RecycledCount);
        Assert.Equal(0, result.PermanentlyDeletedCount);
        Assert.Empty(result.RemovedPaths);
    }

    [Fact]
    public async Task PermanentDelete_OnANetworkLocation_IsAllowed()
    {
        string share = Path.Combine(_root, "share");
        Directory.CreateDirectory(share);
        string file = Path.Combine(share, "shot.exr");
        File.WriteAllText(file, "frame");
        var service = new FileOperationService(_logger, hasNoRecycleBin: p => p.StartsWith(share, StringComparison.OrdinalIgnoreCase));

        FileOperationResult result = await service.DeleteItemsAsync([file], permanent: true);

        Assert.True(result.IsFullSuccess, string.Join("; ", result.Errors));
        Assert.False(File.Exists(file));
        Assert.Equal(1, result.PermanentlyDeletedCount);
        Assert.Equal(0, result.RecycledCount);
    }

    [Theory]
    [InlineData(new string[0], "")]
    [InlineData(new[] { "a" }, " 'a' was partly deleted: some of its contents are already gone for good.")]
    [InlineData(new[] { "a", "b" }, " 'a' and 'b' were partly deleted: some of their contents are already gone for good.")]
    [InlineData(new[] { "a", "b", "c" }, " 'a', 'b' and 'c' were partly deleted: some of their contents are already gone for good.")]
    [InlineData(new[] { "a", "b", "c", "d" }, " 'a', 'b', 'c' and 1 more folder were partly deleted: some of their contents are already gone for good.")]
    [InlineData(new[] { "a", "b", "c", "d", "e" }, " 'a', 'b', 'c' and 2 more folders were partly deleted: some of their contents are already gone for good.")]
    public void PartlyDeletedNote_NamesEveryHalfDeletedFolder(string[] names, string expected) =>
        Assert.Equal(expected, DeleteSummary.PartlyDeletedNote(names));

    [Theory]
    [InlineData(3, 0, "item", "Moved 3 items to the Recycle Bin")]
    [InlineData(1, 0, "item", "Moved 1 item to the Recycle Bin")]
    [InlineData(0, 1, "item", "Permanently deleted 1 item")]
    [InlineData(0, 2, "duplicate file", "Permanently deleted 2 duplicate files")]
    [InlineData(3, 1, "item", "Moved 3 items to the Recycle Bin, permanently deleted 1")]
    [InlineData(1, 2, "duplicate file", "Moved 1 duplicate file to the Recycle Bin, permanently deleted 2")]
    [InlineData(0, 0, "item", "No items were deleted")] // every item failed: never "Moved 0 items to the Recycle Bin"
    public void DeleteSummary_DescribesWhatHappened(int recycled, int permanent, string noun, string expected)
    {
        var result = new FileOperationResult
        {
            SucceededCount = recycled + permanent,
            RecycledCount = recycled,
            PermanentlyDeletedCount = permanent
        };

        Assert.Equal(expected, DeleteSummary.Describe(result, noun));
    }
}
