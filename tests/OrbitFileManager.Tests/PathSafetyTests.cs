using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Search;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>
/// Operations act on the item the user chose, whatever its name looks like (review item SE1).
/// </summary>
/// <remarks>
/// A name on disk may literally contain a %VARIABLE%, for example a folder called "%USERNAME%" left by a script that
/// never expanded it. Orbit used to expand every path it handled, so deleting that folder deleted the folder the
/// variable named instead. Each test uses its own variable whose value is a relative name, just like USERNAME, and a
/// decoy folder with that name next to the literal one: the decoy must never be touched.
/// </remarks>
public sealed class PathSafetyTests : IDisposable
{
    private readonly string _root;
    private readonly string _variable;
    private readonly string _decoyName;
    private readonly string _literal;
    private readonly string _decoy;
    private readonly StructuredLogger _logger;

    public PathSafetyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"OrbitPathSafety_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _variable = $"ORBIT_TEST_{Guid.NewGuid():N}";
        _decoyName = $"decoy_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(_variable, _decoyName);

        _literal = Path.Combine(_root, $"%{_variable}%");
        _decoy = Path.Combine(_root, _decoyName);
        Directory.CreateDirectory(_literal);
        File.WriteAllText(Path.Combine(_literal, "inside.txt"), "literal");
        Directory.CreateDirectory(_decoy);
        File.WriteAllText(Path.Combine(_decoy, "precious.txt"), "decoy");

        _logger = new StructuredLogger(new AppPathsService(Path.Combine(_root, "_app")));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_variable, null);
        try { Directory.Delete(PathValidator.ToExtendedPath(_root), recursive: true); } catch { }
    }

    private void AssertDecoyUntouched()
    {
        Assert.True(File.Exists(Path.Combine(_decoy, "precious.txt")), "the folder the variable names must not be touched");
        Assert.Equal("decoy", File.ReadAllText(Path.Combine(_decoy, "precious.txt")));
        Assert.Single(Directory.GetFileSystemEntries(_decoy));
    }

    [Fact]
    public void NormalizePath_KeepsAVariableInANameLiteral()
    {
        Assert.Equal(_literal, PathValidator.NormalizePath(_literal));
        Assert.Equal(_literal + @"\inside.txt", PathValidator.NormalizePath(_literal + @"\inside.txt"));
        Assert.False(PathValidator.PathsEqual(_literal, _decoy));
        Assert.False(PathValidator.IsSameOrSubPath(_literal, _decoy + @"\sub"));
    }

    [Fact]
    public void ExpandUserInput_ExpandsTypedText_OnlyForDefinedVariables()
    {
        Assert.Equal(_decoyName + @"\a", PathValidator.ExpandUserInput($"  \"%{_variable}%\\a\"  "));
        Assert.Equal("%ORBIT_UNDEFINED_VARIABLE_9f1c%", PathValidator.ExpandUserInput("%ORBIT_UNDEFINED_VARIABLE_9f1c%"));
        Assert.Equal(string.Empty, PathValidator.ExpandUserInput("   "));
        Assert.Equal(string.Empty, PathValidator.ExpandUserInput(null));
    }

    [Fact]
    public void ResolveTypedPath_TakesTheUnchangedBoxLiterally_AndExpandsEditedText()
    {
        // The box still shows the real folder it was filled with: Enter must stay in that folder.
        Assert.Equal(_literal, PathValidator.ResolveTypedPath(_literal, untouchedValue: _literal));
        // The person typed a path with a variable: it is expanded, as in any address bar.
        Assert.Equal(_decoy, PathValidator.ResolveTypedPath(_literal, untouchedValue: _root));
        Assert.Equal(_decoy, PathValidator.ResolveTypedPath(_literal, untouchedValue: null));
    }

    [Fact]
    public void NormalizePath_KeepsAFileNamedNul_AsAFileName()
    {
        string path = Path.Combine(_root, "nul");
        Assert.Equal(path, PathValidator.NormalizePath(path));
        Assert.Equal(path, PathValidator.NormalizePath(path + @"\"));
        Assert.Equal(@"C:\", PathValidator.NormalizePath("C:"));
    }

    [Fact]
    public async Task OpeningTheLiteralFolder_ListsItsOwnFiles()
    {
        var browser = new FileBrowserService(new ShellIntegrationService(), _logger);
        DirectoryLoadResult result = await browser.LoadDirectoryAsync(_literal, includeHidden: true, includeSystem: true,
            largeIcons: false, CancellationToken.None);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(_literal, result.NormalizedPath);
        Assert.Equal(["inside.txt"], result.Items.Select(i => i.Name));
        Assert.All(result.Items, i => Assert.StartsWith(_literal + @"\", i.FullPath, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletingTheLiteralFolder_DeletesOnlyIt(bool permanent)
    {
        // The shell is replaced, so the test leaves nothing in the user's Recycle Bin: the fake removes what it gets.
        var recycled = new List<string>();
        var service = new FileOperationService(_logger, shellRecycle: paths =>
        {
            recycled.AddRange(paths);
            foreach (string path in paths)
                Directory.Delete(path, recursive: true);
            return (0, false);
        });
        FileOperationResult result = await service.DeleteItemsAsync([_literal], permanent);

        Assert.False(result.HasErrors, string.Join("; ", result.Errors));
        Assert.Equal([_literal], result.RemovedPaths);
        string[] expectedRecycled = permanent ? [] : [_literal];
        Assert.Equal(expectedRecycled, recycled); // the shell gets the literal name, not an expanded one
        Assert.False(Directory.Exists(_literal), "the folder the user chose is gone");
        AssertDecoyUntouched();
    }

    [Fact]
    public async Task RenamingTheLiteralFolder_RenamesOnlyIt()
    {
        var service = new FileOperationService(_logger);
        var (ok, newPath, error) = await service.RenameAsync(_literal, "renamed");

        Assert.True(ok, error);
        Assert.Equal(Path.Combine(_root, "renamed"), newPath);
        Assert.True(File.Exists(Path.Combine(_root, "renamed", "inside.txt")));
        Assert.False(Directory.Exists(_literal));
        AssertDecoyUntouched();
    }

    [Fact]
    public async Task CreatingAFolderInsideTheLiteralFolder_CreatesItThere()
    {
        var service = new FileOperationService(_logger);
        var (ok, created, error) = await service.CreateFolderAsync(_literal, "child");

        Assert.True(ok, error);
        Assert.True(Directory.Exists(Path.Combine(_literal, "child")));
        Assert.Equal(Path.Combine(_literal, "child"), created);
        AssertDecoyUntouched();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QueuedMoveOrCopyOfTheLiteralFolder_TakesOnlyIt(bool isMove)
    {
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        using var queue = new FileOperationQueue(_logger);

        FileOperationJob job = queue.EnqueueTransfer([_literal], target, isMove);
        await job.Finished.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(JobStatus.Completed, job.Status);
        string arrived = Path.Combine(target, $"%{_variable}%");
        Assert.True(File.Exists(Path.Combine(arrived, "inside.txt")), "the literal folder arrived with its own file");
        Assert.False(File.Exists(Path.Combine(arrived, "precious.txt")));
        Assert.Equal(!isMove, Directory.Exists(_literal));
        AssertDecoyUntouched();
    }

    [Fact]
    public void TagsOnTheLiteralFolder_StayOnIt()
    {
        var metadata = new MetadataStoreService(new AppPathsService(Path.Combine(_root, "_meta")), _logger);
        metadata.SetColorTag(_literal, "#FF0000");

        Assert.Equal("#FF0000", metadata.GetMetadata(_literal)?.ColorTagHex);
        Assert.Null(metadata.GetMetadata(_decoy));
    }

    [Fact]
    public async Task AFileNamedNul_CanBeDeleted()
    {
        string nul = Path.Combine(_root, "nul");
        File.WriteAllText(PathValidator.ToExtendedPath(nul), "left by a script");
        var service = new FileOperationService(_logger);

        FileOperationResult result = await service.DeleteItemsAsync([nul], permanent: true);

        Assert.False(result.HasErrors, string.Join("; ", result.Errors));
        Assert.Equal([nul], result.RemovedPaths);
        Assert.False(File.Exists(PathValidator.ToExtendedPath(nul)));
    }

    // ─── Names Windows would rewrite: "nul", "rep.", "trail " (SE1) ───────────────

    [Theory]
    [InlineData(@"C:\x\nul")]
    [InlineData(@"C:\x\rep.")]
    [InlineData(@"C:\x\trail ")]
    [InlineData(@"C:\PROGRA~1")]
    [InlineData(@"C:\x\nul\inner.txt")]
    [InlineData(@"C:\x\trail.\sub")]
    [InlineData(@"\\server\share\rep.")]
    public void NormalizePath_KeepsNamesWindowsWouldRewrite(string path) =>
        Assert.Equal(path, PathValidator.NormalizePath(path));

    [Theory]
    [InlineData("C:/x/y/", @"C:\x\y")]
    [InlineData("C:", @"C:\")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"\\server\share\", @"\\server\share")]
    [InlineData(@"C:\x\.\y", @"C:\x\y")]
    [InlineData(@"C:\x\..\y", @"C:\y")]
    [InlineData("  \"C:\\x\\y\"  ", @"C:\x\y")]
    public void NormalizePath_StillCleansUpOrdinaryInput(string input, string expected) =>
        Assert.Equal(expected, PathValidator.NormalizePath(input));

    [Fact]
    public void GetParentDirectoryPath_KeepsNamesLiteral()
    {
        Assert.Equal(@"C:\x", PathValidator.GetParentDirectoryPath(@"C:\x\nul"));
        Assert.Equal(@"C:\x\trail.", PathValidator.GetParentDirectoryPath(@"C:\x\trail.\sub"));
        Assert.Equal(@"C:\x", PathValidator.GetParentDirectoryPath(@"C:\x\rep."));
        Assert.Null(PathValidator.GetParentDirectoryPath(@"C:\"));
    }

    // Rewritten by every Windows version, or by none.
    [Theory]
    [InlineData(@"C:\x\nul", true)]
    [InlineData(@"C:\x\rep.", true)]
    [InlineData(@"C:\x\rep.\inner.txt", true)] // a trailing dot is dropped from every folder name
    [InlineData(@"C:\x\trail ", true)]
    [InlineData(@"\\server\share\rep.", true)]
    [InlineData(@"C:\x\rep", false)]
    [InlineData(@"C:\x\a.b.txt", false)]
    [InlineData(@"C:\x\nullable.txt", false)]
    [InlineData(@"C:\x\trail \inner.txt", false)] // a trailing space only counts on the last name
    [InlineData(@"rep.", false)] // relative: nothing to extend
    [InlineData(@"\\?\C:\x\rep.", false)] // already extended
    public void NeedsExtendedPath_OnlyForNamesWindowsWouldRewrite(string path, bool expected)
    {
        Assert.Equal(expected, PathValidator.NeedsExtendedPath(path));
        Assert.Equal(expected ? PathValidator.ToExtendedPath(path) : path, PathValidator.ForFileSystem(path));
    }

    // Device names: Windows 10 turns "con.h" or "COM1" into devices, Windows 11 only a bare "nul". Orbit follows the
    // Windows it runs on, so these must agree with what this Windows does (Path.GetFullPath uses the same rewriting).
    [Theory]
    [InlineData(@"C:\x\COM1")]
    [InlineData(@"C:\x\con.h")]
    [InlineData(@"C:\x\aux.c")]
    [InlineData(@"C:\x\prn")]
    [InlineData(@"C:\x\nul\inner.txt")]
    [InlineData(@"C:\x\NUL.txt")]
    public void NeedsExtendedPath_FollowsThisWindows_ForDeviceNames(string path)
    {
        bool windowsRewrites = !string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal);
        Assert.Equal(windowsRewrites, PathValidator.NeedsExtendedPath(path));
    }

    [Theory]
    [InlineData(@"C:\x\\y", @"C:\x\y")]
    [InlineData(@"C:\\x", @"C:\x")]
    [InlineData(@"\\server\share\\x", @"\\server\share\x")]
    [InlineData(@"\\server\share\x", @"\\server\share\x")]
    public void NormalizePath_CollapsesDoubledSeparators(string input, string expected) =>
        Assert.Equal(expected, PathValidator.NormalizePath(input));

    // Typed paths are normalized on the UI thread. On a share, a "~" used to make .NET ask the server for the long
    // name (GetLongPathNameW), which waits until an offline server times out; now only the text is worked on. Seen
    // through the admin share: the short name stays as typed instead of being looked up.
    [Fact]
    public void NormalizePath_DoesNotAskAShareForLongNames()
    {
        string share = @"\\localhost\" + char.ToUpperInvariant(_root[0]) + "$";
        if (!Directory.Exists(Path.Combine(share, "PROGRA~1")))
            return; // no admin share or no 8.3 names here

        Assert.Equal(share + @"\PROGRA~1", PathValidator.NormalizePath(share + @"\PROGRA~1\sub\.."));
        Assert.Equal(@"\\orbit-no-such-server.invalid\share\OLD~1", PathValidator.NormalizePath(@"\\orbit-no-such-server.invalid\share\OLD~1\sub\.."));
    }

    [Theory]
    [InlineData(@"C:\x\nul", @"\\?\C:\x\nul")]
    [InlineData(@"\\server\share\rep.", @"\\?\UNC\server\share\rep.")]
    [InlineData(@"\\?\C:\x", @"\\?\C:\x")]
    [InlineData(@"\\.\PhysicalDrive0", @"\\?\PhysicalDrive0")]
    [InlineData(@"\\.\Volume{00000000-0000-0000-0000-000000000000}\x\rep.", @"\\?\Volume{00000000-0000-0000-0000-000000000000}\x\rep.")]
    [InlineData(@"\\.\C:\x\rep.", @"\\?\C:\x\rep.")]
    [InlineData(@"\\.\UNC\server\share\rep.", @"\\?\UNC\server\share\rep.")]
    [InlineData(@"relative\x", @"relative\x")]
    public void ToExtendedPath_AddsThePrefixOnce(string path, string expected) =>
        Assert.Equal(expected, PathValidator.ToExtendedPath(path));

    // Windows rewrites "\\.\C:\x\rep." to "\\.\C:\x\rep" as it does the plain path, so the device form gets the same care.
    [Fact]
    public void TheDeviceFormOfAPath_IsTreatedAsThePlainPath()
    {
        Assert.Equal(@"C:\x\rep.", PathValidator.NormalizePath(@"\\.\C:\x\rep."));
        Assert.Equal(@"\\server\share\x", PathValidator.NormalizePath(@"\\.\UNC\server\share\x"));
        Assert.True(PathValidator.NeedsExtendedPath(@"\\.\C:\x\rep."));
        Assert.False(PathValidator.NeedsExtendedPath(@"\\.\C:\x\rep"));
        Assert.False(PathValidator.NeedsExtendedPath(@"\\.\PhysicalDrive0"));
        Assert.True(PathValidator.NeedsExtendedPath(@"\\.\Volume{00000000-0000-0000-0000-000000000000}\x\rep."));
        Assert.True(PathValidator.NeedsExtendedPath(@"\\.\GLOBALROOT\Device\HarddiskVolume1\x\rep."));
        Assert.False(PathValidator.NeedsExtendedPath(@"\\.\Volume{00000000-0000-0000-0000-000000000000}\x\rep"));
        Assert.Null(PathValidator.PlainFormOfDevicePath(@"\\.\PhysicalDrive0"));
        Assert.Null(PathValidator.PlainFormOfDevicePath(@"\\.\C:"));
    }

    private (string Folder, string Plain, string Dotted) MakeRepPair(string folderName = "pair")
    {
        string folder = Path.Combine(_root, folderName);
        Directory.CreateDirectory(folder);
        string plain = Path.Combine(folder, "rep");
        string dotted = Path.Combine(folder, "rep.");
        File.WriteAllText(plain, "plain");
        File.WriteAllText(TestDisk.Ext(dotted), "dotted");
        Assert.Equal(2, Directory.GetFileSystemEntries(folder).Length);
        return (folder, plain, dotted);
    }

    private static void AssertPairIntact(string plain, string dotted)
    {
        Assert.Equal("plain", File.ReadAllText(plain));
        Assert.Equal("dotted", File.ReadAllText(TestDisk.Ext(dotted)));
    }

    private FileOperationService LocalService() => new(_logger, hasNoRecycleBin: _ => false);

    // A folder "rep." next to "rep": Windows lists "rep" under the name "rep.", so the tab would show rep's files under
    // the other folder's path. Orbit refuses to open it and does not walk into it.
    private (string Plain, string Dotted) MakeRepFolders()
    {
        string folder = Path.Combine(_root, "folders");
        string plain = Path.Combine(folder, "rep");
        string dotted = Path.Combine(folder, "rep.");
        Directory.CreateDirectory(plain);
        File.WriteAllText(Path.Combine(plain, "needle_in_rep.txt"), "rep");
        Directory.CreateDirectory(TestDisk.Ext(dotted));
        return (plain, dotted);
    }

    [Fact]
    public async Task AFolderNamedWithATrailingDot_IsNotOpened_AndItsNeighbourStillIs()
    {
        var (plain, dotted) = MakeRepFolders();
        var browser = new FileBrowserService(new ShellIntegrationService(), _logger);

        var refused = await browser.LoadDirectoryAsync(dotted, includeHidden: false, includeSystem: false, largeIcons: false, CancellationToken.None);
        Assert.False(refused.Success);
        Assert.Empty(refused.Items);
        Assert.Contains("Rename it first", refused.ErrorMessage);

        var opened = await browser.LoadDirectoryAsync(plain, includeHidden: false, includeSystem: false, largeIcons: false, CancellationToken.None);
        Assert.True(opened.Success, opened.ErrorMessage);
        Assert.Equal(["needle_in_rep.txt"], opened.Items.Select(i => i.Name));

        Assert.Empty(browser.ListSubfolders(dotted, includeHidden: false, includeSystem: false, CancellationToken.None).Folders);
        Assert.False(browser.HasAccessibleSubdirectories(dotted, includeHidden: false, includeSystem: false));
    }

    [Theory]
    [InlineData(@"rep.\sub", "rep.")]
    [InlineData("rep.", "rep.")]
    [InlineData("trail ", "trail ")]
    [InlineData("nul", "nul")]
    public void RewrittenName_IsTheNameWindowsWouldChange(string tail, string expected) =>
        Assert.Equal(expected, PathValidator.RewrittenName(Path.Combine(_root, tail)));

    [Fact]
    public async Task APathWithAStrayDot_IsReportedMissing_AndAFolderInsideRepDot_NamesRepDot()
    {
        var (_, dotted) = MakeRepFolders();
        Directory.CreateDirectory(TestDisk.Ext(Path.Combine(dotted, "sub")));
        var browser = new FileBrowserService(new ShellIntegrationService(), _logger);

        var missing = await browser.LoadDirectoryAsync(Path.Combine(_root, "folders", "nothing."), false, false, false, CancellationToken.None);
        Assert.False(missing.Success);
        Assert.Contains("does not exist", missing.ErrorMessage);

        var inside = await browser.LoadDirectoryAsync(Path.Combine(dotted, "sub"), false, false, false, CancellationToken.None);
        Assert.False(inside.Success);
        Assert.Contains("The folder 'rep.' has a name", inside.ErrorMessage);
    }

    [Fact]
    public async Task NewItems_InAFolderWithATrailingDot_AreRefused_AndNothingLandsInItsNeighbour()
    {
        var (plain, dotted) = MakeRepFolders();
        var service = LocalService();

        var folder = await service.CreateFolderAsync(dotted, "New folder");
        var file = await service.CreateTextFileAsync(dotted, "New Text Document.txt");

        Assert.False(folder.Success);
        Assert.Contains("Nothing was created: 'rep.' has a name", folder.ErrorMessage);
        Assert.False(file.Success);
        Assert.Equal(["needle_in_rep.txt"], Directory.GetFileSystemEntries(plain).Select(Path.GetFileName));
        Assert.Empty(Directory.GetFileSystemEntries(TestDisk.Ext(dotted)));

        // A folder below "rep." is named for "rep.", and a stray dot that names nothing is just missing.
        Directory.CreateDirectory(Path.Combine(plain, "sub"));
        Directory.CreateDirectory(TestDisk.Ext(Path.Combine(dotted, "sub")));
        Assert.Contains("'rep.' has a name", (await service.CreateFolderAsync(Path.Combine(dotted, "sub"), "x")).ErrorMessage);
        Assert.Contains("does not exist", (await service.CreateFolderAsync(Path.Combine(plain, "sub") + ".", "x")).ErrorMessage);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(plain, "sub")));
    }

    [Fact]
    public async Task FolderSize_DoesNotMeasureAFolderWithATrailingDot_AsItsNeighbour()
    {
        var (_, dotted) = MakeRepFolders();
        var analyzer = new OrbitFileManager.Services.Productivity.FolderSizeAnalyzerService(_logger);

        var report = await analyzer.AnalyzeFolderAsync(Path.Combine(_root, "folders"));

        Assert.Equal(3, report.TotalSizeBytes); // "rep" once, not twice
        Assert.Equal(1, report.SkippedInaccessibleCount);
        Assert.Equal(0, Assert.Single(report.Items, i => i.Name == "rep.").SizeBytes);

        // One level down, the same folder is counted as not measured, not silently left out.
        var outer = await analyzer.AnalyzeFolderAsync(_root);
        Assert.Equal(1, outer.SkippedInaccessibleCount);

        var root = await Assert.ThrowsAsync<IOException>(() => analyzer.AnalyzeFolderAsync(dotted));
        Assert.Contains("'rep.' has a name", root.Message);
        // Typed in its device form, which Windows rewrites the same way.
        var device = await Assert.ThrowsAsync<IOException>(() => analyzer.AnalyzeFolderAsync(@"\\.\" + dotted));
        Assert.Contains("'rep.' has a name", device.Message);
        // A typed stray dot that names nothing ("solo" exists, "solo." does not): just missing.
        Directory.CreateDirectory(Path.Combine(_root, "folders", "solo"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => analyzer.AnalyzeFolderAsync(Path.Combine(_root, "folders", "solo.")));
        // A lone "lonely." (no "lonely" beside it) is not missing either: it gets the reason.
        string lonely = Path.Combine(_root, "folders", "lonely.");
        Directory.CreateDirectory(TestDisk.Ext(lonely));
        Assert.Contains("'lonely.' has a name", (await Assert.ThrowsAsync<IOException>(() => analyzer.AnalyzeFolderAsync(lonely))).Message);
    }

    [Fact]
    public async Task DuplicateFinder_DoesNotScanTheNeighbour_OfARootWithATrailingDot()
    {
        var (plain, dotted) = MakeRepFolders();
        File.WriteAllText(Path.Combine(plain, "twin_a.txt"), "twin");
        File.WriteAllText(Path.Combine(plain, "twin_b.txt"), "twin");
        var finder = new OrbitFileManager.Services.Productivity.DuplicateFinderService(_logger);

        Assert.Single((await finder.FindDuplicatesAsync([plain])).Groups);
        Assert.Empty((await finder.FindDuplicatesAsync([dotted])).Groups); // rep's twins are not rep.'s
    }

    [Fact]
    public async Task DuplicateFinder_ReadsAFileWithATrailingDotAsItself()
    {
        string folder = Path.Combine(_root, "dupes");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "rep"), "AAAA");
        File.WriteAllText(TestDisk.Ext(Path.Combine(folder, "rep.")), "BBBB");
        File.WriteAllText(Path.Combine(folder, "copy"), "BBBB");

        var result = await new OrbitFileManager.Services.Productivity.DuplicateFinderService(_logger).FindDuplicatesAsync([folder]);

        var group = Assert.Single(result.Groups);
        Assert.Equal(["copy", "rep."], group.Files.Select(f => f.FileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Search_ListsAFileOnce_WhenANeighbourFolderHasTheSameNameWithADot()
    {
        MakeRepFolders();
        var service = new FileSearchService(new AppPathsService(Path.Combine(_root, "_app")), new ShellIntegrationService(), _logger);
        var found = new List<FileEntryItem>();

        var (count, error) = await service.ExecuteSearchAsync(
            new SearchRequest { QueryText = "name:needle", RootLocations = [Path.Combine(_root, "folders")], Recursive = true },
            batch => found.AddRange(batch),
            CancellationToken.None);

        Assert.Null(error);
        Assert.Equal(1, count);
        Assert.Equal(Path.Combine(_root, "folders", "rep", "needle_in_rep.txt"), Assert.Single(found).FullPath);
    }

    [Fact]
    public async Task PermanentDelete_OfRepDot_RemovesOnlyIt()
    {
        var (folder, plain, dotted) = MakeRepPair();

        FileOperationResult result = await LocalService().DeleteItemsAsync([dotted], permanent: true);

        Assert.True(result.IsFullSuccess, string.Join("; ", result.Errors));
        Assert.Equal([dotted], result.RemovedPaths);
        Assert.False(File.Exists(TestDisk.Ext(dotted)));
        Assert.Equal("plain", File.ReadAllText(plain));
        Assert.Single(Directory.GetFileSystemEntries(folder));
    }

    [Fact]
    public async Task RecycleDelete_OfRepDot_IsRefusedAndDeletesNothing()
    {
        var (_, plain, dotted) = MakeRepPair();

        FileOperationResult result = await LocalService().DeleteItemsAsync([dotted], permanent: false);

        Assert.Contains("Recycle Bin cannot take", Assert.Single(result.Errors));
        Assert.Equal(0, result.SucceededCount);
        Assert.Empty(result.RemovedPaths);
        AssertPairIntact(plain, dotted);

        // Typed in its \\?\ form (a tab opened that way), the shell would get the plain "rep." and recycle "rep".
        FileOperationResult prefixed = await LocalService().DeleteItemsAsync([@"\\?\" + dotted], permanent: false);
        Assert.Contains("Recycle Bin cannot take", Assert.Single(prefixed.Errors));
        AssertPairIntact(plain, dotted);
    }

    // \\.\Volume{…}\x\rep. is rewritten to …\rep like a plain path: deleting through it must still remove "rep." only.
    [Fact]
    public async Task Delete_ThroughAVolumePath_ActsOnRepDot_NotItsNeighbour()
    {
        var (_, plain, dotted) = MakeRepPair("volume");
        string root = Path.GetPathRoot(dotted)!;
        var volume = new System.Text.StringBuilder(64);
        Assert.True(GetVolumeNameForVolumeMountPointW(root, volume, volume.Capacity), "the temp folder's volume has a name");
        string viaVolume(string path) => @"\\.\" + volume.ToString()[4..] + path[root.Length..]; // \\.\Volume{…}\Users\…

        // Del: the shell takes no device path, so it is refused with a clear message, and the shell is never asked.
        var recycleOnly = new FileOperationService(_logger, hasNoRecycleBin: _ => false,
            shellRecycle: _ => throw new InvalidOperationException("the shell must not get a device path"));
        FileOperationResult recycle = await recycleOnly.DeleteItemsAsync([viaVolume(plain)], permanent: false);
        Assert.Contains("device path", Assert.Single(recycle.Errors));
        AssertPairIntact(plain, dotted);

        // Shift+Del removes "rep." and leaves "rep".
        FileOperationResult result = await LocalService().DeleteItemsAsync([viaVolume(dotted)], permanent: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Errors));
        Assert.Equal("plain", File.ReadAllText(plain));
        Assert.False(File.Exists(TestDisk.Ext(dotted)));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, System.Text.StringBuilder volumeName, int size);

    // A tab opened by typing \\?\C:\… lists "rep." as itself, but the destination is a plain path that Windows rewrites:
    // the copy would land on "rep" (or be skipped because "rep" is there), and a move would then delete the only "rep.".
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MoveOrCopyFromAPrefixedTab_ToAPlainFolder_RefusesRepDot(bool isMove)
    {
        string tree = Path.Combine(_root, "tree");
        Directory.CreateDirectory(tree);
        File.WriteAllText(Path.Combine(tree, "rep"), "plain");
        File.WriteAllText(TestDisk.Ext(Path.Combine(tree, "rep.")), "dotted");
        string loose = Path.Combine(_root, "loose");
        Directory.CreateDirectory(loose);
        File.WriteAllText(TestDisk.Ext(Path.Combine(loose, "solo.")), "dotted");
        string target = Path.Combine(_root, "target-plain");
        Directory.CreateDirectory(target);
        using var queue = new FileOperationQueue(_logger);

        FileOperationJob job = queue.EnqueueTransfer([@"\\?\" + tree, @"\\?\" + Path.Combine(loose, "solo.")], target, isMove);
        await job.Finished.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Equal(2, job.Errors.Count);
        Assert.All(job.Errors, e => Assert.Contains("Nothing was deleted", e));
        Assert.Equal("dotted", File.ReadAllText(TestDisk.Ext(Path.Combine(tree, "rep."))));
        Assert.Equal("plain", File.ReadAllText(Path.Combine(tree, "rep")));
        Assert.Equal("dotted", File.ReadAllText(TestDisk.Ext(Path.Combine(loose, "solo."))));
        Assert.DoesNotContain(Directory.EnumerateFiles(TestDisk.Ext(target), "*", SearchOption.AllDirectories), f => File.ReadAllText(f) == "dotted");
    }

    [Fact]
    public async Task Rename_OfAFolderNamedRepDot_RenamesThatFolder_NotItsNeighbour()
    {
        var (plain, dotted) = MakeRepFolders();
        string folder = Path.GetDirectoryName(plain)!;
        File.WriteAllText(TestDisk.Ext(Path.Combine(dotted, "own.txt")), "own");

        var (ok, newPath, error) = await LocalService().RenameAsync(dotted, "rep-fixed");

        Assert.True(ok, error);
        Assert.Equal(Path.Combine(folder, "rep-fixed"), newPath);
        Assert.Equal("own", File.ReadAllText(Path.Combine(folder, "rep-fixed", "own.txt")));
        Assert.True(File.Exists(Path.Combine(plain, "needle_in_rep.txt")));
        Assert.False(Directory.Exists(TestDisk.Ext(dotted)));
    }

    [Fact]
    public async Task BatchRename_OfAFolderNamedRepDot_RenamesThatFolder_NotItsNeighbour()
    {
        var (plain, dotted) = MakeRepFolders();
        string folder = Path.GetDirectoryName(plain)!;
        File.WriteAllText(TestDisk.Ext(Path.Combine(dotted, "own.txt")), "own");
        var batch = new BatchRenameService(_logger);

        var plan = batch.BuildPlan([dotted], new BatchRenameOptions { BaseNameOverride = "fixed", EnableNumbering = false, PreserveExtension = false });
        var (ok, count, error) = await batch.ExecutePlanAsync(plan);

        Assert.True(ok, error);
        Assert.Equal(1, count);
        Assert.Equal("own", File.ReadAllText(Path.Combine(folder, "fixed", "own.txt")));
        Assert.True(File.Exists(Path.Combine(plain, "needle_in_rep.txt")));
    }

    [Fact]
    public async Task BatchRenameUndo_OfFoldersNamedRepDotAndSpaces_RestoresThem()
    {
        var (plain, dotted) = MakeRepFolders();
        string folder = Path.GetDirectoryName(plain)!;
        string spaces = Path.Combine(folder, " ");
        Directory.CreateDirectory(TestDisk.Ext(spaces));
        var batch = new BatchRenameService(_logger);

        var plan = batch.BuildPlan([dotted, spaces], new BatchRenameOptions { BaseNameOverride = "fixed", EnableNumbering = true, PreserveExtension = false });
        var (ok, count, error) = await batch.ExecutePlanAsync(plan);
        Assert.True(ok, error);
        Assert.Equal(2, count);
        Assert.False(Directory.Exists(TestDisk.Ext(dotted)));

        // "rep" beside "rep." and the parent of " " must not read as "the old name is taken".
        var (undone, restored, undoError) = await batch.UndoLastBatchAsync();
        Assert.True(undone, undoError);
        Assert.Equal(2, restored);
        Assert.True(Directory.Exists(TestDisk.Ext(dotted)));
        Assert.True(Directory.Exists(TestDisk.Ext(spaces)));
        Assert.True(File.Exists(Path.Combine(plain, "needle_in_rep.txt")));
    }

    // In a case-sensitive folder (WSL, or one set with fsutil) "a.txt" and "A.txt" are two files. Moved to another drive,
    // the second was skipped because the first's copy answered for it, and then the source folder was deleted.
    [Fact]
    public async Task MoveToAnotherRoot_OfNamesDifferingOnlyByCase_DeletesNothing()
    {
        string cased = Path.Combine(_root, "cased");
        Directory.CreateDirectory(cased);
        if (!TryMakeCaseSensitive(cased))
            return; // per-folder case sensitivity is not available here
        File.WriteAllText(Path.Combine(cased, "A.txt"), "upper");
        File.WriteAllText(Path.Combine(cased, "a.txt"), "lower");
        Assert.Equal(2, Directory.GetFiles(cased).Length);
        string target = Path.Combine(_root, "target-cased");
        Directory.CreateDirectory(target);
        using var queue = new FileOperationQueue(_logger);

        // The \\?\ spelling makes it a copy-then-delete move, as to another drive.
        FileOperationJob job = queue.EnqueueTransfer([@"\\?\" + cased], target, isMove: true);
        await job.Finished.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Contains("only by letter case", Assert.Single(job.Errors));
        Assert.Equal("upper", File.ReadAllText(Path.Combine(cased, "A.txt")));
        Assert.Equal("lower", File.ReadAllText(Path.Combine(cased, "a.txt")));
    }

    // A case-sensitive destination keeps both names apart: the copy must not be refused there.
    [Fact]
    public async Task CopyBetweenCaseSensitiveFolders_KeepsBothNames()
    {
        string cased = Path.Combine(_root, "cased-src");
        string target = Path.Combine(_root, "cased-dst");
        Directory.CreateDirectory(cased);
        Directory.CreateDirectory(target);
        if (!TryMakeCaseSensitive(cased) || !TryMakeCaseSensitive(target))
            return; // per-folder case sensitivity is not available here
        File.WriteAllText(Path.Combine(cased, "A.txt"), "upper");
        File.WriteAllText(Path.Combine(cased, "a.txt"), "lower");
        Directory.CreateDirectory(Path.Combine(cased, "Sub"));
        Directory.CreateDirectory(Path.Combine(cased, "sub"));
        File.WriteAllText(Path.Combine(cased, "sub", "in-lower.txt"), "x");
        using var queue = new FileOperationQueue(_logger);

        FileOperationJob job = queue.EnqueueTransfer([@"\\?\" + cased], target, isMove: false);
        await job.Finished.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(job.Status == JobStatus.Completed, string.Join("; ", job.Errors));
        string arrived = Path.Combine(target, "cased-src");
        Assert.Equal("upper", File.ReadAllText(Path.Combine(arrived, "A.txt")));
        Assert.Equal("lower", File.ReadAllText(Path.Combine(arrived, "a.txt")));
        Assert.True(File.Exists(Path.Combine(arrived, "sub", "in-lower.txt")));
        Assert.False(File.Exists(Path.Combine(arrived, "Sub", "in-lower.txt")));
    }

    // "longfoldername" gets the short name LONGFO~1 in the destination, so a real folder named "LONGFO~1" copied after it
    // was poured into it, and a move then deleted the source.
    [Fact]
    public async Task MoveToAnotherRoot_OfAFolderNamedLikeAShortName_DeletesNothing()
    {
        string source = Path.Combine(_root, "shortnames");
        Directory.CreateDirectory(Path.Combine(source, "LONGFO~1"));
        File.WriteAllText(Path.Combine(source, "LONGFO~1", "inner_short.txt"), "short");
        Directory.CreateDirectory(Path.Combine(source, "longfoldername"));
        File.WriteAllText(Path.Combine(source, "longfoldername", "inner_long.txt"), "long");
        if (!Directory.Exists(Path.Combine(source, "LONGFO~2")))
            return; // no 8.3 names on this volume
        string target = Path.Combine(_root, "target-short");
        Directory.CreateDirectory(target);
        using var queue = new FileOperationQueue(_logger);

        FileOperationJob job = queue.EnqueueTransfer([@"\\?\" + source], target, isMove: true);
        await job.Finished.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Contains("short name", Assert.Single(job.Errors));
        Assert.Equal("short", File.ReadAllText(Path.Combine(source, "LONGFO~1", "inner_short.txt")));
        Assert.Equal("long", File.ReadAllText(Path.Combine(source, "longfoldername", "inner_long.txt")));
    }

    // Case-sensitive folders, Replace: the file "longfo~1" is written first (a separate item there), then the folder
    // "LONGFO~1" - another spelling of it, so the short-name test was skipped and the folder was merged into
    // "longfoldername", replacing its files.
    [Fact]
    public async Task ReplaceIntoACaseSensitiveFolder_OfAShortNameSpelledLikeAnEarlierItem_ReplacesNothing()
    {
        string source = Path.Combine(_root, "src");
        string dst = Path.Combine(_root, "dst-cs");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(dst);
        if (!TryMakeCaseSensitive(source) || !TryMakeCaseSensitive(dst))
            return; // per-folder case sensitivity is not available here
        Directory.CreateDirectory(Path.Combine(source, "LONGFO~1"));
        File.WriteAllText(Path.Combine(source, "LONGFO~1", "keep.txt"), "source");
        File.WriteAllText(Path.Combine(source, "longfo~1"), "file");
        string existing = Path.Combine(dst, "src", "longfoldername");
        Directory.CreateDirectory(existing);
        File.WriteAllText(Path.Combine(existing, "keep.txt"), "destination");
        if (!Directory.Exists(Path.Combine(dst, "src", "LONGFO~1")))
            return; // no 8.3 names on this volume

        FileOperationJob job = await QueueRunner.RunAsync(_root, [source], dst, move: false,
            _ => new ConflictDecision(ConflictResolution.Overwrite, true));

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Contains("short name", Assert.Single(job.Errors));
        Assert.Equal("destination", File.ReadAllText(Path.Combine(existing, "keep.txt")));
    }

    private static bool TryMakeCaseSensitive(string folder)
    {
        try
        {
            using var fsutil = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("fsutil.exe", $"file setCaseSensitiveInfo \"{folder}\" enable")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            fsutil.WaitForExit(10_000);
            return fsutil.HasExited && fsutil.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    // A name made only of spaces (a NAS or WSL can create one) resolved to its parent: Del or Shift+Del took the parent.
    [Fact]
    public async Task AnItemNamedOnlySpaces_IsActedOnAsItself_NotItsParent()
    {
        string parent = Path.Combine(_root, "parent");
        Directory.CreateDirectory(parent);
        File.WriteAllText(Path.Combine(parent, "sibling.txt"), "sibling");
        string spaces = Path.Combine(parent, " ");
        Directory.CreateDirectory(TestDisk.Ext(spaces));
        Assert.Equal(spaces, PathValidator.NormalizePath(spaces));

        var service = new FileOperationService(_logger, hasNoRecycleBin: _ => false,
            shellRecycle: _ => throw new InvalidOperationException("the shell must not be asked"));
        FileOperationResult recycle = await service.DeleteItemsAsync([spaces], permanent: false);
        Assert.Contains("Recycle Bin cannot take", Assert.Single(recycle.Errors));
        Assert.True(Directory.Exists(TestDisk.Ext(spaces)));

        FileOperationResult result = await service.DeleteItemsAsync([spaces], permanent: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Errors));
        Assert.False(Directory.Exists(TestDisk.Ext(spaces)));
        Assert.Equal("sibling", File.ReadAllText(Path.Combine(parent, "sibling.txt")));
    }

    [Fact]
    public async Task Rename_OfRepDot_RenamesThatFile_NotItsNeighbour()
    {
        var (folder, plain, dotted) = MakeRepPair();

        var (ok, newPath, error) = await LocalService().RenameAsync(dotted, "rep-fixed.txt");

        Assert.True(ok, error);
        Assert.Equal(Path.Combine(folder, "rep-fixed.txt"), newPath);
        Assert.Equal("dotted", File.ReadAllText(Path.Combine(folder, "rep-fixed.txt")));
        Assert.Equal("plain", File.ReadAllText(plain));
        Assert.False(File.Exists(TestDisk.Ext(dotted)));
    }

    [Fact]
    public async Task AFileNamedNul_IsRefusedByTheRecycleBin_AndCanBeRenamed()
    {
        string nul = Path.Combine(_root, "nul");
        File.WriteAllText(TestDisk.Ext(nul), "left by a script");
        var service = LocalService();

        FileOperationResult recycle = await service.DeleteItemsAsync([nul], permanent: false);
        Assert.Contains("Recycle Bin cannot take", Assert.Single(recycle.Errors));
        Assert.Equal("left by a script", File.ReadAllText(TestDisk.Ext(nul)));

        var (ok, newPath, error) = await service.RenameAsync(nul, "nul-fixed.txt");
        Assert.True(ok, error);
        Assert.Equal(Path.Combine(_root, "nul-fixed.txt"), newPath);
        Assert.Equal("left by a script", File.ReadAllText(Path.Combine(_root, "nul-fixed.txt")));
        Assert.False(File.Exists(TestDisk.Ext(nul)));
    }

    [Theory]
    [InlineData("rep.", false)]
    [InlineData("rep.", true)]
    [InlineData("nul", false)]
    [InlineData("nul", true)]
    public async Task QueuedCopyOrMove_OfATopLevelNameWindowsWouldRewrite_FailsAndTouchesNothing(string name, bool move)
    {
        var (folder, plain, dotted) = MakeRepPair();
        string source = Path.Combine(folder, name);
        if (name == "nul")
            File.WriteAllText(TestDisk.Ext(source), "nul content");
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(dst);

        FileOperationJob job = await QueueRunner.RunAsync(_root, [source], dst, move,
            _ => new ConflictDecision(ConflictResolution.Overwrite, true));

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Contains("Nothing was deleted", Assert.Single(job.Errors));
        Assert.Equal([source], job.SourcesNotDone);
        Assert.Empty(Directory.GetFileSystemEntries(dst));
        AssertPairIntact(plain, dotted);
        if (name == "nul")
            Assert.Equal("nul content", File.ReadAllText(TestDisk.Ext(source)));
    }

    [Theory]
    [InlineData(false)] // copy, same drive
    [InlineData(true)]  // move to another drive letter: copy, then delete the source
    public async Task QueuedTransfer_OfAFolderHoldingRepDot_FailsTheItemAndKeepsTheSource(bool moveToAnotherDrive)
    {
        var (tree, plain, dotted) = MakeRepPair("tree");
        string dstFolder = Path.Combine(_root, "dst");
        Directory.CreateDirectory(dstFolder);
        string? drive = moveToAnotherDrive ? TestDisk.Subst(dstFolder) : null;
        try
        {
            if (moveToAnotherDrive)
                Assert.NotNull(drive);
            string destination = drive is null ? dstFolder : drive + @"\";

            FileOperationJob job = await QueueRunner.RunAsync(_root, [tree], destination, move: moveToAnotherDrive,
                _ => new ConflictDecision(ConflictResolution.Overwrite, true));

            Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
            Assert.Contains("rep.", Assert.Single(job.Errors));
            Assert.Equal([tree], job.SourcesNotDone);
            AssertPairIntact(plain, dotted);

            // Nothing stands in for "rep.": no file in the destination holds its content, and none has its name.
            Assert.False(File.Exists(TestDisk.Ext(Path.Combine(dstFolder, "tree", "rep."))));
            foreach (string written in Directory.GetFiles(TestDisk.Ext(dstFolder), "*", SearchOption.AllDirectories))
                Assert.NotEqual("dotted", File.ReadAllText(written));
        }
        finally
        {
            TestDisk.Unsubst(drive);
        }
    }

    [Fact]
    public async Task QueuedCopy_IntoAFolderNamedWithATrailingDot_FailsTheJob()
    {
        string source = Path.Combine(_root, "a.txt");
        File.WriteAllText(source, "a");
        string neighbour = Path.Combine(_root, "out");
        string dotted = Path.Combine(_root, "out.");
        Directory.CreateDirectory(neighbour);
        Directory.CreateDirectory(TestDisk.Ext(dotted));

        FileOperationJob job = await QueueRunner.RunAsync(_root, [source], dotted, move: false);

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Equal("Destination unavailable", job.SummaryText);
        Assert.Contains("Rename it first", Assert.Single(job.Errors));
        Assert.Empty(Directory.GetFileSystemEntries(neighbour));
        Assert.Empty(Directory.GetFileSystemEntries(TestDisk.Ext(dotted)));
        Assert.True(File.Exists(source));
    }
}
