using OrbitFileManager.Models;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.ViewModels;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>One thumbnail job per tab, for the tabs on screen only (1.3.6).</summary>
public sealed class TabThumbnailJobsTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"OrbitThumbJobsTests_{Guid.NewGuid():N}");
    private readonly FileBrowserService _browser;
    private readonly SettingsService _settings;

    public TabThumbnailJobsTests()
    {
        Directory.CreateDirectory(_tempRoot);
        var paths = new AppPathsService(Path.Combine(_tempRoot, "_app"));
        var logger = new StructuredLogger(paths);
        _settings = new SettingsService(paths, logger);
        _settings.Load();
        _settings.Current.DefaultViewMode = BrowserViewMode.Thumbnails; // tabs made by panes
        _browser = new FileBrowserService(new ShellIntegrationService(), logger);
    }

    private BrowserTabViewModel Tab() => new(_browser, _settings, BrowserViewMode.Thumbnails);

    /// <summary>Stands in for ThumbnailService: records each job and runs until cancelled (or ends at once).</summary>
    private sealed class FakePopulate
    {
        public readonly List<(IReadOnlyList<FileEntryItem> Items, CancellationToken Token)> Calls = [];
        public bool FinishAtOnce;

        public Task Run(IReadOnlyList<FileEntryItem> items, CancellationToken token)
        {
            Calls.Add((items, token));
            return FinishAtOnce ? Task.CompletedTask : Task.Delay(Timeout.Infinite, token);
        }
    }

    // One field for the whole app: the other pane's watcher reload, a hidden tab's load or a restored hidden tab
    // cancelled the job of the tab on screen, and nothing started it again.
    [Fact]
    public void AnotherTabsLoad_DoesNotCancelTheShownTabsJob() => UiThreadContext.Run(async () =>
    {
        using var a = Tab();
        using var b = Tab();
        var fake = new FakePopulate();
        var jobs = new TabThumbnailJobs(fake.Run);

        jobs.Restart(a, shown: true);
        jobs.Restart(b, shown: false); // a hidden tab was listed
        await Task.Yield();
        Assert.False(fake.Calls[0].Token.IsCancellationRequested);
        Assert.True(jobs.IsRunning(a));
        Assert.False(jobs.IsRunning(b));
        Assert.Single(fake.Calls);

        jobs.Restart(b, shown: true); // the other pane's tab was listed (dual pane)
        Assert.False(fake.Calls[0].Token.IsCancellationRequested);
        Assert.True(jobs.IsRunning(a) && jobs.IsRunning(b));
        jobs.StopAll();
    });

    [Fact]
    public void OwnReload_ReplacesItsJob_LeavingThumbnailsStopsIt() => UiThreadContext.Run(async () =>
    {
        using var a = Tab();
        var fake = new FakePopulate();
        var jobs = new TabThumbnailJobs(fake.Run);

        jobs.Restart(a, shown: true);
        jobs.Restart(a, shown: true);
        Assert.True(fake.Calls[0].Token.IsCancellationRequested);
        Assert.False(fake.Calls[1].Token.IsCancellationRequested);

        a.ViewMode = BrowserViewMode.Details;
        jobs.EnsureRunning(a); // a tab switch back to it: not in Thumbnails, so it stops instead
        await Task.Yield();
        Assert.True(fake.Calls[1].Token.IsCancellationRequested);
        Assert.False(jobs.IsRunning(a));
        Assert.Equal(2, fake.Calls.Count);
    });

    // Closing a tab did not cancel its thumbnails, and the app kept referring to it.
    [Fact]
    public void ClosedOrHiddenTab_JobStopsAndTabIsForgotten() => UiThreadContext.Run(async () =>
    {
        var a = Tab();
        using var b = Tab();
        using var c = Tab();
        var fake = new FakePopulate();
        var jobs = new TabThumbnailJobs(fake.Run);

        jobs.Restart(a, shown: true);
        jobs.Restart(b, shown: true);
        fake.FinishAtOnce = true;
        jobs.Restart(c, shown: true); // ran to its end
        fake.FinishAtOnce = false;
        jobs.Sync(shown: [a], open: [a, b, c]); // b and c hidden
        Assert.True(fake.Calls[1].Token.IsCancellationRequested);
        Assert.True(jobs.IsRunning(a));

        // A closing tab leaves its pane before it is disposed: being gone from the open tabs is enough to forget it.
        a.Dispose();
        jobs.Sync(shown: [], open: [b]); // a closed, c removed from its pane
        await Task.Yield();
        Assert.True(fake.Calls[0].Token.IsCancellationRequested);
        Assert.False(jobs.IsRunning(a));
        Assert.Equal(0, jobs.TrackedTabCount);

        jobs.EnsureRunning(a);
        Assert.Equal(3, fake.Calls.Count); // a closed tab never starts
    });

    // A tab shown again finished nothing (only its next load started thumbnails again). A job that ran to its end is
    // not run again on every tab switch: the files that gave no thumbnail would each cost a disk round trip again.
    [Fact]
    public void ShownAgain_ResumesOnce_AndAFinishedJobIsNotRunAgain() => UiThreadContext.Run(async () =>
    {
        using var a = Tab();
        var fake = new FakePopulate();
        var jobs = new TabThumbnailJobs(fake.Run);

        jobs.Restart(a, shown: true);
        jobs.Stop(a); // hidden
        await Task.Yield();
        jobs.EnsureRunning(a); // shown again
        Assert.Equal(2, fake.Calls.Count);
        Assert.False(fake.Calls[1].Token.IsCancellationRequested);
        jobs.EnsureRunning(a);
        Assert.Equal(2, fake.Calls.Count); // already running

        fake.FinishAtOnce = true;
        jobs.Restart(a, shown: true); // listed again; this job ends synchronously
        Assert.Equal(3, fake.Calls.Count);
        Assert.False(jobs.IsRunning(a));
        jobs.EnsureRunning(a);
        Assert.Equal(3, fake.Calls.Count); // ran to its end: not again until the tab is listed again
        jobs.Restart(a, shown: true);
        Assert.Equal(4, fake.Calls.Count);
    });

    // A running search adds rows as it goes; its end lists them again and starts the job.
    [Fact]
    public void SearchingTab_GetsItsJobOnlyWhenTheSearchEnds() => UiThreadContext.Run(async () =>
    {
        using var a = Tab();
        var fake = new FakePopulate();
        var jobs = new TabThumbnailJobs(fake.Run);

        a.IsSearching = true;
        jobs.EnsureRunning(a);
        jobs.Restart(a, shown: true);
        Assert.Empty(fake.Calls);

        a.IsSearching = false;
        jobs.Restart(a, shown: true);
        Assert.Single(fake.Calls);
        jobs.StopAll();
        await Task.Yield();
    });

    // A job resumed while a quick filter hides most of the folder must still cover the hidden items: clearing the
    // filter does not list the folder again, so they would stay icons until a reload.
    [Fact]
    public void Job_CoversTheRowsShownFirst_ThenItemsAQuickFilterHides() => UiThreadContext.Run(async () =>
    {
        string dir = Path.Combine(_tempRoot, "photos");
        Directory.CreateDirectory(dir);
        foreach (string name in new[] { "a.jpg", "b.jpg", "keep.jpg" })
            File.WriteAllText(Path.Combine(dir, name), name);
        using var a = Tab();
        Assert.True(await a.NavigateAsync(dir));
        a.QuickFilterText = "keep";
        Assert.Single(a.DisplayedItems);
        var fake = new FakePopulate();
        var jobs = new TabThumbnailJobs(fake.Run);

        jobs.EnsureRunning(a);

        var items = fake.Calls.Single().Items;
        Assert.Equal(3, items.Count);
        Assert.Equal("keep.jpg", items[0].Name);
        jobs.StopAll();
    });

    // The wiring: which tabs count as on screen, and what a tab switch, a close and the dual-pane switch do.
    [Fact]
    public void OnScreen_TabSwitchCloseAndDualPane_StartAndStopTheRightJobs() => UiThreadContext.Run(async () =>
    {
        string dirA = Path.Combine(_tempRoot, "A"), dirB = Path.Combine(_tempRoot, "B"), dirR = Path.Combine(_tempRoot, "R");
        foreach (string d in new[] { dirA, dirB, dirR })
            Directory.CreateDirectory(d);
        ThumbnailsOnScreen? screen = null;
        BrowserPaneViewModel Pane(string id) => new(id, _browser, _settings, _ => { }, (_, _, _, _) => { }, tab => screen?.ItemsChanged(tab));
        using var left = Pane("Left");
        using var right = Pane("Right");
        bool dual = true;
        var fake = new FakePopulate();
        using (screen = new ThumbnailsOnScreen(left, right, () => dual, new TabThumbnailJobs(fake.Run)))
        {
            await left.NewTabAsync(dirA);
            var a = left.ActiveTab!;
            await right.NewTabAsync(dirR);
            var r = right.ActiveTab!;
            Assert.True(screen.Jobs.IsRunning(a) && screen.Jobs.IsRunning(r));

            await left.NewTabAsync(dirB); // a hidden now
            var b = left.ActiveTab!;
            Assert.False(screen.Jobs.IsRunning(a));
            Assert.True(screen.Jobs.IsRunning(b));
            await b.RefreshAsync(); // a hidden tab's load ...
            await a.RefreshAsync();
            Assert.False(screen.Jobs.IsRunning(a)); // ... starts nothing
            Assert.True(screen.Jobs.IsRunning(r)); // and the other pane's job goes on

            left.ActiveTab = a; // shown again: resumes
            Assert.True(screen.Jobs.IsRunning(a));
            Assert.False(screen.Jobs.IsRunning(b));

            left.CloseTab(a); // closed: stops, b is shown
            Assert.False(screen.Jobs.IsRunning(a));
            Assert.True(screen.Jobs.IsRunning(b));

            dual = false;
            screen.Sync(); // what MainViewModel does when dual pane is turned off
            Assert.False(screen.Jobs.IsRunning(r));
            Assert.Equal(new[] { b }, screen.ShownTabs());
            dual = true;
            screen.Sync();
            Assert.True(screen.Jobs.IsRunning(r));

            // A hidden tab whose thumbnails are all made is let go of as soon as it is closed, not at the next switch.
            fake.FinishAtOnce = true;
            await left.NewTabAsync(dirA);
            var c = left.ActiveTab!;
            left.ActiveTab = b;
            int tracked = screen.Jobs.TrackedTabCount;
            left.CloseTab(c);
            Assert.Equal(tracked - 1, screen.Jobs.TrackedTabCount);

            // Closing the tab on screen starts nothing for it: the pane drops it from its tabs before it picks the
            // next tab to show, and for that moment it is still the pane's ActiveTab.
            await left.NewTabAsync(dirA);
            var d = left.ActiveTab!;
            int calls = fake.Calls.Count;
            left.CloseTab(d);
            Assert.Same(b, left.ActiveTab);
            Assert.Equal(calls, fake.Calls.Count); // b's thumbnails were all made already
        }
        await Task.Yield();
    });

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch { }
    }
}
