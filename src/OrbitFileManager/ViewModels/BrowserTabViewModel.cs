using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrbitFileManager.Models;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;

namespace OrbitFileManager.ViewModels;

public partial class BrowserTabViewModel : ObservableObject, IDisposable
{
    private readonly FileBrowserService _browserService;
    private readonly SettingsService _settingsService;
    private readonly Action<BrowserTabViewModel, string?, string>? _onDirectoryChanged;
    private readonly Action<BrowserTabViewModel>? _onItemsLoaded;
    private readonly Stack<string> _backHistory = new();
    private readonly Stack<string> _forwardHistory = new();

    // A Back/Forward step moves the history at once, so pressing Back twice quickly goes back two folders. Until the
    // folder it leads to has loaded, these hold the history as it was for the folder still on screen (restored if
    // the load fails or something else is opened instead) and the folder the step is heading for.
    private (string[] Back, string[] Forward)? _historyBeforeStep;
    private string? _historyStepTarget;

    private List<FileEntryItem> _allItems = [];
    private CancellationTokenSource? _loadCts;
    private string? _loadingPath;
    // What the load in progress was asked for besides its folder: a move of that folder sends it on to the new place.
    private bool _loadingRecordsHistory;
    private IReadOnlyList<string>? _loadingSelectPaths; // what it selects when it lands (a move renames them)
    private AddressEditRule _loadingAddressEdit;
    private bool _disposed;

    // Address edits started so far (see OnIsAddressEditingChanged): a load ends only an edit that was already open
    // when it started.
    private int _addressEditCount;

    /// <summary>
    /// What a load may do to an address edit when it lands: <c>Keep</c> it whatever (a folder following its move), or
    /// end it only if it is the edit that was open when the open began (<c>EditAtStart</c>; null: none was).
    /// </summary>
    private readonly record struct AddressEditRule(bool Keep, int? EditAtStart);

    // Session restore: the saved folder and selection, used until the first load of a restored tab finishes, so a
    // session saved meanwhile (autosave) still holds them even if that folder is slow or offline.
    private string? _sessionPath;
    private string? _sessionSelectPath;

    /// <summary>Most entries kept per direction when back/forward history is saved with the session.</summary>
    public const int MaxSavedHistoryEntries = 50;

    // Folder watching. Fields without a note are only touched on the UI thread.
    private TimeSpan _refreshDebounce = TimeSpan.FromMilliseconds(350); // tests lengthen it to see a reload scheduled
    private const long RefreshMaxDelayMs = 1500;
    private static readonly TimeSpan FileUpdateDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan NetworkCheckInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WatcherRetryDelay = TimeSpan.FromSeconds(5);

    private FileSystemWatcher? _watcher;
    private string? _watcherPath;
    private CancellationTokenSource? _watchCts;
    private DateTime? _loadedFolderStamp;
    private bool _refreshAfterLoad;
    // The folder on screen changed (or a setting did) while the tab was opening another one: reload it if no open
    // succeeds. Kept across a newer open that replaces the first one.
    private bool _reloadIfOpenFails;
    // A failed open scheduled a reload of the folder on screen: the next load of that folder keeps the open's message
    // and replaces the scheduled reload.
    private bool _keepErrorThroughReload;
    // The list holds search results (InitializeAsSearchTab) until a folder listing lands, also after IsSearchTab was
    // reset by an open still running or one that failed.
    private bool _showsSearchResults;
    private readonly object _watchSync = new();
    private CancellationTokenSource? _refreshDebounceCts;                                  // _watchSync
    private long _refreshBurstStartedAt;                                                   // _watchSync
    private readonly HashSet<string> _changedFiles = new(StringComparer.OrdinalIgnoreCase); // _watchSync
    private bool _fileUpdateScheduled;                                                     // _watchSync

    [ObservableProperty]
    private string _title = "Folder";

    [ObservableProperty]
    private string? _customLabel;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private bool _isLocked;

    [ObservableProperty]
    private string? _lockedRootPath;

    [ObservableProperty]
    private bool _isSearchTab;

    /// <summary>
    /// The list holds search results, not the folder at <see cref="CurrentPath"/>: a search tab, and one whose open from
    /// its results is still running or failed (<see cref="IsSearchTab"/> is reset by then). Ends when a folder is listed.
    /// </summary>
    public bool ShowsSearchResults => _showsSearchResults;

    /// <summary>True while a search is filling this tab (the tab shows a spinner; Stop search ends it).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopSearchCommand))]
    private bool _isSearching;

    [ObservableProperty]
    private string _currentPath = string.Empty;

    [ObservableProperty]
    private string _addressInputText = string.Empty;

    [ObservableProperty]
    private bool _isAddressEditing;

    [ObservableProperty]
    private string _quickFilterText = string.Empty;

    [ObservableProperty]
    private BrowserViewMode _viewMode;

    [ObservableProperty]
    private SortColumn _sortColumn = SortColumn.Name;

    [ObservableProperty]
    private bool _sortDescending;

    [ObservableProperty]
    private bool _groupByType;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>
    /// The tab's own folder could not be opened (deleted, renamed, drive or network share offline, access denied).
    /// The tab keeps the path so it can be retried; the pane offers Retry and Open nearest folder.
    /// </summary>
    [ObservableProperty]
    private bool _isUnavailable;

    [ObservableProperty]
    private FileEntryItem? _selectedItem;

    [ObservableProperty]
    private int _totalItemCount;

    [ObservableProperty]
    private int _displayedItemCount;

    [ObservableProperty]
    private int _selectedCount;

    [ObservableProperty]
    private long _selectedBytes;

    [ObservableProperty]
    private bool _canGoBack;

    [ObservableProperty]
    private bool _canGoForward;

    [ObservableProperty]
    private bool _canGoUp;

    /// <remarks>
    /// Code that removes rows must set <see cref="SelectedItems"/> itself (as ApplyFilterAndSort and RemoveEntries do):
    /// the list does not report rows leaving it as a deselection.
    /// </remarks>
    public BulkObservableCollection<FileEntryItem> DisplayedItems { get; } = [];
    public ObservableCollection<BreadcrumbSegment> Breadcrumbs { get; } = [];

    public IReadOnlyList<FileEntryItem> SelectedItems { get; private set; } = [];

    /// <summary>
    /// Raised whenever this tab navigates to a different folder or initializes search results.
    /// Argument indicates whether a specific child item was explicitly pre-selected.
    /// </summary>
    public event Action<bool>? FolderNavigated;

    /// <summary>
    /// Goes up each time <see cref="FolderNavigated"/> is raised: the list was replaced by another folder or by search
    /// results. A search tab opening its scope folder replaces the list but keeps <see cref="CurrentPath"/>, so what is
    /// remembered about a listing (the pane's scroll position for a hidden tab) must compare this as well as the path.
    /// </summary>
    public int ListReplacedCount { get; private set; }

    private void RaiseFolderNavigated(bool hasExplicitSelection)
    {
        ListReplacedCount++;
        FolderNavigated?.Invoke(hasExplicitSelection);
    }

    public string DisplayTitle => string.IsNullOrWhiteSpace(CustomLabel) ? Title : CustomLabel;
    public bool CanCloseTab => !IsPinned && !IsLocked;

    /// <summary>The tab was closed (disposed). A list of tabs copied before an await can still hold it.</summary>
    public bool IsClosed => _disposed;

    public string ItemCountSummary => string.IsNullOrWhiteSpace(QuickFilterText)
        ? $"{TotalItemCount:N0} item{(TotalItemCount == 1 ? "" : "s")}"
        : $"{DisplayedItemCount:N0} of {TotalItemCount:N0} items";

    public string SelectionSummary
    {
        get
        {
            if (SelectedCount == 0)
                return "No selection";

            return SelectedBytes > 0
                ? $"{SelectedCount:N0} selected ({FileSizeFormatter.FormatBytes(SelectedBytes)})"
                : $"{SelectedCount:N0} selected";
        }
    }

    public BrowserTabViewModel(
        FileBrowserService browserService,
        SettingsService settingsService,
        BrowserViewMode initialViewMode,
        Action<BrowserTabViewModel, string?, string>? onDirectoryChanged = null,
        Action<BrowserTabViewModel>? onItemsLoaded = null)
    {
        _browserService = browserService;
        _settingsService = settingsService;
        _viewMode = initialViewMode;
        _onDirectoryChanged = onDirectoryChanged;
        _onItemsLoaded = onItemsLoaded;
    }

    partial void OnTitleChanged(string value) => OnPropertyChanged(nameof(DisplayTitle));
    partial void OnCustomLabelChanged(string? value) => OnPropertyChanged(nameof(DisplayTitle));
    partial void OnIsPinnedChanged(bool value) => OnPropertyChanged(nameof(CanCloseTab));
    partial void OnIsLockedChanged(bool value) => OnPropertyChanged(nameof(CanCloseTab));

    partial void OnIsAddressEditingChanged(bool value)
    {
        if (value)
            _addressEditCount++;
    }

    /// <summary>
    /// The address edit open now (null: none), a number every new edit changes. A command that checks a path before it
    /// opens it (a tree row, a favorite, Enter in the address box) reads it first: its open ends only that edit (see
    /// <see cref="NavigateAsync(string, int?)"/> and <see cref="EndAddressEdit"/>), never one begun while it ran.
    /// </summary>
    public int? OpenAddressEdit => IsAddressEditing ? _addressEditCount : null;

    /// <summary>Ends the address edit <paramref name="edit"/> (an <see cref="OpenAddressEdit"/> read earlier) if it is still the one open.</summary>
    public void EndAddressEdit(int? edit)
    {
        if (edit is null || OpenAddressEdit != edit)
            return;
        AddressInputText = CurrentPath;
        IsAddressEditing = false;
    }

    /// <summary>From this many items on, the quick filter waits for a pause in typing.</summary>
    public const int DeferQuickFilterFromItems = 3000;
    private DispatcherTimer? _quickFilterTimer;
    private bool _skipQuickFilterPass;

    partial void OnQuickFilterTextChanged(string value)
    {
        if (_skipQuickFilterPass)
            return;

        // Each pass re-lists the whole folder (about 0.15 s for 15,000 files), which made every keystroke lag in a big
        // folder. There the filter runs once typing pauses; clearing it is a single action and runs at once.
        if (_allItems.Count >= DeferQuickFilterFromItems && !string.IsNullOrEmpty(value) &&
            Application.Current?.Dispatcher is { } dispatcher && dispatcher.CheckAccess())
        {
            _quickFilterTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Input, (_, _) =>
            {
                _quickFilterTimer?.Stop();
                if (!_disposed)
                    ApplyFilterAndSort();
            }, dispatcher);
            _quickFilterTimer.Stop();
            _quickFilterTimer.Start();
            return;
        }

        ApplyFilterAndSort();
    }

    /// <summary>
    /// Another folder opened: a filter typed for the old one would hide most of the new one, so it looked empty.
    /// Cleared without a pass of its own; the caller lists the new folder next.
    /// </summary>
    private void ClearQuickFilterForNewFolder()
    {
        _quickFilterTimer?.Stop();
        if (string.IsNullOrEmpty(QuickFilterText))
            return;

        _skipQuickFilterPass = true;
        try
        {
            QuickFilterText = string.Empty;
        }
        finally
        {
            _skipQuickFilterPass = false;
        }
    }

    partial void OnGroupByTypeChanged(bool value)
    {
        ApplyCollectionGrouping();
    }

    partial void OnViewModeChanged(BrowserViewMode oldValue, BrowserViewMode newValue)
    {
        // The folder is listed again only when the views need other icons (16 px vs 32 px). Details, List and Small
        // icons share theirs, as do Large icons and Thumbnails; re-reading a 5,000-file folder on every switch built
        // the new view twice.
        if (!IsSearchTab && !string.IsNullOrEmpty(CurrentPath) && UsesLargeIcons(oldValue) != UsesLargeIcons(newValue))
            _ = RefreshAsync(preserveSelection: true);
        else
            _onItemsLoaded?.Invoke(this);
    }

    public static bool UsesLargeIcons(BrowserViewMode mode) => mode is BrowserViewMode.LargeIcons or BrowserViewMode.Thumbnails;

    public void InitializeAsSearchTab(string queryLabel, string scopePath)
    {
        DetachWatcher();
        IsSearchTab = true;
        _showsSearchResults = true;
        Title = $"Search: {queryLabel}";
        CurrentPath = scopePath;
        AddressInputText = $"search://{queryLabel}";
        Breadcrumbs.Clear();
        Breadcrumbs.Add(new BreadcrumbSegment { Label = $"Search: {queryLabel}", FullPath = scopePath, IsLast = true });

        _allItems.Clear();
        DisplayedItems.Clear();
        UpdateSelection([]); // the list does not clear the tab's selection when rows leave it
        TotalItemCount = 0;
        DisplayedItemCount = 0;
        OnPropertyChanged(nameof(ItemCountSummary));
        UpdateNavigationCapabilities();
        RaiseFolderNavigated(false);
    }

    /// <summary>The search filling this tab, while it runs.</summary>
    public SearchSession? ActiveSearch { get; private set; }

    internal void AttachSearch(SearchSession session)
    {
        AbandonSearch();
        ActiveSearch = session;
        IsSearching = true;
    }

    internal void DetachSearch(SearchSession session)
    {
        if (!ReferenceEquals(ActiveSearch, session))
            return;
        ActiveSearch = null;
        IsSearching = false;
    }

    /// <summary>Stops the search filling this tab; what it found so far stays.</summary>
    [RelayCommand(CanExecute = nameof(IsSearching))]
    public void StopSearch() => ActiveSearch?.Stop();

    /// <summary>The tab closes or opens a folder: stop its search and show nothing more from it.</summary>
    private void AbandonSearch()
    {
        if (ActiveSearch is not { } session)
            return;
        ActiveSearch = null;
        IsSearching = false;
        session.Stop();
    }

    /// <summary>
    /// Adds a batch of search matches. Only the new matches are filtered and added; rows go in one by one (a single
    /// reset would rebuild the list and drop the focused row while someone works in it).
    /// </summary>
    public void AppendSearchResults(IReadOnlyList<FileEntryItem> batch)
    {
        if (batch.Count == 0)
            return;

        _allItems.AddRange(batch);
        TotalItemCount = _allItems.Count;

        string filter = QuickFilterText.Trim();
        foreach (var item in batch)
        {
            if (string.IsNullOrEmpty(filter) ||
                item.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                item.FullPath.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                DisplayedItems.Add(item);
            }
        }

        DisplayedItemCount = DisplayedItems.Count;
        OnPropertyChanged(nameof(ItemCountSummary));
    }

    public Task<bool> NavigateAsync(string targetPath, bool recordHistory = true, string? selectPathAfterLoad = null) =>
        NavigateAsync(targetPath, recordHistory, selectPathAfterLoad is null ? null : [selectPathAfterLoad]);

    /// <param name="selectPathsAfterLoad">Items to select once the folder is listed; the first one becomes <see cref="SelectedItem"/>.</param>
    public Task<bool> NavigateAsync(string targetPath, bool recordHistory, IReadOnlyList<string>? selectPathsAfterLoad) =>
        LoadFolderAsync(targetPath, recordHistory, selectPathsAfterLoad, keepSelectionAtLanding: false);

    /// <summary>
    /// An open the user asked for before a check of the path (a tree row, a favorite, a typed path): when it lands it
    /// ends only the address edit that was open when it was asked for (<paramref name="addressEditAtRequest"/>, the
    /// <see cref="OpenAddressEdit"/> read then), not one begun during the check or the listing.
    /// </summary>
    public Task<bool> NavigateAsync(string targetPath, int? addressEditAtRequest) =>
        LoadFolderAsync(targetPath, recordHistory: true, null, keepSelectionAtLanding: false,
            continuedOpen: new AddressEditRule(Keep: false, addressEditAtRequest));

    /// <param name="keepSelectionAtLanding">
    /// A reload of the folder on screen: select what is selected when the listing is in (clicks made while it was
    /// listed count), instead of <paramref name="selectPathsAfterLoad"/>.
    /// </param>
    /// <param name="keepAddressEdit">Not the user's open (a folder following its move): an address being typed stays.</param>
    /// <param name="continuedOpen">
    /// This load carries on an open that a folder move sent elsewhere (<see cref="FollowMovedFolderAsync"/>), or one asked
    /// for before a check of its path (<see cref="NavigateAsync(string, int?)"/>): the address edit is treated as that open
    /// would have treated it, not by what is open now.
    /// </param>
    private async Task<bool> LoadFolderAsync(
        string targetPath, bool recordHistory, IReadOnlyList<string>? selectPathsAfterLoad, bool keepSelectionAtLanding,
        bool keepAddressEdit = false, AddressEditRule? continuedOpen = null)
    {
        // A closed tab is never listed or watched again: a copy of the tab list taken before an await (F5, a rename,
        // a command that captured its tab) may still hold it, and a load would re-create its folder watcher.
        if (_disposed)
            return false;

        string normalized = PathValidator.NormalizePath(targetPath);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            SettleHistoryStep(openedFolder: null);
            return false;
        }

        AbandonSearch();
        IsSearchTab = false;
        string? previousPath = string.IsNullOrEmpty(CurrentPath) ? null : CurrentPath;
        bool isSamePath = previousPath is not null && PathValidator.PathsEqual(previousPath, normalized);
        // A search tab is at its scope folder, but its results are not that folder: listing it there (the tree's row, the
        // breadcrumb, the address bar, or a reload that replaces that open before it lands) opens a folder. The quick
        // filter is cleared, no selection is carried over, and FolderNavigated (top left) and the directory change are
        // raised. The message, put-off reload and address edit still go by the path.
        bool replacesTheList = !isSamePath || _showsSearchResults;

        var cts = CancellationHelper.Replace(ref _loadCts);

        IsLoading = true;
        // The reload a failed open put off (the folder on screen changed while it ran) keeps that open's message, which
        // would otherwise vanish ~0.35 s after it appeared; every other load clears the message, as before.
        bool keepError = isSamePath && _keepErrorThroughReload;
        _keepErrorThroughReload = false;
        if (keepError)
        {
            // This load lists the folder after every change seen so far, so it is that reload even when something else
            // started it first (a network folder's poll): drop the scheduled one, which would clear the message next.
            lock (_watchSync)
            {
                CancellationHelper.SafeCancel(_refreshDebounceCts);
                _refreshDebounceCts = null;
            }
        }
        else
        {
            ErrorMessage = null;
        }
        _loadingPath = normalized;
        _loadingRecordsHistory = recordHistory;
        _loadingSelectPaths = selectPathsAfterLoad;
        var addressEdit = continuedOpen ?? new AddressEditRule(keepAddressEdit, IsAddressEditing ? _addressEditCount : null);
        _loadingAddressEdit = addressEdit;
        // This load lists the folder after every change seen so far; only changes from here on need another pass.
        _refreshAfterLoad = false;
        if (isSamePath)
            _reloadIfOpenFails = false;

        try
        {
            bool useLargeIcons = UsesLargeIcons(ViewMode);
            DirectoryLoadResult result = await _browserService.LoadDirectoryAsync(
                normalized,
                _settingsService.Current.ShowHiddenFiles,
                _settingsService.Current.ShowSystemFiles,
                useLargeIcons,
                cts.Token);

            if (cts.IsCancellationRequested)
                return false;

            if (!result.Success)
            {
                ErrorMessage = result.ErrorMessage;
                if (string.IsNullOrEmpty(CurrentPath))
                {
                    // First load of this tab (a restored session): keep the tab on its folder instead of losing it.
                    CurrentPath = normalized;
                    AddressInputText = normalized;
                    UpdateTitleAndBreadcrumbs(normalized);
                    UpdateNavigationCapabilities();
                }

                if (PathValidator.PathsEqual(CurrentPath, normalized))
                {
                    IsUnavailable = true;
                }
                else
                {
                    if (_reloadIfOpenFails)
                        _refreshAfterLoad = true; // the tab stays on a folder that changed while this one was being opened
                    _keepErrorThroughReload = _refreshAfterLoad; // that reload (scheduled below) must not wipe this message
                }
                SettleHistoryStep(openedFolder: null); // Back/Forward stays where it was, so the step can be tried again
                return false;
            }

            // Read now, on the UI thread, when the listing is in, not when the reload started: clicks made while a slow
            // folder was listed are what the user wants kept. Read before IsUnavailable and _sessionSelectPath are reset
            // below (CurrentSelectionPaths falls back to an unavailable restored tab's saved selection) and before
            // ApplyFilterAndSort replaces the rows. Nothing awaits between here and there. The items asked for are read
            // from _loadingSelectPaths (this load's, as it was not cancelled): a folder move meanwhile renamed them.
            IReadOnlyList<string>? toSelect = keepSelectionAtLanding && !replacesTheList ? CurrentSelectionPaths() : _loadingSelectPaths;

            // The folder the tab leaves is the one on screen now: a move of it while this load ran gave it a new name
            // (FollowMovedFolderAsync), and Back must lead there, not to the old name.
            string? leaving = string.IsNullOrEmpty(CurrentPath) ? null : CurrentPath;
            SettleHistoryStep(openedFolder: recordHistory ? null : result.NormalizedPath);
            if (recordHistory && leaving is not null && !isSamePath && !PathValidator.PathsEqual(leaving, result.NormalizedPath))
            {
                _backHistory.Push(leaving);
                _forwardHistory.Clear();
            }

            CurrentPath = result.NormalizedPath;
            _reloadIfOpenFails = false;
            // Opening another folder ends an address edit that was open when the open began (Enter, Back while typing).
            // A reload of the folder on screen, a folder following its move, or an open that began before the edit
            // leaves the typing alone; a box nobody has typed in yet shows the folder now open. Enter on the folder on
            // screen is closed by MainViewModel.NavigateToPathAsync.
            if (!IsAddressEditing || (!isSamePath && !addressEdit.Keep && addressEdit.EditAtStart == _addressEditCount))
            {
                AddressInputText = result.NormalizedPath;
                IsAddressEditing = false;
            }
            else if (!isSamePath && string.Equals(AddressInputText, leaving, StringComparison.OrdinalIgnoreCase))
            {
                AddressInputText = result.NormalizedPath;
            }
            IsUnavailable = false;
            _sessionPath = null;
            _sessionSelectPath = null;

            UpdateNavigationCapabilities();
            UpdateTitleAndBreadcrumbs(result.NormalizedPath);

            _allItems = result.Items.ToList();
            _showsSearchResults = false;
            TotalItemCount = _allItems.Count;
            if (replacesTheList)
                ClearQuickFilterForNewFolder();

            ApplyFilterAndSort(toSelect);
            ApplyCollectionGrouping();
            _loadedFolderStamp = result.FolderStampUtc;
            EnsureWatcher(result.NormalizedPath);

            _settingsService.RecordRecentFolder(result.NormalizedPath);
            _onItemsLoaded?.Invoke(this);

            if (replacesTheList)
            {
                _onDirectoryChanged?.Invoke(this, leaving, result.NormalizedPath);
                RaiseFolderNavigated(selectPathsAfterLoad is { Count: > 0 });
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            if (CancellationHelper.Release(ref _loadCts, cts))
            {
                IsLoading = false;
                _loadingPath = null;
                _loadingSelectPaths = null;
                if (_refreshAfterLoad && !_disposed)
                {
                    // Something changed while this load was listing the folder, so the list may already be stale.
                    _refreshAfterLoad = false;
                    ScheduleDebouncedRefresh();
                }
            }
        }
    }

    /// <param name="preserveSelection">Keep the selection as it is when the listing lands (reloads replace the item instances).</param>
    /// <param name="explicitSelectPath">Select this item instead, e.g. a folder just created.</param>
    /// <param name="explicitSelectPaths">Select these items instead, e.g. the files a copy just made.</param>
    public async Task RefreshAsync(
        bool preserveSelection = true,
        string? explicitSelectPath = null,
        IReadOnlyList<string>? explicitSelectPaths = null)
    {
        if (IsSearchTab || string.IsNullOrWhiteSpace(CurrentPath))
            return;
        // The tab is on its way to another folder: reloading this one would cancel that and bring the tab back here
        // (a copy into this folder finishing just as the user opens another one). Reload once that load ends instead:
        // the folder it opened, with settings changed meanwhile, or this one again if it could not open.
        if (IsOpeningAnotherFolder)
        {
            _refreshAfterLoad = true;
            _reloadIfOpenFails = true;
            return;
        }

        IReadOnlyList<string>? explicitPaths =
            explicitSelectPaths is { Count: > 0 } ? explicitSelectPaths
            : explicitSelectPath is not null ? [explicitSelectPath]
            : null;
        // Explicit items (a new folder, the files a copy made, a renamed item) win; otherwise what is selected when the
        // listing lands is kept, not what was selected when the reload started.
        await LoadFolderAsync(CurrentPath, recordHistory: false, explicitPaths,
            keepSelectionAtLanding: explicitPaths is null && preserveSelection);
    }

    /// <summary>The tab is on its way to a folder other than the one on screen (a reload of that folder does not count).</summary>
    public bool IsOpeningAnotherFolder =>
        IsLoading && _loadingPath is not null && !PathValidator.PathsEqual(_loadingPath, CurrentPath);

    /// <summary>The tab is listing <paramref name="path"/> right now (an open of it or a reload).</summary>
    public bool IsOpening(string? path) =>
        IsLoading && _loadingPath is not null && PathValidator.PathsEqual(_loadingPath, path);

    /// <summary>
    /// The folder <paramref name="oldPath"/> was renamed or moved to <paramref name="newPath"/>. A tab showing it, or a
    /// folder inside it, goes to the new place, and an open heading into it goes on there. While the tab opens a
    /// folder elsewhere, the folder on screen only takes its new name (as <see cref="RefreshAsync"/> puts its reload
    /// off): that open goes on, and if it fails, the folder is reloaded at its new place keeping the open's message
    /// once. An address being typed stays. Back/Forward entries are not renamed (as before).
    /// </summary>
    public Task FollowMovedFolderAsync(string oldPath, string newPath) => FollowMovedFoldersAsync([(oldPath, newPath)]);

    /// <summary>
    /// <see cref="FollowMovedFolderAsync"/> for folders renamed all at once (a batch rename and its undo). Every path the
    /// tab holds is moved once, by the closest moved folder at or above it, and the tab decides once. Following the
    /// pairs one by one moved the open that the first pair started again with the next pair, so a batch that shifts
    /// names along (01 to 02, 02 to 03) or swaps two sent a tab in 01 on to 03, another shot's folder. Moves that come
    /// one after another (two calls) do chain: the second one moves the folder the first one went to.
    /// </summary>
    public Task FollowMovedFoldersAsync(IReadOnlyCollection<(string From, string To)> moves)
    {
        if (_disposed || IsSearchTab || moves.Count == 0)
            return Task.CompletedTask;

        string? shown = PathValidator.MovedPath(CurrentPath, moves);
        if (!IsOpeningAnotherFolder)
        {
            return shown is null
                ? Task.CompletedTask
                : LoadFolderAsync(shown, recordHistory: false, null, keepSelectionAtLanding: false, keepAddressEdit: true);
        }

        if (shown is not null)
        {
            // The list stays as it is until the open ends; only the name of the folder on screen changes.
            DetachWatcher(); // it watched the old place
            if (!IsAddressEditing || string.Equals(AddressInputText, CurrentPath, StringComparison.OrdinalIgnoreCase))
                AddressInputText = shown;
            CurrentPath = shown;
            UpdateTitleAndBreadcrumbs(shown);
            UpdateNavigationCapabilities();
            _reloadIfOpenFails = true; // a failed open reloads it there (and keeps the open's message once)
        }

        // The items the open selects when it lands go by their new names (Up from the folder that was renamed selects
        // it), whether or not the open itself is sent on.
        _loadingSelectPaths = _loadingSelectPaths?.Select(p => PathValidator.MovedPath(p, moves) ?? p).ToList();

        if (PathValidator.MovedPath(_loadingPath, moves) is { } opening)
        {
            // The open was heading into the moved folder, which is gone from there: it goes on to the new place, and
            // treats an address being typed as the open did (one that began before the edit leaves it alone).
            if (PathValidator.MovedPath(_historyStepTarget, moves) is { } stepTarget)
                _historyStepTarget = stepTarget;
            return LoadFolderAsync(opening, _loadingRecordsHistory, _loadingSelectPaths, keepSelectionAtLanding: false,
                continuedOpen: _loadingAddressEdit);
        }

        return Task.CompletedTask;
    }

    /// <summary>The selected items' paths, the focused one (<see cref="SelectedItem"/>) first.</summary>
    private IReadOnlyList<string>? CurrentSelectionPaths()
    {
        if (SelectedItems.Count == 0)
            return SelectedItem is not null ? [SelectedItem.FullPath]
                : IsUnavailable && _sessionSelectPath is not null ? [_sessionSelectPath]
                : null;

        var paths = new List<string>(SelectedItems.Count);
        if (SelectedItem is not null)
            paths.Add(SelectedItem.FullPath);
        foreach (var item in SelectedItems)
        {
            if (!ReferenceEquals(item, SelectedItem))
                paths.Add(item.FullPath);
        }
        return paths;
    }

    public Task GoBackAsync() => StepHistoryAsync(_backHistory, _forwardHistory);

    public Task GoForwardAsync() => StepHistoryAsync(_forwardHistory, _backHistory);

    private async Task StepHistoryAsync(Stack<string> stepFrom, Stack<string> stepTo)
    {
        if (stepFrom.Count == 0)
            return;

        // A step taken while another is still loading starts from that step's folder, not the one on screen.
        _historyBeforeStep ??= (_backHistory.ToArray(), _forwardHistory.ToArray());
        string? here = _historyStepTarget ?? (string.IsNullOrEmpty(CurrentPath) ? null : CurrentPath);
        string target = stepFrom.Pop();
        if (here is not null)
            stepTo.Push(here);
        _historyStepTarget = target;

        UpdateNavigationCapabilities();
        await NavigateAsync(target, recordHistory: false);
    }

    /// <summary>
    /// Called when a load finishes (not when a newer one replaced it). Keeps a pending Back/Forward step if its folder
    /// is what opened; otherwise (the load failed, or another folder was opened instead) the history goes back to how
    /// it was for the folder on screen.
    /// </summary>
    private void SettleHistoryStep(string? openedFolder)
    {
        if (_historyBeforeStep is not { } before)
            return;

        if (openedFolder is null || !PathValidator.PathsEqual(openedFolder, _historyStepTarget))
        {
            RestoreStack(_backHistory, before.Back);
            RestoreStack(_forwardHistory, before.Forward);
        }

        _historyBeforeStep = null;
        _historyStepTarget = null;
        UpdateNavigationCapabilities();
    }

    /// <param name="newestFirst">A stack's contents in enumeration order (what <c>ToArray</c> gives).</param>
    private static void RestoreStack(Stack<string> stack, string[] newestFirst)
    {
        stack.Clear();
        for (int i = newestFirst.Length - 1; i >= 0; i--)
            stack.Push(newestFirst[i]);
    }

    public async Task GoUpAsync()
    {
        string? parent = PathValidator.GetParentDirectoryPath(CurrentPath);
        if (!string.IsNullOrEmpty(parent))
        {
            await NavigateAsync(parent, recordHistory: true, selectPathAfterLoad: CurrentPath);
        }
    }

    public void ToggleSort(SortColumn column)
    {
        if (SortColumn == column)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortColumn = column;
            SortDescending = column is SortColumn.Size or SortColumn.Modified or SortColumn.Created;
        }

        ApplyFilterAndSort(CurrentSelectionPaths());
    }

    public void UpdateSelection(IReadOnlyList<FileEntryItem> items)
    {
        SelectedItems = items;
        SelectedCount = items.Count;
        SelectedItem = items.Count > 0 ? items[0] : null;

        long bytes = 0;
        foreach (var item in items)
        {
            if (!item.IsDirectory && item.SizeBytes.HasValue)
                bytes += item.SizeBytes.Value;
        }
        SelectedBytes = bytes;

        OnPropertyChanged(nameof(SelectionSummary));
    }

    /// <summary>
    /// Drops entries that were just deleted, without re-reading the folder. The file watcher still reconciles
    /// the folder afterwards; this only makes the rows disappear immediately.
    /// </summary>
    public void RemoveEntries(IReadOnlySet<string> fullPaths)
    {
        if (fullPaths.Count == 0)
            return;

        int removedCount = _allItems.RemoveAll(i => fullPaths.Contains(i.FullPath));
        if (removedCount == 0)
            return;

        TotalItemCount = _allItems.Count;

        // Removing most of a large list row by row is slower than rebuilding it.
        if (removedCount * 2 > DisplayedItems.Count)
        {
            ApplyFilterAndSort();
            return;
        }

        for (int i = DisplayedItems.Count - 1; i >= 0; i--)
        {
            if (fullPaths.Contains(DisplayedItems[i].FullPath))
                DisplayedItems.RemoveAt(i);
        }

        DisplayedItemCount = DisplayedItems.Count;
        OnPropertyChanged(nameof(ItemCountSummary));
        UpdateSelection(SelectedItems.Where(i => !fullPaths.Contains(i.FullPath)).ToList());
        _onItemsLoaded?.Invoke(this);
    }

    public void MarkCutItems(HashSet<string>? cutPaths)
    {
        foreach (var entry in _allItems)
        {
            entry.IsCutPending = cutPaths is not null && cutPaths.Contains(entry.FullPath);
        }
    }

    public void ClearComparisonHighlights()
    {
        foreach (var entry in _allItems)
        {
            entry.IsComparisonDifferent = false;
            entry.ComparisonBadge = null;
        }
    }

    public IReadOnlyList<FileEntryItem> GetAllLoadedItems() => _allItems;

    public TabSessionState ToSessionState()
    {
        bool loaded = !string.IsNullOrEmpty(CurrentPath);
        return new TabSessionState
        {
            Path = loaded ? CurrentPath : _sessionPath ?? string.Empty,
            CustomLabel = CustomLabel,
            IsPinned = IsPinned,
            IsLocked = IsLocked,
            LockedRootPath = LockedRootPath,
            ViewMode = ViewMode,
            SortColumn = SortColumn,
            SortDescending = SortDescending,
            GroupByType = GroupByType,
            // Until the restored folder has loaded (or while it is unavailable) keep the saved selection.
            SelectedPath = SelectedItem?.FullPath ?? (loaded && !IsUnavailable ? null : _sessionSelectPath),
            // Stacks enumerate newest first; saved oldest first so pushing them back in order rebuilds them.
            // While a Back/Forward step is loading, the history saved is the one for the folder on screen.
            BackHistory = SavedHistory(_historyBeforeStep?.Back ?? _backHistory.ToArray()),
            ForwardHistory = SavedHistory(_historyBeforeStep?.Forward ?? _forwardHistory.ToArray())
        };
    }

    private static List<string>? SavedHistory(string[] newestFirst) =>
        newestFirst.Length == 0 ? null : newestFirst.Take(MaxSavedHistoryEntries).Reverse().ToList();

    /// <summary>
    /// Sets up a tab from a saved session before its folder is loaded: title, address and breadcrumbs show the saved
    /// folder at once, and <see cref="ToSessionState"/> keeps returning it until the load finishes. Does no disk I/O,
    /// so a slow or offline network path cannot hold up startup. Call <see cref="LoadRestoredFolderAsync"/> next.
    /// </summary>
    public void PrepareForRestore(TabSessionState state)
    {
        ApplySessionMetadata(state);
        _sessionPath = PathValidator.NormalizePath(state.Path);
        _sessionSelectPath = state.SelectedPath;
        AddressInputText = _sessionPath;
        UpdateTitleAndBreadcrumbs(_sessionPath);
    }

    /// <summary>Loads the folder given to <see cref="PrepareForRestore"/>, reselecting the saved item.</summary>
    public Task<bool> LoadRestoredFolderAsync() =>
        string.IsNullOrEmpty(_sessionPath)
            ? Task.FromResult(false)
            : NavigateAsync(_sessionPath, recordHistory: false, selectPathAfterLoad: _sessionSelectPath);

    /// <summary>
    /// For an unavailable folder: finds the closest parent that exists, checked off the UI thread because an offline
    /// share can take many seconds to answer. Returns null (and explains why in <see cref="ErrorMessage"/>) when
    /// there is none, or when the tab moved to another folder meanwhile.
    /// </summary>
    public async Task<string?> FindNearestExistingFolderAsync()
    {
        string start = CurrentPath;
        if (string.IsNullOrEmpty(start))
            return null;

        bool showBusy = !IsLoading;
        if (showBusy)
            IsLoading = true;

        string? target;
        try
        {
            target = await Task.Run(() =>
            {
                for (string? candidate = PathValidator.GetParentDirectoryPath(start);
                     candidate is not null;
                     candidate = PathValidator.GetParentDirectoryPath(candidate))
                {
                    if (Directory.Exists(candidate))
                        return candidate;
                }

                return null;
            });
        }
        finally
        {
            if (showBusy && _loadCts is null)
                IsLoading = false;
        }

        if (_disposed || !PathValidator.PathsEqual(CurrentPath, start))
            return null; // the tab moved on meanwhile

        if (target is null)
            ErrorMessage = $"No folder above '{start}' is reachable right now. Try again when the drive or network share is back.";
        return target;
    }

    public void ApplySessionMetadata(TabSessionState state)
    {
        CustomLabel = state.CustomLabel;
        IsPinned = state.IsPinned;
        IsLocked = state.IsLocked;
        LockedRootPath = state.LockedRootPath;
        ViewMode = state.ViewMode;
        SortColumn = state.SortColumn;
        SortDescending = state.SortDescending;
        GroupByType = state.GroupByType;

        _historyBeforeStep = null;
        _historyStepTarget = null;
        _backHistory.Clear();
        foreach (string path in state.BackHistory ?? [])
        {
            if (!string.IsNullOrWhiteSpace(path))
                _backHistory.Push(path);
        }

        _forwardHistory.Clear();
        foreach (string path in state.ForwardHistory ?? [])
        {
            if (!string.IsNullOrWhiteSpace(path))
                _forwardHistory.Push(path);
        }

        UpdateNavigationCapabilities();
    }

    private void ApplyCollectionGrouping()
    {
        if (Application.Current?.Dispatcher is not { } dispatcher)
            return;

        void ApplyOnUi()
        {
            var view = CollectionViewSource.GetDefaultView(DisplayedItems);
            if (view is null)
                return;

            // Touching GroupDescriptions rebuilds the whole list (and loses its sideways scroll position), so only
            // when grouping really changes, not after every reload.
            if ((view.GroupDescriptions.Count > 0) == GroupByType)
                return;

            view.GroupDescriptions.Clear();
            if (GroupByType)
                view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FileEntryItem.GroupCategory)));
        }

        try
        {
            if (dispatcher.CheckAccess())
                ApplyOnUi();
            else
                dispatcher.Invoke(ApplyOnUi);
        }
        catch { }
    }

    /// <param name="pathsToSelect">Items to select afterwards (others are deselected); the first becomes <see cref="SelectedItem"/>.</param>
    private void ApplyFilterAndSort(IReadOnlyList<string>? pathsToSelect = null)
    {
        _quickFilterTimer?.Stop(); // this pass applies the current filter text too
        IEnumerable<FileEntryItem> query = _allItems;

        string filter = QuickFilterText.Trim();
        if (!string.IsNullOrEmpty(filter))
        {
            query = query.Where(item =>
                item.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                item.TypeDescription.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        var sorted = SortEntries(query, SortColumn, SortDescending);

        // One Reset for the whole list: adding rows one at a time cost seconds for a few thousand files.
        DisplayedItems.ReplaceAll(sorted);

        // Normalized once here instead of per row: item paths come from the file system already normalized.
        var matches = new List<(int Rank, FileEntryItem Item)>();
        if (pathsToSelect is { Count: > 0 })
        {
            var wanted = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pathsToSelect.Count; i++)
                wanted.TryAdd(PathValidator.NormalizePath(pathsToSelect[i]), i);

            foreach (var item in sorted)
            {
                if (wanted.TryGetValue(item.FullPath, out int rank))
                    matches.Add((rank, item));
            }
        }

        DisplayedItemCount = DisplayedItems.Count;
        OnPropertyChanged(nameof(ItemCountSummary));

        if (matches.Count > 0)
        {
            // The first requested path that exists becomes the focused item; the rest keep list order.
            var primary = matches.MinBy(m => m.Rank).Item;
            var selection = new List<FileEntryItem>(matches.Count) { primary };
            selection.AddRange(matches.Select(m => m.Item).Where(i => !ReferenceEquals(i, primary)));
            SelectedItem = primary;
            UpdateSelection(selection);
        }
        else
        {
            UpdateSelection([]);
        }
    }

    public static List<FileEntryItem> SortEntries(
        IEnumerable<FileEntryItem> source,
        SortColumn column,
        bool descending)
    {
        var list = source.ToList();
        list.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory)
                return a.IsDirectory ? -1 : 1;

            int cmp = column switch
            {
                SortColumn.Extension => string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase),
                SortColumn.Size => Nullable.Compare(a.SizeBytes, b.SizeBytes),
                SortColumn.Type => string.Compare(a.TypeDescription, b.TypeDescription, StringComparison.OrdinalIgnoreCase),
                SortColumn.Modified => DateTime.Compare(a.ModifiedTime, b.ModifiedTime),
                SortColumn.Created => DateTime.Compare(a.CreatedTime, b.CreatedTime),
                _ => NaturalFileNameCompare(a.Name, b.Name)
            };

            if (cmp == 0)
                cmp = NaturalFileNameCompare(a.Name, b.Name);

            return descending ? -cmp : cmp;
        });

        return list;
    }

    private static int NaturalFileNameCompare(string a, string b)
    {
        int ia = 0, ib = 0;
        while (ia < a.Length && ib < b.Length)
        {
            if (char.IsDigit(a[ia]) && char.IsDigit(b[ib]))
            {
                int startA = ia;
                while (ia < a.Length && char.IsDigit(a[ia])) ia++;
                int startB = ib;
                while (ib < b.Length && char.IsDigit(b[ib])) ib++;

                ReadOnlySpan<char> spanA = a.AsSpan(startA, ia - startA).TrimStart('0');
                ReadOnlySpan<char> spanB = b.AsSpan(startB, ib - startB).TrimStart('0');

                if (spanA.Length != spanB.Length)
                    return spanA.Length.CompareTo(spanB.Length);

                int digitCmp = spanA.CompareTo(spanB, StringComparison.Ordinal);
                if (digitCmp != 0)
                    return digitCmp;
            }
            else
            {
                // Keep underscore-prefixed project folders ahead of numbers and letters.
                if (a[ia] == '_' && b[ib] != '_')
                    return -1;
                if (b[ib] == '_' && a[ia] != '_')
                    return 1;

                int charCmp = char.ToUpperInvariant(a[ia]).CompareTo(char.ToUpperInvariant(b[ib]));
                if (charCmp != 0)
                    return charCmp;
                ia++;
                ib++;
            }
        }

        return a.Length.CompareTo(b.Length);
    }

    private void UpdateNavigationCapabilities()
    {
        CanGoBack = _backHistory.Count > 0;
        CanGoForward = _forwardHistory.Count > 0;
        CanGoUp = !IsSearchTab && PathValidator.GetParentDirectoryPath(CurrentPath) is not null;
    }

    private void UpdateTitleAndBreadcrumbs(string normalizedPath)
    {
        string folderName = Path.GetFileName(normalizedPath.TrimEnd(Path.DirectorySeparatorChar));
        Title = string.IsNullOrWhiteSpace(folderName) ? normalizedPath : folderName;

        Breadcrumbs.Clear();
        foreach (var seg in PathValidator.BuildBreadcrumbs(normalizedPath))
            Breadcrumbs.Add(seg);
    }

    // ── Folder watching ──
    // Created / deleted / renamed entries reload the list; a file that changes size (a copy finishing) is updated in place.
    // A watcher that reports an error is replaced. Network folders are also checked every few seconds, because a share
    // can stop sending change notices without an error, or never send them for changes made on the server itself.

    /// <summary>
    /// Watches <paramref name="directoryPath"/>. A watcher already on that folder is kept, so reloading the same folder
    /// never leaves a moment in which changes go unseen.
    /// </summary>
    private void EnsureWatcher(string directoryPath)
    {
        bool samePath = _watcherPath is not null && PathValidator.PathsEqual(_watcherPath, directoryPath);
        bool network = IsNetworkPath(directoryPath);
        if (samePath && (_watcher is not null || (network && _watchCts is not null)))
            return; // already watching (a network folder may still be setting up its watcher, and is polled anyway)

        DetachWatcher();
        _watcherPath = directoryPath;
        _watchCts = new CancellationTokenSource();

        if (network)
        {
            // Creating the watcher opens the share again. If it stopped answering since the listing, that would hang
            // the UI thread, so it is created on a worker thread; the folder is polled meanwhile and afterwards.
            _ = StartNetworkWatcherAsync(directoryPath, _watchCts.Token);
            return;
        }

        _watcher = TryCreateWatcher(directoryPath);

        // Watcher-driven reloads run on the UI dispatcher; without one (unit tests) there is nothing to check for.
        if (Application.Current is null)
            return;

        // The first check runs at once and catches changes made between listing the folder and the watcher starting.
        bool keepChecking = _watcher is null || IsNetworkPath(directoryPath);
        _ = CheckFolderStampAsync(directoryPath, keepChecking, _watchCts.Token);
    }

    /// <summary>
    /// Stops watching the folder, so it can be renamed or moved (Windows refuses while a watcher has it open).
    /// The next load or refresh watches again.
    /// </summary>
    public void ReleaseWatcher() => DetachWatcher();

    private async Task StartNetworkWatcherAsync(string directoryPath, CancellationToken token)
    {
        if (Application.Current is not null)
            _ = CheckFolderStampAsync(directoryPath, keepChecking: true, token);

        FileSystemWatcher? watcher = await Task.Run(() => TryCreateWatcher(directoryPath));
        if (token.IsCancellationRequested || _disposed)
        {
            DisposeWatcher(watcher);
            return;
        }

        _watcher = watcher;
    }

    private FileSystemWatcher? TryCreateWatcher(string directoryPath)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(directoryPath)
            {
                IncludeSubdirectories = false,
                // The default 8 KB overflows when many files land at once; 64 KB is the most a network share accepts.
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite
            };

            watcher.Created += OnFileSystemChanged;
            watcher.Deleted += OnFileSystemChanged;
            watcher.Renamed += OnFileSystemRenamed;
            watcher.Changed += OnFileContentChanged;
            watcher.Error += OnWatcherError;
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            DisposeWatcher(watcher);
            return null;
        }
    }

    private void OnFileSystemRenamed(object sender, RenamedEventArgs e) => ScheduleDebouncedRefresh();
    private void OnFileSystemChanged(object sender, FileSystemEventArgs e) => ScheduleDebouncedRefresh();

    /// <summary>
    /// Reloads the list shortly after a burst of changes. While changes keep coming (a long copy) the reload is not
    /// postponed for more than <see cref="RefreshMaxDelayMs"/>, so files show up as they arrive.
    /// </summary>
    private void ScheduleDebouncedRefresh()
    {
        if (_disposed || IsSearchTab)
            return;

        // FileSystemWatcher raises events on thread-pool threads, so several calls can race here.
        CancellationTokenSource cts;
        lock (_watchSync)
        {
            long now = Environment.TickCount64;
            if (_refreshDebounceCts is null)
                _refreshBurstStartedAt = now;
            else if (now - _refreshBurstStartedAt >= RefreshMaxDelayMs)
                return; // a reload is already due; let it run instead of pushing it back again

            CancellationHelper.SafeCancel(_refreshDebounceCts);
            cts = new CancellationTokenSource();
            _refreshDebounceCts = cts;
        }

        _ = RunDebouncedRefreshAsync(cts);
    }

    private async Task RunDebouncedRefreshAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(_refreshDebounce, cts.Token).ConfigureAwait(false);
            lock (_watchSync)
            {
                if (!ReferenceEquals(_refreshDebounceCts, cts))
                    return;
                _refreshDebounceCts = null; // the next change starts a new burst
            }

            Application.Current?.Dispatcher.InvokeAsync(RequestRefresh);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            // Superseded sources are only cancelled by the code above, never disposed there.
            cts.Dispose();
        }
    }

    /// <summary>Reloads the list now, or right after the load in progress when one is running. UI thread only.</summary>
    private void RequestRefresh()
    {
        if (_disposed || IsSearchTab || string.IsNullOrEmpty(CurrentPath))
            return;

        if (IsLoading)
        {
            // The running load may have listed the folder before this change; never drop it. A change in the folder
            // being left matters only if the other folder does not open and the tab stays here.
            if (_watcherPath is null || _loadingPath is null || PathValidator.PathsEqual(_watcherPath, _loadingPath))
                _refreshAfterLoad = true;
            else
                _reloadIfOpenFails = true;
            return;
        }

        _ = RefreshAsync(preserveSelection: true);
    }

    private void OnFileContentChanged(object sender, FileSystemEventArgs e)
    {
        if (_disposed || IsSearchTab)
            return;

        lock (_watchSync)
        {
            _changedFiles.Add(e.FullPath);
            if (_fileUpdateScheduled)
                return;
            _fileUpdateScheduled = true;
        }

        _ = UpdateChangedFilesAsync((FileSystemWatcher)sender);
    }

    /// <summary>
    /// Refreshes size and modified time of files that changed, at most once per <see cref="FileUpdateDelay"/>,
    /// without reloading the folder. A file that keeps growing is therefore updated about once a second.
    /// </summary>
    private async Task UpdateChangedFilesAsync(FileSystemWatcher source)
    {
        await Task.Delay(FileUpdateDelay).ConfigureAwait(false);

        string[] paths;
        lock (_watchSync)
        {
            paths = [.. _changedFiles];
            _changedFiles.Clear();
            _fileUpdateScheduled = false;
        }

        if (paths.Length == 0 || _disposed)
            return;

        var updates = new List<(string Path, long Size, DateTime Modified)>(paths.Length);
        foreach (string path in paths)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists) // folders and files deleted since are skipped
                    updates.Add((path, info.Length, info.LastWriteTime));
            }
            catch
            {
            }
        }

        if (updates.Count > 0)
            Application.Current?.Dispatcher.InvokeAsync(() => ApplyFileUpdates(updates, source));
    }

    private void ApplyFileUpdates(List<(string Path, long Size, DateTime Modified)> updates, FileSystemWatcher source)
    {
        if (_disposed || !ReferenceEquals(source, _watcher))
            return; // the tab moved to another folder (or the watcher was replaced and the list reloaded)

        var byPath = new Dictionary<string, FileEntryItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _allItems)
        {
            if (!item.IsDirectory)
                byPath.TryAdd(item.FullPath, item);
        }

        bool selectionChanged = false;
        foreach (var (path, size, modified) in updates)
        {
            if (!byPath.TryGetValue(path, out var item))
                continue; // not listed yet; the reload for its creation brings it in

            item.SizeBytes = size;
            item.FormattedSize = FileSizeFormatter.FormatBytes(size);
            item.ModifiedTime = modified;
            selectionChanged |= SelectedItems.Contains(item);
        }

        if (selectionChanged)
            UpdateSelection(SelectedItems);
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        if (_disposed)
            return;

        // Buffer overflow or a dropped network connection: changes were lost and the watcher may report nothing more.
        var broken = (FileSystemWatcher)sender;
        Application.Current?.Dispatcher.InvokeAsync(() => RecoverWatcher(broken));
    }

    private void RecoverWatcher(FileSystemWatcher broken)
    {
        if (_disposed || !ReferenceEquals(_watcher, broken) || _watcherPath is null || _watchCts is null)
            return;

        DisposeWatcher(broken);
        _watcher = null;
        _ = RestartWatcherAsync(_watcherPath, _watchCts.Token);
    }

    private async Task RestartWatcherAsync(string directoryPath, CancellationToken token)
    {
        TimeSpan delay = TimeSpan.FromMilliseconds(500);
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delay, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // Creating a watcher touches the share, which can hang while the network is down; keep it off the UI thread.
            FileSystemWatcher? watcher = await Task.Run(() => TryCreateWatcher(directoryPath));
            if (token.IsCancellationRequested || _disposed)
            {
                DisposeWatcher(watcher);
                return;
            }

            if (watcher is not null)
            {
                _watcher = watcher;
                RequestRefresh(); // pick up whatever changed while no watcher was running
                return;
            }

            delay = WatcherRetryDelay;
        }
    }

    /// <summary>
    /// Compares the folder's last-write time with the one read when the list was loaded and reloads when it moved.
    /// Runs once, or every <see cref="NetworkCheckInterval"/> when <paramref name="keepChecking"/> is set.
    /// </summary>
    private async Task CheckFolderStampAsync(string directoryPath, bool keepChecking, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            DateTime? stamp = await Task.Run(() => TryGetFolderStamp(directoryPath));
            if (token.IsCancellationRequested || _disposed)
                return;

            if (stamp is not null && !IsLoading)
            {
                if (_loadedFolderStamp is null)
                    _loadedFolderStamp = stamp;
                else if (stamp != _loadedFolderStamp)
                    RequestRefresh();
            }

            if (!keepChecking)
                return;

            try
            {
                await Task.Delay(NetworkCheckInterval, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static DateTime? TryGetFolderStamp(string directoryPath)
    {
        try
        {
            var info = new DirectoryInfo(directoryPath);
            return info.Exists ? info.LastWriteTimeUtc : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsNetworkPath(string path) => NetworkPaths.IsNetwork(path);

    private void DetachWatcher()
    {
        CancellationHelper.CancelAndClear(ref _watchCts);
        lock (_watchSync)
        {
            CancellationHelper.SafeCancel(_refreshDebounceCts);
            _refreshDebounceCts = null;
            _changedFiles.Clear();
        }

        DisposeWatcher(_watcher);
        _watcher = null;
        _watcherPath = null;
    }

    private void DisposeWatcher(FileSystemWatcher? watcher)
    {
        if (watcher is null)
            return;

        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Created -= OnFileSystemChanged;
            watcher.Deleted -= OnFileSystemChanged;
            watcher.Renamed -= OnFileSystemRenamed;
            watcher.Changed -= OnFileContentChanged;
            watcher.Error -= OnWatcherError;
            watcher.Dispose();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        AbandonSearch();
        _quickFilterTimer?.Stop();
        DetachWatcher();
        CancellationHelper.CancelAndClear(ref _loadCts);
    }
}
