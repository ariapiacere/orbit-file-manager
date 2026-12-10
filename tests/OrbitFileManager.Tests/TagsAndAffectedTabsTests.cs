using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>Color tags and notes follow renamed and moved items, are saved once per change, and file operations
/// reload only the tabs they touched.</summary>
public sealed class TagsAndAffectedTabsTests : IDisposable
{
    private const string Red = "#E5484D";
    private const string Blue = "#3E63DD";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"OrbitTagTests_{Guid.NewGuid():N}");
    private readonly AppPathsService _paths;
    private readonly StructuredLogger _logger;

    public TagsAndAffectedTabsTests()
    {
        Directory.CreateDirectory(_root);
        _paths = new AppPathsService(Path.Combine(_root, "app"));
        _logger = new StructuredLogger(_paths);
    }

    private MetadataStoreService NewStore() => new(_paths, _logger);

    [Fact]
    public void TaggingThousandsOfItems_SavesTheFileOnce()
    {
        var store = NewStore();
        var files = Enumerable.Range(0, 5000).Select(i => $@"D:\shots\frame_{i:D4}.exr").ToList();

        Assert.Equal(5000, store.SetColorTags(files, Red));
        Assert.Equal(1, store.SaveCount);
        Assert.Equal(Red, store.GetMetadata(files[4321])?.ColorTagHex);

        Assert.Equal(0, store.SetColorTags(files, Red)); // nothing changed: nothing written
        Assert.Equal(1, store.SaveCount);

        Assert.Equal(5000, store.SetColorTags(files, null));
        Assert.Equal(2, store.SaveCount);
        Assert.Null(store.GetMetadata(files[0]));
        Assert.Equal(5000, NewStore().SetColorTags(files, Blue)); // the cleared tags were saved too
    }

    [Fact]
    public void RenamingAFile_KeepsItsTagAndNote()
    {
        var store = NewStore();
        store.SetColorTag(@"D:\shots\take_01.mov", Red);
        store.SetNote(@"D:\shots\take_01.mov", "client pick");
        store.SetColorTag(@"D:\shots\take_02.mov", Blue);

        Assert.Equal(1, store.MovePaths([(@"D:\shots\take_01.mov", @"D:\shots\final.mov")]));

        Assert.Null(store.GetMetadata(@"D:\shots\take_01.mov"));
        Assert.Equal(Red, store.GetMetadata(@"D:\shots\final.mov")?.ColorTagHex);
        Assert.Equal("client pick", store.GetMetadata(@"D:\shots\final.mov")?.Note);
        Assert.Equal(Blue, store.GetMetadata(@"D:\shots\take_02.mov")?.ColorTagHex);

        // Saved: a restart still shows it.
        Assert.Equal("client pick", NewStore().GetMetadata(@"D:\shots\final.mov")?.Note);
    }

    [Fact]
    public void MovingAFolder_CarriesTheTagsOfEverythingInside()
    {
        var store = NewStore();
        store.SetColorTag(@"D:\work\scene", Red);
        store.SetColorTag(@"D:\work\scene\comp\v001.nk", Blue);
        store.SetNote(@"D:\work\scene\notes.txt", "read me");
        store.SetColorTag(@"D:\work\scene_old\a.txt", Red); // only the name starts the same
        store.SetColorTag(@"D:\work\other.txt", Blue);

        Assert.Equal(3, store.MovePaths([(@"D:\work\scene", @"E:\archive\scene_2026")]));

        Assert.Equal(Red, store.GetMetadata(@"E:\archive\scene_2026")?.ColorTagHex);
        Assert.Equal(Blue, store.GetMetadata(@"E:\archive\scene_2026\comp\v001.nk")?.ColorTagHex);
        Assert.Equal("read me", store.GetMetadata(@"E:\archive\scene_2026\notes.txt")?.Note);
        Assert.Null(store.GetMetadata(@"D:\work\scene\comp\v001.nk"));
        Assert.Equal(Red, store.GetMetadata(@"D:\work\scene_old\a.txt")?.ColorTagHex);
        Assert.Equal(Blue, store.GetMetadata(@"D:\work\other.txt")?.ColorTagHex);
    }

    [Fact]
    public void SwappingTwoNames_SwapsTheirTags_AndACaseOnlyRenameKeepsTheTag()
    {
        var store = NewStore();
        store.SetColorTag(@"D:\a.txt", Red);
        store.SetColorTag(@"D:\b.txt", Blue);

        store.MovePaths([(@"D:\a.txt", @"D:\b.txt"), (@"D:\b.txt", @"D:\a.txt")]);

        Assert.Equal(Blue, store.GetMetadata(@"D:\a.txt")?.ColorTagHex);
        Assert.Equal(Red, store.GetMetadata(@"D:\b.txt")?.ColorTagHex);

        store.MovePaths([(@"D:\a.txt", @"D:\A.TXT")]);
        Assert.Equal(Blue, store.GetMetadata(@"D:\A.TXT")?.ColorTagHex);
        Assert.Contains("A.TXT", File.ReadAllText(store.MetadataFilePath)); // the saved key has the new spelling
    }

    [Fact]
    public void MovingAnUntaggedItem_DoesNotWriteTheFile()
    {
        var store = NewStore();
        store.SetColorTag(@"D:\tagged.txt", Red);
        int saves = store.SaveCount;

        Assert.Equal(0, store.MovePaths([(@"D:\plain.txt", @"D:\renamed.txt")]));
        Assert.Equal(saves, store.SaveCount);
    }

    [Fact]
    public async Task BatchRenameAndUndo_ReportWhatTheyRenamed()
    {
        string dir = Path.Combine(_root, "batch");
        Directory.CreateDirectory(Path.Combine(dir, "shot_a"));
        File.WriteAllText(Path.Combine(dir, "x.txt"), "x");
        var service = new BatchRenameService(_logger);
        var plan = service.BuildPlan(
            [Path.Combine(dir, "shot_a"), Path.Combine(dir, "x.txt")],
            new BatchRenameOptions { Prefix = "new_" });

        var renamed = await service.ExecutePlanAsync(plan);
        Assert.True(renamed.Success, renamed.ErrorMessage);
        Assert.Equal(2, renamed.Count);
        Assert.Equal(
            [(Path.Combine(dir, "shot_a"), Path.Combine(dir, "new_shot_a"), true), (Path.Combine(dir, "x.txt"), Path.Combine(dir, "new_x.txt"), false)],
            renamed.Renamed.Select(p => (p.PreviousFullPath, p.NewFullPath, p.IsDirectory)).ToList());
        Assert.Same(renamed.Renamed, service.PeekUndo());

        var undone = await service.UndoLastBatchAsync();
        Assert.True(undone.Success, undone.ErrorMessage);
        Assert.Equal(
            [(Path.Combine(dir, "new_shot_a"), Path.Combine(dir, "shot_a")), (Path.Combine(dir, "new_x.txt"), Path.Combine(dir, "x.txt"))],
            undone.Renamed.Select(p => (p.PreviousFullPath, p.NewFullPath)).ToList());
        Assert.Null(service.PeekUndo());

        var refused = await service.UndoLastBatchAsync(); // nothing left to undo
        Assert.False(refused.Success);
        Assert.Empty(refused.Renamed);
    }

    [Theory]
    [InlineData(@"D:\dst", false, true)]          // lists the destination
    [InlineData(@"d:\DST\", false, true)]         // same folder, other spelling
    [InlineData(@"D:\src", false, true)]          // lists where a moved item was
    [InlineData(@"D:\dst\sub", false, false)]     // a folder inside the destination: its own listing did not change
    [InlineData(@"E:\elsewhere", false, false)]   // unrelated, e.g. an offline share
    [InlineData(@"D:\src\moved", false, true)]    // inside the moved folder: reloads to show it is gone
    [InlineData(@"D:\src\moved\deep", false, true)]
    [InlineData(@"D:\src\moved", true, false)]    // already following the folder to its new place
    [InlineData(@"D:\src\moved_not", false, false)]
    [InlineData("", false, false)]
    public void OnlyTabsListingAChangedFolderReload(string tabPath, bool isLoading, bool expected)
    {
        string?[] changed = [@"D:\dst", @"D:\src", null];
        string[] removed = [@"D:\src\moved"];

        Assert.Equal(expected, AffectedTabs.ShouldReload(tabPath, isLoading, changed, removed));
    }

    [Fact]
    public void ParentFolders_ListsEachFolderOnceAndSkipsDriveRoots()
    {
        Assert.Equal(
            [@"D:\a", @"D:\b"],
            AffectedTabs.ParentFolders([@"D:\a\1.txt", @"d:\A\2.txt", @"D:\b\c", @"D:\", @"D:\a\3.txt"]));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }
}
