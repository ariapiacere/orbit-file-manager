using OrbitFileManager.Models;
using OrbitFileManager.Utilities;
using OrbitFileManager.ViewModels;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace OrbitFileManager.Controls;

public partial class BrowserPaneControl : UserControl
{
    private const string TabDragFormat = "OrbitInternalTabDrag";
    private const double NameColumnMinWidth = 200;
    // ListViewItem margin + border + padding on both sides, so a fitted row never triggers the horizontal scrollbar.
    private const double DetailsRowChromeWidth = 14;
    private Point _fileDragStartPoint;
    private bool _isFileMouseDownOnItem;
    private Point _tabDragStartPoint;
    private BrowserPaneViewModel? _subscribedPane;
    private BrowserTabViewModel? _subscribedTab;
    private bool _nameColumnUserSized;
    private bool _isFittingNameColumn;
    private bool _isSyncingSelection;
    private bool _isMarqueeArmed;
    private Point _marqueeStartPoint;
    private ModifierKeys _marqueeModifiers;
    private List<FileEntryItem> _marqueeBaseSelection = [];
    private MarqueeSelector? _marquee;

    public static readonly DependencyProperty MainVmProperty = DependencyProperty.Register(
        nameof(MainVm),
        typeof(MainViewModel),
        typeof(BrowserPaneControl),
        new PropertyMetadata(null, OnMainVmChanged));

    public MainViewModel? MainVm
    {
        get => (MainViewModel?)GetValue(MainVmProperty);
        set => SetValue(MainVmProperty, value);
    }

    private BrowserPaneViewModel? PaneVm => DataContext as BrowserPaneViewModel;

    public BrowserPaneControl()
    {
        InitializeComponent();
        DataContextChanged += OnPaneDataContextChanged;

        DetailsListView.SizeChanged += (_, _) => LayoutDetailsColumns();
        DetailsListView.Loaded += (_, _) => { ApplyHorizontalScrollMode(); LayoutDetailsColumns(); };
        DetailsListView.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            // The vertical scrollbar appearing/disappearing changes the usable width.
            if (e.ViewportWidthChange != 0)
                LayoutDetailsColumns();
            if (e.HorizontalChange != 0 || e.ExtentWidthChange != 0)
                KeepGuardedHorizontalOffset(e.OriginalSource as ScrollViewer);
        }));

        // Anything the user does to the list ends the guard, so their own sideways scrolling is never undone.
        DetailsListView.PreviewMouseDown += (_, _) => EndHorizontalGuard();
        DetailsListView.PreviewMouseWheel += (_, _) => EndHorizontalGuard();
        DetailsListView.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right)
                EndHorizontalGuard();
        };

        var widthDescriptor = DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn));
        foreach (GridViewColumn column in DetailsGridView.Columns)
            widthDescriptor.AddValueChanged(column, OnDetailsColumnWidthChanged);

        foreach (ListView list in new[] { DetailsListView, CompactListView, SmallIconsListView, LargeIconsListView, ThumbnailsListView })
        {
            list.IsTextSearchEnabled = true;
            TextSearch.SetTextPath(list, nameof(FileEntryItem.Name));
            list.PreviewMouseLeftButtonUp += FileListView_PreviewMouseLeftButtonUp;
            list.LostMouseCapture += FileListView_LostMouseCapture;
        }
    }

    private void OnPaneDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedPane is not null)
        {
            _subscribedPane.PropertyChanging -= OnPaneVmPropertyChanging;
            _subscribedPane.PropertyChanged -= OnPaneVmPropertyChanged;
        }

        _subscribedPane = e.NewValue as BrowserPaneViewModel;
        if (_subscribedPane is not null)
        {
            _subscribedPane.PropertyChanging += OnPaneVmPropertyChanging;
            _subscribedPane.PropertyChanged += OnPaneVmPropertyChanged;
        }

        RebindActiveTabSubscription(_subscribedPane?.ActiveTab);
    }

    // ─── Tab switch: the entered tab's own selection and scroll position ───────
    // All tabs share the same five lists; a switch swaps the rows inside them. Where the user left each tab is kept
    // here (closed tabs drop out on their own), read while the leaving tab's rows are still on screen.

    private sealed class LeftTabView(string path, int listing, BrowserViewMode mode, double vertical, double horizontal, string? focusedPath, int selectedCount)
    {
        public double Vertical => vertical;
        public double Horizontal => horizontal;

        /// <summary>
        /// The tab still shows that listing of that folder in that view and its selection did not change while it was
        /// hidden (a copy that selected what it made wins over the remembered position). A search tab that opened its
        /// scope folder while hidden keeps the path, but the list is no longer the results: it starts at the top.
        /// </summary>
        public bool StillFits(BrowserTabViewModel t) =>
            t.ListReplacedCount == listing &&
            t.ViewMode == mode && PathValidator.PathsEqual(t.CurrentPath, path) && t.SelectedCount == selectedCount &&
            string.Equals(t.SelectedItem?.FullPath, focusedPath, StringComparison.OrdinalIgnoreCase);
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<BrowserTabViewModel, LeftTabView> _leftTabViews = new();
    // Keyboard focus was in the list when a tab was left. Kept through a close (A -> none -> B) until a tab is entered.
    private bool _listHadFocusBeforeSwap;
    // The tab entered last whose switch has not finished yet: its list still shows the previous tab's offsets.
    private BrowserTabViewModel? _pendingSwitchTab;

    private void OnPaneVmPropertyChanging(object? sender, PropertyChangingEventArgs e)
    {
        // Raised before the field changes, so before any binding swaps the rows: the list still shows the leaving tab.
        if (e.PropertyName != nameof(BrowserPaneViewModel.ActiveTab) || _subscribedPane?.ActiveTab is not { } leaving)
            return;

        ListView lv = GetActiveListView();
        // A rectangle being dragged belongs to the leaving tab's rows; it must not select into the entered tab.
        if (_marquee is not null || _isMarqueeArmed)
            FinishMarquee(Mouse.Captured as ListView ?? lv);

        _listHadFocusBeforeSwap |= lv.IsKeyboardFocusWithin;
        if (!ReferenceEquals(leaving, _pendingSwitchTab) && !string.IsNullOrEmpty(leaving.CurrentPath) &&
            FindDescendant<ScrollViewer>(lv) is { } sv)
        {
            _leftTabViews.AddOrUpdate(leaving, new LeftTabView(leaving.CurrentPath, leaving.ListReplacedCount, leaving.ViewMode,
                sv.VerticalOffset, sv.HorizontalOffset, leaving.SelectedItem?.FullPath, leaving.SelectedCount));
        }
    }

    private void OnPaneVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BrowserPaneViewModel.ActiveTab))
        {
            RebindActiveTabSubscription(_subscribedPane?.ActiveTab);
            _keptHorizontalOffset = 0; // another tab starts at the left on purpose (List view: where it was left)
            EndHorizontalGuard();
            _pendingSwitchTab = _subscribedPane?.ActiveTab;
            if (_pendingSwitchTab is { } entered)
            {
                // Queued now, so the first layout pass with the entered tab's rows already uses its offsets (one frame
                // at the leaving tab's offset otherwise, and rows worked out there). Does not depend on whether the
                // bindings have swapped the rows yet: scroll commands run in the next layout pass.
                QueueEnteredTabOffsets(entered);
                // Loaded runs after that layout and before any queued user input.
                Dispatcher.BeginInvoke(() => FinishTabSwitch(entered), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }
    }

    private void QueueEnteredTabOffsets(BrowserTabViewModel tab)
    {
        ListView active = GetActiveListView();
        LeftTabView? left = _leftTabViews.TryGetValue(tab, out var memo) && memo.StillFits(tab) ? memo : null;
        foreach (ListView lv in EnumerateFileListViews())
        {
            if (FindDescendant<ScrollViewer>(lv) is not { } sv)
                continue;

            if (ReferenceEquals(lv, active) && left is not null)
            {
                sv.ScrollToVerticalOffset(left.Vertical);
                if (ReferenceEquals(lv, CompactListView))
                    sv.ScrollToHorizontalOffset(left.Horizontal); // List scrolls sideways through the folder
                else
                    sv.ScrollToLeftEnd();
            }
            else
            {
                // First visit, another folder, the selection changed while hidden, or a hidden view: start clean.
                sv.ScrollToTop();
                sv.ScrollToLeftEnd();
            }
        }
    }

    /// <summary>
    /// Shows the entered tab's own selection: the restored offset is kept when the tab is as it was left; otherwise the
    /// selection is brought into view. Keyboard focus follows into the list now showing if it was in the list before.
    /// </summary>
    private void FinishTabSwitch(BrowserTabViewModel tab)
    {
        if (!ReferenceEquals(PaneVm?.ActiveTab, tab))
            return; // switched again; that switch finishes
        if (ReferenceEquals(_pendingSwitchTab, tab))
            _pendingSwitchTab = null;

        // Work queued for the leaving tab may have moved the Details rows sideways meanwhile.
        _keptHorizontalOffset = 0;
        EndHorizontalGuard();

        ListView lv = GetActiveListView();
        bool restored = _leftTabViews.TryGetValue(tab, out var left) && left.StillFits(tab);
        // Applies the offsets queued at the switch, so rows, the scroll into view and focus are worked out where the
        // list will show.
        lv.UpdateLayout();
        _lastSynced = null; // the list was reset to the top unless restored: show the selection again
        SyncSelectionIntoActiveList(viewModeChanged: false, scrollIntoView: !restored);

        if (_listHadFocusBeforeSwap && (!lv.IsKeyboardFocusWithin || ReferenceEquals(Keyboard.FocusedElement, lv)))
            FocusSelectedRow(lv, tab, mayScroll: !restored);
        _listHadFocusBeforeSwap = false;
    }

    /// <summary>
    /// Focuses the tab's focused row if it is wholly on screen, else the list itself (a row scrolled away from is not
    /// brought back: the remembered position wins). A row that exists just outside the visible part counts as scrolled
    /// away from, since focusing it would scroll. With <paramref name="mayScroll"/> the selection is being brought into
    /// view anyway, so any existing row takes focus.
    /// </summary>
    private static void FocusSelectedRow(ListView lv, BrowserTabViewModel tab, bool mayScroll)
    {
        if (ListSelectionRules.RowToFocus(lv, tab.SelectedItem, mayScroll) is { } row)
            row.Focus();
        else
            lv.Focus();
    }

    private void RebindActiveTabSubscription(BrowserTabViewModel? newTab)
    {
        if (ReferenceEquals(_subscribedTab, newTab))
            return;

        if (_subscribedTab is not null)
        {
            _subscribedTab.FolderNavigated -= OnTabFolderNavigated;
            _subscribedTab.PropertyChanged -= OnActiveTabPropertyChanged;
            _subscribedTab.DisplayedItems.CollectionChanged -= OnActiveTabRowsChanged;
        }

        _subscribedTab = newTab;
        _offsetBeforeRowsReplaced = null;
        if (_subscribedTab is not null)
        {
            _subscribedTab.FolderNavigated += OnTabFolderNavigated;
            _subscribedTab.PropertyChanged += OnActiveTabPropertyChanged;
            _subscribedTab.DisplayedItems.CollectionChanged += OnActiveTabRowsChanged;
        }
    }

    private void OnTabFolderNavigated(bool hasExplicitSelection)
    {
        // Another listing is not a reload: its selection is brought into view even when it has the same path as the one
        // shown before (a search tab whose open failed still lists the results; Open Containing Folder on one of them).
        _lastSynced = null;
        _offsetBeforeRowsReplaced = null;
        _keptHorizontalOffset = 0; // a different folder starts at the left on purpose
        ResetScrollToLeftAndTop(resetVertical: !hasExplicitSelection);
    }

    // ─── Keeping the Details list's sideways position through reloads ──────────
    // A reload (after Rename, New Folder, a copy, F5 or the folder watcher) empties and refills the list. In between,
    // WPF loses the horizontal offset or scrolls to a row's far edge while bringing the selection back into view, so
    // the list jumped to the far right (or back to the left). From the moment a reload starts until it has settled,
    // any sideways move the user did not make is put back. The user's own input ends that at once.

    private double _keptHorizontalOffset;
    private long _keepHorizontalUntil;

    private ScrollViewer? DetailsScrollViewer() => FindDescendant<ScrollViewer>(DetailsListView);

    private void GuardHorizontalOffset(int milliseconds)
    {
        if (DetailsScrollViewer() is not { } sv)
            return;

        long now = Environment.TickCount64;
        if (now > _keepHorizontalUntil)
            _keptHorizontalOffset = sv.HorizontalOffset; // a new guard remembers where the user is now
        _keepHorizontalUntil = Math.Max(_keepHorizontalUntil, now + milliseconds);
    }

    private void EndHorizontalGuard() => _keepHorizontalUntil = 0;

    private void KeepGuardedHorizontalOffset(ScrollViewer? changed)
    {
        if (changed is null || Environment.TickCount64 > _keepHorizontalUntil || IsFittingColumns ||
            !ReferenceEquals(changed, DetailsScrollViewer()))
            return;

        // While the list is (nearly) empty there is nothing to scroll; the offset comes back once the rows are there.
        double target = Math.Min(_keptHorizontalOffset, changed.ScrollableWidth);
        if (Math.Abs(changed.HorizontalOffset - target) > 0.5)
        {
            // Straight to the row panel: it re-lays out before the next frame is drawn. ScrollToHorizontalOffset is
            // queued and could let one frame show the jump.
            if (FindDescendant<DetailsRowsPanel>(DetailsListView) is { } rows)
                rows.SetHorizontalOffset(target);
            else
                changed.ScrollToHorizontalOffset(target);
        }
    }

    private void OnActiveTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BrowserTabViewModel.IsLoading) && _subscribedTab is { } loadingTab)
            GuardHorizontalOffset(loadingTab.IsLoading ? 3000 : 1000);

        // Each view mode is its own ListView, and reloads (F5, view switch, file watcher) replace the item
        // instances. Either way the tab's selection must be pushed back into the visible list, once the
        // bindings have settled.
        if (e.PropertyName is nameof(BrowserTabViewModel.ViewMode) or nameof(BrowserTabViewModel.SelectedItem))
        {
            bool viewModeChanged = e.PropertyName == nameof(BrowserTabViewModel.ViewMode);
            var changedTab = sender as BrowserTabViewModel;
            Dispatcher.BeginInvoke(() =>
            {
                // Another tab was entered meanwhile: its switch syncs it.
                if (ReferenceEquals(PaneVm?.ActiveTab, changedTab))
                    SyncSelectionIntoActiveList(viewModeChanged);
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    // The selection the list was last synced to, or the user last made in it: a reload that brings the same items back
    // (new instances) keeps the list where the user has it instead of dragging it back to the selection. Cleared at a tab
    // switch and when another listing replaces the list (FolderNavigated).
    private (BrowserTabViewModel Tab, ListView List, string? Primary, int Count)? _lastSynced;

    // Where the list was scrolled when its rows were last replaced. Replacing them moves the Details list on its own
    // (scrolled to the end, it lands near the last folder), so "leave the list where it is" has to put it back.
    private (BrowserTabViewModel Tab, ListView List, double Vertical)? _offsetBeforeRowsReplaced;

    private void OnActiveTabRowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        // Raised before the list lays the new rows out, so the offset is still the one the user sees.
        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset && _subscribedTab is { } tab &&
            ReferenceEquals(PaneVm?.ActiveTab, tab) && GetActiveListView() is { } lv && FindDescendant<ScrollViewer>(lv) is { } sv)
        {
            _offsetBeforeRowsReplaced = (tab, lv, sv.VerticalOffset);
        }
    }

    /// <summary>
    /// Makes the visible list highlight exactly the tab's selection. Without this the list showed a stale or empty
    /// highlight after a view switch or refresh while Delete/Copy acted on the tab's real (invisible) selection.
    /// </summary>
    /// <param name="scrollIntoView">Bring the selection into view when it changed (not when a remembered position is restored).</param>
    private void SyncSelectionIntoActiveList(bool viewModeChanged, bool scrollIntoView = true)
    {
        if (PaneVm?.ActiveTab is not { } tab)
            return;

        ListView lv = GetActiveListView();
        var displayed = new HashSet<FileEntryItem>(tab.DisplayedItems);
        var wanted = tab.SelectedItems.Where(displayed.Contains).ToList();
        var shown = lv.SelectedItems.OfType<FileEntryItem>().ToHashSet();

        string? primary = wanted.Count > 0 ? wanted[0].FullPath : null;
        bool sameSelection = _lastSynced is { } last && ReferenceEquals(last.Tab, tab) && ReferenceEquals(last.List, lv) &&
                             last.Count == wanted.Count && string.Equals(last.Primary, primary, StringComparison.OrdinalIgnoreCase);
        _lastSynced = (tab, lv, primary, wanted.Count);
        var before = _offsetBeforeRowsReplaced;
        _offsetBeforeRowsReplaced = null;

        if (!shown.SetEquals(wanted))
        {
            _isSyncingSelection = true;
            try
            {
                ReplaceListSelection(lv, wanted);
            }
            finally
            {
                _isSyncingSelection = false;
            }

            if (wanted.Count > 0 && scrollIntoView && !sameSelection)
                ScrollIntoViewVertically(lv, wanted[0]);
            else if (wanted.Count > 0 && sameSelection && before is { } b && ReferenceEquals(b.Tab, tab) && ReferenceEquals(b.List, lv) &&
                     FindDescendant<ScrollViewer>(lv) is { } sv && Math.Abs(sv.VerticalOffset - b.Vertical) > 0.5)
                sv.ScrollToVerticalOffset(b.Vertical); // a reload brought the same items back: stay where the user was
        }

        // What you see is what you act on: commands use the tab's selection, so it never keeps items the list
        // cannot show. The order is kept, so the focused item stays first.
        if (wanted.Count != tab.SelectedItems.Count)
            tab.UpdateSelection(wanted);

        if (viewModeChanged && ReferenceEquals(lv, DetailsListView))
        {
            // Coming back to Details could leave the rows scrolled to the far right (Name column hidden).
            _keptHorizontalOffset = 0;
            Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(PaneVm?.ActiveTab, tab))
                    FindDescendant<ScrollViewer>(DetailsListView)?.ScrollToLeftEnd();
            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
    }

    private static readonly System.Reflection.MethodInfo? SetSelectedItemsMethod = typeof(ListBox).GetMethod(
        "SetSelectedItems", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
        [typeof(System.Collections.IEnumerable)]);

    /// <summary>
    /// Makes <paramref name="items"/> the list's selection in one step. Adding them to SelectedItems one at a time
    /// took 1.8 s for 5,000 selected files after a view switch.
    /// </summary>
    private static void ReplaceListSelection(ListView lv, List<FileEntryItem> items)
    {
        if (items.Count > 1 && items.Count == lv.Items.Count)
        {
            lv.SelectAll();
            return;
        }

        if (items.Count > 1 && SetSelectedItemsMethod is not null)
        {
            try
            {
                SetSelectedItemsMethod.Invoke(lv, [items]);
                return;
            }
            catch (System.Reflection.TargetInvocationException)
            {
                // fall back to one at a time below
            }
        }

        lv.SelectedItems.Clear();
        foreach (FileEntryItem item in items)
            lv.SelectedItems.Add(item);
    }

    /// <summary>
    /// Scrolls <paramref name="item"/> into view without moving the Details columns sideways. WPF's ScrollIntoView
    /// also scrolls horizontally to the row's edge, and for a row that has not been created yet (below the
    /// visible rows, e.g. after New Folder or a reload) that is nearly the far right, which hides the Name column.
    /// </summary>
    private void ScrollIntoViewVertically(ListView lv, FileEntryItem item)
    {
        ScrollViewer? sv = ReferenceEquals(lv, DetailsListView) ? FindDescendant<ScrollViewer>(lv) : null;
        if (sv is not null)
            GuardHorizontalOffset(800);
        // During a reload the offset may already have jumped; the guard remembers where the user had it.
        double keepX = sv is null ? 0 : _keptHorizontalOffset;

        lv.ScrollIntoView(item);
        if (sv is null)
            return;

        BrowserTabViewModel? tab = PaneVm?.ActiveTab;
        void Restore()
        {
            // keepX belongs to this tab; another tab entered meanwhile starts at the left (see FinishTabSwitch).
            if (ReferenceEquals(PaneVm?.ActiveTab, tab) && Math.Abs(sv.HorizontalOffset - keepX) > 0.5)
                sv.ScrollToHorizontalOffset(keepX);
        }

        // The sideways scroll can land in a later layout pass, so put the offset back after those too.
        Restore();
        Dispatcher.BeginInvoke(Restore, System.Windows.Threading.DispatcherPriority.Loaded);
        Dispatcher.BeginInvoke(Restore, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    public void ResetScrollToLeftAndTop(bool resetVertical = true)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ResetScrollToLeftAndTop(resetVertical));
            return;
        }

        // The List view scrolls sideways through the folder, so for it "left" is the start of the folder: it is only
        // reset together with the vertical position. Resetting it anyway undid scrolling to the folder selected
        // after Up / Back, which could leave it off screen.
        bool ResetsLeft(ListView lv) => resetVertical || !ReferenceEquals(lv, CompactListView);

        void Apply()
        {
            foreach (ListView lv in EnumerateFileListViews())
            {
                if (FindDescendant<ScrollViewer>(lv) is { } sv)
                {
                    if (ResetsLeft(lv))
                        sv.ScrollToLeftEnd();
                    if (resetVertical)
                        sv.ScrollToTop();
                }
            }
        }

        // A tab entered meanwhile keeps the position it was left at (see FinishTabSwitch).
        BrowserTabViewModel? tab = PaneVm?.ActiveTab;
        Apply();
        Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(PaneVm?.ActiveTab, tab))
                Apply();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
        Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(PaneVm?.ActiveTab, tab))
                return;
            foreach (ListView lv in EnumerateFileListViews())
            {
                if (ResetsLeft(lv) && FindDescendant<ScrollViewer>(lv) is { } sv)
                    sv.ScrollToLeftEnd();
            }
        }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private IEnumerable<ListView> EnumerateFileListViews()
    {
        yield return DetailsListView;
        yield return CompactListView;
        yield return SmallIconsListView;
        yield return LargeIconsListView;
        yield return ThumbnailsListView;
    }

    private static void OnMainVmChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not BrowserPaneControl control)
            return;

        if (e.OldValue is MainViewModel oldVm)
            oldVm.PropertyChanged -= control.OnMainVmPropertyChanged;

        if (e.NewValue is MainViewModel newVm)
        {
            newVm.PropertyChanged += control.OnMainVmPropertyChanged;
            control.SyncDetailsColumns(newVm);
        }
    }

    private void OnMainVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is MainViewModel vm &&
            e.PropertyName is nameof(MainViewModel.ShowExtensionColumn)
                or nameof(MainViewModel.ShowSizeColumn)
                or nameof(MainViewModel.ShowTypeColumn)
                or nameof(MainViewModel.ShowModifiedColumn)
                or nameof(MainViewModel.ShowCreatedColumn)
                or nameof(MainViewModel.ShowAttributesColumn)
                or nameof(MainViewModel.FitDetailsColumns))
        {
            SyncDetailsColumns(vm);
        }
    }

    // Default widths and, for "fit columns" mode, how narrow each column may get and which go first.
    private static readonly Dictionary<string, (double Preferred, double Min, int DropOrder)> ColumnFit = new()
    {
        ["Ext"] = (56, 38, 3),
        ["Size"] = (80, 60, 5),
        ["Type"] = (132, 64, 4),
        // Dates: "2026-11-19 10:01" is 93 px at 12 px Segoe UI, plus 12 px cell padding.
        ["Modified"] = (124, 108, 6),
        ["Created"] = (124, 108, 2),
        ["Attr"] = (48, 36, 1)
    };

    // In "fit columns" mode a column the user dragged keeps that width as its preferred width.
    private readonly Dictionary<GridViewColumn, double> _fitPreferredWidths = [];

    private IEnumerable<(string Key, GridViewColumn Column, bool Visible)> OtherDetailsColumns(MainViewModel vm)
    {
        yield return ("Ext", ColExtension, vm.ShowExtensionColumn);
        yield return ("Size", ColSize, vm.ShowSizeColumn);
        yield return ("Type", ColType, vm.ShowTypeColumn);
        yield return ("Modified", ColModified, vm.ShowModifiedColumn);
        yield return ("Created", ColCreated, vm.ShowCreatedColumn);
        yield return ("Attr", ColAttr, vm.ShowAttributesColumn);
    }

    private void SyncDetailsColumns(MainViewModel vm)
    {
        _isFittingNameColumn = true;
        try
        {
            foreach (var (key, column, visible) in OtherDetailsColumns(vm))
                column.Width = visible ? ColumnFit[key].Preferred : 0;
        }
        finally
        {
            _isFittingNameColumn = false;
        }

        ApplyHorizontalScrollMode();
        LayoutDetailsColumns();
    }

    private bool IsFittingColumns => MainVm?.FitDetailsColumns == true;

    /// <summary>"Fit columns" mode turns the sideways scrollbar off; otherwise it shows when needed.</summary>
    private void ApplyHorizontalScrollMode()
    {
        var mode = IsFittingColumns ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        ScrollViewer.SetHorizontalScrollBarVisibility(DetailsListView, mode);
        if (FindDescendant<ScrollViewer>(DetailsListView) is { } sv)
        {
            sv.HorizontalScrollBarVisibility = mode;
            if (IsFittingColumns)
                sv.ScrollToLeftEnd();
        }
    }

    private void LayoutDetailsColumns()
    {
        if (IsFittingColumns)
            FitAllColumns();
        else
            FitNameColumn();
    }

    private void OnDetailsColumnWidthChanged(object? sender, EventArgs e)
    {
        if (_isFittingNameColumn)
            return;

        if (IsFittingColumns)
        {
            // Dragging another column makes that its width from now on; Name always takes what is left.
            if (sender is GridViewColumn column && !ReferenceEquals(column, ColName) && column.Width > 0)
                _fitPreferredWidths[column] = column.Width;
            FitAllColumns();
            return;
        }

        // A width change on Name that we did not make means the user dragged it: stop auto-fitting.
        if (ReferenceEquals(sender, ColName))
            _nameColumnUserSized = true;
        else
            FitNameColumn();
    }

    /// <summary>"Fit columns" mode: squeezes all visible columns into the pane width (see <see cref="DetailsColumnFitter"/>).</summary>
    private void FitAllColumns()
    {
        if (MainVm is not { } vm || !DetailsListView.IsLoaded)
            return;

        double available = (FindDescendant<ScrollViewer>(DetailsListView) is { ViewportWidth: > 0 } sv
            ? sv.ViewportWidth
            : DetailsListView.ActualWidth) - DetailsRowChromeWidth;

        var visible = OtherDetailsColumns(vm).Where(c => c.Visible).ToList();
        var specs = visible.Select(c =>
        {
            var (preferred, min, dropOrder) = ColumnFit[c.Key];
            if (_fitPreferredWidths.TryGetValue(c.Column, out double dragged))
                preferred = Math.Max(min, dragged);
            return new FitColumn(c.Key, preferred, min, dropOrder);
        }).ToList();

        var (name, widths) = DetailsColumnFitter.Fit(available, specs);

        _isFittingNameColumn = true;
        try
        {
            for (int i = 0; i < visible.Count; i++)
            {
                if (Math.Abs(visible[i].Column.Width - widths[i]) >= 0.5)
                    visible[i].Column.Width = widths[i];
            }
            if (Math.Abs(ColName.Width - name) >= 0.5)
                ColName.Width = name;
        }
        finally
        {
            _isFittingNameColumn = false;
        }
    }

    /// <summary>Gives the Name column whatever width the other visible columns leave free (never below the minimum).</summary>
    private void FitNameColumn()
    {
        if (_nameColumnUserSized || !DetailsListView.IsLoaded)
            return;

        double available = FindDescendant<ScrollViewer>(DetailsListView) is { ViewportWidth: > 0 } sv
            ? sv.ViewportWidth
            : DetailsListView.ActualWidth;
        double otherColumns = DetailsGridView.Columns
            .Where(c => !ReferenceEquals(c, ColName))
            .Sum(c => double.IsNaN(c.Width) ? c.ActualWidth : c.Width);
        double target = Math.Floor(Math.Max(NameColumnMinWidth, available - otherColumns - DetailsRowChromeWidth));

        if (Math.Abs(ColName.Width - target) < 1)
            return;

        _isFittingNameColumn = true;
        try
        {
            ColName.Width = target;
        }
        finally
        {
            _isFittingNameColumn = false;
        }
    }

    public ListView GetActiveListView()
    {
        return PaneVm?.ActiveTab?.ViewMode switch
        {
            BrowserViewMode.List => CompactListView,
            BrowserViewMode.SmallIcons => SmallIconsListView,
            BrowserViewMode.LargeIcons => LargeIconsListView,
            BrowserViewMode.Thumbnails => ThumbnailsListView,
            _ => DetailsListView
        };
    }

    /// <summary>True for one of this pane's file lists or anything inside one (a row, a cell).</summary>
    public bool ContainsFileListElement(object? element) =>
        element is Visual visual && FindAncestor<ListView>(visual) is { } lv && EnumerateFileListViews().Contains(lv);

    /// <summary>
    /// Makes this pane the one keys and commands act on, as a click in it does (nothing when it already is). For
    /// keyboard focus moving into its file list and for a menu opened in it with the keyboard.
    /// </summary>
    public void MakeActivePane()
    {
        if (PaneVm is { } pane && MainVm is { } main && !ReferenceEquals(main.ActivePane, pane))
            pane.Activate();
    }

    // Shift+F10 or the menu key in this pane's list while the other pane is active: the menu's items act on the active
    // pane, so the pane it opens in becomes the active one first. (A right-click has activated it already.)
    private void PaneRoot_ContextMenuOpening(object sender, ContextMenuEventArgs e) => MakeActivePane();

    public void SelectAllItems()
    {
        var lv = GetActiveListView();
        lv.Focus();
        lv.SelectAll();
    }

    public void FocusAddressBar()
    {
        Dispatcher.BeginInvoke(() =>
        {
            PaneAddressTextBox.Focus();
            PaneAddressTextBox.SelectAll();
        });
    }

    public void FocusQuickFilter()
    {
        PaneQuickFilterBox.Focus();
        PaneQuickFilterBox.SelectAll();
    }

    private void PaneRoot_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        PaneVm?.Activate();
    }

    // ─── Tab Strip Events & Drag Reorder ───────────────────────────────────────

    private void TabPill_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _tabDragStartPoint = e.GetPosition(this);

        if (e.ChangedButton == MouseButton.Middle &&
            sender is FrameworkElement { DataContext: BrowserTabViewModel tab })
        {
            PaneVm?.CloseTab(tab);
            e.Handled = true;
        }
    }

    private void TabPill_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            sender is not FrameworkElement { DataContext: BrowserTabViewModel tab } ||
            FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        Vector delta = e.GetPosition(this) - _tabDragStartPoint;
        if (Math.Abs(delta.X) > SystemParameters.MinimumHorizontalDragDistance * 2)
        {
            var data = new DataObject(TabDragFormat, tab);
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move);
        }
    }

    /// <summary>
    /// The cursor over a tab says what a drop there does: the tab's own folder decides copy or move (the pane's
    /// DragOver would judge by the active tab's folder instead), and a tab that cannot take files shows "no drop".
    /// </summary>
    private void TabPill_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetDataPresent(TabDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files &&
            sender is FrameworkElement { DataContext: BrowserTabViewModel { IsSearchTab: false, IsUnavailable: false } destTab } &&
            !string.IsNullOrEmpty(destTab.CurrentPath))
        {
            e.Effects = DetermineDropIsMove(e.KeyStates, files[0], destTab.CurrentPath) ? DragDropEffects.Move : DragDropEffects.Copy;
            return;
        }

        e.Effects = DragDropEffects.None;
    }

    private void TabPill_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TabDragFormat) &&
            e.Data.GetData(TabDragFormat) is BrowserTabViewModel draggedTab &&
            sender is FrameworkElement { DataContext: BrowserTabViewModel targetTab })
        {
            PaneVm?.MoveTab(draggedTab, targetTab);
            e.Handled = true;
            return;
        }

        // Files dropped directly onto a tab copy or move into that tab's folder.
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        // A drop on a tab that cannot take files (a search tab, an offline one) does nothing. It is handled here so it
        // does not bubble up to the pane and land in the active tab's folder instead.
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } droppedFiles &&
            sender is FrameworkElement { DataContext: BrowserTabViewModel destTab } &&
            destTab is { IsSearchTab: false, IsUnavailable: false } &&
            !string.IsNullOrEmpty(destTab.CurrentPath) && // no disk check while dropping; the queue checks it off the UI thread
            MainVm is not null)
        {
            bool isMove = DetermineDropIsMove(e.KeyStates, droppedFiles[0], destTab.CurrentPath);
            MainVm.QueueTransfer(droppedFiles, destTab.CurrentPath, isMove);
            AnswerDropSource(e, queued: true, isMove);
            return;
        }

        AnswerDropSource(e, queued: false, isMove: false);
    }

    /// <summary>
    /// Tells the drag source what this drop did, and marks the event handled.
    /// </summary>
    /// <remarks>
    /// A source treats a Move answer as "the target copied the files, now delete your originals" (an unoptimized move).
    /// Orbit moves files itself, later, through its queue, so a move must answer None. Otherwise a source that follows
    /// that rule deletes the originals while the queue still needs them. WPF's default answer is every effect the source
    /// allowed, Move included, even for a copy. So every path through the drop handlers sets the answer explicitly:
    /// a copy answers Copy, a move answers None, and a refused drop answers None.
    /// </remarks>
    private static void AnswerDropSource(DragEventArgs e, bool queued, bool isMove)
    {
        e.Handled = true;
        if (!queued)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = isMove ? DragDropEffects.None : DragDropEffects.Copy;
        if (!isMove)
            return;

        try
        {
            // An optimized move: the target did the move, so the source has nothing to delete. This only reaches a
            // source in this process: WPF refuses SetData on data from another program (a frozen OLE data object).
            e.Data.SetData(PerformedDropEffectFormat, new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.None)));
        }
        catch (Exception)
        {
            // Data from another program. The None answer is what stops its delete.
        }
    }

    private const string PerformedDropEffectFormat = "Performed DropEffect";

    private void CloseTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BrowserTabViewModel tab })
        {
            PaneVm?.CloseTab(tab);
            e.Handled = true;
        }
    }

    private BrowserTabViewModel? GetContextMenuTab(object sender)
    {
        if (sender is MenuItem mi &&
            mi.Parent is ContextMenu cm &&
            cm.PlacementTarget is FrameworkElement { DataContext: BrowserTabViewModel tab })
        {
            return tab;
        }
        return PaneVm?.ActiveTab;
    }

    private void TabContextMenu_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu { PlacementTarget: FrameworkElement { DataContext: BrowserTabViewModel tab } } cm)
        {
            foreach (object? item in cm.Items)
            {
                if (item is MenuItem mi)
                {
                    if (mi.Name == "PinMenuItem")
                        mi.Header = tab.IsPinned ? "Unpin Tab" : "Pin Tab";
                    else if (mi.Name == "LockMenuItem")
                        mi.Header = tab.IsLocked ? "Unlock Tab" : "Lock Tab to Current Folder";
                }
            }
        }
    }

    private void TabMenu_NewTab_Click(object sender, RoutedEventArgs e) => _ = PaneVm?.NewTabAsync();
    private void TabMenu_Duplicate_Click(object sender, RoutedEventArgs e) => _ = PaneVm?.DuplicateTabAsync(GetContextMenuTab(sender));
    private void TabMenu_RestoreClosed_Click(object sender, RoutedEventArgs e) => _ = PaneVm?.RestoreClosedTabAsync();
    private void TabMenu_Pin_Click(object sender, RoutedEventArgs e) => PaneVm?.TogglePinTab(GetContextMenuTab(sender));
    private void TabMenu_Lock_Click(object sender, RoutedEventArgs e) => PaneVm?.ToggleLockTab(GetContextMenuTab(sender));
    private void TabMenu_CloseOthers_Click(object sender, RoutedEventArgs e) => PaneVm?.CloseOtherTabs(GetContextMenuTab(sender));
    private void TabMenu_Close_Click(object sender, RoutedEventArgs e) => PaneVm?.CloseTab(GetContextMenuTab(sender));

    private void TabMenu_Rename_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetContextMenuTab(sender);
        if (tab is not null)
            MainVm?.PromptRenameTab(tab);
    }

    private void TabMenu_ResetLabel_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetContextMenuTab(sender);
        if (tab is not null)
            tab.CustomLabel = null;
    }

    // ─── Address Bar & Breadcrumb Events ───────────────────────────────────────

    // Hooked to PreviewMouseLeftButtonDown: the breadcrumb ScrollViewer fills the bar and marks the bubbling
    // MouseDown handled, so a bubbling handler only fired on the 2 px padding strip.
    private void BreadcrumbBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) is null && PaneVm?.ActiveTab is { } tab)
        {
            PaneVm.Activate();
            tab.AddressInputText = tab.CurrentPath;
            tab.IsAddressEditing = true;
            FocusAddressBar();
            e.Handled = true;
        }
    }

    private void BreadcrumbScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Long paths overflow the bar; keep the current (last) folder in view instead of the drive root.
        if (e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0)
            BreadcrumbScrollViewer.ScrollToRightEnd();
    }

    private void BreadcrumbSegment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string targetPath } && PaneVm is not null)
        {
            PaneVm.Activate();
            _ = PaneVm.NavigateActiveOrSpawnIfLockedAsync(targetPath);
        }
    }

    private void PinCurrentToFavorites_Click(object sender, RoutedEventArgs e)
    {
        PaneVm?.Activate();
        MainVm?.AddCurrentFolderToFavorites();
    }

    private void AddressTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (PaneVm?.ActiveTab is not { } tab)
            return;

        if (e.Key == Key.Enter)
        {
            PaneVm.Activate();
            // Typed text gets %VARIABLES% expanded; the unchanged current folder is taken literally.
            _ = MainVm?.NavigateToPathAsync(PathValidator.ResolveTypedPath(tab.AddressInputText, tab.CurrentPath));
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            tab.AddressInputText = tab.CurrentPath;
            tab.IsAddressEditing = false;
            GetActiveListView().Focus();
            e.Handled = true;
        }
    }

    private void AddressTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (PaneVm?.ActiveTab is { } tab)
        {
            tab.AddressInputText = tab.CurrentPath;
            tab.IsAddressEditing = false;
        }
    }

    private void ClearFilter_Click(object sender, RoutedEventArgs e)
    {
        if (PaneVm?.ActiveTab is { } tab)
            tab.QuickFilterText = string.Empty;
    }

    // ─── Unavailable folder banner ────────────────────────────────────────────

    private void UnavailableRetry_Click(object sender, RoutedEventArgs e)
    {
        PaneVm?.Activate();
        if (PaneVm?.ActiveTab is { } tab)
            _ = tab.RefreshAsync(preserveSelection: true);
    }

    private async void UnavailableOpenParent_Click(object sender, RoutedEventArgs e)
    {
        if (PaneVm is not { ActiveTab: { } tab } pane)
            return;

        pane.Activate();
        string? target = await tab.FindNearestExistingFolderAsync();
        // In place, so Back returns to the unavailable folder; a locked tab opens it in a new tab instead.
        if (target is not null && ReferenceEquals(pane.ActiveTab, tab))
            await pane.NavigateActiveOrSpawnIfLockedAsync(target);
    }

    // ─── Column Sorting ────────────────────────────────────────────────────────

    private void SortHeader_Name_Click(object sender, RoutedEventArgs e) => PaneVm?.ActiveTab?.ToggleSort(SortColumn.Name);
    private void SortHeader_Ext_Click(object sender, RoutedEventArgs e) => PaneVm?.ActiveTab?.ToggleSort(SortColumn.Extension);
    private void SortHeader_Size_Click(object sender, RoutedEventArgs e) => PaneVm?.ActiveTab?.ToggleSort(SortColumn.Size);
    private void SortHeader_Type_Click(object sender, RoutedEventArgs e) => PaneVm?.ActiveTab?.ToggleSort(SortColumn.Type);
    private void SortHeader_Modified_Click(object sender, RoutedEventArgs e) => PaneVm?.ActiveTab?.ToggleSort(SortColumn.Modified);
    private void SortHeader_Created_Click(object sender, RoutedEventArgs e) => PaneVm?.ActiveTab?.ToggleSort(SortColumn.Created);

    // ─── File List Selection, Mouse & Drag-and-Drop ────────────────────────────

    private void DetailsListView_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        // Prevent wide GridView rows from snapping the horizontal ScrollBar to the right edge on click/focus
        if (!e.TargetRect.IsEmpty || e.OriginalSource is not DependencyObject src)
            return;

        var item = src as ListViewItem ?? FindAncestor<ListViewItem>(src);
        if (item is null)
            return;

        e.Handled = true;

        var sv = FindDescendant<ScrollViewer>(DetailsListView);
        if (sv is null)
            return;

        double savedHorizontalOffset = sv.HorizontalOffset;
        double safeX = Math.Clamp(savedHorizontalOffset, 0, Math.Max(0, item.ActualWidth - 2.0));
        double safeHeight = Math.Max(1.0, item.ActualHeight);

        item.BringIntoView(new Rect(safeX, 0, 1.0, safeHeight));

        if (Math.Abs(sv.HorizontalOffset - savedHorizontalOffset) > 0.5)
        {
            sv.ScrollToHorizontalOffset(savedHorizontalOffset);
        }
    }

    private void FileListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Rows that left the list (a tab switch swapped in another tab's rows, a view switch, a reload, a delete) are not
        // the user deselecting. Read as one, the swap of a tab switch wiped the entered tab's selection. A rule on the
        // event, not a flag: it holds whatever order the pane's listeners run in.
        if (_isSyncingSelection || sender is not ListView lv || PaneVm?.ActiveTab is null || lv.Visibility != Visibility.Visible ||
            ListSelectionRules.RowsLeftTheList(e, lv))
            return;

        var selected = new List<FileEntryItem>(lv.SelectedItems.Count);
        foreach (object? obj in lv.SelectedItems)
        {
            if (obj is FileEntryItem item)
                selected.Add(item);
        }

        PaneVm.ActiveTab.UpdateSelection(selected);
        RememberShownSelection(PaneVm.ActiveTab, lv, selected);
        if (PaneVm.IsActivePane)
            MainVm?.NotifyActiveSelectionChanged();
    }

    /// <summary>
    /// The list itself shows <paramref name="items"/> (the user selected them there), so they count as synced; nothing
    /// scrolls. A Ctrl-click, Shift-click, Ctrl+A or rectangle that keeps the focused item first changes no SelectedItem,
    /// so no sync runs: with the old count kept, the next reload of the same items scrolled back to the focused one.
    /// </summary>
    private void RememberShownSelection(BrowserTabViewModel tab, ListView lv, IReadOnlyList<FileEntryItem> items) =>
        _lastSynced = (tab, lv, items.Count > 0 ? items[0].FullPath : null, items.Count);

    private void FileListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject) is not null)
        {
            PaneVm?.Activate();
            _ = MainVm?.OpenSelectedAsync();
            e.Handled = true;
        }
    }

    private void FileListView_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListView lv)
            return;

        var source = e.OriginalSource as DependencyObject;
        var clickedItem = FindAncestor<ListViewItem>(source);
        bool armed = e.ChangedButton == MouseButton.Left
            ? ArmMarquee(lv, e.GetPosition(lv), source, Keyboard.Modifiers)
            : _isMarqueeArmed = false;
        _fileDragStartPoint = e.GetPosition(lv);
        _isFileMouseDownOnItem = clickedItem is not null && !armed;

        if (e.ChangedButton == MouseButton.Middle &&
            clickedItem?.DataContext is FileEntryItem { IsDirectory: true } folder)
        {
            _ = PaneVm?.NewTabAsync(folder.FullPath);
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Left &&
            clickedItem is null &&
            !IsOnListChrome(source) &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0)
        {
            lv.SelectedItems.Clear();
        }
    }

    // ─── Rectangle (Marquee) Selection ─────────────────────────────────────────

    /// <summary>
    /// Arms a selection rectangle for a left press that is not meant to drag files: on empty space in any view, or
    /// in Details on any column but Name (dragging the Name cell still moves the files), like Explorer.
    /// </summary>
    private bool ArmMarquee(ListView lv, Point position, DependencyObject? source, ModifierKeys modifiers)
    {
        _isMarqueeArmed = false;
        if (IsOnListChrome(source))
            return false;

        if (FindAncestor<ListViewItem>(source) is not null &&
            (!ReferenceEquals(lv, DetailsListView) || IsInNameCell(source)))
        {
            return false;
        }

        _isMarqueeArmed = true;
        _marqueeStartPoint = position;
        _marqueeModifiers = modifiers;
        // Snapshot before the row under the pointer reacts to the press, so Ctrl toggles against the old selection.
        _marqueeBaseSelection = lv.SelectedItems.OfType<FileEntryItem>().ToList();
        return true;
    }

    /// <summary>Starts the rectangle once the pointer has moved far enough, then follows it. True while it is active.</summary>
    private bool TrackMarquee(ListView lv, Point position, bool leftButtonPressed)
    {
        if (_marquee is not null)
        {
            if (leftButtonPressed)
                _marquee.Update(position);
            else
                FinishMarquee(lv);
            return true;
        }

        if (!_isMarqueeArmed)
            return false;

        if (!leftButtonPressed)
        {
            _isMarqueeArmed = false;
            return false;
        }

        Vector moved = position - _marqueeStartPoint;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return false;
        }

        _isMarqueeArmed = false;
        // Capture before the marquee exists: re-capturing can raise LostMouseCapture, which ends an active marquee.
        lv.CaptureMouse();
        _marquee = MarqueeSelector.Begin(
            lv,
            _marqueeStartPoint,
            byRows: ReferenceEquals(lv, DetailsListView),
            _marqueeModifiers,
            _marqueeBaseSelection,
            items => ApplyMarqueeSelection(lv, items));

        if (_marquee is null)
        {
            lv.ReleaseMouseCapture();
            return false;
        }

        _marquee.Update(position);
        return true;
    }

    private bool FinishMarquee(ListView lv)
    {
        _isMarqueeArmed = false;
        if (_marquee is null)
            return false;

        MarqueeSelector marquee = _marquee;
        _marquee = null;
        marquee.End();
        if (lv.IsMouseCaptured)
            lv.ReleaseMouseCapture();

        if (PaneVm?.IsActivePane == true)
            MainVm?.NotifyActiveSelectionChanged();
        return true;
    }

    /// <summary>Shows <paramref name="items"/> as the list's selection and pushes it to the tab in one step.</summary>
    private void ApplyMarqueeSelection(ListView lv, List<FileEntryItem> items)
    {
        if (PaneVm?.ActiveTab is not { } tab)
            return;

        var wanted = new HashSet<FileEntryItem>(items);
        _isSyncingSelection = true;
        try
        {
            for (int i = lv.SelectedItems.Count - 1; i >= 0; i--)
            {
                if (lv.SelectedItems[i] is not FileEntryItem item || !wanted.Contains(item))
                    lv.SelectedItems.RemoveAt(i);
            }

            var shown = lv.SelectedItems.OfType<FileEntryItem>().ToHashSet();
            foreach (FileEntryItem item in items)
            {
                if (!shown.Contains(item))
                    lv.SelectedItems.Add(item);
            }
        }
        finally
        {
            _isSyncingSelection = false;
        }

        tab.UpdateSelection(items);
        RememberShownSelection(tab, lv, items);
    }

    private void FileListView_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListView lv && FinishMarquee(lv))
            e.Handled = true;
    }

    private void FileListView_LostMouseCapture(object sender, MouseEventArgs e)
    {
        // Capture taken away mid-drag (Alt+Tab, a dialog): keep what is selected so far.
        if (sender is ListView lv && ReferenceEquals(e.OriginalSource, lv))
            FinishMarquee(lv);
    }

    private static bool IsOnListChrome(DependencyObject? source) =>
        FindAncestor<ScrollBar>(source) is not null || FindAncestor<GridViewColumnHeader>(source) is not null;

    private static bool IsInNameCell(DependencyObject? source)
    {
        for (DependencyObject? current = source; current is not null and not ListViewItem; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { Name: "NameCell" })
                return true;
        }
        return false;
    }

    private void FileListView_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is ListView marqueeList && TrackMarquee(marqueeList, e.GetPosition(marqueeList), e.LeftButton == MouseButtonState.Pressed))
        {
            // Keeps the list's own drag-to-extend selection and the file drag below from running.
            e.Handled = true;
            return;
        }

        if (!_isFileMouseDownOnItem ||
            e.LeftButton != MouseButtonState.Pressed ||
            sender is not ListView lv ||
            PaneVm?.ActiveTab is null)
        {
            return;
        }

        if (FindAncestor<ScrollBar>(e.OriginalSource as DependencyObject) is not null ||
            FindAncestor<GridViewColumnHeader>(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        Vector diff = e.GetPosition(lv) - _fileDragStartPoint;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance * 2 &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance * 2)
        {
            return;
        }

        var selectedPaths = PaneVm.ActiveTab.SelectedItems.Select(i => i.FullPath).ToArray();
        if (selectedPaths.Length == 0)
            return;

        _isFileMouseDownOnItem = false;
        var data = new DataObject(DataFormats.FileDrop, selectedPaths);
        DragDrop.DoDragDrop(lv, data, DragDropEffects.Copy | DragDropEffects.Move);
    }

    private void PaneRoot_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TabDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        if (!e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] files ||
            files.Length == 0 ||
            PaneVm?.ActiveTab is not { IsSearchTab: false } tab ||
            string.IsNullOrWhiteSpace(tab.CurrentPath))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        string destDir = ResolveDropDestinationDirectory(e.OriginalSource as DependencyObject, tab.CurrentPath);
        bool isMove = DetermineDropIsMove(e.KeyStates, files[0], destDir);
        e.Effects = isMove ? DragDropEffects.Move : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void PaneRoot_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] files ||
            files.Length == 0 ||
            PaneVm?.ActiveTab is not { IsSearchTab: false } tab ||
            string.IsNullOrWhiteSpace(tab.CurrentPath) ||
            MainVm is null)
        {
            AnswerDropSource(e, queued: false, isMove: false);
            return;
        }

        string destDir = ResolveDropDestinationDirectory(e.OriginalSource as DependencyObject, tab.CurrentPath);

        // Ignore dropping onto the exact same folder when moving
        bool isMove = DetermineDropIsMove(e.KeyStates, files[0], destDir);
        if (isMove && files.All(f => PathValidator.PathsEqual(Path.GetDirectoryName(f), destDir)))
        {
            AnswerDropSource(e, queued: false, isMove: false);
            return;
        }

        MainVm.QueueTransfer(files, destDir, isMove);
        AnswerDropSource(e, queued: true, isMove);
    }

    private static string ResolveDropDestinationDirectory(DependencyObject? hitTarget, string fallbackPaneDir)
    {
        var row = FindAncestor<ListViewItem>(hitTarget);
        if (row?.DataContext is FileEntryItem { IsDirectory: true } folderEntry)
            return folderEntry.FullPath;

        return fallbackPaneDir;
    }

    private static bool DetermineDropIsMove(DragDropKeyStates keyStates, string firstSourcePath, string destinationDir)
    {
        if ((keyStates & DragDropKeyStates.ControlKey) != 0)
            return false; // Explicit Copy

        if ((keyStates & DragDropKeyStates.ShiftKey) != 0)
            return true;  // Explicit Move

        // Windows Explorer standard: same volume defaults to Move, different volume defaults to Copy
        string? srcRoot = Path.GetPathRoot(firstSourcePath);
        string? dstRoot = Path.GetPathRoot(destinationDir);
        return !string.IsNullOrEmpty(srcRoot) &&
               string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null)
            return null;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;

            if (FindDescendant<T>(child) is { } nested)
                return nested;
        }

        return null;
    }
}
