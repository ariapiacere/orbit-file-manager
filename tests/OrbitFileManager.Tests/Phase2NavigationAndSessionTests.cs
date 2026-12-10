using OrbitFileManager.Models;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.ViewModels;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

public sealed class Phase2NavigationAndSessionTests : IDisposable
{
    private readonly string _tempRoot;

    public Phase2NavigationAndSessionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"OrbitPhase2Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task PaneViewModel_SupportsPinLockReorderAndRestoreClosedTab()
    {
        string dirA = Path.Combine(_tempRoot, "Alpha");
        string dirB = Path.Combine(_tempRoot, "Beta");
        string dirC = Path.Combine(_tempRoot, "Gamma");
        string subA = Path.Combine(dirA, "Child");
        Directory.CreateDirectory(subA);
        Directory.CreateDirectory(dirB);
        Directory.CreateDirectory(dirC);

        var paths = new AppPathsService(Path.Combine(_tempRoot, "_app"));
        var logger = new StructuredLogger(paths);
        var settings = new SettingsService(paths, logger);
        settings.Load();
        var browser = new FileBrowserService(new ShellIntegrationService(), logger);

        using var pane = new BrowserPaneViewModel(
            "Left",
            browser,
            settings,
            _ => { },
            (_, _, _, _) => { },
            _ => { });

        await pane.NewTabAsync(dirA);
        await pane.NewTabAsync(dirB);
        await pane.NewTabAsync(dirC);
        Assert.Equal(3, pane.Tabs.Count);

        // Lock first tab (dirA): attempting to close must be blocked
        var tabA = pane.Tabs[0];
        pane.ToggleLockTab(tabA);
        Assert.True(tabA.IsLocked);
        pane.CloseTab(tabA);
        Assert.Equal(3, pane.Tabs.Count);

        // Navigating locked tabA to external dirB spawns a new tab instead of overwriting locked root
        pane.ActiveTab = tabA;
        await pane.NavigateActiveOrSpawnIfLockedAsync(dirB);
        Assert.Equal(4, pane.Tabs.Count);
        Assert.Equal(dirA, tabA.CurrentPath);

        // Navigating locked tabA into its own child subA navigates in-place
        pane.ActiveTab = tabA;
        await pane.NavigateActiveOrSpawnIfLockedAsync(subA);
        Assert.Equal(subA, tabA.CurrentPath);

        // Close unlocked tabC and restore via RestoreClosedTabAsync
        var tabC = pane.Tabs.First(t => t.CurrentPath == dirC);
        pane.CloseTab(tabC);
        Assert.Equal(3, pane.Tabs.Count);
        Assert.True(pane.CanRestoreClosedTab);

        await pane.RestoreClosedTabAsync();
        Assert.Equal(4, pane.Tabs.Count);
        Assert.Equal(dirC, pane.ActiveTab?.CurrentPath);
    }

    [Fact]
    public void SessionAndMetadataServices_RoundTripDualPaneAndItemTags()
    {
        var paths = new AppPathsService(Path.Combine(_tempRoot, "_portable"));
        var logger = new StructuredLogger(paths);
        var sessionSvc = new SessionService(paths, logger);

        var session = new AppSessionState
        {
            IsDualPane = true,
            SplitOrientation = SplitOrientationMode.Horizontal,
            VerticalSplitRatio = 0.3,
            HorizontalSplitRatio = 0.65,
            ActivePaneId = "Right",
            IsSyncNavigationEnabled = true,
            LeftPane = new PaneSessionState
            {
                ActiveTabIndex = 0,
                Tabs = [new TabSessionState { Path = _tempRoot, CustomLabel = "Renders", IsPinned = true }]
            },
            RightPane = new PaneSessionState
            {
                ActiveTabIndex = 0,
                Tabs = [new TabSessionState { Path = _tempRoot, IsLocked = true, LockedRootPath = _tempRoot }]
            }
        };

        Assert.True(sessionSvc.SaveSession(session));
        var loaded = sessionSvc.LoadSession();
        Assert.NotNull(loaded);
        Assert.True(loaded!.IsDualPane);
        Assert.Equal(SplitOrientationMode.Horizontal, loaded.SplitOrientation);
        Assert.Equal(0.3, loaded.VerticalSplitRatio);
        Assert.Equal(0.65, loaded.HorizontalSplitRatio);
        Assert.Equal("Renders", loaded.LeftPane.Tabs[0].CustomLabel);
        Assert.True(loaded.RightPane.Tabs[0].IsLocked);

        string sampleFile = Path.Combine(_tempRoot, "shot.exr");
        File.WriteAllText(sampleFile, "exr");

        var metaSvc = new MetadataStoreService(paths, logger);
        metaSvc.SetColorTag(sampleFile, "#FF3B82F6");
        metaSvc.SetNote(sampleFile, "Approved final take");

        var reloadedMetaSvc = new MetadataStoreService(paths, logger);
        var meta = reloadedMetaSvc.GetMetadata(sampleFile);
        Assert.NotNull(meta);
        Assert.Equal("#FF3B82F6", meta!.ColorTagHex);
        Assert.Equal("Approved final take", meta.Note);
    }

    [Fact]
    public async Task TabViewModel_RaisesFolderNavigatedOnDirectoryChangeButNotOnSameFolderRefresh()
    {
        string dir1 = Path.Combine(_tempRoot, "NavOne");
        string dir2 = Path.Combine(_tempRoot, "NavTwo");
        Directory.CreateDirectory(dir1);
        Directory.CreateDirectory(dir2);

        var paths = new AppPathsService(Path.Combine(_tempRoot, "_navEvent"));
        var logger = new StructuredLogger(paths);
        var settings = new SettingsService(paths, logger);
        settings.Load();
        var browser = new FileBrowserService(new ShellIntegrationService(), logger);

        using var tab = new BrowserTabViewModel(browser, settings, BrowserViewMode.Details);
        int folderNavigatedCount = 0;
        tab.FolderNavigated += _ => folderNavigatedCount++;

        await tab.NavigateAsync(dir1);
        Assert.Equal(1, folderNavigatedCount);

        // Same-folder refresh should not reset scroll via FolderNavigated
        await tab.RefreshAsync(preserveSelection: true);
        Assert.Equal(1, folderNavigatedCount);

        // Changing folder must raise FolderNavigated so horizontal scroll resets to left
        await tab.NavigateAsync(dir2);
        Assert.Equal(2, folderNavigatedCount);
    }

    // A copy into the folder being left finished while the next folder was loading: the reload after the copy
    // cancelled that load and the tab went back. Run like the UI thread (see UiThreadContext), where the reload comes
    // before the load's continuation.
    [Fact]
    public void TabViewModel_RefreshWhileOpeningAnotherFolder_DoesNotPullTheTabBack() => UiThreadContext.Run(async () =>
    {
        string left = Path.Combine(_tempRoot, "Leaving");
        string next = Path.Combine(_tempRoot, "Opening");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(next);

        var paths = new AppPathsService(Path.Combine(_tempRoot, "_navRace"));
        var logger = new StructuredLogger(paths);
        var settings = new SettingsService(paths, logger);
        settings.Load();
        var browser = new FileBrowserService(new ShellIntegrationService(), logger);

        using var tab = new BrowserTabViewModel(browser, settings, BrowserViewMode.Details);
        await tab.NavigateAsync(left);

        Task<bool> opening = tab.NavigateAsync(next, recordHistory: true, selectPathsAfterLoad: null);
        Assert.True(tab.IsLoading);
        await tab.RefreshAsync(preserveSelection: true);

        Assert.True(await opening);
        Assert.Equal(next, tab.CurrentPath, ignoreCase: true);
    });

    // The reload put off while another folder was opening must still come when a newer open replaces that one and
    // fails: the tab stays on the folder that changed. The reload is scheduled (debounced) when the open ends.
    [Fact]
    public void TabViewModel_ReloadPutOffDuringAnOpen_SurvivesANewerOpenThatFails() => UiThreadContext.Run(async () =>
    {
        string left = Path.Combine(_tempRoot, "Staying");
        string next = Path.Combine(_tempRoot, "Opening");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(next);
        using var tab = NewTab("_navRaceFail");
        await tab.NavigateAsync(left);

        Task<bool> opening = tab.NavigateAsync(next, recordHistory: true, selectPathsAfterLoad: null);
        await tab.RefreshAsync(preserveSelection: true); // a copy into "Staying" finished
        Task<bool> missing = tab.NavigateAsync(Path.Combine(_tempRoot, "Gone"), recordHistory: true, selectPathsAfterLoad: null);

        Assert.False(await opening);
        Assert.False(await missing);
        Assert.Equal(left, tab.CurrentPath, ignoreCase: true);
        Assert.True(ReloadScheduled(tab), "the folder still on screen is reloaded");
    });

    // The reload a failed open put off must not wipe that open's message (it vanished ~0.35 s after it appeared);
    // any later reload (a rename, F5, a change seen) clears it, as before.
    [Fact]
    public void TabViewModel_ReloadPutOffByAFailedOpen_KeepsItsMessageOnce() => UiThreadContext.Run(async () =>
    {
        string left = Path.Combine(_tempRoot, "Here");
        Directory.CreateDirectory(left);
        using var tab = NewTab("_navMessage");
        await tab.NavigateAsync(left);

        Task<bool> missing = tab.NavigateAsync(Path.Combine(_tempRoot, "Gone"), recordHistory: true, selectPathsAfterLoad: null);
        await tab.RefreshAsync(preserveSelection: true); // a copy into "Here" finished while "Gone" was opening
        Assert.False(await missing);
        string? message = tab.ErrorMessage;
        Assert.NotNull(message);
        Assert.True(ReloadScheduled(tab));

        // A reload of "Here" started before the scheduled one (a network folder's poll) takes its place: the scheduled
        // one must not run after it and clear the message.
        await tab.RefreshAsync(preserveSelection: true);
        Assert.Equal(message, tab.ErrorMessage);
        Assert.False(tab.IsUnavailable);
        Assert.False(ReloadScheduled(tab), "the scheduled reload was replaced");

        await tab.RefreshAsync(preserveSelection: true);
        Assert.Null(tab.ErrorMessage);
    });

    // A change the watcher saw in the folder on screen while another folder was opening: when that open fails, the
    // folder on screen is reloaded.
    [Fact]
    public void TabViewModel_WatcherChangeDuringAnOpenThatFails_ReloadsTheFolderOnScreen() => UiThreadContext.Run(async () =>
    {
        string left = Path.Combine(_tempRoot, "Watched");
        Directory.CreateDirectory(left);
        using var tab = NewTab("_navWatch");
        await tab.NavigateAsync(left);
        Assert.Equal(left, WatcherPath(tab), ignoreCase: true);

        Task<bool> missing = tab.NavigateAsync(Path.Combine(_tempRoot, "Gone"), recordHistory: true, selectPathsAfterLoad: null);
        typeof(BrowserTabViewModel).GetMethod("RequestRefresh", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(tab, null); // what the watcher's debounced change calls

        Assert.False(await missing);
        Assert.True(ReloadScheduled(tab), "the folder still on screen is reloaded");
    });

    private static string? WatcherPath(BrowserTabViewModel tab) =>
        (string?)typeof(BrowserTabViewModel).GetField("_watcherPath", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(tab);

    private BrowserTabViewModel NewTab(string appFolder)
    {
        var paths = new AppPathsService(Path.Combine(_tempRoot, appFolder));
        var logger = new StructuredLogger(paths);
        var settings = new SettingsService(paths, logger);
        settings.Load();
        var tab = new BrowserTabViewModel(new FileBrowserService(new ShellIntegrationService(), logger), settings, BrowserViewMode.Details);
        // A long debounce keeps a scheduled reload visible to ReloadScheduled however slow the machine is.
        typeof(BrowserTabViewModel).GetField("_refreshDebounce", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(tab, TimeSpan.FromMinutes(1));
        return tab;
    }

    // The debounced reload runs through the app's dispatcher, which tests do not have; whether it was scheduled is
    // read from the tab (NewTab makes its debounce a minute long, so the check does not race it).
    private static bool ReloadScheduled(BrowserTabViewModel tab) =>
        typeof(BrowserTabViewModel).GetField("_refreshDebounceCts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(tab) is not null;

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
