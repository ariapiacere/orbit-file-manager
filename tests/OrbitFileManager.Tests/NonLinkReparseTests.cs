using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Productivity;
using OrbitFileManager.Services.Search;
using OrbitFileManager.Services.Settings;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>
/// Reparse points that are not links (cloud-sync folders and placeholders) are ordinary folders for copying, searching,
/// sizing, duplicate finding and listing; links are never followed (GX1). A third-party reparse tag stands in for a
/// cloud folder.
/// </summary>
public sealed class NonLinkReparseTests : IDisposable
{
    private readonly string _root = TestDisk.NewRoot("OrbitNonLinkReparse");
    private readonly AppPathsService _paths;
    private readonly StructuredLogger _logger;

    public NonLinkReparseTests()
    {
        _paths = new AppPathsService(Path.Combine(_root, "_app"));
        _logger = new StructuredLogger(_paths);
    }

    public void Dispose() => TestDisk.DeleteTree(_root);

    private string Write(string relative, string content)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>A folder with content, then tagged as a non-link reparse point.</summary>
    private string CloudFolder(string relative, params (string Name, string Content)[] files)
    {
        string folder = Path.Combine(_root, relative);
        Directory.CreateDirectory(folder);
        foreach (var (name, content) in files)
            File.WriteAllText(Path.Combine(folder, name), content);
        TestDisk.SetReparseTag(folder, TestDisk.NonLinkTag);
        return folder;
    }

    private string Junction(string relative, string target)
    {
        string link = Path.Combine(_root, relative);
        TestDisk.MakeJunction(link, target);
        return link;
    }

    // ─── Queue ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task QueuedCopy_OfANonLinkReparseFolder_CopiesItsContent()
    {
        string cloud = CloudFolder("cloud", ("one.txt", "1"), ("two.txt", "22"));
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(dst);

        FileOperationJob job = await QueueRunner.RunAsync(_root, [cloud], dst, move: false);

        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Empty(job.Errors);
        Assert.Equal(2, job.TotalFiles);
        Assert.Equal(2, job.ProcessedFiles);
        Assert.Equal("1", File.ReadAllText(Path.Combine(dst, "cloud", "one.txt")));
        Assert.Equal("22", File.ReadAllText(Path.Combine(dst, "cloud", "two.txt")));
        Assert.Equal("1", File.ReadAllText(Path.Combine(cloud, "one.txt")));
    }

    [Fact]
    public async Task QueuedCopy_CopiesANonLinkReparseSubfolder_AndNeverCopiesWhatAJunctionPointsTo()
    {
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "big.bin"), new byte[64 * 1024]);

        Write(Path.Combine("proj", "top.txt"), "top");
        CloudFolder(Path.Combine("proj", "cloudsub"), ("c.txt", "cloud content"));
        Junction(Path.Combine("proj", "link"), outside);
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(dst);

        FileOperationJob job = await QueueRunner.RunAsync(_root, [Path.Combine(_root, "proj")], dst, move: false);

        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Empty(job.Errors);
        Assert.Equal(2, job.TotalFiles); // top.txt and c.txt: the link's target is not part of the work
        Assert.Equal("top".Length + "cloud content".Length, job.TotalBytes);
        Assert.Equal("top", File.ReadAllText(Path.Combine(dst, "proj", "top.txt")));
        Assert.Equal("cloud content", File.ReadAllText(Path.Combine(dst, "proj", "cloudsub", "c.txt")));

        var copiedLink = new DirectoryInfo(Path.Combine(dst, "proj", "link"));
        Assert.True(copiedLink.Exists);
        if ((copiedLink.Attributes & FileAttributes.ReparsePoint) != 0)
            Assert.Equal(outside, copiedLink.LinkTarget!.TrimEnd(Path.DirectorySeparatorChar), ignoreCase: true); // recreated as a link
        else
            Assert.Empty(copiedLink.EnumerateFileSystemInfos()); // links cannot be created here: an empty folder
        Assert.Single(Directory.GetFiles(outside));
    }

    // ─── Search ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Search_LooksInsideNonLinkReparseFolders_ButNeverThroughAJunction()
    {
        string searchRoot = Path.Combine(_root, "search");
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(searchRoot);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "needle_link.txt"), "only through the junction");
        CloudFolder(Path.Combine("search", "cloud"), ("needle_cloud.txt", "in the cloud folder"));
        Write(Path.Combine("search", "plain", "needle_plain.txt"), "plain");
        Junction(Path.Combine("search", "link"), outside);

        var service = new FileSearchService(_paths, new ShellIntegrationService(), _logger);
        var found = new List<FileEntryItem>();
        var (count, error) = await service.ExecuteSearchAsync(
            new SearchRequest { QueryText = "name:needle", RootLocations = [searchRoot], Recursive = true },
            batch => found.AddRange(batch),
            CancellationToken.None);

        Assert.Null(error);
        Assert.Equal(["needle_cloud.txt", "needle_plain.txt"], found.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task Search_MarksOnlyLinksAsLinks()
    {
        string searchRoot = Path.Combine(_root, "search");
        Directory.CreateDirectory(Path.Combine(_root, "outside"));
        CloudFolder(Path.Combine("search", "match_cloud"), ("x.txt", "x"));
        Junction(Path.Combine("search", "match_link"), Path.Combine(_root, "outside"));

        var service = new FileSearchService(_paths, new ShellIntegrationService(), _logger);
        var found = new List<FileEntryItem>();
        await service.ExecuteSearchAsync(
            new SearchRequest { QueryText = "name:match", RootLocations = [searchRoot], Recursive = true },
            batch => found.AddRange(batch),
            CancellationToken.None);

        FileEntryItem cloud = Assert.Single(found, f => f.Name == "match_cloud");
        FileEntryItem link = Assert.Single(found, f => f.Name == "match_link");
        Assert.False(cloud.IsSymbolicLink);
        Assert.DoesNotContain('L', cloud.AttributesSummary);
        Assert.True(link.IsSymbolicLink);
        Assert.Contains('L', link.AttributesSummary);
    }

    // ─── Folder size ───────────────────────────────────────────────────────────

    [Fact]
    public async Task FolderSize_CountsNonLinkReparseFolders_AndAddsNothingForJunctions()
    {
        string big = Path.Combine(_root, "big");
        Directory.CreateDirectory(big);
        File.WriteAllBytes(Path.Combine(big, "big.bin"), new byte[100_000]);

        string measured = Path.Combine(_root, "measured");
        Directory.CreateDirectory(measured);
        CloudFolder(Path.Combine("measured", "cloud"), ("a.bin", new string('a', 100)), ("b.bin", new string('b', 200)));
        Write(Path.Combine("measured", "normal", "n.bin"), new string('n', 50));
        Junction(Path.Combine("measured", "normal", "innerlink"), big);
        Junction(Path.Combine("measured", "toplink"), big);

        FolderSizeReport report = await new FolderSizeAnalyzerService(_logger).AnalyzeFolderAsync(measured);

        Assert.Equal(350, report.TotalSizeBytes);
        Assert.Equal(3, report.TotalFiles);
        FolderSizeItem cloud = Assert.Single(report.Items, i => i.Name == "cloud");
        Assert.Equal(300, cloud.SizeBytes);
        Assert.Equal(2, cloud.FileCount);
        FolderSizeItem normal = Assert.Single(report.Items, i => i.Name == "normal");
        Assert.Equal(50, normal.SizeBytes);
        Assert.All(report.Items, i => Assert.True(i.SizeBytes < 100_000, $"'{i.Name}' counted the junction target"));
    }

    // ─── Duplicate finder ──────────────────────────────────────────────────────

    [Fact]
    public async Task DuplicateFinder_ScansNonLinkReparseFolders_SkipsJunctionsAndOfflineFiles()
    {
        const string content = "the same frame data, long enough to count";
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "via_link.bin"), content);

        string scanned = Path.Combine(_root, "scanned");
        CloudFolder(Path.Combine("scanned", "cloud"), ("in_cloud.bin", content));
        Write(Path.Combine("scanned", "plain", "in_plain.bin"), content);
        string offline = Write(Path.Combine("scanned", "plain", "online_only.bin"), content);
        File.SetAttributes(offline, FileAttributes.Offline);
        Assert.True(File.GetAttributes(offline).HasFlag(FileAttributes.Offline), "the fixture must carry the Offline attribute");
        Junction(Path.Combine("scanned", "link"), outside);

        DuplicateScanResult result = await new DuplicateFinderService(_logger).FindDuplicatesAsync([scanned]);

        DuplicateFileGroup group = Assert.Single(result.Groups);
        Assert.Equal(["in_cloud.bin", "in_plain.bin"], group.Files.Select(f => f.FileName).Order(StringComparer.Ordinal));
    }

    // ─── Folder listing ────────────────────────────────────────────────────────

    [Fact]
    public async Task Listing_MarksOnlyLinksAsLinks()
    {
        string listed = Path.Combine(_root, "listed");
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(listed);
        Directory.CreateDirectory(target);
        CloudFolder(Path.Combine("listed", "cloud"), ("x.txt", "x"));
        Junction(Path.Combine("listed", "junction"), target);
        TestDisk.MakeBrokenJunction(Path.Combine(listed, "broken"), Path.Combine(_root, "gone"));
        string odd = Path.Combine(listed, "odd");
        Directory.CreateDirectory(odd);
        TestDisk.SetReparseTag(odd, TestDisk.UnknownLinkTag);
        Directory.CreateDirectory(Path.Combine(listed, "plain"));

        var browser = new FileBrowserService(new ShellIntegrationService(), _logger);
        DirectoryLoadResult result = await browser.LoadDirectoryAsync(listed, includeHidden: true, includeSystem: true,
            largeIcons: false, CancellationToken.None);

        Assert.True(result.Success, result.ErrorMessage);
        var byName = result.Items.ToDictionary(i => i.Name);
        Assert.Equal(["broken", "cloud", "junction", "odd", "plain"], byName.Keys.Order(StringComparer.Ordinal));
        foreach (string name in new[] { "junction", "broken", "odd" })
        {
            Assert.True(byName[name].IsSymbolicLink, $"'{name}' is a link");
            Assert.Contains('L', byName[name].AttributesSummary);
        }

        foreach (string name in new[] { "cloud", "plain" })
        {
            Assert.False(byName[name].IsSymbolicLink, $"'{name}' is not a link");
            Assert.DoesNotContain('L', byName[name].AttributesSummary);
        }

        Assert.Equal(target, byName["junction"].LinkTarget?.TrimEnd(Path.DirectorySeparatorChar), ignoreCase: true);
        Assert.Null(byName["cloud"].LinkTarget);
    }
}
