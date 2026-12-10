using CommunityToolkit.Mvvm.Input;
using OrbitFileManager.Controls;
using OrbitFileManager.Models;
using OrbitFileManager.Services;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using OrbitFileManager.ViewModels;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace OrbitFileManager;

public partial class MainWindow : Window
{
    public static readonly DependencyProperty ShowToolbarLabelsProperty = DependencyProperty.Register(
        nameof(ShowToolbarLabels),
        typeof(bool),
        typeof(MainWindow),
        new PropertyMetadata(true));

    /// <summary>
    /// The "Show button text labels" setting, except that labels are dropped while the window is too
    /// narrow for the full toolbar (e.g. dual-pane controls at the default width).
    /// </summary>
    public bool ShowToolbarLabels
    {
        get => (bool)GetValue(ShowToolbarLabelsProperty);
        set => SetValue(ShowToolbarLabelsProperty, value);
    }

    private readonly MainViewModel _viewModel;
    private readonly SettingsService _settingsService;
    private readonly ShortcutService _shortcutService;
    private readonly Dictionary<TextBlock, double> _toolbarLabelWidths = [];
    private double _savedSidebarWidth = 260;
    private double _savedPreviewWidth = 310;
    private const double PaneSplitterThickness = 8;

    public MainWindow(MainViewModel viewModel, SettingsService settingsService, ShortcutService shortcutService)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _settingsService = settingsService;
        _shortcutService = shortcutService;
        DataContext = _viewModel;

        ApplyInitialWindowPlacement(_settingsService.Current);

        SourceInitialized += (_, _) =>
        {
            ThemeService.ApplyWindowTitleBarTheme(this, _settingsService.Current.Theme == AppThemeMode.Dark);
            // Windows broadcasts WM_DEVICECHANGE when a drive (or a card in a reader) arrives or goes away.
            System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle)?.AddHook(OnWindowMessage);
        };

        _viewModel.RequestSelectAllInActiveList += () => GetActivePaneControl().SelectAllItems();
        _viewModel.RequestFocusAddressBar += () => GetActivePaneControl().FocusAddressBar();
        _viewModel.RequestFocusQuickFilter += () => GetActivePaneControl().FocusQuickFilter();
        _viewModel.RequestCloseForUpdate += Close;
        _viewModel.PropertyChanged += OnMainViewModelPropertyChanged;

        ToolbarDock.SizeChanged += (_, _) => UpdateToolbarLabelFit();
        ToolbarRightGroup.SizeChanged += (_, _) => UpdateToolbarLabelFit();
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.InitializeAsync();
        SyncColumnVisibility();
        SyncSidebarLayout();
        SyncDualPaneLayout();
        ScheduleToolbarLabelFit();
    }

    private void ScheduleToolbarLabelFit() =>
        Dispatcher.BeginInvoke(UpdateToolbarLabelFit, System.Windows.Threading.DispatcherPriority.Loaded);

    /// <summary>Hides the toolbar text labels when the left button groups would otherwise be clipped.</summary>
    private void UpdateToolbarLabelFit()
    {
        if (!IsLoaded)
            return;

        if (!_viewModel.ShowToolbarTextLabels)
        {
            ShowToolbarLabels = false;
            return;
        }

        // Width the left side needs: StackPanel children are measured unconstrained, so their sizes are real.
        double needed = 0;
        foreach (UIElement child in ToolbarDock.Children)
        {
            if (ReferenceEquals(child, ToolbarRightGroup))
                continue;

            needed += ReferenceEquals(child, ToolbarActionsPanel)
                ? ToolbarActionsPanel.Children.Cast<UIElement>().Sum(c => c.DesiredSize.Width)
                : child.DesiredSize.Width;
        }

        // While labels are hidden, add back the widths they had so we know when they fit again.
        foreach (TextBlock label in new[] { ToolbarLabelNewFolder, ToolbarLabelBatchRename, ToolbarLabelSearch, ToolbarLabelDualPane, ToolbarLabelTools })
        {
            if (label.IsVisible)
                _toolbarLabelWidths[label] = label.DesiredSize.Width;
            else if (!ShowToolbarLabels &&
                     label.Parent is FrameworkElement { Parent: UIElement { Visibility: Visibility.Visible } } &&
                     _toolbarLabelWidths.TryGetValue(label, out double width))
                needed += width;
        }

        double available = ToolbarDock.ActualWidth - ToolbarRightGroup.ActualWidth;
        ShowToolbarLabels = needed <= available;
    }

    private BrowserPaneControl GetActivePaneControl() =>
        ReferenceEquals(_viewModel.ActivePane, _viewModel.RightPane) ? RightPaneControl : LeftPaneControl;

    private void ApplyInitialWindowPlacement(AppSettings settings)
    {
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;
        _savedSidebarWidth = settings.SidebarWidth;
        _savedPreviewWidth = settings.PreviewPanelWidth;

        if (settings.WindowLeft.HasValue && settings.WindowTop.HasValue)
        {
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vWidth = SystemParameters.VirtualScreenWidth;
            double vHeight = SystemParameters.VirtualScreenHeight;

            if (settings.WindowLeft.Value >= vLeft - 50 &&
                settings.WindowLeft.Value < vLeft + vWidth - 100 &&
                settings.WindowTop.Value >= vTop - 50 &&
                settings.WindowTop.Value < vTop + vHeight - 100)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = settings.WindowLeft.Value;
                Top = settings.WindowTop.Value;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (settings.IsWindowMaximized)
            WindowState = WindowState.Maximized;
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.ShowSidebar):
            case nameof(MainViewModel.ShowPreviewPanel):
                SyncColumnVisibility();
                break;

            case nameof(MainViewModel.MiniTreeMode):
                SyncSidebarLayout();
                break;

            case nameof(MainViewModel.IsDualPane):
            case nameof(MainViewModel.SplitOrientation):
                SyncDualPaneLayout();
                ScheduleToolbarLabelFit();
                break;

            case nameof(MainViewModel.VerticalSplitRatio):
            case nameof(MainViewModel.HorizontalSplitRatio):
                SyncDualPaneLayout();
                break;

            case nameof(MainViewModel.ShowToolbarTextLabels):
            case nameof(MainViewModel.ShowToolbarBatchRename):
            case nameof(MainViewModel.ShowToolbarSearch):
            case nameof(MainViewModel.ShowToolbarDualPane):
            case nameof(MainViewModel.ShowToolbarToolsMenu):
            case nameof(MainViewModel.CanUndoBatchRename):
                ScheduleToolbarLabelFit();
                break;
        }
    }

    private void SyncColumnVisibility()
    {
        if (_viewModel.ShowSidebar)
        {
            SidebarColumn.MinWidth = 170;
            SidebarColumn.Width = new GridLength(Math.Clamp(_savedSidebarWidth, 170, 520));
            SidebarSplitterColumn.Width = new GridLength(5);
        }
        else
        {
            if (SidebarColumn.ActualWidth >= 170)
                _savedSidebarWidth = SidebarColumn.ActualWidth;
            SidebarColumn.MinWidth = 0;
            SidebarColumn.Width = new GridLength(0);
            SidebarSplitterColumn.Width = new GridLength(0);
        }

        if (_viewModel.ShowPreviewPanel)
        {
            PreviewColumn.MinWidth = 220;
            PreviewColumn.Width = new GridLength(Math.Clamp(_savedPreviewWidth, 220, 600));
            PreviewSplitterColumn.Width = new GridLength(5);
        }
        else
        {
            if (PreviewColumn.ActualWidth >= 220)
                _savedPreviewWidth = PreviewColumn.ActualWidth;
            PreviewColumn.MinWidth = 0;
            PreviewColumn.Width = new GridLength(0);
            PreviewSplitterColumn.Width = new GridLength(0);
        }
    }

    private void SyncDualPaneLayout()
    {
        if (!_viewModel.IsDualPane)
        {
            LeftPaneCol.Width = new GridLength(1, GridUnitType.Star);
            VerticalPaneSplitterCol.Width = new GridLength(0);
            RightPaneCol.MinWidth = 0;
            RightPaneCol.Width = new GridLength(0);

            TopPaneRow.Height = new GridLength(1, GridUnitType.Star);
            HorizontalPaneSplitterRow.Height = new GridLength(0);
            BottomPaneRow.MinHeight = 0;
            BottomPaneRow.Height = new GridLength(0);

            VerticalPaneSplitter.Visibility = Visibility.Collapsed;
            HorizontalPaneSplitter.Visibility = Visibility.Collapsed;
            RightPaneControl.Visibility = Visibility.Collapsed;
            return;
        }

        RightPaneControl.Visibility = Visibility.Visible;

        if (_viewModel.SplitOrientation == SplitOrientationMode.Vertical)
        {
            // Left | Right
            TopPaneRow.Height = new GridLength(1, GridUnitType.Star);
            HorizontalPaneSplitterRow.Height = new GridLength(0);
            BottomPaneRow.MinHeight = 0;
            BottomPaneRow.Height = new GridLength(0);

            double share = _viewModel.VerticalSplitRatio;
            LeftPaneCol.Width = new GridLength(share, GridUnitType.Star);
            VerticalPaneSplitterCol.Width = new GridLength(PaneSplitterThickness);
            RightPaneCol.MinWidth = 220;
            RightPaneCol.Width = new GridLength(1 - share, GridUnitType.Star);

            Grid.SetRow(RightPaneControl, 0);
            Grid.SetColumn(RightPaneControl, 2);

            HorizontalPaneSplitter.Visibility = Visibility.Collapsed;
            VerticalPaneSplitter.Visibility = Visibility.Visible;
        }
        else
        {
            // Top / Bottom
            LeftPaneCol.Width = new GridLength(1, GridUnitType.Star);
            VerticalPaneSplitterCol.Width = new GridLength(0);
            RightPaneCol.MinWidth = 0;
            RightPaneCol.Width = new GridLength(0);

            double share = _viewModel.HorizontalSplitRatio;
            TopPaneRow.Height = new GridLength(share, GridUnitType.Star);
            HorizontalPaneSplitterRow.Height = new GridLength(PaneSplitterThickness);
            BottomPaneRow.MinHeight = 160;
            BottomPaneRow.Height = new GridLength(1 - share, GridUnitType.Star);

            Grid.SetRow(RightPaneControl, 2);
            Grid.SetColumn(RightPaneControl, 0);

            VerticalPaneSplitter.Visibility = Visibility.Collapsed;
            HorizontalPaneSplitter.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Remembers where the user left the pane splitter (saved with the session).</summary>
    private void PaneSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        // The splitter has only changed the definitions so far; measure them before reading sizes.
        PanesHostGrid.UpdateLayout();

        if (ReferenceEquals(sender, VerticalPaneSplitter))
        {
            double total = LeftPaneCol.ActualWidth + RightPaneCol.ActualWidth;
            if (total > 0)
                _viewModel.VerticalSplitRatio = LeftPaneCol.ActualWidth / total;
        }
        else
        {
            double total = TopPaneRow.ActualHeight + BottomPaneRow.ActualHeight;
            if (total > 0)
                _viewModel.HorizontalSplitRatio = TopPaneRow.ActualHeight / total;
        }
    }

    private void PaneSplitter_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(sender, VerticalPaneSplitter))
            _viewModel.VerticalSplitRatio = 0.5;
        else
            _viewModel.HorizontalSplitRatio = 0.5;

        // The ratio may already be 0.5 while the panes are clamped by their minimum sizes.
        SyncDualPaneLayout();
        e.Handled = true;
    }

    private void FavoritesSection_DragOver(object sender, DragEventArgs e)
    {
        // Runs on every mouse move: no disk checks here (an item from an offline share froze the window).
        // The drop keeps only the folders.
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Link;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void FavoritesSection_Drop(object sender, DragEventArgs e)
    {
        // Favorites only point at the folders, so the source is told Link. Never leave WPF's default answer, which
        // includes Move: a source would take that as "delete your originals".
        e.Effects = DragDropEffects.None;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            _ = _viewModel.DropPathsIntoFavoritesAsync(paths);
            e.Effects = DragDropEffects.Link;
            e.Handled = true;
        }
    }

    // ─── Folder tree ───────────────────────────────────────────────────────────

    /// <summary>Share of the sidebar (below Favorites) the folder tree gets until the user drags the splitter.</summary>
    private const double DefaultSidebarTreeShare = 0.5;

    /// <summary>Sizes the lists / folder tree split from the saved share; Mini mode hides the tree and its splitter.</summary>
    private void SyncSidebarLayout()
    {
        bool showTree = !_viewModel.MiniTreeMode;
        double share = _settingsService.Current.SidebarTreeShare;

        SidebarListsRow.Height = new GridLength(showTree ? 1 - share : 1, GridUnitType.Star);
        SidebarListsRow.MinHeight = showTree ? 60 : 0;
        SidebarTreeRow.Height = showTree ? new GridLength(share, GridUnitType.Star) : new GridLength(0);
        SidebarTreeRow.MinHeight = showTree ? 90 : 0;
        SidebarTreeSplitter.Visibility = showTree ? Visibility.Visible : Visibility.Collapsed;
        FolderTreeSection.Visibility = showTree ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SidebarTreeSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        SidebarRoot.UpdateLayout();
        double total = SidebarListsRow.ActualHeight + SidebarTreeRow.ActualHeight;
        if (total <= 0)
            return;

        SaveSidebarTreeShare(SidebarTreeRow.ActualHeight / total);
    }

    private void SidebarTreeSplitter_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        SaveSidebarTreeShare(DefaultSidebarTreeShare);
        e.Handled = true;
    }

    private void SaveSidebarTreeShare(double share)
    {
        _settingsService.Current.SidebarTreeShare = Math.Clamp(share, 0.15, 0.85);
        _settingsService.Save();
        SyncSidebarLayout();
    }

    // A folder opens when the user picks it (click, arrow keys), never because the tree changed its selection by
    // itself: with virtualized rows, scrolling a selected folder out of view and back can re-select it.
    private bool _treeSelectionByUser;

    private void MarkTreeSelectionByUser()
    {
        _treeSelectionByUser = true;
        // Cleared once this input event is fully handled; the selection change it causes happens inside it.
        Dispatcher.BeginInvoke(() => _treeSelectionByUser = false, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void FolderTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            FindVisualAncestor<ToggleButton>(source) is not null ||  // the expand arrow
            FindVisualAncestor<ScrollBar>(source) is not null ||
            FindVisualAncestor<TreeViewItem>(source) is not { DataContext: FolderTreeNodeViewModel node } item ||
            string.IsNullOrEmpty(node.FullPath))
            return;

        if (item.IsSelected)
        {
            // Clicking the selected folder again opens it again (the tab may have moved on since); the selection
            // does not change, so nothing else would.
            _ = OpenTreeFolderAsync(node);
            return;
        }

        MarkTreeSelectionByUser();
    }

    /// <summary>
    /// Opens a folder of the tree in the active tab (a locked tab opens it in a new tab): Enter on a tree row, and a click
    /// on the row already highlighted. Nothing happens while the tab shows that folder (a search tab rooted at it shows
    /// its results, not the folder, also once an open from them has failed), unless it could not be shown there (then it
    /// is tried again) or the tab is on its way to another folder. Nothing happens either while that folder is still
    /// being opened (arrow keys open a row at once, and the user then presses Enter): opening it again would start a slow
    /// share's listing over, and a locked tab would get a second new tab. Once the open has reached a tab, only the
    /// active tab tells: an open it has moved on from (or a new tab closed since) is over, even while its cancelled
    /// listing is still stuck on a share that does not answer, and the row opens again.
    /// </summary>
    private Task OpenTreeFolderAsync(FolderTreeNodeViewModel? node)
    {
        if (node is null || string.IsNullOrEmpty(node.FullPath))
            return Task.CompletedTask;

        if (_viewModel.ActiveTab is { } tab)
        {
            bool shown = !tab.ShowsSearchResults && !tab.IsUnavailable && !tab.IsOpeningAnotherFolder &&
                         PathValidator.PathsEqual(tab.CurrentPath, node.FullPath);
            // The tree's own open counts only while it checks the path, whatever else the tab opens meanwhile (an earlier
            // row's open landing, Backspace); once it reaches a tab, that tab tells whether it still lists the folder.
            bool opening = tab.IsOpening(node.FullPath) ||
                           (!_treeOpen.PathChecked.IsCompleted && !_treeOpen.Open.IsCompleted && ReferenceEquals(_treeOpen.Tab, tab) &&
                            PathValidator.PathsEqual(_treeOpen.Path, node.FullPath));
            if (shown || opening)
                return Task.CompletedTask;
        }

        return OpenFromTree(node.FullPath);
    }

    // The tree's latest open, the tab it was asked from, and whether it has checked the path yet: before it reaches a
    // tab, the open checks whether the path is a file, which takes up to 2.5 s on a share that does not answer.
    private (BrowserTabViewModel? Tab, string Path, Task Open, Task PathChecked) _treeOpen =
        (null, string.Empty, Task.CompletedTask, Task.CompletedTask);

    private Task OpenFromTree(string path)
    {
        BrowserTabViewModel? tab = _viewModel.ActiveTab;
        // Made before the open: a check answered at once (a share known to be offline) reaches the tab inside the call.
        var pathChecked = new TaskCompletionSource();
        Task open = _viewModel.OpenPathAsync(path, () => pathChecked.TrySetResult());
        _treeOpen = (tab, path, open, pathChecked.Task);
        return open;
    }

    /// <summary>The tree row a key was pressed on, or the highlighted one.</summary>
    private FolderTreeNodeViewModel? TreeNodeAt(DependencyObject? source) =>
        FindVisualAncestor<TreeViewItem>(source)?.DataContext as FolderTreeNodeViewModel
        ?? FolderTreeView.SelectedItem as FolderTreeNodeViewModel;

    private void FolderTree_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            MarkTreeSelectionByUser();
    }

    private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!_treeSelectionByUser)
            return;

        _treeSelectionByUser = false;
        if (e.NewValue is FolderTreeNodeViewModel node && !string.IsNullOrWhiteSpace(node.FullPath))
            _ = OpenFromTree(node.FullPath);
    }

    private static T? FindVisualAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null)
        {
            if (element is T match)
                return match;
            element = element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return null;
    }

    private const int WM_DEVICECHANGE = 0x0219;
    private const long DBT_DEVICEARRIVAL = 0x8000;
    private const long DBT_DEVICEREMOVECOMPLETE = 0x8004;

    private IntPtr OnWindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // A volume (USB disk, card in a reader) arrived or went away: refresh the drive list and tree.
        if (msg == WM_DEVICECHANGE && wParam.ToInt64() is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE)
            _viewModel.OnDeviceChange();
        return IntPtr.Zero;
    }

    private void ToolsMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (ToolsMenuButton.ContextMenu is { } menu)
        {
            menu.PlacementTarget = ToolsMenuButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    // ─── Keys ──────────────────────────────────────────────────────────────────
    // Keys act on the active pane. After a mouse click on a button, a tab or a sidebar entry they still act on its file
    // list (the click leaves keyboard focus on the button, and Enter must not click toolbar Paste a second time); a
    // control reached with Tab or the arrow keys gets Enter. See KeyRouting for which control keeps which key.

    private bool _navigationKeyDown;                // a Tab or arrow key is being handled right now
    private IInputElement? _focusedByNavigationKey; // the element such a key moved focus to, while it keeps focus

    private void NoteNavigationKey(Key key, ModifierKeys modifiers)
    {
        bool navigation = (key is Key.Tab or Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown) &&
                          (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0;
        _navigationKeyDown = navigation;
        // WPF moves focus for Tab and the arrow keys while it handles this same key; done by the time this runs.
        if (navigation)
            Dispatcher.BeginInvoke(() => _navigationKeyDown = false, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // A click hands the keys back to the file list, also while an arrow key auto-repeats.
        _navigationKeyDown = false;
        _focusedByNavigationKey = null;
    }

    private void Window_PreviewGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // A trip through a menu or other popup changes neither: Escape brings focus back to the control it opened from.
        if (!IsInThisWindow(e.NewFocus))
            return;

        if (_navigationKeyDown)
            _focusedByNavigationKey = e.NewFocus;
        else if (!ReferenceEquals(e.NewFocus, _focusedByNavigationKey) || IsInThisWindow(e.OldFocus))
            _focusedByNavigationKey = null; // moved by a click or by code; coming back from a dialog or another window keeps it

        // Focus moved into a file list from elsewhere in this window (Tab, or code): that pane is the one keys act on now,
        // as after a click in it. Not when focus only comes back (from a dialog, a menu, another window) or moves between
        // one pane's lists (a tab or view switch), and never per key: a click on the other pane's empty space makes that
        // pane active while focus stays in this list, and the keys then act there.
        foreach (BrowserPaneControl pane in new[] { LeftPaneControl, RightPaneControl })
        {
            if (pane.ContainsFileListElement(e.NewFocus) &&
                e.OldFocus is DependencyObject old && !ReferenceEquals(old, this) && IsInThisWindow(old) &&
                !pane.ContainsFileListElement(old))
            {
                pane.MakeActivePane();
            }
        }
    }

    private bool IsInThisWindow(object? element) =>
        element is DependencyObject d && PresentationSource.FromDependencyObject(d) is { } source && ReferenceEquals(source.RootVisual, this);

    private KeyScope ClassifyKeyScope(DependencyObject? source)
    {
        if (source is TextBoxBase || Keyboard.FocusedElement is TextBoxBase)
            return KeyScope.Text;
        if (LeftPaneControl.ContainsFileListElement(source) || RightPaneControl.ContainsFileListElement(source))
            return KeyScope.FileList;
        if (ReferenceEquals(FindVisualAncestor<TreeView>(source), FolderTreeView))
            return KeyScope.Tree;
        return source is not null && ReferenceEquals(source, _focusedByNavigationKey) ? KeyScope.TabbedTo : KeyScope.Clicked;
    }

    /// <remarks>
    /// Every key this handles is marked handled before its first await: once the handler yields, the key routes on
    /// at once, and an unhandled key would reach the focused list or tree (and anything bound to it) as well.
    /// A held key does its action once (the repeats are handled and do nothing), except Ctrl+Tab, Ctrl+Shift+Tab,
    /// Alt+Left/Right/Up and Backspace.
    /// </remarks>
    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        ModifierKeys mods = Keyboard.Modifiers;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        NoteNavigationKey(key, mods);

        // A menu or other popup keeps its keys: Enter runs the menu item, not the list's selection.
        if (!IsInThisWindow(e.OriginalSource))
            return;

        var source = e.OriginalSource as DependencyObject;
        KeyScope scope = ClassifyKeyScope(source);
        bool inTextBox = scope == KeyScope.Text;

        // 1. Evaluate user-customizable shortcuts first (Data/shortcuts.json)
        bool isTypingKeyInTextBox = inTextBox &&
                                    (mods == ModifierKeys.None || mods == ModifierKeys.Shift) &&
                                    (key < Key.F1 || key > Key.F24);
        if (!isTypingKeyInTextBox)
        {
            if (_shortcutService.MatchShortcut(mods, key) is { } customAction && Enum.IsDefined(customAction))
            {
                e.Handled = true;
                if (e.IsRepeat)
                    return;
                await ExecuteShortcutActionAsync(customAction);
                return;
            }
        }

        // 2. Built-in navigation & editing shortcuts
        if (mods == ModifierKeys.Control)
        {
            switch (key)
            {
                case Key.Tab:
                    _viewModel.NextTab();
                    e.Handled = true;
                    return;
                case Key.L:
                    e.Handled = true;
                    if (!e.IsRepeat)
                        _viewModel.BeginAddressEdit();
                    return;
                case Key.N:
                    e.Handled = true;
                    if (e.IsRepeat)
                        return;
                    await _viewModel.CreateNewFileAsync();
                    return;
            }
        }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            switch (key)
            {
                case Key.Tab:
                    _viewModel.PreviousTab();
                    e.Handled = true;
                    return;
                case Key.N:
                    e.Handled = true;
                    if (e.IsRepeat)
                        return;
                    await _viewModel.CreateNewFolderAsync();
                    return;
                case Key.C:
                    e.Handled = true;
                    if (e.IsRepeat)
                        return;
                    await _viewModel.CopyFullPathAsync();
                    return;
            }
        }
        else if (mods == ModifierKeys.Alt)
        {
            switch (key)
            {
                case Key.Left:
                    e.Handled = true;
                    await _viewModel.NavigateBackAsync();
                    return;
                case Key.Right:
                    e.Handled = true;
                    await _viewModel.NavigateForwardAsync();
                    return;
                case Key.Up:
                    e.Handled = true;
                    await _viewModel.NavigateUpAsync();
                    return;
                case Key.D:
                    e.Handled = true;
                    if (!e.IsRepeat)
                        _viewModel.BeginAddressEdit();
                    return;
                case Key.Enter:
                    e.Handled = true;
                    if (!e.IsRepeat)
                        _viewModel.ShowProperties();
                    return;
            }
        }

        if (mods == ModifierKeys.None && key == Key.F5)
        {
            e.Handled = true;
            if (e.IsRepeat)
                return;
            await _viewModel.RefreshAsync();
            return;
        }

        if (inTextBox)
            return;

        // 3. Keys for the file list (Enter, Delete, F2, Ctrl+C/X/V/A/Z, Backspace), unless the focused control keeps them.
        KeyAction action = KeyRouting.ForListKey(scope, mods, key, e.IsRepeat);
        if (action == KeyAction.PassThrough)
            return;

        e.Handled = true;
        if (action == KeyAction.Swallow)
            return;
        await RunListKeyAsync(action, scope, source);
    }

    private async Task RunListKeyAsync(KeyAction action, KeyScope scope, DependencyObject? source)
    {
        switch (action)
        {
            case KeyAction.OpenSelected:
                await _viewModel.OpenSelectedAsync();
                return;
            case KeyAction.OpenTreeFolder:
                await OpenTreeFolderAsync(TreeNodeAt(source));
                return;
            case KeyAction.Delete:
                await _viewModel.DeleteToRecycleBinAsync();
                return;
            case KeyAction.DeletePermanently:
                await _viewModel.DeletePermanentlyAsync();
                return;
            case KeyAction.Rename:
                // The rename refreshes its folder after renaming; until then the list shows the old name, and a second F2
                // would rename an item that is gone.
                await RunOnceAsync(_viewModel.RenameSelectedCommand, "A rename is still running.");
                return;
            case KeyAction.NavigateUp:
                await _viewModel.NavigateUpAsync();
                return;
            case KeyAction.Copy:
                await _viewModel.CopySelectedAsync();
                return;
            case KeyAction.Cut:
                await _viewModel.CutSelectedAsync();
                return;
            case KeyAction.Paste:
                // In the tree, Ctrl+V pastes into the folder on screen only if it is the one highlighted there (a search
                // tab rooted at it shows its results, not the folder, also once an open from them has failed). The
                // "Loading..." row of a folder being listed is no folder: Enter on it opens nothing.
                if (scope == KeyScope.Tree && TreeNodeAt(source) is var node &&
                    (node is null || string.IsNullOrEmpty(node.FullPath) ||
                     _viewModel.ActiveTab is not { IsOpeningAnotherFolder: false, ShowsSearchResults: false } tab ||
                     !PathValidator.PathsEqual(tab.CurrentPath, node.FullPath)))
                {
                    _viewModel.StatusMessage = node is null || string.IsNullOrEmpty(node.FullPath)
                        ? "Nothing pasted. Open a folder first, then paste."
                        : $"Nothing pasted. The tab does not show '{node.Name}': press Enter to open it, then paste.";
                    return;
                }
                await _viewModel.PasteAsync();
                return;
            case KeyAction.SelectAll:
                _viewModel.SelectAll();
                return;
            case KeyAction.UndoBatchRename:
                await RunOnceAsync(_viewModel.UndoLastBatchRenameCommand, MainViewModel.UndoStillRunningMessage, "Nothing to undo.");
                return;
        }
    }

    /// <summary>
    /// Runs a command the way its toolbar button and menu item do: not a second time while it still runs. A second
    /// Ctrl+Z pressed during an undo used to start another undo, which found nothing left and failed.
    /// </summary>
    private async Task RunOnceAsync(IAsyncRelayCommand command, string stillRunningMessage, string? cannotRunMessage = null)
    {
        if (command.IsRunning)
        {
            _viewModel.StatusMessage = stillRunningMessage;
            return;
        }

        if (command.CanExecute(null))
            await command.ExecuteAsync(null);
        else if (cannotRunMessage is not null)
            _viewModel.StatusMessage = cannotRunMessage;
    }

    /// <remarks>
    /// The tools go through their commands (<see cref="RunOnceAsync"/>), as their toolbar buttons and menu items do. A
    /// second Ctrl+M while the last batch rename still reloads its folder planned against the old names, and Apply then
    /// failed. New tabs, reopened tabs and the toggles act on every press.
    /// </remarks>
    private async Task ExecuteShortcutActionAsync(OrbitShortcutAction action)
    {
        switch (action)
        {
            case OrbitShortcutAction.NewTab:
                await _viewModel.NewTabAsync();
                return;
            case OrbitShortcutAction.CloseTab:
                _viewModel.CloseTab();
                return;
            case OrbitShortcutAction.RestoreClosedTab:
                await _viewModel.RestoreClosedTabAsync();
                return;
            case OrbitShortcutAction.ToggleDualPane:
                await _viewModel.ToggleDualPaneAsync();
                return;
            case OrbitShortcutAction.SwitchActivePane:
                _viewModel.SwitchActivePane();
                GetActivePaneControl().GetActiveListView().Focus();
                return;
            case OrbitShortcutAction.BatchRename:
                await RunOnceAsync(_viewModel.OpenBatchRenameCommand, "The last batch rename is still finishing.");
                return;
            case OrbitShortcutAction.AdvancedSearch:
                await RunOnceAsync(_viewModel.OpenAdvancedSearchCommand, "Advanced Search is still opening.");
                return;
            case OrbitShortcutAction.QuickFilter:
                _viewModel.FocusQuickFilter();
                return;
            case OrbitShortcutAction.ToggleHiddenFiles:
                await _viewModel.ToggleHiddenFilesAsync();
                return;
            case OrbitShortcutAction.TogglePreviewPanel:
                _viewModel.TogglePreviewPanel();
                return;
            case OrbitShortcutAction.ToggleSidebar:
                _viewModel.ToggleSidebar();
                return;
            case OrbitShortcutAction.DuplicateFinder:
                await RunOnceAsync(_viewModel.OpenDuplicateFinderCommand, "The Duplicate File Finder is still running.");
                return;
            case OrbitShortcutAction.FolderSizeAnalyzer:
                await RunOnceAsync(_viewModel.OpenFolderSizeAnalyzerCommand, "The Folder Size Analyzer is still running.");
                return;
            case OrbitShortcutAction.CalculateChecksums:
                await RunOnceAsync(_viewModel.OpenChecksumToolCommand, "The checksum calculator is still running.");
                return;
            default:
                return;
        }
    }

    private bool _transfersStopped;

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_transfersStopped && _viewModel.HasActiveTransfers)
        {
            // Never cancel copies or moves without asking, and give the current one a moment to clean up.
            e.Cancel = true;
            if (!_viewModel.ConfirmStopRunningWork(forUpdate: false))
                return;

            IsEnabled = false; // no new work while the current copy stops (at most a few seconds)
            await _viewModel.StopTransfersAsync();
            _transfersStopped = true;
            Close();
            return;
        }

        if (!_transfersStopped && !_viewModel.ConfirmStopRunningWork(forUpdate: false))
        {
            e.Cancel = true; // a delete is running
            return;
        }

        SaveWindowAndSession();
        _viewModel.Dispose();
    }

    // The user clicked away from the note box (or another window took the focus): save what was typed to its item now,
    // so a crash cannot lose it.
    private void NoteTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => _viewModel.CommitNote();

    /// <summary>
    /// Saves window placement, panel widths and the open tabs. Called on close and when Windows signs out, restarts
    /// or shuts down: WPF does not raise Closing in that case.
    /// </summary>
    public void SaveWindowAndSession()
    {
        double sidebarW = _viewModel.ShowSidebar && SidebarColumn.ActualWidth >= 170
            ? SidebarColumn.ActualWidth
            : _savedSidebarWidth;
        double previewW = _viewModel.ShowPreviewPanel && PreviewColumn.ActualWidth >= 220
            ? PreviewColumn.ActualWidth
            : _savedPreviewWidth;

        _viewModel.SaveSessionAndSettings(
            Width,
            Height,
            Left,
            Top,
            WindowState == WindowState.Maximized,
            sidebarW,
            previewW);
    }
}
