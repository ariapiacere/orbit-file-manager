using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using OrbitFileManager.ViewModels;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>
/// The sidebar folder tree reads folders off the UI thread, hands the UI one finished list, settles expand arrows in
/// the background, and tries a folder again after it failed to load.
/// </summary>
public sealed class FolderTreeTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly FileBrowserService _browser;

    public FolderTreeTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"OrbitFolderTreeTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _browser = new FileBrowserService(new ShellIntegrationService(), new StructuredLogger(new AppPathsService(Path.Combine(_tempRoot, "_app"))));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Trait("Category", "Timing")] // wall-clock budget: skipped on shared CI machines
    [Fact]
    public async Task Expanding3000Subfolders_ShowsThemInOneShortUiStep_WithTheRightArrows()
    {
        string wide = Path.Combine(_tempRoot, "wide");
        for (int i = 0; i < 3000; i++)
        {
            string d = Directory.CreateDirectory(Path.Combine(wide, $"folder_{i:D4}")).FullName;
            if (i % 10 == 0)
                Directory.CreateDirectory(Path.Combine(d, "inner"));
        }

        var ui = new TimingUiDispatcher();
        var ctx = new FolderTreeContext(new DiskSource(_browser), ui);
        var node = new FolderTreeNodeViewModel("wide", wide, null, isDriveRoot: false, mayHaveChildren: true, ctx);
        int resets = 0;
        node.Children.CollectionChanged += (_, _) => resets++;

        await node.LoadChildrenAsync();

        Assert.Equal(3000, node.Children.Count);
        Assert.Equal(1, resets); // one change notice for 3,000 folders, not 3,000
        Assert.True(ui.LongestMs < 50, $"longest UI step {ui.LongestMs:0.0} ms");
        Assert.All(node.Children, c => Assert.Equal(c.Name.EndsWith('0'), c.Children.Count > 0));
    }

    [Trait("Category", "Timing")] // wall-clock budget: skipped on shared CI machines
    [Fact]
    public async Task ArrowsNotCheckedWithinTheBudget_AreShownFirst_ThenSettledInTheBackground()
    {
        // 600 folders at 2 ms per check: far more than fits in the budget.
        var source = new FakeSource
        {
            List = _ => SubfolderListing.Listed(Enumerable.Range(0, 600).Select(i => new SubfolderEntry($"f{i:D3}", $@"X:\big\f{i:D3}")).ToList()),
            Has = p => p.EndsWith('0'),
            HasDelay = TimeSpan.FromMilliseconds(2)
        };
        var ui = new TimingUiDispatcher();
        var node = new FolderTreeNodeViewModel("big", @"X:\big", null, false, true, new FolderTreeContext(source, ui));
        int checksWhenShown = -1;
        var clock = Stopwatch.StartNew();
        long shownAfterMs = -1;
        node.Children.CollectionChanged += (_, _) =>
        {
            if (checksWhenShown < 0)
            {
                checksWhenShown = source.HasCalls;
                shownAfterMs = clock.ElapsedMilliseconds;
            }
        };

        await node.LoadChildrenAsync();

        Assert.InRange(checksWhenShown, 1, 400); // shown before every folder was checked...
        Assert.True(shownAfterMs < 1000, $"shown after {shownAfterMs} ms");
        Assert.Equal(600, source.HasCalls);        // ...and every folder checked afterwards
        Assert.All(node.Children, c => Assert.Equal(c.Name.EndsWith('0'), c.Children.Count > 0));
        Assert.True(ui.LongestMs < 50, $"longest UI step {ui.LongestMs:0.0} ms");
    }

    [Fact]
    public async Task AFolderThatCannotBeRead_FoldsBackKeepingItsArrow_AndLoadsOnTheNextExpand()
    {
        int calls = 0;
        var source = new FakeSource
        {
            List = _ => ++calls == 1
                ? SubfolderListing.Failed("The network path was not found.")
                : SubfolderListing.Listed([new SubfolderEntry("Shots", @"\\nas\proj\Shots")])
        };
        var errors = new List<(string Path, string Reason)>();
        var ctx = new FolderTreeContext(source, new InlineUiDispatcher(), reportError: (p, r) => errors.Add((p, r)));
        var node = new FolderTreeNodeViewModel("proj", @"\\nas\proj", null, false, true, ctx);

        node.IsExpanded = true;
        Assert.True(await WaitUntil(() => !node.IsExpanded), "the failed folder folds back up");
        Assert.False(node.ChildrenLoaded);
        Assert.Single(node.Children);                       // the "Loading..." row: the arrow stays
        Assert.Equal(string.Empty, node.Children[0].FullPath);
        Assert.Equal((@"\\nas\proj", "The network path was not found."), Assert.Single(errors));

        node.IsExpanded = true;
        Assert.True(await WaitUntil(() => node.ChildrenLoaded), "expanding again lists it");
        Assert.True(node.IsExpanded);
        Assert.Equal("Shots", Assert.Single(node.Children).Name);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task NetworkFolders_AreNotCheckedOneByOne_AndAnEmptyOneLosesItsArrowWhenExpanded()
    {
        var source = new FakeSource
        {
            Network = true,
            List = p => p == @"\\nas\proj"
                ? SubfolderListing.Listed(Enumerable.Range(0, 50).Select(i => new SubfolderEntry($"s{i:D2}", $@"\\nas\proj\s{i:D2}")).ToList())
                : SubfolderListing.Listed([])
        };
        var node = new FolderTreeNodeViewModel("proj", @"\\nas\proj", null, false, true, new FolderTreeContext(source, new InlineUiDispatcher()));

        await node.LoadChildrenAsync();

        Assert.Equal(50, node.Children.Count);
        Assert.Equal(0, source.HasCalls);
        Assert.All(node.Children, c => Assert.Single(c.Children)); // every one shows an arrow

        var empty = node.Children[7];
        await empty.LoadChildrenAsync();
        Assert.True(empty.ChildrenLoaded);
        Assert.Empty(empty.Children);
    }

    [Fact]
    public async Task ARebuiltTree_StopsCheckingTheOldTreesArrows()
    {
        var source = new FakeSource
        {
            List = _ => SubfolderListing.Listed(Enumerable.Range(0, 2000).Select(i => new SubfolderEntry($"f{i:D4}", $@"X:\big\f{i:D4}")).ToList()),
            HasDelay = TimeSpan.FromMilliseconds(2)
        };
        var ctx = new FolderTreeContext(source, new InlineUiDispatcher());
        var node = new FolderTreeNodeViewModel("big", @"X:\big", null, false, true, ctx);
        node.Children.CollectionChanged += (_, _) => ctx.Cancel(); // F5 right after the list is shown

        await node.LoadChildrenAsync();
        int checks = source.HasCalls;
        await Task.Delay(100);

        Assert.Equal(2000, node.Children.Count);
        Assert.True(checks < 400, $"{checks} folders checked after the tree was replaced");
        Assert.Equal(checks, source.HasCalls);
    }

    [Fact]
    public void ListSubfolders_ReportsAMissingFolderAsAFailure_AndListsTheRestSortedWithoutHiddenOnes()
    {
        var missing = _browser.ListSubfolders(Path.Combine(_tempRoot, "gone"), includeHidden: false, includeSystem: false, CancellationToken.None);
        Assert.False(missing.Success);
        Assert.False(string.IsNullOrWhiteSpace(missing.ErrorMessage));

        string root = Path.Combine(_tempRoot, "root");
        Directory.CreateDirectory(Path.Combine(root, "beta"));
        Directory.CreateDirectory(Path.Combine(root, "Alpha"));
        var hidden = Directory.CreateDirectory(Path.Combine(root, ".cache"));
        hidden.Attributes |= FileAttributes.Hidden;
        File.WriteAllText(Path.Combine(root, "notes.txt"), "x");

        var listed = _browser.ListSubfolders(root, includeHidden: false, includeSystem: false, CancellationToken.None);
        Assert.True(listed.Success);
        Assert.Equal(["Alpha", "beta"], listed.Folders.Select(f => f.Name));
        Assert.Equal(Path.Combine(root, "Alpha"), listed.Folders[0].FullPath);

        var withHidden = _browser.ListSubfolders(root, includeHidden: true, includeSystem: false, CancellationToken.None);
        Assert.Equal([".cache", "Alpha", "beta"], withHidden.Folders.Select(f => f.Name));
    }

    private static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs)
                return false;
            await Task.Delay(10);
        }
        return true;
    }

    /// <summary>The real disk through <see cref="FileBrowserService"/>, hidden folders left out.</summary>
    private sealed class DiskSource(FileBrowserService browser) : IFolderTreeSource
    {
        public SubfolderListing ListSubfolders(string path, CancellationToken cancellationToken) =>
            browser.ListSubfolders(path, false, false, cancellationToken);

        public bool HasSubfolders(string path) => browser.HasAccessibleSubdirectories(path, false, false);

        public bool IsNetworkPath(string path) => false;
    }

    private sealed class FakeSource : IFolderTreeSource
    {
        private int _hasCalls;

        public Func<string, SubfolderListing> List { get; init; } = _ => SubfolderListing.Listed([]);
        public Func<string, bool> Has { get; init; } = _ => false;
        public TimeSpan HasDelay { get; init; }
        public bool Network { get; init; }
        public int HasCalls => Volatile.Read(ref _hasCalls);

        public SubfolderListing ListSubfolders(string path, CancellationToken cancellationToken) => List(path);

        public bool HasSubfolders(string path)
        {
            Interlocked.Increment(ref _hasCalls);
            if (HasDelay > TimeSpan.Zero)
                Thread.Sleep(HasDelay);
            return Has(path);
        }

        public bool IsNetworkPath(string path) => Network;
    }

    /// <summary>A stand-in UI thread that remembers its longest piece of work.</summary>
    private sealed class TimingUiDispatcher : IUiDispatcher
    {
        private readonly object _gate = new();
        public double LongestMs { get; private set; }

        public void Post(Action action)
        {
            lock (_gate)
            {
                var clock = Stopwatch.StartNew();
                action();
                LongestMs = Math.Max(LongestMs, clock.Elapsed.TotalMilliseconds);
            }
        }

        public Task InvokeAsync(Action action)
        {
            Post(action);
            return Task.CompletedTask;
        }
    }
}
