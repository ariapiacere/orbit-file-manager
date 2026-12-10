using OrbitFileManager.Models;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.ViewModels;
using System.Collections.ObjectModel;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>F5's order: the tabs on screen first, the other tabs right after (1.3.6).</summary>
public sealed class WorkspaceRefreshTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"OrbitWorkspaceRefreshTests_{Guid.NewGuid():N}");
    private readonly FileBrowserService _browser;
    private readonly SettingsService _settings;

    public WorkspaceRefreshTests()
    {
        Directory.CreateDirectory(_tempRoot);
        var paths = new AppPathsService(Path.Combine(_tempRoot, "_app"));
        var logger = new StructuredLogger(paths);
        _settings = new SettingsService(paths, logger);
        _settings.Load();
        _browser = new FileBrowserService(new ShellIntegrationService(), logger);
    }

    private BrowserTabViewModel Tab() => new(_browser, _settings, BrowserViewMode.Details);

    /// <summary>A stand-in for tab.RefreshAsync: records the order and finishes when the test says so.</summary>
    private sealed class FakeReloads
    {
        public readonly List<BrowserTabViewModel> Started = [];
        private readonly Dictionary<BrowserTabViewModel, TaskCompletionSource> _pending = [];

        public Task Reload(BrowserTabViewModel tab)
        {
            Started.Add(tab);
            var tcs = new TaskCompletionSource();
            _pending[tab] = tcs;
            return tcs.Task;
        }

        public void Finish(BrowserTabViewModel tab) => _pending[tab].SetResult();
        public int Running => _pending.Values.Count(t => !t.Task.IsCompleted);
    }

    private static async Task Pump(int turns = 10)
    {
        for (int i = 0; i < turns; i++)
            await Task.Yield();
    }

    private static async Task<bool> Eventually(Func<bool> condition, int timeoutMs = 30000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(10);
        return condition();
    }

    /// <summary>Awaits a task that should finish, with a generous limit so a broken refresh fails instead of hanging.</summary>
    private static async Task Done(Task task)
    {
        Assert.Same(task, await Task.WhenAny(task, Task.Delay(30000)));
        await task;
    }

    // F5 walked every tab in order, left pane first, hidden ones included: a hidden tab listed before the one on screen
    // (a big folder, an offline share) held up the visible list and the status line.
    [Fact]
    public void ShownTabs_AreNotHeldUpByAHiddenTab_AndOthersFollowThem() => UiThreadContext.Run(async () =>
    {
        using var hidden = Tab();
        using var shownTab = Tab();
        var fake = new FakeReloads();

        var (shown, others) = WorkspaceRefresh.Start([shownTab], [hidden, shownTab], fake.Reload, TimeSpan.FromMinutes(10));

        Assert.Equal(new[] { shownTab }, fake.Started); // the hidden tab waits for the shown one
        fake.Finish(shownTab);
        await Done(shown);
        Assert.True(await Eventually(() => fake.Started.Contains(hidden)), "the hidden tab is reloaded right after");
        Assert.False(others.IsCompleted);
        fake.Finish(hidden);
        await Done(others);
    });

    // A shown tab on an offline share (about 20 s) must not leave the other tabs stale that long.
    [Fact]
    public void ShownTabThatDoesNotFinish_ReleasesTheOthersAfterTheLimit() => UiThreadContext.Run(async () =>
    {
        using var hidden = Tab();
        using var shownTab = Tab();
        var fake = new FakeReloads();

        var (shown, others) = WorkspaceRefresh.Start([shownTab], [shownTab, hidden], fake.Reload, TimeSpan.FromMilliseconds(50));

        Assert.True(await Eventually(() => fake.Started.Contains(hidden)), "the hidden tab is reloaded while the shown one still loads");
        Assert.False(shown.IsCompleted);
        fake.Finish(shownTab);
        fake.Finish(hidden);
        await Done(Task.WhenAll(shown, others));
    });

    // F5 walked the live tab collection across its awaits: a tab opened, moved or closed meanwhile threw "Collection
    // was modified", the rest of the tabs were never reloaded, and a closed tab could be reloaded (and watched) again.
    [Fact]
    public void TabListChangesDuringTheRefresh_DoNotBreakIt_AndClosedTabsAreSkipped() => UiThreadContext.Run(async () =>
    {
        using var s = Tab();
        using var h1 = Tab();
        var h2 = Tab();
        using var added = Tab();
        var tabs = new ObservableCollection<BrowserTabViewModel> { s, h1, h2 };
        var fake = new FakeReloads();

        var (shown, others) = WorkspaceRefresh.Start([s], tabs, fake.Reload, TimeSpan.FromMinutes(10));
        tabs.Add(added);
        tabs.Move(0, 2);
        tabs.Remove(h2);
        h2.Dispose(); // closed before its turn

        fake.Finish(s);
        await Done(shown);
        Assert.True(await Eventually(() => fake.Started.Contains(h1)));
        fake.Finish(h1);
        await Done(others);

        Assert.Equal(new[] { s, h1 }, fake.Started);
    });

    // Nothing waits for the other tabs, and each finished load sorts and decorates its items on the UI thread: they
    // reload a few at a time, not all at once.
    [Fact]
    public void OtherTabs_ReloadAFewAtATime() => UiThreadContext.Run(async () =>
    {
        var hidden = Enumerable.Range(0, WorkspaceRefresh.MaxOthersAtOnce + 2).Select(_ => Tab()).ToList();
        var fake = new FakeReloads();
        try
        {
            var (shown, others) = WorkspaceRefresh.Start([], hidden, fake.Reload, TimeSpan.FromMinutes(10));
            await Done(shown);
            Assert.True(await Eventually(() => fake.Started.Count == WorkspaceRefresh.MaxOthersAtOnce));
            await Pump();
            Assert.Equal(WorkspaceRefresh.MaxOthersAtOnce, fake.Started.Count);

            hidden[^1].Dispose(); // closed while it waits for a free slot
            fake.Finish(hidden[0]);
            Assert.True(await Eventually(() => fake.Started.Count == WorkspaceRefresh.MaxOthersAtOnce + 1));
            Assert.Same(hidden[WorkspaceRefresh.MaxOthersAtOnce], fake.Started[^1]);
            Assert.Equal(WorkspaceRefresh.MaxOthersAtOnce, fake.Running);

            foreach (var tab in fake.Started.ToList())
            {
                if (!ReferenceEquals(tab, hidden[0]))
                    fake.Finish(tab);
            }
            await Done(others);
            Assert.DoesNotContain(hidden[^1], fake.Started);
        }
        finally
        {
            foreach (var tab in hidden)
                tab.Dispose();
        }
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
