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

    // Ctrl+V in the folder tree is refused while the tab is on its way to another folder, but not during a reload of the
    // folder on screen (a watcher's, F5, a finished copy): in a busy folder it would be refused at random.
    [Fact]
    public void TabViewModel_IsOpeningAnotherFolder_NotDuringAReloadOfTheFolderOnScreen() => UiThreadContext.Run(async () =>
    {
        string here = Path.Combine(_tempRoot, "OnScreen");
        string next = Path.Combine(_tempRoot, "Elsewhere");
        Directory.CreateDirectory(here);
        Directory.CreateDirectory(next);
        using var tab = NewTab("_openingAnother");
        await tab.NavigateAsync(here);
        Assert.False(tab.IsOpeningAnotherFolder);

        Task reload = tab.RefreshAsync(preserveSelection: true);
        Assert.True(tab.IsLoading);
        Assert.False(tab.IsOpeningAnotherFolder, "a reload of the folder on screen is not another folder");
        await reload;

        Task<bool> opening = tab.NavigateAsync(next, recordHistory: true, selectPathsAfterLoad: null);
        Assert.True(tab.IsOpeningAnotherFolder);
        Assert.True(await opening);
        Assert.False(tab.IsOpeningAnotherFolder);
    });

    // Enter on a tree row asks whether the tab is already opening that folder (arrow keys open a row at once): opening
    // it again started a slow share's listing over.
    [Fact]
    public void TabViewModel_IsOpening_TheFolderItIsListing() => UiThreadContext.Run(async () =>
    {
        string here = Path.Combine(_tempRoot, "OpeningHere");
        string next = Path.Combine(_tempRoot, "OpeningNext");
        Directory.CreateDirectory(here);
        Directory.CreateDirectory(next);
        using var tab = NewTab("_isOpening");
        await tab.NavigateAsync(here);
        Assert.False(tab.IsOpening(here), "not while the folder is only on screen");

        Task<bool> opening = tab.NavigateAsync(next, recordHistory: true, selectPathsAfterLoad: null);
        Assert.True(tab.IsOpening(next));
        Assert.True(tab.IsOpening(next + Path.DirectorySeparatorChar), "the same folder written with a trailing separator");
        Assert.False(tab.IsOpening(here), "not the folder it leaves");
        Assert.False(tab.IsOpening(null));
        Assert.True(await opening);
        Assert.False(tab.IsOpening(next), "not once the folder is in");

        Task reload = tab.RefreshAsync(preserveSelection: true);
        Assert.True(tab.IsOpening(next), "a reload lists the folder too");
        await reload;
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

    // A reload keeps what is selected when its listing lands, not what was selected when it started: clicks made while
    // a slow folder was listed are kept. The load's continuation is posted to the single UI thread, so it cannot land
    // before the code right after the call.
    [Fact]
    public void TabViewModel_ReloadSelectsWhatIsSelectedWhenTheListingLands() => UiThreadContext.Run(async () =>
    {
        string dir = MakeFolder("SelReload", "a.txt", "b.txt", "c.txt");
        using var tab = NewTab("_selReload");
        await tab.NavigateAsync(dir);
        tab.UpdateSelection([Item(tab, "a.txt")]);

        Task reload = tab.RefreshAsync(preserveSelection: true);
        Assert.True(tab.IsLoading);
        tab.UpdateSelection([Item(tab, "c.txt"), Item(tab, "b.txt")]); // clicks while it lists
        await reload;

        Assert.Equal(new[] { "c.txt", "b.txt" }, tab.SelectedItems.Select(i => i.Name));
        Assert.Equal("c.txt", tab.SelectedItem!.Name);
        Assert.All(tab.SelectedItems, i => Assert.Contains(i, tab.DisplayedItems));
    });

    [Fact]
    public void TabViewModel_SelectionClearedWhileAReloadLists_StaysCleared() => UiThreadContext.Run(async () =>
    {
        string dir = MakeFolder("SelCleared", "a.txt", "b.txt");
        using var tab = NewTab("_selCleared");
        await tab.NavigateAsync(dir);
        tab.UpdateSelection([Item(tab, "a.txt")]);

        Task reload = tab.RefreshAsync(preserveSelection: true);
        Assert.True(tab.IsLoading);
        tab.UpdateSelection([]); // a click on empty space
        await reload;

        Assert.Equal(0, tab.SelectedCount);
        Assert.Null(tab.SelectedItem);
    });

    // The watcher's reload goes through the same path: a click made while it lists wins.
    [Fact]
    public void TabViewModel_WatcherReload_KeepsAClickMadeWhileItLists() => UiThreadContext.Run(async () =>
    {
        string dir = MakeFolder("SelWatch", "a.txt", "b.txt");
        using var tab = NewTab("_selWatch");
        await tab.NavigateAsync(dir);
        tab.UpdateSelection([Item(tab, "a.txt")]);

        typeof(BrowserTabViewModel).GetMethod("RequestRefresh", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(tab, null); // what the watcher's debounced change calls
        Assert.True(tab.IsLoading);
        tab.UpdateSelection([Item(tab, "b.txt")]);
        while (tab.IsLoading)
            await Task.Delay(10);

        Assert.Equal("b.txt", tab.SelectedItem?.Name);
        Assert.Equal(1, tab.SelectedCount);
    });

    // A guard: items a reload is told to select (a new folder, the files a copy made, a renamed item) still win over
    // clicks made while it lists.
    [Fact]
    public void TabViewModel_ExplicitSelectionOfAReload_WinsOverClicksMadeDuringIt() => UiThreadContext.Run(async () =>
    {
        string dir = MakeFolder("SelExplicit", "a.txt", "b.txt", "c.txt");
        using var tab = NewTab("_selExplicit");
        await tab.NavigateAsync(dir);
        tab.UpdateSelection([Item(tab, "a.txt")]);

        Task one = tab.RefreshAsync(preserveSelection: false, explicitSelectPath: Path.Combine(dir, "c.txt"));
        tab.UpdateSelection([Item(tab, "b.txt")]);
        await one;
        Assert.Equal(new[] { "c.txt" }, tab.SelectedItems.Select(i => i.Name));

        Task many = tab.RefreshAsync(preserveSelection: true, explicitSelectPaths: [Path.Combine(dir, "c.txt"), Path.Combine(dir, "b.txt")]);
        tab.UpdateSelection([Item(tab, "a.txt")]);
        await many;
        Assert.Equal("c.txt", tab.SelectedItem?.Name);
        Assert.Equal(new[] { "c.txt", "b.txt" }, tab.SelectedItems.Select(i => i.Name));
    });

    // The list no longer clears a tab's selection when rows leave it, so a tab reused for search results clears its own.
    [Fact]
    public void TabViewModel_SearchTab_StartsWithNoSelection() => UiThreadContext.Run(async () =>
    {
        string dir = MakeFolder("SelSearch", "a.txt");
        using var tab = NewTab("_selSearch");
        await tab.NavigateAsync(dir);
        tab.UpdateSelection([Item(tab, "a.txt")]);

        tab.InitializeAsSearchTab("a", dir);

        Assert.Empty(tab.DisplayedItems);
        Assert.Equal(0, tab.SelectedCount);
        Assert.Null(tab.SelectedItem);
        Assert.Empty(tab.SelectedItems);
    });

    // A search tab is at its scope folder (the tree keeps that folder's row highlighted), but its list holds the results.
    // Opening that folder in it (Enter or a click on the row, the breadcrumb, the address bar) was taken for a reload of
    // the folder on screen: the folder was listed under the results' quick filter and kept their scroll position, since
    // FolderNavigated (a new folder starts at the top left) and the directory change were not raised.
    [Fact]
    public void TabViewModel_SearchTabOpeningItsScopeFolder_OpensTheFolder() => UiThreadContext.Run(async () =>
    {
        var events = new List<string>();
        using var tab = await SearchTabFilteredToHero("SearchScopeOpen", events);
        string dir = tab.CurrentPath;

        Assert.True(await tab.NavigateAsync(dir, addressEditAtRequest: null));

        Assert.False(tab.IsSearchTab);
        Assert.Equal(string.Empty, tab.QuickFilterText);
        Assert.Equal(4, tab.DisplayedItems.Count);
        Assert.Equal(new[] { "directory", "navigated" }, events);
        Assert.False(tab.CanGoBack); // the results cannot be listed again

        // The folder is on screen now: loading it again is a reload.
        events.Clear();
        tab.QuickFilterText = "a";
        await tab.RefreshAsync(preserveSelection: true);
        Assert.Equal("a", tab.QuickFilterText);
        Assert.Empty(events);
    });

    // That open is replaced before it lands by a reload of the folder (F5, or a paste into it finishing): the list still
    // holds the results, so the reload opens the folder too. No result stays selected; the paste's items are selected.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TabViewModel_SearchTabOpeningItsScopeFolder_ReplacedByAReloadBeforeItLands(bool explicitSelect) => UiThreadContext.Run(async () =>
    {
        var events = new List<string>();
        using var tab = await SearchTabFilteredToHero("SearchScopeReload" + explicitSelect, events);
        string dir = tab.CurrentPath;
        tab.UpdateSelection([Item(tab, "hero.psd")]);

        Task<bool> opening = tab.NavigateAsync(dir, addressEditAtRequest: null);
        Assert.True(tab.IsLoading);
        Assert.False(tab.IsSearchTab);
        if (explicitSelect)
            await tab.RefreshAsync(explicitSelectPath: Path.Combine(dir, "b.txt"));
        else
            await tab.RefreshAsync(preserveSelection: true);
        Assert.False(await opening);

        Assert.Equal(string.Empty, tab.QuickFilterText);
        Assert.Equal(4, tab.DisplayedItems.Count);
        Assert.Equal(explicitSelect ? new[] { "b.txt" } : Array.Empty<string>(), tab.SelectedItems.Select(i => i.Name));
        Assert.Equal(new[] { "directory", "navigated" }, events);
    });

    // The pane remembers where a hidden tab was left by its folder. A search tab opening its scope folder keeps the path,
    // so when that open landed while the tab was hidden, the folder came back at the results' scroll position. The count
    // of list replacements tells the two listings apart; a reload of the folder on screen keeps it (and the position).
    [Fact]
    public void TabViewModel_ListReplacedCount_ChangesWhenTheScopeFolderReplacesTheResults() => UiThreadContext.Run(async () =>
    {
        var events = new List<string>();
        using var tab = await SearchTabFilteredToHero("SearchScopeListing", events);
        string dir = tab.CurrentPath;
        int results = tab.ListReplacedCount;

        Assert.True(await tab.NavigateAsync(dir, addressEditAtRequest: null));
        Assert.Equal(dir, tab.CurrentPath, ignoreCase: true);
        int folder = tab.ListReplacedCount;
        Assert.NotEqual(results, folder);
        Assert.Equal(events.Count(e => e == "navigated"), folder - results);

        await tab.RefreshAsync(preserveSelection: true);
        Assert.Equal(folder, tab.ListReplacedCount);

        tab.InitializeAsSearchTab("*.psd", dir);
        Assert.NotEqual(folder, tab.ListReplacedCount);
        Assert.Equal(dir, tab.CurrentPath, ignoreCase: true);
    });

    // An open from the results that fails (a result folder deleted since the search, a mistyped path) resets IsSearchTab,
    // but the results stay on screen and the tab stays at its scope folder. The tree takes ShowsSearchResults for "the tab
    // does not show that folder": read as IsSearchTab, Enter on the scope folder's row opened nothing, and Ctrl+V on it
    // was not refused.
    [Fact]
    public void TabViewModel_SearchTabWhoseOpenFailed_StillShowsSearchResults() => UiThreadContext.Run(async () =>
    {
        var events = new List<string>();
        using var tab = await SearchTabFilteredToHero("SearchOpenFailed", events);
        string dir = tab.CurrentPath;
        Assert.True(tab.ShowsSearchResults);

        Assert.False(await tab.NavigateAsync(Path.Combine(dir, "deleted-since-the-search")));

        Assert.False(tab.IsSearchTab);
        Assert.False(tab.IsUnavailable);
        Assert.Equal(dir, tab.CurrentPath, ignoreCase: true);
        Assert.Equal(new[] { "hero.psd" }, tab.DisplayedItems.Select(i => i.Name));
        Assert.True(tab.ShowsSearchResults);

        // The scope folder opened from there replaces the results.
        Assert.True(await tab.NavigateAsync(dir, addressEditAtRequest: null));
        Assert.False(tab.ShowsSearchResults);
        Assert.Equal(4, tab.DisplayedItems.Count);
        Assert.Equal(new[] { "directory", "navigated" }, events);
    });

    /// <summary>A search tab rooted at a new folder, listing its two .psd files under the quick filter 'hero'.</summary>
    private async Task<BrowserTabViewModel> SearchTabFilteredToHero(string name, List<string> events)
    {
        string dir = MakeFolder(name, "hero.psd", "villain.psd", "a.txt", "b.txt");
        var tab = NewTab("_" + name, onDirectoryChanged: (_, _, _) => events.Add("directory"));
        await tab.NavigateAsync(dir);
        var found = tab.DisplayedItems.Where(i => i.Name.EndsWith(".psd", StringComparison.Ordinal)).ToList();
        tab.InitializeAsSearchTab("*.psd", dir);
        tab.AppendSearchResults(found);
        tab.QuickFilterText = "hero";
        Assert.Equal(new[] { "hero.psd" }, tab.DisplayedItems.Select(i => i.Name));
        tab.FolderNavigated += _ => events.Add("navigated");
        events.Clear();
        return tab;
    }

    // ─── 1.3.6: a reload of the folder on screen leaves an address being typed alone ───

    // The watcher, a network folder's poll or a copy finishing reloads the folder on screen: that closed the address
    // box and replaced what the user was typing with the folder's path.
    [Fact]
    public void TabViewModel_ReloadOfTheFolderOnScreen_LeavesAnAddressBeingTypedAlone() => UiThreadContext.Run(async () =>
    {
        string dir = MakeFolder("AddrReload", "a.txt");
        using var tab = NewTab("_addrReload");
        await tab.NavigateAsync(dir);
        tab.IsAddressEditing = true;
        tab.AddressInputText = @"\\nas\proj\shots\sh0";

        await tab.RefreshAsync(preserveSelection: true);

        Assert.True(tab.IsAddressEditing);
        Assert.Equal(@"\\nas\proj\shots\sh0", tab.AddressInputText);
    });

    // A guard: an open submitted while the box was open (Enter, Alt+Left while typing) still ends the edit.
    [Fact]
    public void TabViewModel_OpeningAnotherFolder_EndsTheAddressEdit() => UiThreadContext.Run(async () =>
    {
        string dir1 = MakeFolder("AddrOne");
        string dir2 = MakeFolder("AddrTwo");
        using var tab = NewTab("_addrOpen");
        await tab.NavigateAsync(dir1);
        tab.IsAddressEditing = true;
        tab.AddressInputText = "typed";

        Assert.True(await tab.NavigateAsync(dir2));

        Assert.False(tab.IsAddressEditing);
        Assert.Equal(dir2, tab.AddressInputText, ignoreCase: true);
    });

    // A slow open that was under way before the user began typing an address does not end that edit when it lands; a
    // box nobody has typed in yet shows the folder opened (Enter would otherwise go back to the old one).
    [Fact]
    public void TabViewModel_OpenThatBeganBeforeTheAddressEdit_LeavesItAlone() => UiThreadContext.Run(async () =>
    {
        string dir1 = MakeFolder("AddrBefore1");
        string dir2 = MakeFolder("AddrBefore2");
        string dir3 = MakeFolder("AddrBefore3");
        using var tab = NewTab("_addrBefore");
        await tab.NavigateAsync(dir1);

        Task<bool> slow = tab.NavigateAsync(dir2, recordHistory: true, selectPathsAfterLoad: null);
        tab.AddressInputText = tab.CurrentPath; // the box opens on the folder on screen (BeginAddressEdit)
        tab.IsAddressEditing = true;
        tab.AddressInputText = @"D:\typ";
        Assert.True(await slow);
        Assert.True(tab.IsAddressEditing);
        Assert.Equal(@"D:\typ", tab.AddressInputText);

        tab.IsAddressEditing = false; // Escape
        Task<bool> next = tab.NavigateAsync(dir3, recordHistory: true, selectPathsAfterLoad: null);
        tab.AddressInputText = tab.CurrentPath;
        tab.IsAddressEditing = true; // opened again, nothing typed yet
        Assert.True(await next);
        Assert.True(tab.IsAddressEditing);
        Assert.Equal(dir3, tab.AddressInputText, ignoreCase: true);
    });

    // A tree row, a favorite, a Recent folder or a typed path is checked first (file or folder?), up to 2.5 s on a share,
    // then listed. MainViewModel.NavigateToPathAsync reads the tab's edit when it is asked (OpenAddressEdit) and passes it
    // on. An edit the user began meanwhile (Ctrl+L) was closed and its text thrown away when the folder landed: by the open
    // itself if the edit began during the check, by the end of the submitted edit if it began during the listing.
    [Fact]
    public void PaneViewModel_OpenAskedForBeforeAnAddressEdit_LeavesThatEditAlone() => UiThreadContext.Run(async () =>
    {
        string dir1 = MakeFolder("AskedBefore1");
        string dir2 = MakeFolder("AskedBefore2");
        using var pane = NewPane("_askedBefore");
        await pane.NewTabAsync(dir1);
        var tab = pane.ActiveTab!;

        // A click on a tree row: no edit is open. The user types an address while the path is checked.
        int? atClick = tab.OpenAddressEdit;
        Assert.Null(atClick);
        BeginTyping(tab, @"\\nas\proj\comp\");
        Assert.True(await pane.NavigateOrSpawnIfLockedAsync(tab, dir2, atClick));
        tab.EndAddressEdit(atClick);
        Assert.Equal(dir2, tab.CurrentPath, ignoreCase: true);
        Assert.True(tab.IsAddressEditing);
        Assert.Equal(@"\\nas\proj\comp\", tab.AddressInputText);

        // A Recent entry for the folder on screen (a reload), with the typing begun while it is listed.
        tab.IsAddressEditing = false; // Escape
        atClick = tab.OpenAddressEdit;
        Task<bool> reload = pane.NavigateOrSpawnIfLockedAsync(tab, dir2, atClick);
        Assert.True(tab.IsLoading);
        BeginTyping(tab, @"D:\typ");
        Assert.True(await reload);
        tab.EndAddressEdit(atClick);
        Assert.True(tab.IsAddressEditing);
        Assert.Equal(@"D:\typ", tab.AddressInputText);

        // Enter in the box submits the edit open then: it ends, whether another folder opens or the one on screen reloads.
        int? submitted = tab.OpenAddressEdit;
        Assert.NotNull(submitted);
        Assert.True(await pane.NavigateOrSpawnIfLockedAsync(tab, dir1, submitted));
        Assert.False(tab.IsAddressEditing);
        Assert.Equal(dir1, tab.AddressInputText, ignoreCase: true);

        BeginTyping(tab, tab.CurrentPath);
        submitted = tab.OpenAddressEdit;
        Assert.True(await pane.NavigateOrSpawnIfLockedAsync(tab, dir1, submitted));
        Assert.True(tab.IsAddressEditing, "a reload leaves the edit to the command that submitted it");
        tab.EndAddressEdit(submitted);
        Assert.False(tab.IsAddressEditing);
        Assert.Equal(dir1, tab.AddressInputText, ignoreCase: true);
    });

    /// <summary>Ctrl+L (the box opens on the folder on screen), then typing.</summary>
    private static void BeginTyping(BrowserTabViewModel tab, string text)
    {
        tab.AddressInputText = tab.CurrentPath;
        tab.IsAddressEditing = true;
        tab.AddressInputText = text;
    }

    // Ctrl+Tab or a tab pill clicked while typing: the address box's focus handler only reaches the tab entered, so the
    // tab left kept an open box with stale text (until now any reload closed it; reloads no longer do).
    [Fact]
    public async Task PaneViewModel_SwitchingTabs_EndsTheAddressEditOfTheTabLeft()
    {
        string dirA = MakeFolder("SwitchA");
        string dirB = MakeFolder("SwitchB");
        using var pane = NewPane("_switchAddr");
        await pane.NewTabAsync(dirA);
        var a = pane.ActiveTab!;
        await pane.NewTabAsync(dirB);
        pane.ActiveTab = a;
        a.IsAddressEditing = true;
        a.AddressInputText = @"D:\half typed";

        pane.NextTab();

        Assert.False(a.IsAddressEditing);
        Assert.Equal(dirA, a.AddressInputText, ignoreCase: true);
    }

    // ─── 1.3.6: a rename or move of the folder on screen while the tab opens another one ───

    // The folder on screen was renamed (F2 in the other pane, a batch rename, a queued move) while the tab opened
    // another folder: the follow cancelled that open and pulled the tab to the folder's new place. No real move here:
    // both places exist, so the test does not race the disk.
    [Fact]
    public void TabViewModel_FolderOnScreenMovedWhileOpeningAnother_DoesNotPullTheTabBack() => UiThreadContext.Run(async () =>
    {
        string from = MakeFolder("MovedFrom");
        string to = MakeFolder("MovedTo");
        string other = MakeFolder("OpeningWhileMoved");
        using var tab = NewTab("_navMoved");
        await tab.NavigateAsync(from);

        Task<bool> opening = tab.NavigateAsync(other, recordHistory: true, selectPathsAfterLoad: null);
        Assert.True(tab.IsLoading);
        await tab.FollowMovedFolderAsync(from, to);

        Assert.True(await opening);
        Assert.Equal(other, tab.CurrentPath, ignoreCase: true);
        Assert.Equal(to, tab.ToSessionState().BackHistory!.Last(), ignoreCase: true); // Back leads to the new name
    });

    // That open fails: the tab reloads the moved folder at its new place and keeps the open's message once.
    [Fact]
    public void TabViewModel_FolderOnScreenMovedDuringAnOpenThatFails_ReloadsItAtItsNewPlace() => UiThreadContext.Run(async () =>
    {
        string from = MakeFolder("MovedFromFail");
        string to = MakeFolder("MovedToFail", "kept.txt");
        using var tab = NewTab("_navMovedFail");
        await tab.NavigateAsync(from);

        Task<bool> missing = tab.NavigateAsync(Path.Combine(_tempRoot, "GoneWhileMoved"), recordHistory: true, selectPathsAfterLoad: null);
        await tab.FollowMovedFolderAsync(from, to);

        Assert.False(await missing);
        Assert.Equal(to, tab.CurrentPath, ignoreCase: true);
        string? message = tab.ErrorMessage;
        Assert.NotNull(message);
        Assert.True(ReloadScheduled(tab), "the moved folder is reloaded at its new place");

        await tab.RefreshAsync(preserveSelection: true); // stands in for the scheduled reload
        Assert.Contains(tab.DisplayedItems, i => i.Name == "kept.txt");
        Assert.Equal(message, tab.ErrorMessage);
        Assert.False(tab.IsUnavailable);
    });

    // An open heading INTO the folder that moved (Up into it, a double-click into a folder inside it) goes on to the
    // new place instead of landing on, or failing at, the old one.
    [Fact]
    public void TabViewModel_OpenIntoAFolderThatMoved_GoesOnToItsNewPlace() => UiThreadContext.Run(async () =>
    {
        string from = MakeFolder("IntoFrom");
        MakeFolder(Path.Combine("IntoFrom", "sub"));
        string to = MakeFolder("IntoTo");
        MakeFolder(Path.Combine("IntoTo", "sub"), "here.txt");
        using var tab = NewTab("_navInto");
        await tab.NavigateAsync(from);

        Task<bool> opening = tab.NavigateAsync(Path.Combine(from, "sub"), recordHistory: true, selectPathsAfterLoad: null);
        Task follow = tab.FollowMovedFolderAsync(from, to);
        await opening; // replaced by the open at the new place
        await follow;

        Assert.Equal(Path.Combine(to, "sub"), tab.CurrentPath, ignoreCase: true);
        Assert.Contains(tab.DisplayedItems, i => i.Name == "here.txt");
        Assert.Equal(to, tab.ToSessionState().BackHistory!.Last(), ignoreCase: true);
    });

    // The same for a tab elsewhere whose open heads into the moved folder (it is not showing it, so it was not
    // followed at all): it lands at the new place with the item it was asked to select.
    [Fact]
    public void TabViewModel_OpenIntoAMovedFolderFromElsewhere_GoesOnToItsNewPlace() => UiThreadContext.Run(async () =>
    {
        string elsewhere = MakeFolder("IntoElsewhere");
        string from = MakeFolder(Path.Combine("IntoFrom2", "sub"), "x.txt");
        string to = MakeFolder(Path.Combine("IntoTo2", "sub"), "x.txt");
        using var tab = NewTab("_navIntoElsewhere");
        await tab.NavigateAsync(elsewhere);

        Task<bool> opening = tab.NavigateAsync(from, recordHistory: true, selectPathsAfterLoad: [Path.Combine(from, "x.txt")]);
        Task follow = tab.FollowMovedFolderAsync(Path.Combine(_tempRoot, "IntoFrom2"), Path.Combine(_tempRoot, "IntoTo2"));
        await opening;
        await follow;

        Assert.Equal(to, tab.CurrentPath, ignoreCase: true);
        Assert.Equal(Path.Combine(to, "x.txt"), tab.SelectedItem?.FullPath, ignoreCase: true);
        Assert.Equal(elsewhere, tab.ToSessionState().BackHistory!.Last(), ignoreCase: true);
    });

    // A Back step into the folder that moved keeps the step (it is not undone because the folder it opened has a new
    // name).
    [Fact]
    public void TabViewModel_BackStepIntoAFolderThatMoved_KeepsTheStep() => UiThreadContext.Run(async () =>
    {
        string from = MakeFolder("StepFrom");
        string sub = MakeFolder(Path.Combine("StepFrom", "sub"));
        string to = MakeFolder("StepTo");
        MakeFolder(Path.Combine("StepTo", "sub"));
        using var tab = NewTab("_navStep");
        await tab.NavigateAsync(from);
        await tab.NavigateAsync(sub);

        Task back = tab.GoBackAsync();
        Task follow = tab.FollowMovedFolderAsync(from, to);
        await back;
        await follow;

        Assert.Equal(to, tab.CurrentPath, ignoreCase: true);
        Assert.False(tab.CanGoBack, "the step back was kept");
        Assert.True(tab.CanGoForward);
    });

    // An open sent on to the moved folder's new place was a new load that looked at the address edit as it was then: an
    // open that began before the user started typing, or a folder following its move, closed the box and threw the
    // typing away when it landed.
    [Fact]
    public void TabViewModel_OpenSentOnByAFolderMove_LeavesAnAddressTypedSinceAlone() => UiThreadContext.Run(async () =>
    {
        string elsewhere = MakeFolder("SentOnElsewhere");
        string from = MakeFolder("SentOnFrom");
        string to = MakeFolder("SentOnTo");
        using var tab = NewTab("_sentOn");
        await tab.NavigateAsync(elsewhere);

        // A slow open (double-click, Up) begins; then the user opens the address box and types.
        Task<bool> opening = tab.NavigateAsync(from, recordHistory: true, selectPathsAfterLoad: null);
        tab.AddressInputText = tab.CurrentPath;
        tab.IsAddressEditing = true;
        tab.AddressInputText = @"D:\typ";
        Task follow = tab.FollowMovedFolderAsync(from, to);
        await opening;
        await follow;

        Assert.Equal(to, tab.CurrentPath, ignoreCase: true);
        Assert.True(tab.IsAddressEditing);
        Assert.Equal(@"D:\typ", tab.AddressInputText);

        // The folder on screen is renamed twice in a row while the user types: the follow of the first rename is sent
        // on by the second, and still leaves the typing alone.
        string twice = MakeFolder("SentOnTwice");
        tab.AddressInputText = @"D:\typ2";
        Task first = tab.FollowMovedFolderAsync(to, Path.Combine(_tempRoot, "SentOnBetween"));
        Task second = tab.FollowMovedFolderAsync(Path.Combine(_tempRoot, "SentOnBetween"), twice);
        await first;
        await second;

        Assert.Equal(twice, tab.CurrentPath, ignoreCase: true);
        Assert.True(tab.IsAddressEditing);
        Assert.Equal(@"D:\typ2", tab.AddressInputText);
    });

    // Up from a folder that is renamed while the parent lists (F2 in the other pane): the open goes on, but it selected
    // the folder by its old name, so the folder the user came from was not selected.
    [Fact]
    public void TabViewModel_UpFromAFolderRenamedMeanwhile_SelectsItByItsNewName() => UiThreadContext.Run(async () =>
    {
        string parent = MakeFolder("UpRenamed");
        string shots = MakeFolder(Path.Combine("UpRenamed", "shots"));
        string renamed = MakeFolder(Path.Combine("UpRenamed", "shots_v2")); // both exist: no race with the disk
        using var tab = NewTab("_upRenamed");
        await tab.NavigateAsync(shots);

        Task up = tab.GoUpAsync();
        Assert.True(tab.IsOpeningAnotherFolder);
        await tab.FollowMovedFolderAsync(shots, renamed); // the folder on screen takes its new name; the Up goes on
        await up;

        Assert.Equal(parent, tab.CurrentPath, ignoreCase: true);
        Assert.Equal(renamed, tab.SelectedItem?.FullPath, ignoreCase: true);
        Assert.Equal(renamed, tab.ToSessionState().BackHistory!.Last(), ignoreCase: true);
    });

    // A batch rename renames its folders all at once. Followed pair by pair, the open the first pair started (to
    // shot_02) was taken for an open heading into the next pair's folder and sent on to shot_03, then shot_04: the tab
    // landed in another shot's folder. A swap sent the tab back to its old name, now the other folder. No real move:
    // every place exists, so the test does not race the disk.
    [Fact]
    public void TabViewModel_BatchThatShiftsOrSwapsFolderNames_SendsTheTabToItsOwnFolder() => UiThreadContext.Run(async () =>
    {
        string shot1 = MakeFolder(Path.Combine("Shift", "shot_01"), "in_01.txt");
        string shot2 = MakeFolder(Path.Combine("Shift", "shot_02"), "in_02.txt");
        string shot3 = MakeFolder(Path.Combine("Shift", "shot_03"), "in_03.txt");
        string shot4 = MakeFolder(Path.Combine("Shift", "shot_04"));
        using var tab = NewTab("_batchShift");
        await tab.NavigateAsync(shot1);

        await tab.FollowMovedFoldersAsync([(shot1, shot2), (shot2, shot3), (shot3, shot4)]);

        Assert.Equal(shot2, tab.CurrentPath, ignoreCase: true);
        Assert.False(tab.IsLoading);

        await tab.FollowMovedFoldersAsync([(shot2, shot3), (shot3, shot2)]); // a swap
        Assert.Equal(shot3, tab.CurrentPath, ignoreCase: true);
    });

    // The same batch while an Up from shot_01 is under way: the parent selects shot_01 by its new name, shot_02, and
    // Back leads there (pair by pair, it was shot_04).
    [Fact]
    public void TabViewModel_BatchThatShiftsFolderNames_DuringAnUp_SelectsTheFolderByItsNewName() => UiThreadContext.Run(async () =>
    {
        string parent = MakeFolder("ShiftUp");
        string shot1 = MakeFolder(Path.Combine("ShiftUp", "shot_01"));
        string shot2 = MakeFolder(Path.Combine("ShiftUp", "shot_02"));
        string shot3 = MakeFolder(Path.Combine("ShiftUp", "shot_03"));
        string shot4 = MakeFolder(Path.Combine("ShiftUp", "shot_04"));
        using var tab = NewTab("_batchShiftUp");
        await tab.NavigateAsync(shot1);

        Task up = tab.GoUpAsync();
        Assert.True(tab.IsOpeningAnotherFolder);
        await tab.FollowMovedFoldersAsync([(shot1, shot2), (shot2, shot3), (shot3, shot4)]);
        await up;

        Assert.Equal(parent, tab.CurrentPath, ignoreCase: true);
        Assert.Equal(shot2, tab.SelectedItem?.FullPath, ignoreCase: true);
        Assert.Equal(shot2, tab.ToSessionState().BackHistory!.Last(), ignoreCase: true);
    });

    // ─── 1.3.6: lists of tabs and tabs captured before an await ───

    // F5's copy of the tab list, a rename's released tabs or a command's captured tab can still hold a tab closed
    // meanwhile. Loading it listed the folder, re-created its folder watcher (which keeps the folder from being renamed)
    // and reported the load for a tab that is gone.
    [Fact]
    public void TabViewModel_ClosedTab_IsNeverLoadedOrWatchedAgain() => UiThreadContext.Run(async () =>
    {
        string dirA = MakeFolder("ClosedA");
        string dirB = MakeFolder("ClosedB", "b.txt");
        int loads = 0;
        var tab = NewTab("_closed", _ => loads++);
        Assert.True(await tab.NavigateAsync(dirA));
        tab.Dispose();
        Assert.True(tab.IsClosed);

        Assert.False(await tab.NavigateAsync(dirB, recordHistory: true, selectPathsAfterLoad: null));
        await tab.RefreshAsync(preserveSelection: true);
        await tab.GoUpAsync();

        Assert.Null(WatcherPath(tab));
        Assert.False(tab.IsLoading);
        Assert.Equal(dirA, tab.CurrentPath, ignoreCase: true);
        Assert.Equal(1, loads);
    });

    // A typed path, a tree click or an Open command acts on the tab it was meant for, even if another tab is active by
    // the time it runs; a tab locked to another tree opens a new tab; a closed tab opens nothing.
    [Fact]
    public void PaneViewModel_NavigateOrSpawn_UsesTheGivenTab_NotTheActiveOne() => UiThreadContext.Run(async () =>
    {
        string dirA = MakeFolder("SpawnA", "x.txt");
        string dirB = MakeFolder("SpawnB");
        string dirC = MakeFolder("SpawnC");
        using var pane = NewPane("_spawn");
        await pane.NewTabAsync(dirA);
        var t1 = pane.ActiveTab!;
        await pane.NewTabAsync(dirB);
        var t2 = pane.ActiveTab!;

        Assert.True(await pane.NavigateOrSpawnIfLockedAsync(t1, dirC));
        Assert.Equal(dirC, t1.CurrentPath, ignoreCase: true);
        Assert.Equal(dirB, t2.CurrentPath, ignoreCase: true);
        Assert.Same(t2, pane.ActiveTab);
        Assert.Equal(2, pane.Tabs.Count);

        pane.ToggleLockTab(t1); // locked to SpawnC
        Assert.True(await pane.NavigateOrSpawnIfLockedAsync(t1, dirA));
        Assert.Equal(3, pane.Tabs.Count);
        Assert.Equal(dirC, t1.CurrentPath, ignoreCase: true);
        Assert.Equal(dirA, pane.ActiveTab!.CurrentPath, ignoreCase: true);

        pane.ToggleLockTab(t1); // unlocked, so it can be closed
        pane.CloseTab(t1);
        Assert.True(t1.IsClosed);
        Assert.False(await pane.NavigateOrSpawnIfLockedAsync(t1, dirB));
        Assert.Equal(2, pane.Tabs.Count);
        Assert.Equal(dirC, t1.CurrentPath, ignoreCase: true);

        // A locked tab is closed only by replacing all tabs (a workspace or session restore disposes them first): it
        // opens no new tab either.
        pane.ToggleLockTab(t2);
        t2.Dispose();
        Assert.False(await pane.NavigateOrSpawnIfLockedAsync(t2, dirC));
        Assert.Equal(2, pane.Tabs.Count);

        var opened = await pane.OpenInNewTabAsync(dirA, Path.Combine(dirA, "x.txt"));
        Assert.Same(opened, pane.ActiveTab);
        Assert.Equal("x.txt", opened.SelectedItem?.Name);
    });

    // A command that awaited (a check of an offline share, a load) and then opens a new tab must not take the activation
    // back from a pane the user clicked into meanwhile: the keys would act on the pane they left.
    [Fact]
    public void PaneViewModel_OpenInNewTab_ActivatesOnlyAPaneThatIsStillActive() => UiThreadContext.Run(async () =>
    {
        string dir = MakeFolder("Activation");
        var paths = new AppPathsService(Path.Combine(_tempRoot, "_activation"));
        var logger = new StructuredLogger(paths);
        var settings = new SettingsService(paths, logger);
        settings.Load();
        int activations = 0;
        using var pane = new BrowserPaneViewModel("Left", new FileBrowserService(new ShellIntegrationService(), logger), settings,
            _ => activations++, (_, _, _, _) => { }, _ => { });

        pane.IsActivePane = false; // the user moved to the other pane
        await pane.OpenInNewTabAsync(dir);
        Assert.Equal(0, activations);
        Assert.Single(pane.Tabs);

        pane.IsActivePane = true;
        await pane.OpenInNewTabAsync(dir);
        Assert.Equal(1, activations);
    });

    private BrowserPaneViewModel NewPane(string appFolder)
    {
        var paths = new AppPathsService(Path.Combine(_tempRoot, appFolder));
        var logger = new StructuredLogger(paths);
        var settings = new SettingsService(paths, logger);
        settings.Load();
        return new BrowserPaneViewModel("Left", new FileBrowserService(new ShellIntegrationService(), logger), settings,
            _ => { }, (_, _, _, _) => { }, _ => { });
    }

    private string MakeFolder(string name, params string[] files)
    {
        string dir = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(dir);
        foreach (string file in files)
            File.WriteAllText(Path.Combine(dir, file), file);
        return dir;
    }

    private static FileEntryItem Item(BrowserTabViewModel tab, string name) => tab.DisplayedItems.Single(i => i.Name == name);

    private static string? WatcherPath(BrowserTabViewModel tab) =>
        (string?)typeof(BrowserTabViewModel).GetField("_watcherPath", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(tab);

    private BrowserTabViewModel NewTab(string appFolder, Action<BrowserTabViewModel>? onItemsLoaded = null,
        Action<BrowserTabViewModel, string?, string>? onDirectoryChanged = null)
    {
        var paths = new AppPathsService(Path.Combine(_tempRoot, appFolder));
        var logger = new StructuredLogger(paths);
        var settings = new SettingsService(paths, logger);
        settings.Load();
        var tab = new BrowserTabViewModel(new FileBrowserService(new ShellIntegrationService(), logger), settings, BrowserViewMode.Details,
            onDirectoryChanged, onItemsLoaded);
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
