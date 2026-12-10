using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrbitFileManager.Models;
using OrbitFileManager.Services;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Preview;
using OrbitFileManager.Services.Productivity;
using OrbitFileManager.Services.Search;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Services.Thumbnails;
using OrbitFileManager.Services.Updates;
using OrbitFileManager.Utilities;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace OrbitFileManager.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly AppPathsService _pathsService;
    private readonly SettingsService _settingsService;
    private readonly ShortcutService _shortcutService;
    private readonly FavoritesService _favoritesService;
    private readonly SessionService _sessionService;
    private readonly MetadataStoreService _metadataService;
    private readonly FileBrowserService _browserService;
    private readonly ShellIntegrationService _shellService;
    private readonly FileOperationService _fileOperationService;
    private readonly FileOperationQueue _operationQueue;
    private readonly BatchRenameService _batchRenameService;
    private readonly FileSearchService _searchService;
    private readonly ThumbnailService _thumbnailService;
    private readonly PreviewService _previewService;
    private readonly ChecksumService _checksumService;
    private readonly DuplicateFinderService _duplicateFinderService;
    private readonly FolderSizeAnalyzerService _folderSizeAnalyzerService;
    private readonly UpdateService _updateService;
    private readonly IUserDialogService _dialogService;
    private readonly IThemeService _themeService;
    private readonly StructuredLogger _logger;

    private HashSet<string>? _activeCutPaths;
    private readonly List<FileOperationJob> _cutPastesRunning = []; // UI thread only
    private CancellationTokenSource? _previewCts;
    private long _lastPreviewRequest;
    // The file CurrentPreview shows or is loading: the same, unchanged file selected again (a reload lists it as a new
    // item) keeps its preview and zoom. Cleared where a file may have changed without its size or date changing.
    private (string Path, long? Size, DateTime Modified)? _previewKey;
    private bool _previewQueued;

    /// <summary>When the selection moves again within <see cref="PreviewMovingWindow"/>, the preview waits this long for
    /// it to settle, so holding an arrow key through a folder of photos decodes the one it stops on, not each one.</summary>
    private static readonly TimeSpan PreviewSettleDelay = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan PreviewMovingWindow = TimeSpan.FromMilliseconds(250);
    private CancellationTokenSource? _operationCts;

    /// <summary>Searches running now, one per search tab (UI thread only).</summary>
    private readonly List<SearchSession> _searches = [];
    private readonly IUiDispatcher _ui = WpfUiDispatcher.ForCurrentApp();
    /// <summary>One thumbnail job per tab on screen (hidden and closed tabs stop).</summary>
    private readonly ThumbnailsOnScreen _thumbnails;
    private BrowserTabViewModel? _subscribedActiveTab;
    private bool _isSyncingNavigation;
    private bool _disposed;
    private int _driveSummaryVersion;

    // Session autosave: started once the saved tabs are restored; see StartSessionAutoSave.
    private SessionAutoSaver? _sessionAutoSaver;
    private readonly HashSet<BrowserTabViewModel> _sessionWatchedTabs = [];

    /// <summary>Main-window properties that are part of the saved session.</summary>
    private static readonly HashSet<string> SessionLayoutProperties =
    [
        nameof(IsDualPane), nameof(SplitOrientation), nameof(VerticalSplitRatio), nameof(HorizontalSplitRatio),
        nameof(ActivePane), nameof(IsSyncNavigationEnabled)
    ];

    /// <summary>Tab properties that are part of the saved session (selection and history are caught by the timer).</summary>
    private static readonly HashSet<string> SessionTabProperties =
    [
        nameof(BrowserTabViewModel.CurrentPath), nameof(BrowserTabViewModel.CustomLabel), nameof(BrowserTabViewModel.IsPinned),
        nameof(BrowserTabViewModel.IsLocked), nameof(BrowserTabViewModel.LockedRootPath), nameof(BrowserTabViewModel.ViewMode),
        nameof(BrowserTabViewModel.SortColumn), nameof(BrowserTabViewModel.SortDescending), nameof(BrowserTabViewModel.GroupByType),
        nameof(BrowserTabViewModel.IsSearchTab)
    ];

    public BrowserPaneViewModel LeftPane { get; }
    public BrowserPaneViewModel RightPane { get; }

    public ObservableCollection<FavoriteItem> QuickAccessItems { get; } = [];
    public ObservableCollection<FavoriteItem> FavoriteItems { get; } = [];
    public ObservableCollection<DriveEntryItem> Drives { get; } = [];
    public ObservableCollection<FolderTreeNodeViewModel> FolderTreeRoots { get; } = [];
    public ObservableCollection<string> RecentFolders { get; } = [];
    public ObservableCollection<WorkspacePreset> SavedWorkspaces { get; } = [];

    [ObservableProperty]
    private BrowserPaneViewModel _activePane;

    [ObservableProperty]
    private bool _isDualPane;

    [ObservableProperty]
    private SplitOrientationMode _splitOrientation = SplitOrientationMode.Vertical;

    /// <summary>Share of the dual-pane area given to the left pane in a side-by-side split.</summary>
    [ObservableProperty]
    private double _verticalSplitRatio = 0.5;

    /// <summary>Share of the dual-pane area given to the top pane in a top-and-bottom split.</summary>
    [ObservableProperty]
    private double _horizontalSplitRatio = 0.5;

    [ObservableProperty]
    private bool _isSyncNavigationEnabled;

    /// <summary>Compare mode keeps differences highlighted, re-checking whenever either pane loads a folder.</summary>
    [ObservableProperty]
    private bool _isComparingPanes;

    [ObservableProperty]
    private FilePreviewData _currentPreview = new() { Kind = PreviewKind.None };

    /// <summary>The preview pane's note box, tied to the item its text was typed for.</summary>
    public ItemNoteEditor NoteBox { get; }

    [ObservableProperty]
    private double _imageZoom = 1.0;

    [ObservableProperty]
    private bool _isFitToPanel = true;

    [ObservableProperty]
    private bool _showSidebar = true;

    [ObservableProperty]
    private bool _miniTreeMode;

    [ObservableProperty]
    private bool _showPreviewPanel = true;

    [ObservableProperty]
    private bool _showOperationQueuePanel;

    /// <summary>The queue panel lists every job; otherwise it shows one bar (<see cref="FileOperationQueue.CurrentJob"/>).</summary>
    [ObservableProperty]
    private bool _showAllQueueJobs;

    [ObservableProperty]
    private bool _canUndoBatchRename;

    public FileOperationQueue OperationQueue => _operationQueue;

    [ObservableProperty]
    private bool _showHiddenFiles;

    [ObservableProperty]
    private bool _showExtensionColumn = true;

    [ObservableProperty]
    private bool _showSizeColumn = true;

    [ObservableProperty]
    private bool _showTypeColumn = true;

    [ObservableProperty]
    private bool _showModifiedColumn = true;

    [ObservableProperty]
    private bool _showCreatedColumn = true;

    [ObservableProperty]
    private bool _showAttributesColumn = true;

    /// <summary>Details columns are squeezed into the pane width: no sideways scrollbar (see BrowserPaneControl).</summary>
    [ObservableProperty]
    private bool _fitDetailsColumns;

    [ObservableProperty]
    private bool _showToolbarTextLabels = true;

    [ObservableProperty]
    private bool _showToolbarBatchRename = true;

    [ObservableProperty]
    private bool _showToolbarSearch = true;

    [ObservableProperty]
    private bool _showToolbarDualPane = true;

    [ObservableProperty]
    private bool _showToolbarToolsMenu = true;

    [ObservableProperty]
    private AppThemeMode _currentTheme = AppThemeMode.Dark;

    [ObservableProperty]
    private string _statusMessage = "Ready";

    /// <summary>True while a delete runs (shows Cancel in the status bar). Searches run in their tabs and do not set it.</summary>
    [ObservableProperty]
    private bool _isOperationBusy;

    [ObservableProperty]
    private string _driveSpaceSummary = string.Empty;

    public BrowserTabViewModel? ActiveTab => ActivePane.ActiveTab;
    public BrowserPaneViewModel InactivePane => ReferenceEquals(ActivePane, LeftPane) ? RightPane : LeftPane;

    /// <summary>Newer GitHub release found by the last update check, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdateAvailable), nameof(UpdateBadgeText))]
    private UpdateInfo? _availableUpdate;

    public bool IsUpdateAvailable => AvailableUpdate is not null;
    public string UpdateBadgeText => AvailableUpdate is null ? string.Empty : $"Update to {UpdateService.Format(AvailableUpdate.Version)}";
    public string AppVersionText => $"Orbit {UpdateService.Format(UpdateService.CurrentVersion)}";

    public string StorageModeBadge => _pathsService.IsPortable ? "Portable" : "AppData";
    public string StorageRootPath => _pathsService.StorageRoot;

    // Virtual hook so Phase 4 ThumbnailService can load async thumbnails on tab load
    public Action<BrowserTabViewModel>? TabThumbnailsLoader { get; set; }

    public event Action? RequestSelectAllInActiveList;
    public event Action? RequestFocusAddressBar;
    public event Action? RequestFocusQuickFilter;
    /// <summary>Raised after an update installer was started; the window closes so the installer can replace the files.</summary>
    public event Action? RequestCloseForUpdate;

    public MainViewModel(
        AppPathsService pathsService,
        SettingsService settingsService,
        ShortcutService shortcutService,
        FavoritesService favoritesService,
        SessionService sessionService,
        MetadataStoreService metadataService,
        FileBrowserService browserService,
        ShellIntegrationService shellService,
        FileOperationService fileOperationService,
        FileOperationQueue operationQueue,
        BatchRenameService batchRenameService,
        FileSearchService searchService,
        ThumbnailService thumbnailService,
        PreviewService previewService,
        ChecksumService checksumService,
        DuplicateFinderService duplicateFinderService,
        FolderSizeAnalyzerService folderSizeAnalyzerService,
        UpdateService updateService,
        IUserDialogService dialogService,
        IThemeService themeService,
        StructuredLogger logger)
    {
        _pathsService = pathsService;
        _settingsService = settingsService;
        _shortcutService = shortcutService;
        _favoritesService = favoritesService;
        _sessionService = sessionService;
        _metadataService = metadataService;
        NoteBox = new ItemNoteEditor(metadataService);
        _browserService = browserService;
        _shellService = shellService;
        _fileOperationService = fileOperationService;
        _operationQueue = operationQueue;
        _batchRenameService = batchRenameService;
        _searchService = searchService;
        _thumbnailService = thumbnailService;
        _previewService = previewService;
        _checksumService = checksumService;
        _duplicateFinderService = duplicateFinderService;
        _folderSizeAnalyzerService = folderSizeAnalyzerService;
        _updateService = updateService;
        _dialogService = dialogService;
        _themeService = themeService;
        _logger = logger;

        _operationQueue.ConflictResolver = _dialogService.ResolveConflictAsync;
        _operationQueue.OnJobFinishedRefresh = async job =>
        {
            if (Application.Current?.Dispatcher is { } disp)
                await disp.InvokeAsync(() => AfterTransferJobAsync(job));
        };
        // A folder being moved by renaming: let go of the watchers in it, then follow it to its new place.
        _operationQueue.ReleaseHandlesUnder = folder =>
        {
            foreach (var tab in TabsInside(folder))
                tab.ReleaseWatcher();
        };
        _operationQueue.FolderRenamed = (oldPath, newPath) => FollowRenamedFolder(oldPath, newPath);

        LeftPane = new BrowserPaneViewModel(
            "Left",
            _browserService,
            _settingsService,
            ActivatePane,
            OnPaneDirectoryNavigated,
            OnTabItemsLoaded);

        RightPane = new BrowserPaneViewModel(
            "Right",
            _browserService,
            _settingsService,
            ActivatePane,
            OnPaneDirectoryNavigated,
            OnTabItemsLoaded);

        LeftPane.PropertyChanged += OnPanePropertyChanged;
        RightPane.PropertyChanged += OnPanePropertyChanged;
        LeftPane.Tabs.CollectionChanged += OnPaneTabsChanged;
        RightPane.Tabs.CollectionChanged += OnPaneTabsChanged;
        _thumbnails = new ThumbnailsOnScreen(LeftPane, RightPane, () => IsDualPane,
            new TabThumbnailJobs(_thumbnailService.PopulateThumbnailsForTabAsync));
        TabThumbnailsLoader = _thumbnails.ItemsChanged;
        PropertyChanged += OnSessionLayoutPropertyChanged;

        _activePane = LeftPane;
        LeftPane.IsActivePane = true;
    }

    public async Task InitializeAsync()
    {
        AppSettings settings = _settingsService.Current;
        ShowSidebar = settings.ShowSidebar;
        MiniTreeMode = settings.MiniTreeMode;
        ShowPreviewPanel = settings.ShowPreviewPanel;
        ShowHiddenFiles = settings.ShowHiddenFiles;
        ShowExtensionColumn = settings.ShowExtensionColumn;
        ShowSizeColumn = settings.ShowSizeColumn;
        ShowTypeColumn = settings.ShowTypeColumn;
        ShowModifiedColumn = settings.ShowModifiedColumn;
        ShowCreatedColumn = settings.ShowCreatedColumn;
        ShowAttributesColumn = settings.ShowAttributesColumn;
        FitDetailsColumns = settings.FitDetailsColumns;
        ShowToolbarTextLabels = settings.ShowToolbarTextLabels;
        ShowToolbarBatchRename = settings.ShowToolbarBatchRename;
        ShowToolbarSearch = settings.ShowToolbarSearch;
        ShowToolbarDualPane = settings.ShowToolbarDualPane;
        ShowToolbarToolsMenu = settings.ShowToolbarToolsMenu;
        CurrentTheme = settings.Theme;
        _themeService.ApplyTheme(settings.Theme, settings.Accent);

        LoadSidebarData();
        ReloadSavedWorkspaces();

        SessionLoadResult restored = settings.RestoreTabsOnStartup
            ? _sessionService.LoadSessionWithRecovery()
            : new SessionLoadResult(null, SessionLoadSource.None, null);
        if (restored.Session is not null)
        {
            // Tabs appear at once; their folders load in the background, so an offline share cannot hold up startup.
            await ApplySessionStateAsync(restored.Session, waitForLoads: false);
        }
        else
        {
            await LeftPane.RestoreSessionAsync(null, settings.DefaultStartPath, waitForLoads: false);
            await RightPane.RestoreSessionAsync(null, settings.DefaultStartPath, waitForLoads: false);
            ActivatePane(LeftPane);
        }

        RebindSubscribedActiveTab();
        StatusMessage = restored switch
        {
            { Source: SessionLoadSource.Backup } => "Tabs restored from the backup copy (the last session file was damaged or missing).",
            { Source: SessionLoadSource.None, Problem: not null } => "The saved tabs could not be restored (the session file was damaged). Started fresh.",
            _ => "Ready"
        };
        StartSessionAutoSave();
        StartDriveWatcher();
        _logger.Info("App", "Orbit File Manager initialized.", new { dualPane = IsDualPane, portable = _pathsService.IsPortable, dataFolder = _pathsService.StorageRoot, version = UpdateService.Format(UpdateService.CurrentVersion) });

        ReportLastUpdateResult();
        _ = CheckForUpdatesOnStartupAsync();
    }

    partial void OnShowExtensionColumnChanged(bool value) { _settingsService.Current.ShowExtensionColumn = value; _settingsService.Save(); }
    partial void OnShowSizeColumnChanged(bool value) { _settingsService.Current.ShowSizeColumn = value; _settingsService.Save(); }
    partial void OnShowTypeColumnChanged(bool value) { _settingsService.Current.ShowTypeColumn = value; _settingsService.Save(); }
    partial void OnShowModifiedColumnChanged(bool value) { _settingsService.Current.ShowModifiedColumn = value; _settingsService.Save(); }
    partial void OnShowCreatedColumnChanged(bool value) { _settingsService.Current.ShowCreatedColumn = value; _settingsService.Save(); }
    partial void OnShowAttributesColumnChanged(bool value) { _settingsService.Current.ShowAttributesColumn = value; _settingsService.Save(); }
    partial void OnFitDetailsColumnsChanged(bool value) { _settingsService.Current.FitDetailsColumns = value; _settingsService.Save(); }

    [RelayCommand]
    public void ToggleFitDetailsColumns()
    {
        FitDetailsColumns = !FitDetailsColumns;
        StatusMessage = FitDetailsColumns
            ? "Details columns now fit the pane (no sideways scrolling)."
            : "Details columns keep their full width.";
    }

    public void ActivatePane(BrowserPaneViewModel pane)
    {
        if (!IsDualPane && ReferenceEquals(pane, RightPane))
            return;

        LeftPane.IsActivePane = ReferenceEquals(pane, LeftPane);
        RightPane.IsActivePane = ReferenceEquals(pane, RightPane);

        if (!ReferenceEquals(ActivePane, pane))
            ActivePane = pane;

        RebindSubscribedActiveTab();
    }

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not BrowserPaneViewModel pane || e.PropertyName != nameof(BrowserPaneViewModel.ActiveTab))
            return;

        _sessionAutoSaver?.RequestSave();

        if (ReferenceEquals(pane, ActivePane))
            RebindSubscribedActiveTab();

        if (IsComparingPanes)
            HighlightPaneDifferences();
    }

    private void RebindSubscribedActiveTab()
    {
        if (_subscribedActiveTab is not null)
            _subscribedActiveTab.PropertyChanged -= OnActiveTabPropertyChanged;

        _subscribedActiveTab = ActivePane.ActiveTab;
        if (_subscribedActiveTab is not null)
        {
            _subscribedActiveTab.PropertyChanged += OnActiveTabPropertyChanged;
            _subscribedActiveTab.MarkCutItems(_activeCutPaths);
            UpdateDriveSpaceSummary(_subscribedActiveTab.CurrentPath);
            QueuePreviewRefresh();
        }
        else
        {
            _ = RefreshPreviewAsync(null); // no await on this path: clears the preview and points the note box at nothing now
            DriveSpaceSummary = string.Empty;
        }

        OnPropertyChanged(nameof(ActiveTab));
        NotifyNavigationCommandsChanged();
    }

    public void NotifyActiveSelectionChanged()
    {
        if (ActiveTab is not null)
            QueuePreviewRefresh();
    }

    private void OnActiveTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not BrowserTabViewModel tab)
            return;

        switch (e.PropertyName)
        {
            case nameof(BrowserTabViewModel.CanGoBack):
            case nameof(BrowserTabViewModel.CanGoForward):
            case nameof(BrowserTabViewModel.CanGoUp):
                NotifyNavigationCommandsChanged();
                break;

            case nameof(BrowserTabViewModel.SelectedItem):
                QueuePreviewRefresh();
                break;

            case nameof(BrowserTabViewModel.CurrentPath):
                UpdateDriveSpaceSummary(tab.CurrentPath);
                SyncRecentFoldersFromSettings();
                break;

            case nameof(BrowserTabViewModel.ViewMode) when tab.ViewMode != BrowserViewMode.Thumbnails:
                // Stop making thumbnails now, not after the folder is read again for the new view.
                _thumbnails.Stop(tab);
                break;
        }
    }

    private void OnTabItemsLoaded(BrowserTabViewModel tab)
    {
        _metadataService.DecorateItems(tab.GetAllLoadedItems());
        tab.MarkCutItems(_activeCutPaths);
        AfterTabItemsChanged(tab);
    }

    /// <summary>Thumbnails and the pane comparison, once a tab's items are decorated.</summary>
    private void AfterTabItemsChanged(BrowserTabViewModel tab)
    {
        TabThumbnailsLoader?.Invoke(tab);

        if (IsComparingPanes && (ReferenceEquals(tab, LeftPane.ActiveTab) || ReferenceEquals(tab, RightPane.ActiveTab)))
            HighlightPaneDifferences();
    }

    private void OnPaneDirectoryNavigated(
        BrowserPaneViewModel sourcePane,
        BrowserTabViewModel sourceTab,
        string? previousPath,
        string newPath)
    {
        // A tab not on screen (a folder followed after a move, a typed path that opens in the tab it was typed in after
        // a switch to another tab) neither sets the drive summary nor steers the other pane.
        bool shownTab = ReferenceEquals(sourceTab, sourcePane.ActiveTab);
        if (ReferenceEquals(sourcePane, ActivePane))
        {
            if (shownTab)
                UpdateDriveSpaceSummary(newPath);
            SyncRecentFoldersFromSettings();
        }

        // Synchronized Dual-Pane Navigation
        if (!shownTab || !IsDualPane || !IsSyncNavigationEnabled || _isSyncingNavigation || string.IsNullOrEmpty(previousPath))
            return;

        var otherPane = ReferenceEquals(sourcePane, LeftPane) ? RightPane : LeftPane;
        if (otherPane.ActiveTab is not { IsSearchTab: false } otherTab || string.IsNullOrEmpty(otherTab.CurrentPath))
            return;

        string? candidateMirrorPath = null;

        // Case 1: Navigated into direct child subfolder -> open same-named child in other pane
        string? newParent = PathValidator.GetParentDirectoryPath(newPath);
        if (newParent is not null && PathValidator.PathsEqual(newParent, previousPath))
        {
            string childName = Path.GetFileName(newPath);
            candidateMirrorPath = Path.Combine(otherTab.CurrentPath, childName);
        }
        // Case 2: Navigated Up one level -> navigate other pane Up one level
        else
        {
            string? prevParent = PathValidator.GetParentDirectoryPath(previousPath);
            if (prevParent is not null && PathValidator.PathsEqual(prevParent, newPath))
            {
                candidateMirrorPath = PathValidator.GetParentDirectoryPath(otherTab.CurrentPath);
            }
        }

        if (!string.IsNullOrEmpty(candidateMirrorPath))
        {
            _isSyncingNavigation = true;
            _ = MirrorNavigateAsync(otherTab, candidateMirrorPath);
        }
    }

    private async Task MirrorNavigateAsync(BrowserTabViewModel otherTab, string mirrorPath)
    {
        try
        {
            // Only follow when the other side has that folder (checked off the UI thread).
            if (await PathProbe.DirectoryExistsAsync(mirrorPath))
                await otherTab.NavigateAsync(mirrorPath);
        }
        finally
        {
            _isSyncingNavigation = false;
        }
    }

    private void NotifyNavigationCommandsChanged()
    {
        NavigateBackCommand.NotifyCanExecuteChanged();
        NavigateForwardCommand.NotifyCanExecuteChanged();
        NavigateUpCommand.NotifyCanExecuteChanged();
    }

    public void LoadSidebarData()
    {
        QuickAccessItems.Clear();
        foreach (var qa in _favoritesService.GetQuickAccessItems())
            QuickAccessItems.Add(qa);

        FavoriteItems.Clear();
        foreach (var fav in _favoritesService.LoadFavorites())
            FavoriteItems.Add(fav);

        // The drives fill in a moment later: reading them waits on every mapped drive's server.
        _ = RefreshDrivesAndTreeAsync();
        SyncRecentFoldersFromSettings();
    }

    /// <summary>
    /// Rebuilds the drive list and the folder tree from scratch (F5, the hidden-files switch). The drives are read off
    /// the UI thread: a mapped drive whose server is gone can take many seconds to answer, and the window used to
    /// freeze for that long at startup and on every F5.
    /// </summary>
    public async Task RefreshDrivesAndTreeAsync()
    {
        if (_disposed)
            return;

        // A newer rebuild replaces this one; an in-place refresh in flight is dropped (this rebuild reads the drives
        // after it started, so it sees what that refresh saw).
        int version = ++_driveRebuildVersion;
        ++_driveRefreshVersion;
        _driveRebuildRunning = true;
        bool includeHidden = _settingsService.Current.ShowHiddenFiles;
        bool includeSystem = _settingsService.Current.ShowSystemFiles;

        List<(DriveEntryItem Drive, bool HasChildren)>? fresh = null;
        try
        {
            fresh = await Task.Run(() =>
                _browserService.GetConnectedDrives()
                    .Select(d => (d, d.IsReady && _browserService.HasAccessibleSubdirectories(d.RootPath, includeHidden, includeSystem)))
                    .ToList());
        }
        catch (Exception ex)
        {
            _logger.Warn("Drives", "Could not read the drives.", ex);
        }

        if (_disposed || version != _driveRebuildVersion)
            return; // a newer rebuild is on its way

        _driveRebuildRunning = false;
        if (fresh is not null)
            ApplyRebuiltDrives(fresh);

        // A drive came or went while this rebuild was reading: merge that in now, keeping the new tree.
        if (_drivesChangedDuringRebuild)
        {
            _drivesChangedDuringRebuild = false;
            await RefreshDrivesInPlaceAsync();
        }
    }

    private void ApplyRebuiltDrives(List<(DriveEntryItem Drive, bool HasChildren)> fresh)
    {
        Drives.Clear();
        FolderTreeRoots.Clear();

        // The old tree's folders stop reading and checking in the background.
        _folderTree?.Cancel();
        _folderTree = null;

        foreach (var (drive, hasChildren) in fresh)
        {
            Drives.Add(drive);
            if (drive.IsReady)
            {
                FolderTreeRoots.Add(new FolderTreeNodeViewModel(
                    drive.DisplayLabel,
                    drive.RootPath,
                    drive.Icon,
                    isDriveRoot: true,
                    mayHaveChildren: hasChildren,
                    FolderTree));
            }
        }

        if (ActiveTab is not null)
            UpdateDriveSpaceSummary(ActiveTab.CurrentPath);
    }

    private FolderTreeContext? _folderTree;

    /// <summary>What the current folder tree's nodes share; replaced (and the old one stopped) when the tree is rebuilt.</summary>
    private FolderTreeContext FolderTree => _folderTree ??= new FolderTreeContext(
        new FileSystemFolderTreeSource(_browserService, _settingsService),
        _ui,
        _shellService.GetEntryMetadata("Directory", string.Empty, isDirectory: true, largeIcon: false).Icon,
        (path, reason) => StatusMessage = $"Could not open {path}. {reason}");

    // ─── Drives plugged in / removed while Orbit runs ──────────────────────────

    private DriveWatcher? _driveWatcher;
    private int _driveRefreshVersion;
    private int _driveRebuildVersion;
    private bool _driveRebuildRunning;
    private bool _drivesChangedDuringRebuild;

    private void StartDriveWatcher()
    {
        if (_disposed || _driveWatcher is not null || Application.Current?.Dispatcher is not { } dispatcher)
            return;

        _driveWatcher = new DriveWatcher();
        _driveWatcher.DrivesChanged += () =>
        {
            NetworkPaths.Reset(); // a letter can come back mapped to something else
            dispatcher.InvokeAsync(() => _ = RefreshDrivesInPlaceAsync());
        };
        _driveWatcher.Start();
    }

    /// <summary>MainWindow forwards Windows' device-change broadcast (a drive or its media came or went).</summary>
    public void OnDeviceChange() => _driveWatcher?.NotifyDeviceChange();

    /// <summary>
    /// Re-reads the drives off the UI thread (a mapped drive whose server is gone can take seconds) and only adds or
    /// removes what changed, so expanded folders in the tree stay expanded. Unlike F5, which rebuilds everything.
    /// </summary>
    public async Task RefreshDrivesInPlaceAsync()
    {
        if (_disposed)
            return;

        // A full rebuild (startup, F5, hidden files) is still reading: let it finish and merge this in afterwards.
        // Overtaking it used to drop the rebuild, and at startup reported every drive as "connected".
        if (_driveRebuildRunning)
        {
            _drivesChangedDuringRebuild = true;
            return;
        }

        int version = ++_driveRefreshVersion;
        bool includeHidden = _settingsService.Current.ShowHiddenFiles;
        bool includeSystem = _settingsService.Current.ShowSystemFiles;
        var known = FolderTreeRoots.Select(n => n.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);

        List<(DriveEntryItem Drive, bool HasChildren)> fresh = await Task.Run(() =>
            _browserService.GetConnectedDrives()
                .Select(d => (d, d.IsReady && !known.Contains(d.RootPath) &&
                                 _browserService.HasAccessibleSubdirectories(d.RootPath, includeHidden, includeSystem)))
                .ToList());

        if (_disposed || version != _driveRefreshVersion)
            return; // a newer refresh is on its way

        var before = Drives.Select(d => d.RootPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var after = fresh.Select(f => f.Drive.RootPath).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // The drive list holds no state of its own (just capacity bars), so it is simply replaced.
        Drives.Clear();
        foreach (var (drive, _) in fresh)
            Drives.Add(drive);

        // Tree: keep the nodes of drives that are still there (with their expanded folders), drop the rest,
        // add new ones, all in drive order.
        var ready = fresh.Where(f => f.Drive.IsReady).ToList();
        var readyRoots = ready.Select(f => f.Drive.RootPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = FolderTreeRoots.Count - 1; i >= 0; i--)
        {
            if (!readyRoots.Contains(FolderTreeRoots[i].FullPath))
                FolderTreeRoots.RemoveAt(i);
        }

        for (int i = 0; i < ready.Count; i++)
        {
            var (drive, hasChildren) = ready[i];
            int existing = -1;
            for (int j = 0; j < FolderTreeRoots.Count; j++)
            {
                if (string.Equals(FolderTreeRoots[j].FullPath, drive.RootPath, StringComparison.OrdinalIgnoreCase))
                {
                    existing = j;
                    break;
                }
            }

            if (existing < 0)
            {
                FolderTreeRoots.Insert(Math.Min(i, FolderTreeRoots.Count), new FolderTreeNodeViewModel(
                    drive.DisplayLabel, drive.RootPath, drive.Icon, isDriveRoot: true, mayHaveChildren: hasChildren,
                    FolderTree));
            }
            else if (existing != i && i < FolderTreeRoots.Count)
            {
                FolderTreeRoots.Move(existing, i);
            }
        }

        var added = fresh.Where(f => !before.Contains(f.Drive.RootPath)).Select(f => f.Drive.DisplayLabel).ToList();
        var removed = before.Where(r => !after.Contains(r)).Select(r => r.TrimEnd('\\')).ToList();
        if (added.Count > 0 || removed.Count > 0)
        {
            var parts = new List<string>();
            if (added.Count > 0)
                parts.Add($"Drive connected: {string.Join(", ", added)}");
            if (removed.Count > 0)
                parts.Add($"Drive removed: {string.Join(", ", removed)}");
            StatusMessage = string.Join(". ", parts) + ".";
            _logger.Info("Drives", "Drives changed while running.", new { added, removed });
        }

        if (ActiveTab is not null)
            UpdateDriveSpaceSummary(ActiveTab.CurrentPath);
    }

    // ─── Dual-Pane Commands ────────────────────────────────────────────────────

    [RelayCommand]
    public async Task ToggleDualPaneAsync()
    {
        IsDualPane = !IsDualPane;
        if (IsDualPane && RightPane.Tabs.Count == 0)
        {
            string seedPath = ActiveTab?.CurrentPath ?? _settingsService.Current.DefaultStartPath;
            await RightPane.RestoreSessionAsync(null, seedPath);
        }
        else if (!IsDualPane && ReferenceEquals(ActivePane, RightPane))
        {
            ActivatePane(LeftPane);
        }

        StatusMessage = IsDualPane ? "Dual-Pane mode enabled (F6 to switch panes)." : "Single-Pane mode.";
    }

    partial void OnIsDualPaneChanged(bool value)
    {
        if (!value && IsComparingPanes)
            StopComparingPanes();
        _thumbnails.Sync(); // the right pane's tab is shown or hidden
    }

    [RelayCommand]
    public void ToggleSplitOrientation()
    {
        if (!IsDualPane)
            IsDualPane = true;

        SplitOrientation = SplitOrientation == SplitOrientationMode.Vertical
            ? SplitOrientationMode.Horizontal
            : SplitOrientationMode.Vertical;

        StatusMessage = SplitOrientation == SplitOrientationMode.Vertical
            ? "Split layout: Side-by-Side (Vertical)."
            : "Split layout: Top-and-Bottom (Horizontal).";
    }

    [RelayCommand]
    public void SwitchActivePane()
    {
        if (!IsDualPane)
            return;

        ActivatePane(ReferenceEquals(ActivePane, LeftPane) ? RightPane : LeftPane);
        StatusMessage = $"Active pane: {ActivePane.PaneId}";
    }

    [RelayCommand]
    public async Task SwapPanesAsync()
    {
        // The two tabs on screen now: a tab switched to while the folders load is not the one swapped.
        if (!IsDualPane || LeftPane.ActiveTab is not { } leftTab || RightPane.ActiveTab is not { } rightTab)
            return;

        string leftPath = leftTab.CurrentPath;
        string rightPath = rightTab.CurrentPath;
        if (string.IsNullOrEmpty(leftPath) || string.IsNullOrEmpty(rightPath))
            return;

        bool wasSync = IsSyncNavigationEnabled;
        IsSyncNavigationEnabled = false;
        try
        {
            // Both at once: an offline side does not hold up the other.
            await Task.WhenAll(leftTab.NavigateAsync(rightPath), rightTab.NavigateAsync(leftPath));
            StatusMessage = "Swapped Left and Right pane locations.";
        }
        finally
        {
            IsSyncNavigationEnabled = wasSync;
        }
    }

    [RelayCommand]
    public void ToggleSyncNavigation()
    {
        IsSyncNavigationEnabled = !IsSyncNavigationEnabled;
        StatusMessage = IsSyncNavigationEnabled
            ? "Synchronized Dual-Pane navigation enabled."
            : "Synchronized Dual-Pane navigation disabled.";
    }

    /// <summary>Toggles compare mode: the first press highlights differences, the next one clears them.</summary>
    [RelayCommand]
    public void ComparePanes()
    {
        if (IsComparingPanes)
        {
            StopComparingPanes();
            StatusMessage = "Folder comparison turned off.";
            return;
        }

        if (!IsDualPane || LeftPane.ActiveTab is null || RightPane.ActiveTab is null)
        {
            StatusMessage = "Enable Dual-Pane mode to compare two folders.";
            return;
        }

        IsComparingPanes = true;
        int diffCount = HighlightPaneDifferences();
        StatusMessage = diffCount == 0
            ? "Folders match — no unique or modified differences detected."
            : $"Folder comparison highlighted {diffCount:N0} difference(s).";
    }

    private void StopComparingPanes()
    {
        IsComparingPanes = false;
        foreach (var tab in LeftPane.Tabs.Concat(RightPane.Tabs))
            tab.ClearComparisonHighlights();
    }

    private int HighlightPaneDifferences()
    {
        if (LeftPane.ActiveTab is not { } leftTab || RightPane.ActiveTab is not { } rightTab)
            return 0;

        // Tabs that are no longer side by side drop their old highlights.
        foreach (var tab in LeftPane.Tabs.Concat(RightPane.Tabs))
        {
            if (!ReferenceEquals(tab, leftTab) && !ReferenceEquals(tab, rightTab))
                tab.ClearComparisonHighlights();
        }

        var leftItems = leftTab.GetAllLoadedItems();
        var rightItems = rightTab.GetAllLoadedItems();

        // Search tabs can list the same name from different folders; compare against the first one.
        var leftMap = leftItems.GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var rightMap = rightItems.GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        int diffCount = 0;

        foreach (var l in leftItems)
        {
            if (!rightMap.TryGetValue(l.Name, out var match))
            {
                l.IsComparisonDifferent = true;
                l.ComparisonBadge = "Unique";
                diffCount++;
            }
            else if (!l.IsDirectory && !match.IsDirectory && l.SizeBytes != match.SizeBytes)
            {
                l.IsComparisonDifferent = true;
                l.ComparisonBadge = "Size ≠";
                diffCount++;
            }
            else if (!l.IsDirectory && !match.IsDirectory && Math.Abs((l.ModifiedTime - match.ModifiedTime).TotalSeconds) > 2)
            {
                l.IsComparisonDifferent = true;
                l.ComparisonBadge = l.ModifiedTime > match.ModifiedTime ? "Newer" : "Older";
                diffCount++;
            }
            else
            {
                l.IsComparisonDifferent = false;
                l.ComparisonBadge = null;
            }
        }

        foreach (var r in rightItems)
        {
            if (!leftMap.TryGetValue(r.Name, out var match))
            {
                r.IsComparisonDifferent = true;
                r.ComparisonBadge = "Unique";
                diffCount++;
            }
            else if (!r.IsDirectory && !match.IsDirectory && r.SizeBytes != match.SizeBytes)
            {
                r.IsComparisonDifferent = true;
                r.ComparisonBadge = "Size ≠";
            }
            else if (!r.IsDirectory && !match.IsDirectory && Math.Abs((r.ModifiedTime - match.ModifiedTime).TotalSeconds) > 2)
            {
                r.IsComparisonDifferent = true;
                r.ComparisonBadge = r.ModifiedTime > match.ModifiedTime ? "Newer" : "Older";
            }
            else
            {
                r.IsComparisonDifferent = false;
                r.ComparisonBadge = null;
            }
        }

        return diffCount;
    }

    [RelayCommand]
    public void CopyToOtherPane() => TransferToOtherPane(isMove: false);

    [RelayCommand]
    public void MoveToOtherPane() => TransferToOtherPane(isMove: true);

    private void TransferToOtherPane(bool isMove)
    {
        if (!IsDualPane || ActiveTab is null || ActiveTab.SelectedItems.Count == 0)
            return;

        string? destDir = InactivePane.ActiveTab?.CurrentPath;
        // No disk check here (the queue checks the destination off the UI thread); an offline tab is known already.
        if (string.IsNullOrWhiteSpace(destDir) || InactivePane.ActiveTab is { IsUnavailable: true })
        {
            StatusMessage = "Destination pane does not have a valid open folder.";
            return;
        }

        var paths = ActiveTab.SelectedItems.Select(i => i.FullPath).ToList();
        QueueTransfer(paths, destDir, isMove);
    }

    // ─── Active Pane Tab Shortcuts ─────────────────────────────────────────────

    [RelayCommand]
    public Task NewTabAsync(string? path = null) => ActivePane.NewTabAsync(path);

    [RelayCommand]
    public Task DuplicateTabAsync() => ActivePane.DuplicateTabAsync();

    [RelayCommand]
    public void CloseTab() => ActivePane.CloseTab();

    [RelayCommand]
    public Task RestoreClosedTabAsync() => ActivePane.RestoreClosedTabAsync();

    [RelayCommand]
    public void NextTab() => ActivePane.NextTab();

    [RelayCommand]
    public void PreviousTab() => ActivePane.PreviousTab();

    public void PromptRenameTab(BrowserTabViewModel tab)
    {
        string current = tab.CustomLabel ?? tab.Title;
        string? label = _dialogService.PromptTextInput(
            "Rename Tab Label",
            "Enter a custom display label for this tab:",
            current,
            validateAsFileName: false);

        if (label is not null)
            tab.CustomLabel = label;
    }

    // ─── Navigation ────────────────────────────────────────────────────────────

    private bool CanNavigateBack() => ActiveTab?.CanGoBack == true;
    private bool CanNavigateForward() => ActiveTab?.CanGoForward == true;
    private bool CanNavigateUp() => ActiveTab?.CanGoUp == true;

    [RelayCommand(CanExecute = nameof(CanNavigateBack))]
    public async Task NavigateBackAsync()
    {
        if (ActiveTab is not null)
            await ActiveTab.GoBackAsync();
    }

    [RelayCommand(CanExecute = nameof(CanNavigateForward))]
    public async Task NavigateForwardAsync()
    {
        if (ActiveTab is not null)
            await ActiveTab.GoForwardAsync();
    }

    [RelayCommand(CanExecute = nameof(CanNavigateUp))]
    public async Task NavigateUpAsync()
    {
        if (ActiveTab is not null)
            await ActiveTab.GoUpAsync();
    }

    /// <summary>
    /// F5: the tabs on screen reload first and the status says so once they are done; the other tabs and the drives
    /// reload in the background (a hidden tab or a mapped drive on an offline server holds up nothing).
    /// </summary>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        _previewKey = null; // F5 decodes the selected preview again
        PathProbe.Reset(); // F5 asks offline servers again
        NetworkPaths.Reset(); // and reads drive types again (a letter may have been remapped)
        _ = ObserveAsync(RefreshDrivesAndTreeAsync(), "Drives"); // a newer rebuild replaces it

        // Through tab.RefreshAsync, never NavigateAsync(CurrentPath): a tab opening another folder puts its reload off.
        var (shown, others) = WorkspaceRefresh.Start(ShownTabs(), GetAllOpenTabs().ToList(),
            tab => tab.RefreshAsync(preserveSelection: true), WorkspaceRefresh.OthersAfter);
        _ = ObserveAsync(others, "Refresh");
        await shown;

        StatusMessage = "Refreshed workspace.";
    }

    /// <summary>The tabs on screen: each pane's active tab, the right pane's only in dual-pane mode.</summary>
    private List<BrowserTabViewModel> ShownTabs() => ThumbnailsOnScreen.ShownTabs(LeftPane, RightPane, IsDualPane);

    /// <summary>Work nothing awaits: a failure is logged instead of going unobserved.</summary>
    private async Task ObserveAsync(Task work, string area)
    {
        try
        {
            await work;
        }
        catch (Exception ex)
        {
            _logger.Error(area, "Background refresh failed.", ex);
        }
    }

    [RelayCommand]
    public Task NavigateToPathAsync(string? path) => OpenPathAsync(path, pathChecked: null);

    /// <summary><see cref="NavigateToPathAsync"/>, telling the caller when the check of the path is over.</summary>
    /// <param name="pathChecked">
    /// Called once the path is checked. From then on the open has reached a tab (the one it was asked from, or a new
    /// tab when that one is locked to another folder tree), whose <see cref="BrowserTabViewModel.IsOpening"/> tells
    /// whether it still lists the folder, or it has ended (a file opened in its program, the tab was closed). Its task
    /// does not tell: a listing cancelled by a later open can stay stuck in a share's call for many seconds.
    /// </param>
    public async Task OpenPathAsync(string? path, Action? pathChecked)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        string normalized = PathValidator.NormalizePath(path);
        // The pane and tab the user typed in or clicked for: the check below can take seconds on an offline share, and
        // a click in the other pane or on another tab meanwhile must not send the folder there.
        BrowserPaneViewModel pane = ActivePane;
        BrowserTabViewModel? submittingTab = pane.ActiveTab;
        // The address edit open now, which Enter in the box submits: this open ends that edit only. One the user begins
        // while the path is checked or the folder listed (after a click on a tree row, a favorite, a Recent folder) stays.
        int? submittedEdit = submittingTab?.OpenAddressEdit;

        // A file opens in its program. Checked off the UI thread with a time limit: on an offline share the
        // check alone used to freeze the window for ~20 s. If the share does not answer, the folder load below
        // reports it in the tab.
        PathKind kind = await PathProbe.GetKindAsync(normalized);
        pathChecked?.Invoke();
        if (kind == PathKind.File)
        {
            var (ok, err) = _shellService.OpenWithDefaultApplication(normalized);
            if (!ok && err is not null)
                _dialogService.ShowError("Open File", err);
            if (submittingTab is { IsClosed: false })
                submittingTab.EndAddressEdit(submittedEdit);
            return;
        }

        if (submittingTab is { IsClosed: true })
        {
            StatusMessage = $"Not opened: the tab {normalized} was meant for was closed.";
            return;
        }

        bool okNav = await pane.NavigateOrSpawnIfLockedAsync(submittingTab, normalized, submittedEdit);
        // Enter on the folder on screen reloads it, and a reload leaves an address being typed alone: the edit that was
        // submitted ends here (an edit begun since stays).
        if (okNav)
            submittingTab?.EndAddressEdit(submittedEdit);
        if (!okNav && submittingTab is { IsClosed: true })
            StatusMessage = $"Not opened: the tab {normalized} was meant for was closed.";
        else if (!okNav && submittingTab?.ErrorMessage is { } msg)
            StatusMessage = msg;
        else if (okNav)
            StatusMessage = $"Opened {normalized}";
    }

    [RelayCommand]
    public void BeginAddressEdit()
    {
        if (ActiveTab is null)
            return;

        ActiveTab.AddressInputText = ActiveTab.CurrentPath;
        ActiveTab.IsAddressEditing = true;
        RequestFocusAddressBar?.Invoke();
    }

    [RelayCommand]
    public void FocusQuickFilter()
    {
        RequestFocusQuickFilter?.Invoke();
    }

    [RelayCommand]
    public async Task OpenAdvancedSearchAsync()
    {
        // The search tab opens in the pane it was asked in (the checks below can take seconds on an offline share).
        var pane = ActivePane;
        var defaults = new List<string>();
        string? activePath = pane.ActiveTab?.CurrentPath;
        string? otherPath = IsDualPane ? InactivePane.ActiveTab?.CurrentPath : null;
        if (await PathProbe.DirectoryExistsAsync(activePath))
            defaults.Add(activePath!);
        if (!string.IsNullOrWhiteSpace(otherPath) &&
            !defaults.Any(d => PathValidator.PathsEqual(d, otherPath)) &&
            await PathProbe.DirectoryExistsAsync(otherPath))
        {
            defaults.Add(otherPath);
        }

        if (defaults.Count == 0)
            defaults.Add(_settingsService.Current.DefaultStartPath);

        SearchRequest? req = _dialogService.ShowAdvancedSearchDialog(
            _searchService,
            defaults,
            _settingsService.Current.ShowHiddenFiles);

        if (req is null)
            return;

        var searchTab = pane.CreateTabInstance();
        string queryTitle = string.IsNullOrWhiteSpace(req.QueryText) ? "All Items" : req.QueryText;
        searchTab.InitializeAsSearchTab(queryTitle, req.RootLocations[0]);
        pane.Tabs.Add(searchTab);
        pane.ActiveTab = searchTab; // no activation: a pane the user has moved to keeps it

        // Not awaited: the search lives in its tab, so the command (and Delete, other searches) are free at once.
        _ = RunSearchAsync(searchTab, req, queryTitle);
    }

    /// <summary>Runs a search into its tab until it completes, is stopped, or the tab closes or opens a folder.</summary>
    private async Task RunSearchAsync(BrowserTabViewModel searchTab, SearchRequest req, string queryTitle)
    {
        var session = new SearchSession(
            searchTab,
            req,
            _searchService.ExecuteSearchAsync,
            _ui,
            prepareOffUi: batch => _metadataService.DecorateItems(batch),
            prepareOnUi: MarkCutItems);
        session.ResultsShown += OnSearchResultsShown;
        _searches.Add(session);
        StatusMessage = $"Searching for '{queryTitle}'...";

        try
        {
            SearchOutcome outcome = await session.RunAsync();
            switch (outcome.End)
            {
                case SearchEnd.Completed:
                    StatusMessage = $"Search complete — {outcome.Found:N0} match(es) for '{queryTitle}'.";
                    break;
                case SearchEnd.Stopped:
                    StatusMessage = $"Search stopped ({outcome.Found:N0} match(es) kept).";
                    break;
                case SearchEnd.Abandoned:
                    // Its tab was closed or went to a folder; only replace this search's own progress message.
                    if (StatusMessage.StartsWith("Searching", StringComparison.Ordinal))
                        StatusMessage = $"Search for '{queryTitle}' stopped.";
                    return;
                case SearchEnd.Failed:
                    StatusMessage = $"Search error: {outcome.Error}";
                    _dialogService.ShowError("Search Error", outcome.Error ?? "The search failed.");
                    break;
            }

            AfterTabItemsChanged(searchTab);
        }
        finally
        {
            session.ResultsShown -= OnSearchResultsShown;
            _searches.Remove(session);
        }
    }

    private void OnSearchResultsShown(SearchSession session)
    {
        // A running delete reports its own progress; the search tab shows its count either way.
        if (!_deleteRunning && ReferenceEquals(session.Tab, ActiveTab))
            StatusMessage = $"Searching... {session.Tab.TotalItemCount:N0} match(es) found";
    }

    private void MarkCutItems(IReadOnlyList<FileEntryItem> items)
    {
        if (_activeCutPaths is not { } cut)
            return;
        foreach (var item in items)
            item.IsCutPending = cut.Contains(item.FullPath);
    }

    // ─── Favorites & Workspaces ────────────────────────────────────────────────

    [RelayCommand]
    public void AddCurrentFolderToFavorites()
    {
        // The open folder was just listed, so it exists; an unavailable (offline) tab is not added.
        if (ActiveTab is { IsSearchTab: false, IsUnavailable: false } && !string.IsNullOrWhiteSpace(ActiveTab.CurrentPath))
            AddPathToFavorites(ActiveTab.CurrentPath);
    }

    [RelayCommand]
    public void AddSelectedToFavorites()
    {
        if (ActiveTab?.SelectedItem is { IsDirectory: true } dir)
            AddPathToFavorites(dir.FullPath);
        else
            AddCurrentFolderToFavorites();
    }

    public async Task DropPathsIntoFavoritesAsync(IEnumerable<string> paths)
    {
        int added = 0;
        foreach (string p in paths.ToList())
        {
            // Only folders: checked off the UI thread (a dropped item from an offline share must not freeze it).
            if (!FavoriteItems.Any(f => PathValidator.PathsEqual(f.Path, p)) && await PathProbe.DirectoryExistsAsync(p) &&
                !FavoriteItems.Any(f => PathValidator.PathsEqual(f.Path, p)))
            {
                string label = Path.GetFileName(p.TrimEnd(Path.DirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(label)) label = p;
                FavoriteItems.Add(new FavoriteItem { Name = label, Path = p });
                added++;
            }
        }

        if (added > 0)
        {
            _favoritesService.SaveFavorites(FavoriteItems);
            StatusMessage = $"Added {added} folder(s) to Favorites.";
        }
        else
        {
            StatusMessage = "Nothing added: Favorites take folders that are not in the list yet.";
        }
    }

    /// <summary>Adds a folder the caller knows exists (listed just now); no disk check on the UI thread.</summary>
    private void AddPathToFavorites(string folderPath)
    {
        if (FavoriteItems.Any(f => PathValidator.PathsEqual(f.Path, folderPath)))
        {
            StatusMessage = "Folder is already in Favorites.";
            return;
        }

        string label = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(label))
            label = folderPath;

        FavoriteItems.Add(new FavoriteItem { Name = label, Path = folderPath });
        _favoritesService.SaveFavorites(FavoriteItems);
        StatusMessage = $"Added '{label}' to Favorites.";
    }

    [RelayCommand]
    public void RenameFavorite(FavoriteItem? item)
    {
        if (item is null)
            return;

        string? newLabel = _dialogService.PromptTextInput(
            "Rename Favorite",
            "Enter display label for this favorite folder:",
            item.Name,
            validateAsFileName: false);

        if (string.IsNullOrWhiteSpace(newLabel))
            return;

        int idx = FavoriteItems.IndexOf(item);
        if (idx >= 0)
        {
            FavoriteItems[idx] = new FavoriteItem { Name = newLabel, Path = item.Path, Category = item.Category };
            _favoritesService.SaveFavorites(FavoriteItems);
            StatusMessage = $"Renamed favorite to '{newLabel}'.";
        }
    }

    [RelayCommand]
    public void RemoveFavorite(FavoriteItem? item)
    {
        if (item is null)
            return;

        if (FavoriteItems.Remove(item))
        {
            _favoritesService.SaveFavorites(FavoriteItems);
            StatusMessage = $"Removed '{item.Name}' from Favorites.";
        }
    }

    [RelayCommand]
    public void ToggleMiniTreeMode()
    {
        MiniTreeMode = !MiniTreeMode;
        _settingsService.Current.MiniTreeMode = MiniTreeMode;
        _settingsService.Save();
    }

    [RelayCommand]
    public void SaveCurrentWorkspace()
    {
        string? name = _dialogService.PromptTextInput(
            "Save Workspace Layout",
            "Enter a name for this workspace (panes + tabs):",
            $"Workspace {SavedWorkspaces.Count + 1}",
            validateAsFileName: false);

        if (string.IsNullOrWhiteSpace(name))
            return;

        var existing = SavedWorkspaces.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            SavedWorkspaces.Remove(existing);

        SavedWorkspaces.Add(new WorkspacePreset
        {
            Name = name,
            Session = BuildCurrentSessionState()
        });

        _sessionService.SaveWorkspaces(SavedWorkspaces);
        StatusMessage = $"Saved workspace '{name}'.";
    }

    [RelayCommand]
    public async Task LoadWorkspaceAsync(WorkspacePreset? preset)
    {
        if (preset is null)
            return;

        await ApplySessionStateAsync(preset.Session);
        StatusMessage = $"Loaded workspace '{preset.Name}'.";
    }

    [RelayCommand]
    public void DeleteWorkspace(WorkspacePreset? preset)
    {
        if (preset is null)
            return;

        if (SavedWorkspaces.Remove(preset))
        {
            _sessionService.SaveWorkspaces(SavedWorkspaces);
            StatusMessage = $"Deleted workspace '{preset.Name}'.";
        }
    }

    private void ReloadSavedWorkspaces()
    {
        SavedWorkspaces.Clear();
        foreach (var w in _sessionService.LoadWorkspaces())
            SavedWorkspaces.Add(w);
    }

    // ─── Core File Operations ──────────────────────────────────────────────────

    [RelayCommand]
    public async Task OpenSelectedAsync()
    {
        // Folders open in the pane the items were opened from, even if the user clicks into the other pane meanwhile.
        var pane = ActivePane;
        if (pane.ActiveTab is not { } tab || tab.SelectedItems.ToList() is not { Count: > 0 } selected)
            return;

        if (selected.Count == 1 && selected[0].IsDirectory)
        {
            await pane.NavigateOrSpawnIfLockedAsync(tab, selected[0].FullPath);
            return;
        }

        foreach (var entry in selected)
        {
            if (entry.IsDirectory)
            {
                await pane.OpenInNewTabAsync(entry.FullPath);
            }
            else
            {
                var (ok, err) = _shellService.OpenWithDefaultApplication(entry.FullPath);
                if (!ok && err is not null)
                    _dialogService.ShowError("Open File", err);
            }
        }
    }

    [RelayCommand]
    public async Task OpenSelectedInNewTabAsync()
    {
        if (ActiveTab?.SelectedItem is { IsDirectory: true } folder)
            await ActivePane.NewTabAsync(folder.FullPath);
    }

    [RelayCommand]
    public async Task OpenContainingFolderAsync()
    {
        // The pane and tab it was asked in: the check below can take seconds on an offline share.
        var pane = ActivePane;
        if (pane.ActiveTab is not { SelectedItem: { } item } tab)
            return;

        string? parent = Path.GetDirectoryName(item.FullPath);
        if (parent is null || !await PathProbe.DirectoryExistsAsync(parent))
            return;

        if (tab.IsClosed)
        {
            // Closed while the folder was checked: nothing opens, as for a typed path, and the status line says why.
            StatusMessage = $"Not opened: {parent}. The tab it was asked from was closed.";
            return;
        }

        if (tab.IsSearchTab)
            await pane.OpenInNewTabAsync(parent, selectPathAfterLoad: item.FullPath); // one load, the item selected
        else
            await tab.NavigateAsync(parent, recordHistory: true, selectPathAfterLoad: item.FullPath);
    }

    [RelayCommand]
    public void RevealSelectedInExplorer()
    {
        string? target = ActiveTab?.SelectedItem?.FullPath ?? ActiveTab?.CurrentPath;
        if (string.IsNullOrWhiteSpace(target))
            return;

        var (ok, err) = _shellService.RevealInWindowsExplorer(target);
        if (!ok && err is not null)
            _dialogService.ShowError("Windows Explorer", err);
    }

    [RelayCommand]
    public void ShowProperties()
    {
        string? target = ActiveTab?.SelectedItem?.FullPath ?? ActiveTab?.CurrentPath;
        if (string.IsNullOrWhiteSpace(target))
            return;

        if (!_shellService.ShowNativePropertiesDialog(target))
            StatusMessage = "Properties dialog unavailable for this item.";
    }

    [RelayCommand]
    public async Task CreateNewFolderAsync()
    {
        if (ActiveTab is not { IsSearchTab: false } tab || string.IsNullOrWhiteSpace(tab.CurrentPath))
            return;

        string? input = _dialogService.PromptTextInput(
            "New Folder",
            "Enter a name for the new folder:",
            "New folder");

        if (input is null)
            return;

        string folder = tab.CurrentPath; // what that tab shows when OK is pressed
        var (success, createdPath, error) = await _fileOperationService.CreateFolderAsync(folder, input.Trim());
        if (!success)
        {
            _dialogService.ShowError("Create Folder Failed", error ?? "Unknown error.");
            return;
        }

        await SelectCreatedItemAsync(tab, folder, createdPath);
        StatusMessage = $"Created folder '{input.Trim()}'.";
    }

    /// <summary>
    /// Selects a new item in the tab it was made in (not whichever tab is active once it exists), if that tab still
    /// shows the folder. Other tabs on the folder get it from their watcher and keep their own selection.
    /// </summary>
    private static Task SelectCreatedItemAsync(BrowserTabViewModel tab, string folder, string? createdPath) =>
        !tab.IsClosed && PathValidator.PathsEqual(tab.CurrentPath, folder)
            ? tab.RefreshAsync(preserveSelection: false, explicitSelectPath: createdPath)
            : Task.CompletedTask;

    [RelayCommand]
    public async Task CreateNewFileAsync()
    {
        if (ActiveTab is not { IsSearchTab: false } tab || string.IsNullOrWhiteSpace(tab.CurrentPath))
            return;

        const string defaultName = "New Document.txt";
        int stemLength = Path.GetFileNameWithoutExtension(defaultName).Length;

        string? input = _dialogService.PromptTextInput(
            "New Text File",
            "Enter a name for the new file:",
            defaultName,
            selectPrefixLength: stemLength);

        if (input is null)
            return;

        string folder = tab.CurrentPath; // what that tab shows when OK is pressed
        var (success, createdPath, error) = await _fileOperationService.CreateTextFileAsync(folder, input.Trim());
        if (!success)
        {
            _dialogService.ShowError("Create File Failed", error ?? "Unknown error.");
            return;
        }

        await SelectCreatedItemAsync(tab, folder, createdPath);
        StatusMessage = $"Created file '{input.Trim()}'.";
    }

    [RelayCommand]
    public async Task RenameSelectedAsync()
    {
        // The tab F2 was pressed in selects the renamed item, even if another tab is active once the rename is done.
        if (ActiveTab is not { SelectedItem: { } target } renamingTab)
            return;

        int selectLen = target.IsDirectory
            ? target.Name.Length
            : Path.GetFileNameWithoutExtension(target.Name).Length;
        if (selectLen <= 0)
            selectLen = target.Name.Length;

        string? newName = _dialogService.PromptTextInput(
            "Rename",
            $"Rename '{target.Name}' to:",
            target.Name,
            selectPrefixLength: selectLen);

        if (newName is null || string.Equals(newName, target.Name, StringComparison.Ordinal))
            return;

        string oldPath = target.FullPath;
        var released = target.IsDirectory ? ReleaseWatchersInside([oldPath]) : [];
        var (success, newPath, error) = await _fileOperationService.RenameAsync(oldPath, newName.Trim());
        if (!success || newPath is null)
        {
            AfterFolderRenames(released, []);
            _dialogService.ShowError("Rename Failed", error ?? "Unable to rename item.");
            return;
        }

        MoveItemMetadata([(oldPath, newPath)]);
        AfterFolderRenames(released, target.IsDirectory ? [(oldPath, newPath)] : []);
        await RefreshTabsShowingAsync(
            [PathValidator.GetParentDirectoryPath(newPath)],
            select: tab => ReferenceEquals(tab, renamingTab) ? [newPath] : null);

        StatusMessage = $"Renamed to '{newName.Trim()}'.";
    }

    [RelayCommand]
    public async Task OpenBatchRenameAsync()
    {
        if (ActiveTab is null)
            return;

        // The dialog plans against the names on disk, which an undo that is still running is changing.
        if (UndoLastBatchRenameCommand.IsRunning)
        {
            StatusMessage = UndoStillRunningMessage;
            return;
        }

        var items = ActiveTab.SelectedItems.Count > 0 ? ActiveTab.SelectedItems.ToList() : ActiveTab.DisplayedItems.ToList();
        var targets = items.Select(i => new RenameSource(i.FullPath, i.IsDirectory)).ToList();

        if (targets.Count == 0)
        {
            StatusMessage = "Select one or more items to batch rename.";
            return;
        }

        var released = ReleaseWatchersInside(items.Where(i => i.IsDirectory).Select(i => i.FullPath));
        IReadOnlyList<RenamePair> renamed = _dialogService.ShowBatchRenameDialog(_batchRenameService, targets) ?? [];
        CanUndoBatchRename = _batchRenameService.CanUndo;
        UndoLastBatchRenameCommand.NotifyCanExecuteChanged();

        await AfterBatchRenameAsync(released, renamed);
        if (renamed.Count > 0)
            StatusMessage = $"Batch renamed {renamed.Count:N0} item(s). Press Ctrl+Z to undo.";
    }

    /// <summary>Shown when Ctrl+Z or Batch Rename is used while an undo is still renaming.</summary>
    public const string UndoStillRunningMessage = "The batch rename undo is still running.";

    /// <summary>After a batch rename or its undo: tags and tabs inside renamed folders follow, the folders reload.</summary>
    private async Task AfterBatchRenameAsync(IReadOnlyList<BrowserTabViewModel> released, IReadOnlyList<RenamePair> renamed)
    {
        MoveItemMetadata(renamed.Select(p => (p.PreviousFullPath, p.NewFullPath)));
        AfterFolderRenames(released, renamed.Where(p => p.IsDirectory).Select(p => (p.PreviousFullPath, p.NewFullPath)));
        if (renamed.Count > 0)
            await RefreshTabsShowingAsync(AffectedTabs.ParentFolders(renamed.Select(p => p.NewFullPath)));
    }

    private bool CanExecuteUndoBatchRename() => _batchRenameService.CanUndo;

    [RelayCommand(CanExecute = nameof(CanExecuteUndoBatchRename))]
    public async Task UndoLastBatchRenameAsync()
    {
        var renamedFolders = _batchRenameService.PeekUndo()?.Where(p => p.IsDirectory).Select(p => p.NewFullPath) ?? [];
        var released = ReleaseWatchersInside(renamedFolders);
        // A big batch takes a while: say so, so nobody presses Ctrl+Z again thinking nothing happened.
        StatusMessage = "Undoing the last batch rename...";
        var result = await _batchRenameService.UndoLastBatchRenameWrapperAsync();
        CanUndoBatchRename = _batchRenameService.CanUndo;
        UndoLastBatchRenameCommand.NotifyCanExecuteChanged();

        // This undo's own renames: never another run's.
        await AfterBatchRenameAsync(released, result.Success ? result.Renamed : []);
        if (!result.Success)
        {
            StatusMessage = "The last batch rename was not undone.";
            _dialogService.ShowError("Undo Batch Rename", result.ErrorMessage ?? "Unable to undo batch rename.");
            return;
        }

        StatusMessage = $"Undid batch rename ({result.Count:N0} item(s) restored).";
    }

    [RelayCommand]
    public void ToggleOperationQueuePanel()
    {
        ShowOperationQueuePanel = !ShowOperationQueuePanel;
    }

    [RelayCommand]
    public void ClearCompletedQueueJobs()
    {
        _operationQueue.ClearFinishedJobs();
    }

    [RelayCommand]
    public void ToggleShowAllQueueJobs()
    {
        ShowAllQueueJobs = !ShowAllQueueJobs;
    }

    [RelayCommand]
    public async Task CopySelectedAsync()
    {
        if (ActiveTab is null || ActiveTab.SelectedItems.Count == 0)
            return;

        var paths = ActiveTab.SelectedItems.Select(i => i.FullPath).ToList();
        if (!await _fileOperationService.SetClipboardFilesAsync(paths, isCut: false))
        {
            StatusMessage = $"Nothing copied. {ClipboardAccess.BusyMessage}";
            return;
        }

        _activeCutPaths = null;
        UpdateCutVisualsAcrossTabs();
        StatusMessage = $"Copied {paths.Count:N0} item{(paths.Count == 1 ? "" : "s")} to clipboard.";
    }

    [RelayCommand]
    public async Task CutSelectedAsync()
    {
        if (ActiveTab is null || ActiveTab.SelectedItems.Count == 0)
            return;

        var paths = ActiveTab.SelectedItems.Select(i => i.FullPath).ToList();
        if (!await _fileOperationService.SetClipboardFilesAsync(paths, isCut: true))
        {
            StatusMessage = $"Nothing cut. {ClipboardAccess.BusyMessage}";
            return;
        }

        _activeCutPaths = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        UpdateCutVisualsAcrossTabs();
        StatusMessage = $"Cut {paths.Count:N0} item{(paths.Count == 1 ? "" : "s")} — press Ctrl+V in destination.";
    }

    [RelayCommand]
    public async Task PasteAsync()
    {
        if (ActiveTab is null || ActiveTab.IsSearchTab || string.IsNullOrWhiteSpace(ActiveTab.CurrentPath))
            return;

        string destination = ActiveTab.CurrentPath;
        var (paths, isCut, busy) = await _fileOperationService.GetClipboardFilesAsync();
        if (busy)
        {
            StatusMessage = $"Nothing pasted. {ClipboardAccess.BusyMessage}";
            return;
        }

        if (paths.Count == 0)
        {
            StatusMessage = "Clipboard does not contain any files or folders.";
            return;
        }

        if (isCut && _cutPastesRunning.Any(running => PathValidator.SamePathSet(running.SourcePaths, paths)))
        {
            StatusMessage = "Nothing pasted. Those items are already being moved.";
            return;
        }

        var job = QueueTransfer(paths, destination, isMove: isCut);

        if (isCut)
        {
            // Like Explorer, the paste uses the cut up, but only once the move has finished: if it fails or is
            // cancelled, what is left stays cut and can be pasted again.
            _cutPastesRunning.Add(job);
            _ = ReleaseCutAfterMoveAsync(job, _activeCutPaths);
        }
    }

    /// <summary>
    /// After the move a cut was pasted into: clears the cut from the clipboard, or keeps just the items that did not
    /// move. A clipboard that something else was cut or copied to in the meantime is left alone. UI thread.
    /// </summary>
    private async Task ReleaseCutAfterMoveAsync(FileOperationJob job, HashSet<string>? cutShown)
    {
        try
        {
            await job.Finished;
            IReadOnlyList<string> notDone = job.SourcesNotDone;
            List<string> left = notDone.Count == 0
                ? []
                : await Task.Run(() => notDone.Where(p => File.Exists(p) || Directory.Exists(p)).ToList());

            var (clipboardPaths, clipboardIsCut, busy) = await _fileOperationService.GetClipboardFilesAsync();
            bool stillThisCut = !busy && clipboardIsCut && PathValidator.SamePathSet(clipboardPaths, job.SourcePaths);
            if (stillThisCut)
            {
                // Best effort: a busy clipboard only means the cut files stay listed there.
                if (left.Count == 0)
                    await ClipboardAccess.TryRunAsync(Clipboard.Clear);
                else
                    await _fileOperationService.SetClipboardFilesAsync(left, isCut: true);
            }

            if (ReferenceEquals(_activeCutPaths, cutShown))
            {
                _activeCutPaths = stillThisCut && left.Count > 0
                    ? new HashSet<string>(left, StringComparer.OrdinalIgnoreCase)
                    : null;
                UpdateCutVisualsAcrossTabs();
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Clipboard", "Could not update the clipboard after a cut and paste.", ex);
        }
        finally
        {
            _cutPastesRunning.Remove(job);
        }
    }

    private async Task CopyTextAsync(string text, string doneMessage)
    {
        StatusMessage = await ClipboardAccess.TryRunAsync(() => Clipboard.SetText(text))
            ? doneMessage
            : $"Nothing copied. {ClipboardAccess.BusyMessage}";
    }

    /// <summary>Every copy and move goes through the queue (one engine: <see cref="FileOperationQueue"/>).</summary>
    public FileOperationJob QueueTransfer(IReadOnlyList<string> sourcePaths, string destinationPath, bool isMove)
    {
        var job = _operationQueue.EnqueueTransfer(sourcePaths, destinationPath, isMove);
        ShowOperationQueuePanel = true;
        StatusMessage = $"Queued: {job.Title}";
        return job;
    }

    [RelayCommand]
    public async Task DeleteToRecycleBinAsync()
    {
        await ExecuteDeleteAsync(permanent: false);
    }

    [RelayCommand]
    public async Task DeletePermanentlyAsync()
    {
        await ExecuteDeleteAsync(permanent: true);
    }

    private async Task ExecuteDeleteAsync(bool permanent)
    {
        if (ActiveTab is null || ActiveTab.SelectedItems.Count == 0)
            return;

        if (IsOperationBusy || _deleteStarting)
        {
            StatusMessage = "A delete is still running. Wait for it to finish, or press Cancel.";
            return;
        }

        // Set before the first await: a second Delete pressed while the network check below runs must not start a
        // second delete (and a second confirmation) for the same items.
        _deleteStarting = true;
        try
        {
            await ConfirmAndDeleteAsync(permanent);
        }
        finally
        {
            _deleteStarting = false;
        }
    }

    private bool _deleteStarting;

    private async Task ConfirmAndDeleteAsync(bool permanent)
    {
        if (ActiveTab is null)
            return;

        var selected = ActiveTab.SelectedItems.ToList();
        // Shared folders, mapped drives and removable drives have no Recycle Bin, so a delete there is always permanent
        // and asks as one (the shell would otherwise destroy the items after its own prompt while Orbit said "recycled").
        bool noRecycleBin = await NetworkPaths.AnyWithoutRecycleBinAsync(selected.Select(s => s.FullPath));
        bool effectivePermanent = permanent || noRecycleBin;
        bool containsSystemOrReadOnly = selected.Any(i => i.IsSystem || i.IsReadOnly);

        if (effectivePermanent || _settingsService.Current.ConfirmRecycleBinDelete || containsSystemOrReadOnly)
        {
            string subject = selected.Count == 1
                ? $"'{selected[0].Name}'"
                : $"{selected.Count:N0} selected items";

            string warning = effectivePermanent
                ? $"Are you sure you want to PERMANENTLY delete {subject}?{(noRecycleBin && !permanent ? "\n\nNote: Network locations (shared folders and mapped drives) and removable drives (USB flash drives, memory cards) have no Recycle Bin." : "")}\n\nThis action cannot be undone."
                : $"Move {subject} to the Windows Recycle Bin?";

            if (containsSystemOrReadOnly)
                warning += "\n\nWarning: Selection includes read-only or system items.";

            bool confirmed = _dialogService.ConfirmAction(
                effectivePermanent ? "Permanent Delete" : "Move to Recycle Bin",
                warning,
                effectivePermanent ? "Delete Permanently" : "Move to Recycle Bin",
                isDanger: effectivePermanent);

            if (!confirmed)
                return;
        }

        var cts = CancellationHelper.Replace(ref _operationCts);

        IsOperationBusy = true;
        _deleteRunning = true;
        var progress = new Progress<string>(msg => StatusMessage = msg);

        try
        {
            var paths = selected.Select(s => s.FullPath).ToList();
            FileOperationResult result = await _fileOperationService.DeleteItemsAsync(
                paths,
                permanent: effectivePermanent,
                statusProgress: progress,
                cancellationToken: cts.Token);

            // Drop the deleted rows in place. Reloading every open tab and rebuilding the drive list and folder
            // tree here made each delete slower (and collapsed the tree); the folder watchers reconcile anyway.
            var removed = new HashSet<string>(result.RemovedPaths, StringComparer.OrdinalIgnoreCase);
            foreach (var tab in GetAllOpenTabs())
                tab.RemoveEntries(removed);
            UpdateDriveSpaceSummary(ActiveTab?.CurrentPath);

            // Every folder left half deleted, by an error or by Stop, is named on the status line: a folder stopped by
            // Stop has no error of its own, and the error list below is cut at 10.
            string partly = DeleteSummary.PartlyDeletedNote(result.PartlyDeletedNames);
            if (result.HasErrors)
            {
                StatusMessage = $"{(result.IsCancelled ? "Delete stopped" : "Delete finished")} with {result.Errors.Count} error(s). {DeleteSummary.Describe(result, "item")}.{partly}";
                string more = result.Errors.Count > 10 ? $"{Environment.NewLine}...and {result.Errors.Count - 10:N0} more error(s)." : string.Empty;
                _dialogService.ShowError("Delete Error", string.Join(Environment.NewLine, result.Errors.Take(10)) + more);
            }
            else if (result.IsCancelled)
            {
                StatusMessage = $"Delete stopped: {result.SucceededCount:N0} of {paths.Count:N0} item{(paths.Count == 1 ? "" : "s")} removed.{partly}";
            }
            else
            {
                // Built from what happened to each item, not from what was asked: a link is removed, not recycled.
                StatusMessage = DeleteSummary.Describe(result, "item") + ".";
            }
        }
        finally
        {
            CancellationHelper.Release(ref _operationCts, cts);
            IsOperationBusy = false;
            _deleteRunning = false;
        }
    }

    private bool _deleteRunning;
    private bool _stopRunningWorkConfirmed;

    /// <summary>What closing Orbit now would stop, e.g. "2 copy or move jobs are", or null when nothing is running.</summary>
    public string? DescribeRunningWork()
    {
        int jobs = _operationQueue.ActiveJobCount;
        var parts = new List<string>(2);
        if (jobs > 0)
            parts.Add(jobs == 1 ? "a copy or move" : $"{jobs:N0} copy or move jobs");
        if (_deleteRunning)
            parts.Add("a delete");
        return parts.Count == 0 ? null : string.Join(" and ", parts);
    }

    /// <summary>
    /// Asks before closing (or updating) cancels running copies, moves or a delete. True means go ahead; asked
    /// once, so the window closing for an update does not ask again.
    /// </summary>
    public bool ConfirmStopRunningWork(bool forUpdate)
    {
        if (_stopRunningWorkConfirmed)
            return true;

        string? work = DescribeRunningWork();
        if (work is null)
            return true;

        string verb = forUpdate ? "Updating" : "Closing";
        bool confirmed = _dialogService.ConfirmAction(
            forUpdate ? "Update Orbit" : "Close Orbit",
            $"Orbit is still running {work}.\n\n{verb} now cancels it: what is already done stays, the file being " +
            "copied right now is removed, and the rest is left where it was.\n\nKeep Orbit open to let it finish.",
            forUpdate ? "Cancel and Update" : "Cancel and Close",
            isDanger: true,
            cancelButtonLabel: "Keep Orbit Open");
        _stopRunningWorkConfirmed = confirmed;
        return confirmed;
    }

    /// <summary>True while copies or moves are queued or running.</summary>
    public bool HasActiveTransfers => _operationQueue.ActiveJobCount > 0;

    /// <summary>Cancels every copy and move and waits briefly for the current one to remove its half-written file.</summary>
    public Task StopTransfersAsync() => _operationQueue.CancelAllAsync(TimeSpan.FromSeconds(3));

    /// <summary>Cancels the running delete. Searches are stopped from their own tab (Stop search).</summary>
    [RelayCommand]
    public void CancelActiveOperation()
    {
        CancellationHelper.SafeCancel(_operationCts);
    }

    [RelayCommand]
    public void SelectAll()
    {
        RequestSelectAllInActiveList?.Invoke();
    }

    // ─── Color Tags & File Notes ───────────────────────────────────────────────

    [RelayCommand]
    public void SetColorTag(string? colorHex)
    {
        if (ActiveTab is null || ActiveTab.SelectedItems.Count == 0)
            return;

        string? normalizedHex = string.IsNullOrWhiteSpace(colorHex) ? null : colorHex;
        foreach (var item in ActiveTab.SelectedItems)
            item.ColorTagHex = normalizedHex;
        _metadataService.SetColorTags(ActiveTab.SelectedItems.Select(i => i.FullPath), normalizedHex); // one save for all

        StatusMessage = normalizedHex is null ? "Cleared color tag." : "Applied color tag.";
    }

    /// <summary>
    /// Saves the note box to the item it was typed for (not to whatever is selected by now). "Saved" only when the file
    /// holds it: a write that failed (also on the focus loss of this very click) is tried again here.
    /// </summary>
    [RelayCommand]
    public void SaveSelectedItemNote()
    {
        if (NoteBox.ItemPath is not { } path)
            return;

        if (NoteBox.Save() is { } saved)
            AfterNoteSaved(saved);
        else
            StatusMessage = $"Saved note for '{Path.GetFileName(path)}'.";
    }

    /// <summary>Saves text typed in the note box to its item, if there is any (the box lost the focus, the app exits).</summary>
    public void CommitNote() => AfterNoteSaved(NoteBox.Commit());

    private void ShowNoteFor(FileEntryItem? item) => AfterNoteSaved(NoteBox.ShowFor(item?.FullPath));

    private void AfterNoteSaved(SavedNote? saved)
    {
        if (saved is not { } s)
            return;

        // Listed items show their note (a tooltip, the tag filter); keep them in step with the store.
        foreach (var tab in GetAllOpenTabs())
        {
            foreach (var item in tab.GetAllLoadedItems())
            {
                if (string.Equals(item.FullPath, s.ItemPath, StringComparison.OrdinalIgnoreCase))
                    item.Note = s.Note;
            }
        }

        string name = Path.GetFileName(s.ItemPath) is { Length: > 0 } n ? n : s.ItemPath;
        StatusMessage = s.Written
            ? $"Saved note for '{name}'."
            : $"Could not write the note for '{name}' to disk (see the log). It is kept until Orbit closes.";
    }

    /// <summary>Renamed or moved items take their tags and notes along, and the note box follows its item.</summary>
    private void MoveItemMetadata(IEnumerable<(string From, string To)> moves)
    {
        var list = moves.ToList();
        _metadataService.MovePaths(list);
        NoteBox.FollowMoves(list);
    }

    // ─── Path Copy Helpers ─────────────────────────────────────────────────────

    [RelayCommand]
    public async Task CopyFullPathAsync()
    {
        if (ActiveTab is null)
            return;

        string text = ActiveTab.SelectedItems.Count > 0
            ? string.Join(Environment.NewLine, ActiveTab.SelectedItems.Select(i => i.FullPath))
            : ActiveTab.CurrentPath;

        if (!string.IsNullOrEmpty(text))
            await CopyTextAsync(text, "Copied full path(s) to clipboard.");
    }

    [RelayCommand]
    public async Task CopyFileNameAsync()
    {
        if (ActiveTab is null || ActiveTab.SelectedItems.Count == 0)
            return;

        string text = string.Join(Environment.NewLine, ActiveTab.SelectedItems.Select(i => i.Name));
        await CopyTextAsync(text, $"Copied {ActiveTab.SelectedItems.Count:N0} filename(s) to clipboard.");
    }

    [RelayCommand]
    public async Task CopyRelativePathAsync()
    {
        if (ActiveTab is null || ActiveTab.SelectedItems.Count == 0 || string.IsNullOrEmpty(ActiveTab.CurrentPath))
            return;

        string baseDir = ActiveTab.CurrentPath;
        string text = string.Join(
            Environment.NewLine,
            ActiveTab.SelectedItems.Select(i => Path.GetRelativePath(baseDir, i.FullPath)));

        await CopyTextAsync(text, "Copied relative path(s) to clipboard.");
    }

    // ─── View Modes, Panels & Settings ─────────────────────────────────────────

    [RelayCommand]
    public void SetViewMode(BrowserViewMode mode)
    {
        _settingsService.Current.DefaultViewMode = mode;
        if (ActiveTab is not null)
            ActiveTab.ViewMode = mode;
        _settingsService.Save();
        OnPropertyChanged(nameof(ActiveTab));
    }

    [RelayCommand]
    public async Task ToggleHiddenFilesAsync()
    {
        ShowHiddenFiles = !ShowHiddenFiles;
        _settingsService.Current.ShowHiddenFiles = ShowHiddenFiles;
        _settingsService.Save();

        Task drives = RefreshDrivesAndTreeAsync();
        await RefreshAllTabsAsync();
        await drives;

        StatusMessage = ShowHiddenFiles ? "Showing hidden files." : "Hidden files concealed.";
    }

    [RelayCommand]
    public void TogglePreviewPanel()
    {
        ShowPreviewPanel = !ShowPreviewPanel;
        _settingsService.Current.ShowPreviewPanel = ShowPreviewPanel;
        _settingsService.Save();

        if (ShowPreviewPanel && ActiveTab is not null)
            QueuePreviewRefresh();
    }

    [RelayCommand]
    public void ToggleSidebar()
    {
        ShowSidebar = !ShowSidebar;
        _settingsService.Current.ShowSidebar = ShowSidebar;
        _settingsService.Save();
    }

    [RelayCommand]
    public void ToggleTheme()
    {
        CurrentTheme = CurrentTheme == AppThemeMode.Dark ? AppThemeMode.Light : AppThemeMode.Dark;
        _themeService.ApplyTheme(CurrentTheme);
        _settingsService.Current.Theme = CurrentTheme;
        _settingsService.Save();
        StatusMessage = $"Switched to {CurrentTheme} theme.";
    }

    [RelayCommand]
    public async Task OpenSettingsAsync()
    {
        bool previousHidden = _settingsService.Current.ShowHiddenFiles;
        bool previousSystem = _settingsService.Current.ShowSystemFiles;

        // The dialog previews theme and accent live and puts the saved ones back when it is cancelled.
        bool saved = _dialogService.ShowSettingsDialog(
            _settingsService.Current,
            _shortcutService,
            _pathsService);

        if (!saved)
            return;

        ShowHiddenFiles = _settingsService.Current.ShowHiddenFiles;
        ShowSidebar = _settingsService.Current.ShowSidebar;
        ShowPreviewPanel = _settingsService.Current.ShowPreviewPanel;
        ShowToolbarTextLabels = _settingsService.Current.ShowToolbarTextLabels;
        ShowToolbarBatchRename = _settingsService.Current.ShowToolbarBatchRename;
        ShowToolbarSearch = _settingsService.Current.ShowToolbarSearch;
        ShowToolbarDualPane = _settingsService.Current.ShowToolbarDualPane;
        ShowToolbarToolsMenu = _settingsService.Current.ShowToolbarToolsMenu;

        CurrentTheme = _settingsService.Current.Theme;
        if (_themeService.CurrentTheme != CurrentTheme || _themeService.CurrentAccent != _settingsService.Current.Accent)
            _themeService.ApplyTheme(CurrentTheme, _settingsService.Current.Accent);

        _settingsService.Save();

        if (previousHidden != _settingsService.Current.ShowHiddenFiles ||
            previousSystem != _settingsService.Current.ShowSystemFiles)
        {
            Task drives = RefreshDrivesAndTreeAsync();
            await RefreshAllTabsAsync();
            await drives;
        }

        StatusMessage = "Settings saved.";
    }

    // ─── Productivity Modules (Checksums, Duplicate Finder, Folder Size) ───────

    [RelayCommand]
    public async Task OpenChecksumToolAsync()
    {
        if (ActiveTab is null)
            return;

        var selectedFiles = new List<string>();
        foreach (string path in ActiveTab.SelectedItems.Where(i => !i.IsDirectory).Select(i => i.FullPath).ToList())
        {
            if (await PathProbe.GetKindAsync(path) == PathKind.File) // off the UI thread; an offline share answers once
                selectedFiles.Add(path);
        }

        if (selectedFiles.Count == 0)
        {
            StatusMessage = "Select one or more files to calculate MD5 / SHA checksums.";
            _dialogService.ShowError("Checksum Calculator", "Please select at least one file (not a folder) in the browser first.");
            return;
        }

        _dialogService.ShowChecksumDialog(_checksumService, selectedFiles);
        StatusMessage = $"Inspected checksums for {selectedFiles.Count:N0} file(s).";
    }

    [RelayCommand]
    public async Task OpenDuplicateFinderAsync()
    {
        string? targetFolder = await ResolveTargetFolderForToolAsync();
        if (targetFolder is null)
        {
            StatusMessage = "Open or select a valid folder to scan for duplicates.";
            return;
        }

        // The dialog stays open until its deletes are done, so this is what it really removed: the folders that
        // lost files reload, wherever the dialog scanned.
        var removed = _dialogService.ShowDuplicateFinderDialog(
            _duplicateFinderService,
            _fileOperationService,
            targetFolder,
            _settingsService.Current.ShowHiddenFiles);

        if (removed.Count > 0)
        {
            await RefreshTabsShowingAsync(AffectedTabs.ParentFolders(removed));
            StatusMessage = "Refreshed tabs after duplicate cleanup.";
        }
    }

    [RelayCommand]
    public async Task OpenFolderSizeAnalyzerAsync()
    {
        var pane = ActivePane; // a folder opened from the analyzer goes to the pane it was started in
        string? targetFolder = await ResolveTargetFolderForToolAsync();
        if (targetFolder is null)
        {
            StatusMessage = "Open or select a valid folder to analyze disk usage.";
            return;
        }

        string? requestedTabPath = _dialogService.ShowFolderSizeDialog(_folderSizeAnalyzerService, targetFolder);
        if (!string.IsNullOrWhiteSpace(requestedTabPath))
        {
            await pane.OpenInNewTabAsync(requestedTabPath);
            StatusMessage = $"Opened '{requestedTabPath}' in new tab.";
        }
    }

    /// <summary>The selected folder, else the open one, else the start folder: the first that answers (checked off the UI thread).</summary>
    private async Task<string?> ResolveTargetFolderForToolAsync()
    {
        string?[] candidates =
        [
            ActiveTab?.SelectedItem is { IsDirectory: true } selectedDir ? selectedDir.FullPath : null,
            ActiveTab is { IsUnavailable: false } ? ActiveTab.CurrentPath : null,
            _settingsService.Current.DefaultStartPath
        ];

        foreach (string? candidate in candidates)
        {
            if (await PathProbe.DirectoryExistsAsync(candidate))
                return candidate;
        }

        return null;
    }

    // ─── Image Preview Zoom Controls ───────────────────────────────────────────

    [RelayCommand]
    public void ZoomInPreview()
    {
        IsFitToPanel = false;
        ImageZoom = Math.Clamp(Math.Round(ImageZoom + 0.25, 2), 0.25, 6.0);
    }

    [RelayCommand]
    public void ZoomOutPreview()
    {
        IsFitToPanel = false;
        ImageZoom = Math.Clamp(Math.Round(ImageZoom - 0.25, 2), 0.25, 6.0);
    }

    [RelayCommand]
    public void FitPreviewToPanel()
    {
        IsFitToPanel = true;
        ImageZoom = 1.0;
    }

    [RelayCommand]
    public void ActualSizePreview()
    {
        IsFitToPanel = false;
        ImageZoom = 1.0;
    }

    // ─── Session Persistence & Internal Helpers ────────────────────────────────

    public AppSessionState BuildCurrentSessionState()
    {
        return new AppSessionState
        {
            IsDualPane = IsDualPane,
            SplitOrientation = SplitOrientation,
            VerticalSplitRatio = VerticalSplitRatio,
            HorizontalSplitRatio = HorizontalSplitRatio,
            ActivePaneId = ActivePane.PaneId,
            IsSyncNavigationEnabled = IsSyncNavigationEnabled,
            LeftPane = LeftPane.ToSessionState(),
            RightPane = RightPane.ToSessionState()
        };
    }

    /// <summary>
    /// Restores a saved session or workspace. With <paramref name="waitForLoads"/> false it returns as soon as the
    /// tabs exist; their folders keep loading in the background.
    /// </summary>
    public async Task ApplySessionStateAsync(AppSessionState session, bool waitForLoads = true)
    {
        session.Sanitize();
        string fallback = _settingsService.Current.DefaultStartPath;
        IsDualPane = session.IsDualPane;
        SplitOrientation = session.SplitOrientation;
        VerticalSplitRatio = AppSessionState.ClampSplitRatio(session.VerticalSplitRatio);
        HorizontalSplitRatio = AppSessionState.ClampSplitRatio(session.HorizontalSplitRatio);
        IsSyncNavigationEnabled = session.IsSyncNavigationEnabled;

        await LeftPane.RestoreSessionAsync(session.LeftPane, fallback, waitForLoads);
        await RightPane.RestoreSessionAsync(session.RightPane, fallback, waitForLoads);

        if (IsDualPane && string.Equals(session.ActivePaneId, "Right", StringComparison.OrdinalIgnoreCase))
            ActivatePane(RightPane);
        else
            ActivatePane(LeftPane);
    }

    public void SaveSessionAndSettings(double width, double height, double left, double top, bool isMaximized, double sidebarWidth, double previewWidth)
    {
        CommitNote(); // a note being typed is saved to its item on exit
        AppSettings s = _settingsService.Current;
        if (!isMaximized)
        {
            s.WindowWidth = width;
            s.WindowHeight = height;
            s.WindowLeft = left;
            s.WindowTop = top;
        }
        s.IsWindowMaximized = isMaximized;
        if (sidebarWidth >= 160)
            s.SidebarWidth = sidebarWidth;
        if (previewWidth >= 200)
            s.PreviewPanelWidth = previewWidth;

        s.LastOpenTabs = LeftPane.Tabs
            .Where(t => !t.IsSearchTab && !string.IsNullOrWhiteSpace(t.CurrentPath))
            .Select(t => t.CurrentPath)
            .ToList();
        s.ActiveTabIndex = LeftPane.ActiveTab is not null ? Math.Max(0, LeftPane.Tabs.IndexOf(LeftPane.ActiveTab)) : 0;

        _settingsService.Save();
        _sessionService.SaveSession(BuildCurrentSessionState());
    }

    // ─── Session autosave ─────────────────────────────────────────────────────

    /// <summary>
    /// From here on every tab and layout change is saved within about a second (and everything else every few
    /// seconds), so the tabs survive a crash, a forced kill or a Windows restart, not only a normal close.
    /// </summary>
    private void StartSessionAutoSave()
    {
        if (_disposed || _sessionAutoSaver is not null || Application.Current?.Dispatcher is not { } dispatcher)
            return;

        SyncSessionWatchedTabs();
        _sessionAutoSaver = new SessionAutoSaver(_sessionService, BuildCurrentSessionState, _logger, dispatcher);
        _sessionAutoSaver.Start();
    }

    private void OnSessionLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not null && SessionLayoutProperties.Contains(e.PropertyName))
            _sessionAutoSaver?.RequestSave();
    }

    private void OnPaneTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SyncSessionWatchedTabs();
        _sessionAutoSaver?.RequestSave(); // opened, closed, reordered
    }

    private void OnTabSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not null && SessionTabProperties.Contains(e.PropertyName))
            _sessionAutoSaver?.RequestSave();
    }

    /// <summary>Watches exactly the open tabs (a Reset from Tabs.Clear() does not list the removed ones).</summary>
    private void SyncSessionWatchedTabs()
    {
        var open = GetAllOpenTabs().ToHashSet();
        foreach (var gone in _sessionWatchedTabs.Where(t => !open.Contains(t)).ToList())
        {
            gone.PropertyChanged -= OnTabSessionPropertyChanged;
            _sessionWatchedTabs.Remove(gone);
        }

        foreach (var tab in open)
        {
            if (_sessionWatchedTabs.Add(tab))
                tab.PropertyChanged += OnTabSessionPropertyChanged;
        }
    }

    /// <summary>Reloads every open folder tab, all at once: for settings that change what every list shows.</summary>
    public async Task RefreshAllTabsAsync()
    {
        _thumbnailService.ClearCache();
        _previewKey = null;
        await Task.WhenAll(GetAllOpenTabs().Select(tab => tab.RefreshAsync(preserveSelection: true)));
    }

    /// <summary>
    /// Reloads, all at once, only the folder tabs a file operation changed (see <see cref="AffectedTabs.ShouldReload"/>);
    /// a tab on an offline share elsewhere no longer holds them up. The folder watchers catch anything else.
    /// </summary>
    /// <param name="select">Items a tab should select instead of keeping its selection (null: keep it).</param>
    private async Task RefreshTabsShowingAsync(
        IReadOnlyCollection<string?> changedFolders,
        IReadOnlyCollection<string>? removedTrees = null,
        Func<BrowserTabViewModel, IReadOnlyList<string>?>? select = null)
    {
        // A replacement can have the same size and timestamp as the previous file.
        _thumbnailService.ClearCache();
        if (_previewKey is { } previewed && PreviewedFileTouched(previewed.Path, changedFolders, removedTrees))
            _previewKey = null; // decoded again; an operation elsewhere leaves the preview and its zoom alone
        var tabs = GetAllOpenTabs()
            .Where(t => !t.IsSearchTab && AffectedTabs.ShouldReload(t.CurrentPath, t.IsLoading, changedFolders, removedTrees))
            .ToList();
        await Task.WhenAll(tabs.Select(tab => select?.Invoke(tab) is { Count: > 0 } paths
            ? tab.RefreshAsync(preserveSelection: false, explicitSelectPaths: paths)
            : tab.RefreshAsync(preserveSelection: true)));
    }

    /// <summary>After a queued copy or move: tags follow what moved, and the folders it touched reload.</summary>
    private Task AfterTransferJobAsync(FileOperationJob job)
    {
        if (job.IsMove && job.MovedItems is { Count: > 0 } moved)
            MoveItemMetadata(moved);

        // Like Explorer: what a copy, move or drop just made ends up selected in the folder it landed in.
        var created = job.CreatedPaths.ToList();
        var changed = new List<string?> { job.DestinationDirectory };
        if (job.IsMove)
            changed.AddRange(AffectedTabs.ParentFolders(job.SourcePaths));
        return RefreshTabsShowingAsync(
            changed,
            removedTrees: job.IsMove ? job.SourcePaths : null,
            select: tab => PathValidator.PathsEqual(tab.CurrentPath, job.DestinationDirectory) ? created : null);
    }

    /// <summary>
    /// Tabs showing a folder that was renamed or moved, or a folder inside it, go to its new place; an open heading into
    /// it goes on there. A tab opening a folder elsewhere is not pulled back (see <see cref="BrowserTabViewModel.FollowMovedFolderAsync"/>).
    /// </summary>
    private void FollowRenamedFolder(string oldPath, string newPath) => FollowRenamedFolders([(oldPath, newPath)]);

    /// <summary>
    /// <see cref="FollowRenamedFolder"/> for folders renamed at once (a batch rename and its undo): each tab gets them
    /// all in one call, so a batch that shifts names along or swaps two sends a tab to its own folder's new name.
    /// </summary>
    private void FollowRenamedFolders(IReadOnlyCollection<(string From, string To)> moves)
    {
        if (moves.Count == 0)
            return;
        foreach (var tab in GetAllOpenTabs().ToList())
            _ = tab.FollowMovedFoldersAsync(moves);
    }

    /// <summary>
    /// Lets go of the folder watchers of tabs showing these folders or a folder inside them: Windows refuses to
    /// rename a folder while a watcher has it open. Returns the tabs, to hand to <see cref="AfterFolderRenames"/>.
    /// </summary>
    private List<BrowserTabViewModel> ReleaseWatchersInside(IEnumerable<string> folders)
    {
        var released = folders.SelectMany(TabsInside).Distinct().ToList();
        foreach (var tab in released)
            tab.ReleaseWatcher();
        return released;
    }

    /// <summary>
    /// Tabs inside a folder that was renamed follow it, and an open heading into one goes on to its new place, even when
    /// no tab showed it (nothing was released); the other released tabs (the rename failed or was cancelled) reload,
    /// which watches their folder again.
    /// </summary>
    private void AfterFolderRenames(IReadOnlyList<BrowserTabViewModel> released, IEnumerable<(string From, string To)> renamedFolders)
    {
        // All of a batch's renames happened at once: the tabs inside them are taken before any tab follows, and every tab
        // follows them in one step (one by one, a tab in 01 of 01->02, 02->03 went on to 03).
        var moves = renamedFolders.ToList();
        var followed = moves.SelectMany(m => TabsInside(m.From)).ToHashSet();
        FollowRenamedFolders(moves);

        foreach (var tab in released)
        {
            if (!followed.Contains(tab))
                _ = tab.RefreshAsync(preserveSelection: true);
        }
    }

    /// <summary>Folder tabs showing <paramref name="folder"/> or a folder inside it.</summary>
    private List<BrowserTabViewModel> TabsInside(string folder) =>
        GetAllOpenTabs()
            .Where(t => !t.IsSearchTab && !string.IsNullOrEmpty(t.CurrentPath) && PathValidator.IsSameOrSubPath(folder, t.CurrentPath))
            .ToList();

    private IEnumerable<BrowserTabViewModel> GetAllOpenTabs()
    {
        foreach (var t in LeftPane.Tabs)
            yield return t;
        foreach (var t in RightPane.Tabs)
            yield return t;
    }

    /// <summary>An operation changed the folder the previewed file is in, or moved it away.</summary>
    private static bool PreviewedFileTouched(string path, IReadOnlyCollection<string?> changedFolders, IReadOnlyCollection<string>? removedTrees)
    {
        string? parent = PathValidator.GetParentDirectoryPath(path);
        return changedFolders.Any(f => f is not null && (PathValidator.PathsEqual(f, parent) || PathValidator.PathsEqual(f, path)))
            || removedTrees?.Any(t => PathValidator.IsSameOrSubPath(t, path)) == true;
    }

    /// <summary>
    /// One action reports the selection more than once in one dispatcher operation: the tab and the list both report
    /// a click, a tab switch swaps the rows, and a selection may be cleared and put back on the new items of a reload.
    /// The preview and the note box follow the selection as it stands once that operation is done. Normal priority runs
    /// ahead of input and rendering, so a click still previews at once.
    /// </summary>
    private void QueuePreviewRefresh()
    {
        if (Application.Current?.Dispatcher is not { } dispatcher)
        {
            _ = RefreshPreviewAsync(ActiveTab?.SelectedItem);
            return;
        }

        if (_previewQueued)
            return;
        _previewQueued = true;
        dispatcher.BeginInvoke(() =>
        {
            _previewQueued = false;
            if (!_disposed)
                _ = RefreshPreviewAsync(ActiveTab?.SelectedItem);
        }, DispatcherPriority.Normal);
    }

    private async Task RefreshPreviewAsync(FileEntryItem? selected)
    {
        ShowNoteFor(selected); // text typed for the item left is saved to that item first

        if (!ShowPreviewPanel || selected is null)
        {
            // Clear (not just dispose) the previous source: leaving a disposed instance in the field made the
            // next selection and MainViewModel.Dispose() throw ObjectDisposedException.
            CancellationHelper.CancelAndClear(ref _previewCts);
            _previewKey = null;
            CurrentPreview = new FilePreviewData { Kind = PreviewKind.None };
            return;
        }

        // The same, unchanged file: a reload's new item for it, or the second report of one click (the tab and the
        // list both report it). Its preview and zoom stay. Checked before the timing below: a reload in the background
        // is not the selection moving.
        if (_previewKey is { } shown && PathValidator.PathsEqual(shown.Path, selected.FullPath) &&
            shown.Size == selected.SizeBytes && shown.Modified == selected.ModifiedTime)
            return;

        CancellationHelper.CancelAndClear(ref _previewCts);

        // A single click previews at once; a selection that is still moving waits until it stops.
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        bool selectionMoving = _lastPreviewRequest != 0 &&
            System.Diagnostics.Stopwatch.GetElapsedTime(_lastPreviewRequest, now) < PreviewMovingWindow;
        _lastPreviewRequest = now;

        var cts = CancellationHelper.Replace(ref _previewCts);
        _previewKey = (selected.FullPath, selected.SizeBytes, selected.ModifiedTime);

        try
        {
            if (selectionMoving)
                await Task.Delay(PreviewSettleDelay, cts.Token);
            var data = await _previewService.LoadPreviewAsync(selected, cts.Token);
            if (!cts.IsCancellationRequested)
            {
                IsFitToPanel = true;
                ImageZoom = 1.0;
                CurrentPreview = data;
                if (data.RetryOnReload)
                    _previewKey = null; // locked, missing, unreadable or no picture: the next reload tries again
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.Error("Preview", "Preview failed to load.", ex, new { path = selected.FullPath });
            if (!cts.IsCancellationRequested)
            {
                _previewKey = null;
                CurrentPreview = new FilePreviewData { Kind = PreviewKind.None };
            }
        }
        finally
        {
            CancellationHelper.Release(ref _previewCts, cts);
        }
    }

    private void UpdateCutVisualsAcrossTabs()
    {
        foreach (var tab in GetAllOpenTabs())
            tab.MarkCutItems(_activeCutPaths);
    }

    private void UpdateDriveSpaceSummary(string? path) => _ = UpdateDriveSpaceSummaryAsync(path);

    /// <summary>
    /// Reads free space off the UI thread: a disconnected mapped drive (a restored tab on R:\ while the NAS is down)
    /// can take many seconds to report that it is not ready. Only the newest request updates the status bar.
    /// </summary>
    private async Task UpdateDriveSpaceSummaryAsync(string? path)
    {
        int version = ++_driveSummaryVersion;
        if (string.IsNullOrWhiteSpace(path))
        {
            DriveSpaceSummary = string.Empty;
            return;
        }

        string summary = string.Empty;
        try
        {
            string? root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                summary = root ?? string.Empty;
            }
            else
            {
                summary = await Task.Run(() =>
                {
                    var drive = new DriveInfo(root);
                    return drive.IsReady
                        ? $"{root.TrimEnd('\\')} • {FileSizeFormatter.FormatBytes(drive.AvailableFreeSpace)} free of {FileSizeFormatter.FormatBytes(drive.TotalSize)}"
                        : string.Empty;
                });
            }
        }
        catch
        {
        }

        if (version == _driveSummaryVersion)
            DriveSpaceSummary = summary;
    }

    private void SyncRecentFoldersFromSettings()
    {
        RecentFolders.Clear();
        foreach (string recent in _settingsService.Current.RecentFolders)
            RecentFolders.Add(recent);
    }

    // ─── Updates ───────────────────────────────────────────────────────────────

    private void ReportLastUpdateResult()
    {
        if (_updateService.TakeLastInstallResult() is not { } result)
            return;

        if (result.Succeeded)
        {
            StatusMessage = $"Updated to Orbit {result.Version}.";
        }
        else
        {
            _dialogService.ShowError(
                "Update Failed",
                $"Orbit {result.Version} could not be copied into this folder, so the previous version is still running.\n\nDetails: {UpdateService.InstallLogPath}");
        }
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        if (!_settingsService.Current.CheckForUpdatesOnStartup)
            return;

        // Let the first folder load finish before going to the network.
        await Task.Delay(TimeSpan.FromSeconds(3));
        try
        {
            AvailableUpdate = await _updateService.CheckForUpdateAsync();
            if (AvailableUpdate is not null)
                StatusMessage = $"Orbit {UpdateService.Format(AvailableUpdate.Version)} is available.";
        }
        catch (Exception ex)
        {
            // Offline or GitHub unreachable: stay quiet on startup.
            _logger.Warn("Update", "Startup update check failed.", new { ex.Message });
        }
    }

    [RelayCommand]
    public async Task CheckForUpdatesAsync()
    {
        StatusMessage = "Checking for updates...";
        try
        {
            AvailableUpdate = await _updateService.CheckForUpdateAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = "Update check failed.";
            _dialogService.ShowError(
                "Check for Updates",
                $"Could not reach GitHub to check for updates.\n\n{ex.Message}\n\nNew versions can also be downloaded from {UpdateService.ReleasesPageUrl}");
            return;
        }

        // A manual check always answers with a window; a status-bar line alone is easy to miss.
        if (AvailableUpdate is null)
        {
            StatusMessage = $"{AppVersionText} is up to date.";
            _dialogService.ShowMessage("Check for Updates", $"You have the latest version ({AppVersionText}).");
        }
        else
        {
            InstallUpdate();
        }
    }

    [RelayCommand]
    public void InstallUpdate()
    {
        if (AvailableUpdate is null)
            return;

        // Ask before the installer starts: once it runs, Orbit has to close.
        if (!ConfirmStopRunningWork(forUpdate: true))
            return;

        if (_dialogService.ShowUpdateDialog(_updateService, AvailableUpdate))
            RequestCloseForUpdate?.Invoke();
        else
            _stopRunningWorkConfirmed = false; // update put off: closing later asks again
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _driveWatcher?.Dispose();
        _driveWatcher = null;
        _folderTree?.Cancel();
        _sessionAutoSaver?.Dispose(); // the window saved the final session just before
        _sessionAutoSaver = null;
        CancellationHelper.CancelAndClear(ref _previewCts);
        CancellationHelper.CancelAndClear(ref _operationCts);
        foreach (var search in _searches.ToList())
            search.Stop();
        _thumbnails.Dispose();

        LeftPane.Dispose();
        RightPane.Dispose();
        _operationQueue.Dispose();
    }
}
