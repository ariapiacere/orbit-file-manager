using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrbitFileManager.Models;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.Collections.ObjectModel;

namespace OrbitFileManager.ViewModels;

public partial class BrowserPaneViewModel : ObservableObject, IDisposable
{
    private readonly FileBrowserService _browserService;
    private readonly SettingsService _settingsService;
    private readonly Action<BrowserPaneViewModel> _onActivated;
    private readonly Action<BrowserPaneViewModel, BrowserTabViewModel, string?, string> _onPaneDirectoryChanged;
    private readonly Action<BrowserTabViewModel> _onTabItemsLoaded;
    private readonly Stack<TabSessionState> _closedTabs = new();
    private bool _disposed;

    public string PaneId { get; }

    public ObservableCollection<BrowserTabViewModel> Tabs { get; } = [];

    [ObservableProperty]
    private BrowserTabViewModel? _activeTab;

    [ObservableProperty]
    private bool _isActivePane;

    public bool CanRestoreClosedTab => _closedTabs.Count > 0;

    public BrowserPaneViewModel(
        string paneId,
        FileBrowserService browserService,
        SettingsService settingsService,
        Action<BrowserPaneViewModel> onActivated,
        Action<BrowserPaneViewModel, BrowserTabViewModel, string?, string> onPaneDirectoryChanged,
        Action<BrowserTabViewModel> onTabItemsLoaded)
    {
        PaneId = paneId;
        _browserService = browserService;
        _settingsService = settingsService;
        _onActivated = onActivated;
        _onPaneDirectoryChanged = onPaneDirectoryChanged;
        _onTabItemsLoaded = onTabItemsLoaded;
    }

    partial void OnActiveTabChanged(BrowserTabViewModel? oldValue, BrowserTabViewModel? newValue)
    {
        // Switching tabs ends an address edit, as losing the focus does. The address box's focus handler runs only
        // after the switch, on the tab entered, so the tab left kept an open box with its stale text.
        if (oldValue is { IsAddressEditing: true })
        {
            oldValue.AddressInputText = oldValue.CurrentPath;
            oldValue.IsAddressEditing = false;
        }
    }

    [RelayCommand]
    public void Activate()
    {
        _onActivated(this);
    }

    public BrowserTabViewModel CreateTabInstance()
    {
        return new BrowserTabViewModel(
            _browserService,
            _settingsService,
            _settingsService.Current.DefaultViewMode,
            onDirectoryChanged: (tab, prevPath, newPath) => _onPaneDirectoryChanged(this, tab, prevPath, newPath),
            onItemsLoaded: _onTabItemsLoaded);
    }

    [RelayCommand]
    public async Task NewTabAsync(string? path = null)
    {
        Activate();
        // An unavailable tab (offline share) is skipped without touching the disk: checking it can stall for many seconds.
        // A folder asked for by name opens as is (an offline one shows as unavailable in its tab). Otherwise the
        // open folder, if it still answers (checked off the UI thread), else the start folder.
        string? activePath = ActiveTab is { IsUnavailable: false, CurrentPath: { Length: > 0 } current } ? current : null;
        string targetPath = !string.IsNullOrWhiteSpace(path)
            ? path
            : (activePath is not null && await Utilities.PathProbe.DirectoryExistsAsync(activePath)
                ? activePath
                : _settingsService.Current.DefaultStartPath);

        var tab = CreateTabInstance();
        Tabs.Add(tab);
        ActiveTab = tab;
        await tab.NavigateAsync(targetPath, recordHistory: false);
    }

    [RelayCommand]
    public async Task DuplicateTabAsync(BrowserTabViewModel? sourceTab = null)
    {
        Activate();
        var src = sourceTab ?? ActiveTab;
        if (src is null)
            return;

        var copy = CreateTabInstance();
        copy.CustomLabel = src.CustomLabel;
        copy.ViewMode = src.ViewMode;
        copy.SortColumn = src.SortColumn;
        copy.SortDescending = src.SortDescending;
        copy.GroupByType = src.GroupByType;

        int insertIdx = Math.Clamp(Tabs.IndexOf(src) + 1, 0, Tabs.Count);
        Tabs.Insert(insertIdx, copy);
        ActiveTab = copy;
        await copy.NavigateAsync(src.CurrentPath, recordHistory: false);
    }

    [RelayCommand]
    public void CloseTab(BrowserTabViewModel? tab = null)
    {
        var target = tab ?? ActiveTab;
        if (target is null)
            return;

        // Pinned or Locked tabs are protected from accidental closing
        if (target.IsPinned || target.IsLocked)
            return;

        if (!target.IsSearchTab && !string.IsNullOrWhiteSpace(target.CurrentPath))
        {
            _closedTabs.Push(target.ToSessionState());
            OnPropertyChanged(nameof(CanRestoreClosedTab));
        }

        if (Tabs.Count <= 1)
        {
            _ = target.NavigateAsync(_settingsService.Current.DefaultStartPath);
            return;
        }

        int idx = Tabs.IndexOf(target);
        bool wasActive = ReferenceEquals(target, ActiveTab);

        Tabs.Remove(target);
        target.Dispose();

        if (wasActive && Tabs.Count > 0)
        {
            int nextIdx = Math.Clamp(idx, 0, Tabs.Count - 1);
            ActiveTab = Tabs[nextIdx];
        }
    }

    [RelayCommand]
    public void CloseOtherTabs(BrowserTabViewModel? keepTab = null)
    {
        var keep = keepTab ?? ActiveTab;
        if (keep is null)
            return;

        var removable = Tabs.Where(t => !ReferenceEquals(t, keep) && !t.IsPinned && !t.IsLocked).ToList();
        foreach (var r in removable)
        {
            if (!r.IsSearchTab && !string.IsNullOrWhiteSpace(r.CurrentPath))
                _closedTabs.Push(r.ToSessionState());
            Tabs.Remove(r);
            r.Dispose();
        }

        ActiveTab = keep;
        OnPropertyChanged(nameof(CanRestoreClosedTab));
    }

    [RelayCommand]
    public async Task RestoreClosedTabAsync()
    {
        if (_closedTabs.Count == 0)
            return;

        var state = _closedTabs.Pop();
        OnPropertyChanged(nameof(CanRestoreClosedTab));

        var tab = CreateTabInstance();
        tab.ApplySessionMetadata(state);
        Tabs.Add(tab);
        ActiveTab = tab;
        await tab.NavigateAsync(state.Path, recordHistory: false);
    }

    [RelayCommand]
    public void TogglePinTab(BrowserTabViewModel? tab = null)
    {
        var target = tab ?? ActiveTab;
        if (target is null)
            return;

        target.IsPinned = !target.IsPinned;
        if (target.IsPinned)
        {
            // Move pinned tabs toward the left alongside existing pinned tabs
            int currentIdx = Tabs.IndexOf(target);
            int targetIdx = 0;
            while (targetIdx < Tabs.Count && Tabs[targetIdx].IsPinned && !ReferenceEquals(Tabs[targetIdx], target))
                targetIdx++;

            if (currentIdx >= 0 && targetIdx < currentIdx)
                Tabs.Move(currentIdx, targetIdx);
        }
    }

    [RelayCommand]
    public void ToggleLockTab(BrowserTabViewModel? tab = null)
    {
        var target = tab ?? ActiveTab;
        if (target is null)
            return;

        target.IsLocked = !target.IsLocked;
        target.LockedRootPath = target.IsLocked ? target.CurrentPath : null;
    }

    public void MoveTab(BrowserTabViewModel draggedTab, BrowserTabViewModel targetTab)
    {
        if (ReferenceEquals(draggedTab, targetTab))
            return;

        int oldIndex = Tabs.IndexOf(draggedTab);
        int newIndex = Tabs.IndexOf(targetTab);
        if (oldIndex < 0 || newIndex < 0)
            return;

        // Keep pinned tabs grouped with pinned tabs
        if (draggedTab.IsPinned != targetTab.IsPinned)
            return;

        Tabs.Move(oldIndex, newIndex);
    }

    public Task<bool> NavigateActiveOrSpawnIfLockedAsync(string targetPath) => NavigateOrSpawnIfLockedAsync(ActiveTab, targetPath);

    /// <summary>
    /// Opens the folder in the tab the user acted in, even if another tab became active meanwhile, or in a new tab when
    /// that tab is locked to another folder tree (or there is none). A tab closed meanwhile opens nothing.
    /// </summary>
    public Task<bool> NavigateOrSpawnIfLockedAsync(BrowserTabViewModel? tab, string targetPath) =>
        NavigateOrSpawnIfLockedAsync(tab, targetPath, tab?.OpenAddressEdit);

    /// <param name="addressEditAtRequest">
    /// The tab's address edit when the user asked for this open (<see cref="BrowserTabViewModel.OpenAddressEdit"/> read
    /// then): the path was checked first, and an edit begun meanwhile stays when the folder lands.
    /// </param>
    public async Task<bool> NavigateOrSpawnIfLockedAsync(BrowserTabViewModel? tab, string targetPath, int? addressEditAtRequest)
    {
        if (tab is null)
        {
            await OpenInNewTabAsync(targetPath);
            return true;
        }

        if (tab.IsClosed)
            return false;

        // If tab is locked to a root path and user navigates outside that subtree, open in a new tab
        if (tab.IsLocked &&
            !string.IsNullOrWhiteSpace(tab.LockedRootPath) &&
            !PathValidator.IsSameOrSubPath(tab.LockedRootPath, targetPath))
        {
            await OpenInNewTabAsync(targetPath);
            return true;
        }

        return await tab.NavigateAsync(targetPath, addressEditAtRequest);
    }

    /// <summary>
    /// A new tab on <paramref name="path"/>, selecting <paramref name="selectPathAfterLoad"/> after its one load; returns
    /// the tab, so callers need not read ActiveTab again after the await. Unlike <see cref="NewTabAsync"/> (the user's
    /// own new tab) it activates the pane only while it is still the active one: a command that awaited first must not
    /// take the activation back from a pane the user has moved to.
    /// </summary>
    public async Task<BrowserTabViewModel> OpenInNewTabAsync(string path, string? selectPathAfterLoad = null)
    {
        if (IsActivePane)
            Activate();
        var tab = CreateTabInstance();
        Tabs.Add(tab);
        ActiveTab = tab;
        await tab.NavigateAsync(path, recordHistory: false, selectPathAfterLoad);
        return tab;
    }

    public void NextTab()
    {
        if (Tabs.Count <= 1 || ActiveTab is null)
            return;

        int next = (Tabs.IndexOf(ActiveTab) + 1) % Tabs.Count;
        ActiveTab = Tabs[next];
    }

    public void PreviousTab()
    {
        if (Tabs.Count <= 1 || ActiveTab is null)
            return;

        int current = Tabs.IndexOf(ActiveTab);
        int prev = (current - 1 + Tabs.Count) % Tabs.Count;
        ActiveTab = Tabs[prev];
    }

    public PaneSessionState ToSessionState()
    {
        // Search tabs are not saved (their results cannot be restored), so the active index is counted among the
        // saved tabs. An active search tab hands the mark to the closest saved tab before it.
        var tabs = new List<TabSessionState>(Tabs.Count);
        int activeAt = ActiveTab is null ? -1 : Tabs.IndexOf(ActiveTab);
        int activeIdx = 0;
        for (int i = 0; i < Tabs.Count; i++)
        {
            TabSessionState state = Tabs[i].ToSessionState();
            if (Tabs[i].IsSearchTab || string.IsNullOrWhiteSpace(state.Path))
                continue;

            tabs.Add(state);
            if (i <= activeAt)
                activeIdx = tabs.Count - 1;
        }

        return new PaneSessionState
        {
            Tabs = tabs,
            ActiveTabIndex = Math.Clamp(activeIdx, 0, Math.Max(0, tabs.Count - 1))
        };
    }

    /// <summary>
    /// Replaces the open tabs with a saved session. Every saved tab comes back, including ones whose folder is gone or
    /// offline (they show as unavailable instead of being dropped). Tabs, titles and the active tab are set up at once
    /// without touching the disk; the folders then load in parallel off the UI thread. With
    /// <paramref name="waitForLoads"/> false the method returns before they finish, so a slow network path never
    /// delays startup.
    /// </summary>
    public async Task RestoreSessionAsync(PaneSessionState? state, string fallbackPath, bool waitForLoads = true)
    {
        foreach (var existing in Tabs.ToList())
            existing.Dispose();
        Tabs.Clear();

        foreach (var tabState in state?.Tabs ?? [])
        {
            if (tabState is null || string.IsNullOrWhiteSpace(tabState.Path))
                continue;

            var tab = CreateTabInstance();
            tab.PrepareForRestore(tabState);
            Tabs.Add(tab);
        }

        if (Tabs.Count == 0)
        {
            var defaultTab = CreateTabInstance();
            defaultTab.PrepareForRestore(new TabSessionState
            {
                Path = fallbackPath,
                ViewMode = _settingsService.Current.DefaultViewMode
            });
            Tabs.Add(defaultTab);
        }

        int idx = state is not null ? Math.Clamp(state.ActiveTabIndex, 0, Tabs.Count - 1) : 0;
        ActiveTab = Tabs[idx];

        // Active tab first so the folder the user looks at is listed first.
        var loads = Tabs
            .OrderBy(t => ReferenceEquals(t, ActiveTab) ? 0 : 1)
            .Select(LoadRestoredTabAsync)
            .ToList();

        if (waitForLoads)
            await Task.WhenAll(loads);
    }

    private static async Task LoadRestoredTabAsync(BrowserTabViewModel tab)
    {
        try
        {
            await tab.LoadRestoredFolderAsync();
        }
        catch (Exception ex)
        {
            tab.ErrorMessage = $"Could not open this folder: {ex.Message}";
            tab.IsUnavailable = true;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        foreach (var t in Tabs)
            t.Dispose();
    }
}
