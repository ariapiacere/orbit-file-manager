using OrbitFileManager;
using OrbitFileManager.Controls;
using OrbitFileManager.Models;
using OrbitFileManager.ViewModels;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Utilities;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace OrbitHarness;

// In-process UI harness: hosts the real App, drives MainViewModel and checks the visible WPF state.
public static class Program
{
    static string OutDir = "";
    static string Mode = "";
    static int Failures;
    static int DispatcherErrors;

    [STAThread]
    public static int Main(string[] args)
    {
        Mode = args.Length > 0 ? args[0] : "newfolder";
        OutDir = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "out");
        Directory.CreateDirectory(OutDir);

        // Without portable.txt (written by the build) the app would use, and change, the real Orbit data in AppData.
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, OrbitFileManager.Services.Settings.AppPathsService.PortableMarkerFileName)))
        {
            Console.Error.WriteLine($"portable.txt is missing next to {AppContext.BaseDirectory}: rebuild the harness (dotnet build). Not starting, so real Orbit data stays untouched.");
            return 1;
        }

        var app = new App();
        app.InitializeComponent();
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log($"DISPATCHER EXCEPTION: {e.Exception.GetType().Name}: {e.Exception.Message}");
            Failures++;
            DispatcherErrors++;
            e.Handled = true;
        };
        app.Startup += (_, _) =>
        {
            app.Dispatcher.BeginInvoke(async () =>
            {
                try { await RunAsync(); }
                catch (Exception ex) { Log("SCRIPT ERROR: " + ex); Failures++; }
                finally { Environment.Exit(Failures); }
            }, DispatcherPriority.ApplicationIdle);
        };
        app.Run();
        return Failures;
    }

    static void Log(string s) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {s}");

    static void Check(bool ok, string what)
    {
        Log((ok ? "PASS " : "FAIL ") + what);
        if (!ok) Failures++;
    }

    static MainWindow Win => (MainWindow)Application.Current.MainWindow;
    static MainViewModel Vm => (MainViewModel)Win.DataContext;
    static BrowserPaneControl LeftPane => (BrowserPaneControl)Win.FindName("LeftPaneControl");

    static async Task Settle(int ms = 400)
    {
        await Task.Delay(ms);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    static async Task WaitLoaded()
    {
        for (int i = 0; i < 100; i++)
        {
            if (Vm.ActiveTab is { IsLoading: false } t && !string.IsNullOrEmpty(t.CurrentPath))
                break;
            await Task.Delay(100);
        }
        await Settle();
    }

    static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    static void ShotFull(Window w, string name)
    {
        var root = (FrameworkElement)w.Content;
        root.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(w.Background ?? Brushes.Black, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(OutDir, name + ".png"));
        enc.Save(fs);
        Log($"shot {name}");
    }

    static async Task RunAsync()
    {
        // A hung layout must not block the run for ever.
        _ = Task.Run(async () =>
        {
            int limit = int.TryParse(Environment.GetEnvironmentVariable("HARNESS_TIMEOUT_S"), out int s) ? s : 240;
            await Task.Delay(TimeSpan.FromSeconds(limit));
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] TIMEOUT after {limit} s (UI thread hung?)");
            Environment.Exit(99);
        });
        await WaitLoaded();
        Win.Width = 1420; Win.Height = 880;
        await Settle();

        if (Mode == "newfolder")
            await NewFolderAndPasteTest();
        else if (Mode == "clipboard")
            await ClipboardTest();
        else if (Mode == "copyrepro")
            await CopyReproTest();
        else if (Mode == "fitcolumns")
            await FitColumnsTest();
        else if (Mode == "renamejump")
            await RenameJumpTest();
        else if (Mode == "queuebar")
            await QueueBarTest();
        else if (Mode == "favdock")
            await FavoritesDockTest();
        else if (Mode == "drives")
            await DrivesTest();
        else if (Mode == "settings")
            await SettingsTempTest();
        else if (Mode == "bigfolder")
            await BigFolderTest();
        else if (Mode == "addprofile")
            await AddProfile();
        else if (Mode == "viewswitch")
            await ViewSwitchTest();
        else if (Mode == "tabselect")
            await TabSelectTest();
        else if (Mode == "perfscan")
            await PerfScan();
        else if (Mode == "tiles")
            await TilesTest();
        else if (Mode == "listkeys")
            await ListKeysTest();
        else if (Mode == "smallfixes")
            await SmallFixesTest();
        else if (Mode == "keyscope")
            await KeyScopeTest();
        else if (Mode == "reloadkeep")
            await ReloadKeepTest();
        else if (Mode == "offline")
            await OfflineTest();
        else if (Mode == "movefallback")
            await MoveFallbackTest();
        else if (Mode == "movewatched")
            await MoveWatchedTest();
        else if (Mode == "closeprompt")
            await ClosePromptTest();
        else if (Mode == "targetrefresh")
            await TargetRefreshTest();
        else if (Mode == "thumbjobs")
            await ThumbJobsTest();
        else if (Mode == "targetcapture")
            await TargetCaptureTest();
        else if (Mode == "renamewatched")
            await RenameWatchedTest();
        else if (Mode == "tagfollow")
            await TagFollowTest();
        else if (Mode == "dialogbusy")
            await DialogBusyTest();
        else if (Mode == "copyperf")
            await CopyPerfTest();
        else if (Mode == "search")
            await SearchTest();
        else if (Mode == "renameperf")
            await RenamePerfTest();
        else if (Mode == "previewperf")
            await PreviewPerfTest();
        else if (Mode == "treeperf")
            await TreePerfTest();
        else if (Mode == "dropresult")
            await DropResultTest();
        else if (Mode == "pathsafety")
            await PathSafetyTest();
        else
            Log("unknown mode " + Mode);
    }

    // ── Big folders: how long a load takes and how long the UI thread is stuck ──
    static string MakeBigFolder(int count)
    {
        string dir = Path.Combine(Path.GetTempPath(), "orbit-big", $"f{count}");
        if (Directory.Exists(dir) && Directory.EnumerateFiles(dir).Count() == count) return dir;
        try { Directory.Delete(dir, true); } catch { }
        Directory.CreateDirectory(dir);
        string[] exts = [".txt", ".png", ".jpg", ".exr", ".psd", ".mp4", ".blend", ".json", ".pdf", ".zip"];
        for (int i = 0; i < count; i++)
            File.WriteAllBytes(Path.Combine(dir, $"shot_{i:D5}{exts[i % exts.Length]}"), Array.Empty<byte>());
        for (int i = 0; i < 20; i++) Directory.CreateDirectory(Path.Combine(dir, $"folder_{i:D2}"));
        return dir;
    }

    static async Task<(double total, double maxStall, int count)> TimeLoad(string dir, Func<Task> load)
    {
        var disp = Application.Current.Dispatcher;
        bool done = false;
        double maxStall = 0;
        var probe = Task.Run(async () =>
        {
            while (!Volatile.Read(ref done))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await disp.InvokeAsync(() => { }, DispatcherPriority.Input);
                maxStall = Math.Max(maxStall, sw.Elapsed.TotalMilliseconds);
                await Task.Delay(5);
            }
        });
        var total = System.Diagnostics.Stopwatch.StartNew();
        await load();
        for (int i = 0; i < 600 && (Vm.ActiveTab!.IsLoading || !PathsEq(Vm.ActiveTab.CurrentPath, dir)); i++) await Task.Delay(10);
        await disp.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        double t = total.Elapsed.TotalMilliseconds;
        Volatile.Write(ref done, true);
        await probe;
        return (t, maxStall, Vm.ActiveTab!.DisplayedItems.Count);
    }

    static bool PathsEq(string? a, string? b) => string.Equals(a?.TrimEnd(Path.DirectorySeparatorChar), b?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    static async Task BigFolderTest()
    {
        int[] sizes = (Environment.GetEnvironmentVariable("BIG_SIZES") ?? "1500,5000,15000").Split(',').Select(int.Parse).ToArray();
        string home = Path.GetTempPath();
        foreach (string viewName in (Environment.GetEnvironmentVariable("BIG_VIEWS") ?? "Details").Split(','))
        {
            var view = Enum.Parse<BrowserViewMode>(viewName);
            Vm.ActiveTab!.ViewMode = view;
            Vm.ActiveTab!.GroupByType = Environment.GetEnvironmentVariable("BIG_GROUP") == "1";
            await Settle(800);
            foreach (int n in sizes)
            {
                string dir = MakeBigFolder(n);
                await Vm.ActiveTab!.NavigateAsync(home);
                await Settle(500);
                var open = await TimeLoad(dir, () => Vm.ActiveTab!.NavigateAsync(dir));
                Log($"{viewName} open {n,6}: {open.total,7:0} ms total, UI stuck up to {open.maxStall,6:0} ms, rows {open.count}");
                await Settle(300);
                var refresh = await TimeLoad(dir, () => Vm.ActiveTab!.RefreshAsync());
                Log($"{viewName} F5   {n,6}: {refresh.total,7:0} ms total, UI stuck up to {refresh.maxStall,6:0} ms");
                var sort = await TimeLoad(dir, () => { Vm.ActiveTab!.ToggleSort(SortColumn.Modified); return Task.CompletedTask; });
                Log($"{viewName} sort {n,6}: {sort.total,7:0} ms total, UI stuck up to {sort.maxStall,6:0} ms");
                Vm.ActiveTab!.ToggleSort(SortColumn.Name);
                await Settle(300);
            }
        }
        await Vm.ActiveTab!.NavigateAsync(home);
        Vm.ActiveTab!.ViewMode = BrowserViewMode.Details;
        Vm.ActiveTab!.GroupByType = false;
        await Settle();
    }

    static async Task WaitTabLoaded()
    {
        await Settle(200);
        for (int i = 0; i < 300 && Vm.ActiveTab!.IsLoading; i++) await Task.Delay(20);
        await Settle(400);
    }

    static async Task ViewSwitchTest()
    {
        string dir = MakeBigFolder(1500);
        var tab = Vm.ActiveTab!;
        tab.ViewMode = BrowserViewMode.Details;
        await tab.NavigateAsync(dir);
        await WaitTabLoaded();
        var details = (ListView)LeftPane.FindName("DetailsListView");
        var large = (ListView)LeftPane.FindName("LargeIconsListView");
        Check(details.Items.Count == 1520 && large.ItemsSource is null, $"Details has the rows ({details.Items.Count}), hidden Large Icons has none");

        var pick = tab.DisplayedItems.Skip(30).Take(3).ToList();
        details.SelectedItems.Clear();
        foreach (var it in pick) details.SelectedItems.Add(it);
        await Settle();
        Check(tab.SelectedCount == 3, $"3 selected in Details (tab says {tab.SelectedCount})");

        // A switch that does not reload (List shares Details' icons): the list that is hidden now loses its rows, which
        // must not read as the user deselecting them (it held only because that list was already collapsed).
        var compact = (ListView)LeftPane.FindName("CompactListView");
        tab.ViewMode = BrowserViewMode.List;
        await Settle();
        Check(tab.SelectedCount == 3 && SelectionShown(compact, tab), $"List without a reload keeps the 3 (tab {tab.SelectedCount}, list {compact.SelectedItems.Count})");
        tab.ViewMode = BrowserViewMode.Details;
        await Settle();
        Check(tab.SelectedCount == 3 && SelectionShown(details, tab), $"back to Details without a reload keeps the 3 (tab {tab.SelectedCount}, list {details.SelectedItems.Count})");

        // A click made while a view switch reloads the folder (other icon size) is kept when the listing lands. In the
        // same synchronous block, so the load cannot land first: the Large list already has the rows and shows.
        var clicked = tab.DisplayedItems[40];
        tab.ViewMode = BrowserViewMode.LargeIcons;
        bool reloading = tab.IsLoading;
        large.SelectedItems.Clear();
        large.SelectedItems.Add(clicked);
        Check(reloading && tab.SelectedCount == 1 && ReferenceEquals(tab.SelectedItem, clicked), $"setup: a click during the icon-size reload reached the tab (loading {reloading}, tab {tab.SelectedCount})");
        await WaitTabLoaded();
        Check(tab.SelectedCount == 1 && tab.SelectedItem?.Name == clicked.Name && SelectionShown(large, tab),
            $"the click made while the switch reloaded is kept ({string.Join(",", tab.SelectedItems.Select(i => i.Name))}; list {large.SelectedItems.Count})");
        tab.ViewMode = BrowserViewMode.Details;
        await WaitTabLoaded();
        details.SelectedItems.Clear();
        foreach (var it in tab.DisplayedItems.Skip(30).Take(3)) details.SelectedItems.Add(it);
        pick = tab.DisplayedItems.Skip(30).Take(3).ToList();
        await Settle();
        Check(tab.SelectedCount == 3, $"3 selected in Details again (tab says {tab.SelectedCount})");

        tab.ViewMode = BrowserViewMode.LargeIcons;
        await WaitTabLoaded();
        var largeSel = large.SelectedItems.OfType<OrbitFileManager.Models.FileEntryItem>().Select(i => i.Name).OrderBy(n => n).ToList();
        Check(large.Items.Count == 1520 && details.ItemsSource is null, $"Large Icons has the rows ({large.Items.Count}), hidden Details has none");
        Check(tab.SelectedCount == 3 && largeSel.SequenceEqual(pick.Select(p => p.Name).OrderBy(n => n)), $"selection kept after switching to Large Icons (tab {tab.SelectedCount}, list {string.Join(",", largeSel)})");

        tab.ViewMode = BrowserViewMode.Details;
        await WaitTabLoaded();
        Check(details.Items.Count == 1520 && tab.SelectedCount == 3 && details.SelectedItems.Count == 3, $"back in Details: rows {details.Items.Count}, selected {details.SelectedItems.Count}");

        await TimeLoad(dir, () => tab.RefreshAsync());
        await Settle();
        Check(tab.SelectedCount == 3 && details.SelectedItems.Count == 3, $"F5 keeps the 3 selected (list {details.SelectedItems.Count})");

        tab.GroupByType = true;
        await Settle(500);
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(tab.DisplayedItems);
        Check(view.Groups?.Count > 1 && details.Items.Count == 1520, $"group by type: {view.Groups?.Count} groups");
        await TimeLoad(dir, () => tab.RefreshAsync());
        Check(view.Groups?.Count > 1 && details.Items.Count == 1520, $"F5 while grouped keeps groups ({view.Groups?.Count})");
        var sv = FindDescendant<ScrollViewer>(details)!;
        sv.ScrollToVerticalOffset(sv.ScrollableHeight / 2);
        await Settle(500);
        int realized = 0; int headers = 0;
        void Walk(DependencyObject d) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) { var c = VisualTreeHelper.GetChild(d, i); if (c is ListViewItem) realized++; if (c is GroupItem) headers++; Walk(c); } }
        Walk(details);
        Log($"grouped, scrolled to the middle: offset {sv.VerticalOffset:0}/{sv.ScrollableHeight:0}, rows on screen {realized}, groups realized {headers}");
        Check(realized > 5 && realized < 200, $"grouped rows are virtualized ({realized} created)");
        ShotFull(Win, "viewswitch-grouped-middle");
        sv.ScrollToTop();
        await Settle(300);
        tab.GroupByType = false;
        await Settle(400);

        tab.QuickFilterText = "shot_0001";
        await Settle(400);
        Check(details.Items.Count == 10, $"quick filter shows 10 rows ({details.Items.Count})");
        tab.QuickFilterText = "";
        await Settle(400);
        Check(details.Items.Count == 1520, $"clearing the filter shows all rows ({details.Items.Count})");
        ShotFull(Win, "viewswitch-details");
        await tab.NavigateAsync(Path.GetTempPath());
        await WaitTabLoaded();
    }

    // ── 1.3.6: what you see is what you act on. A tab switch shows the tab's own selection and scroll position ──
    /// <summary>The list highlights exactly the tab's selection (the same item instances).</summary>
    static bool SelectionShown(ListView lv, BrowserTabViewModel tab) =>
        lv.SelectedItems.OfType<FileEntryItem>().ToHashSet().SetEquals(tab.SelectedItems);

    /// <summary>The item's row (Details) or tile exists and lies inside the visible part of the list.</summary>
    static bool RowInView(ListView lv, object? item)
    {
        if (item is null || lv.ItemContainerGenerator.ContainerFromItem(item) is not ListViewItem c || !c.IsVisible) return false;
        if (FindDescendant<VirtualizingWrapPanel>(lv) is not null) return TileInView(lv, item);
        if (FindDescendant<DetailsRowsPanel>(lv) is not { } rows) return false;
        Rect b = c.TransformToAncestor(rows).TransformBounds(new Rect(c.RenderSize));
        return b.Top >= -1 && b.Bottom <= rows.ActualHeight + 1;
    }

    static string Names(BrowserTabViewModel tab) => string.Join(",", tab.SelectedItems.Select(i => i.Name));

    static async Task TabSelectTest()
    {
        if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
        Vm.ActivatePane(Vm.LeftPane);
        while (Vm.LeftPane.Tabs.Count > 1) Vm.LeftPane.CloseTab(Vm.LeftPane.Tabs[^1]);
        await Settle(300);
        string root = Path.Combine(Path.GetTempPath(), "orbit_tabselect");
        try { Directory.Delete(root, true); } catch { }
        string x = Path.Combine(root, "X"), y = Path.Combine(root, "Y"), src = Path.Combine(root, "src");
        foreach (string d in new[] { x, y, src }) Directory.CreateDirectory(d);
        for (int i = 0; i < 400; i++) File.WriteAllBytes(Path.Combine(x, $"file_{i:D4}.txt"), []);
        for (int i = 0; i < 300; i++) File.WriteAllBytes(Path.Combine(y, $"file_{i:D4}.txt"), []);
        File.WriteAllText(Path.Combine(src, "p.txt"), "p");
        File.WriteAllText(Path.Combine(src, "q.txt"), "q");
        int errorsBefore = DispatcherErrors;
        try
        {
            var details = (ListView)LeftPane.FindName("DetailsListView");
            var compact = (ListView)LeftPane.FindName("CompactListView");
            var thumbs = (ListView)LeftPane.FindName("ThumbnailsListView");
            var sv = FindDescendant<ScrollViewer>(details)!;

            // 1. Details in both tabs: entering a tab shows its own selection where the user left it.
            var a = Vm.LeftPane.ActiveTab!;
            a.ViewMode = BrowserViewMode.Details;
            await a.NavigateAsync(x);
            await WaitTabLoaded();
            details.SelectedItems.Clear();
            details.SelectedItems.Add(Item(a, "file_0300.txt"));
            await Settle();
            sv.ScrollToVerticalOffset(250);
            await Settle();
            double aOffset = sv.VerticalOffset;
            Check(aOffset > 100 && a.SelectedItem?.Name == "file_0300.txt", $"setup: tab A selects file_0300 and is scrolled to {aOffset:0}");

            await Vm.LeftPane.NewTabAsync(y);
            var b = Vm.LeftPane.ActiveTab!;
            b.ViewMode = BrowserViewMode.Details;
            await WaitTabLoaded();
            details.SelectedItems.Clear();
            details.SelectedItems.Add(Item(b, "file_0005.txt"));
            await Settle();
            Check(b.SelectedItem?.Name == "file_0005.txt" && SelectionShown(details, b), $"setup: tab B selects file_0005 ({Names(b)})");

            Vm.PreviousTab();
            await Settle();
            Check(ReferenceEquals(Vm.ActiveTab, a) && a.SelectedCount == 1 && a.SelectedItem?.Name == "file_0300.txt",
                $"entering A keeps A's selection ({a.SelectedCount}: {Names(a)})");
            Check(SelectionShown(details, a) && details.SelectedItems.Count == 1, $"and the list highlights it ({details.SelectedItems.Count} highlighted)");
            Check(Math.Abs(sv.VerticalOffset - aOffset) < 1, $"and A is scrolled where it was left ({sv.VerticalOffset:0}, left at {aOffset:0})");
            Check(b.SelectedCount == 1, $"leaving B did not change B ({Names(b)})");

            Vm.NextTab();
            await Settle();
            Check(ReferenceEquals(Vm.ActiveTab, b) && b.SelectedItem?.Name == "file_0005.txt" && SelectionShown(details, b) && details.SelectedItems.Count == 1,
                $"entering B again highlights B's file_0005 (tab {Names(b)}, list {details.SelectedItems.Count})");

            // Work queued for the tab being left (its selection changed just before the switch) must not run against the
            // tab entered: it scrolled A to A's selection instead of where A was left.
            b.UpdateSelection([Item(b, "file_0100.txt")!]);
            Vm.PreviousTab();
            await Settle();
            Check(ReferenceEquals(Vm.ActiveTab, a) && SelectionShown(details, a) && Math.Abs(sv.VerticalOffset - aOffset) < 1,
                $"a sync queued for the tab left does not move the tab entered (offset {sv.VerticalOffset:0}, left at {aOffset:0})");
            Vm.NextTab();
            await Settle();

            // 2. Different views: the scroll position comes back per tab and keyboard focus follows into the list now showing.
            b.ViewMode = BrowserViewMode.Thumbnails;
            await WaitTabLoaded();
            thumbs.SelectedItems.Clear();
            thumbs.SelectedItems.Add(Item(b, "file_0200.txt"));
            await Settle();
            var tsv = FindDescendant<ScrollViewer>(thumbs)!;
            tsv.ScrollToVerticalOffset(1000);
            await Settle();
            double bOffset = tsv.VerticalOffset;
            Win.Activate();
            thumbs.Focus();
            await Settle(200);
            Check(bOffset > 500 && thumbs.IsKeyboardFocusWithin && b.SelectedItem?.Name == "file_0200.txt",
                $"setup: B in Thumbnails selects file_0200, scrolled to {bOffset:0}, focus in the list {thumbs.IsKeyboardFocusWithin}");

            Vm.PreviousTab();
            await Settle();
            Check(a.SelectedItem?.Name == "file_0300.txt" && SelectionShown(details, a) && Math.Abs(sv.VerticalOffset - aOffset) < 1,
                $"Thumbnails -> Details: A's selection and position ({Names(a)}, offset {sv.VerticalOffset:0})");
            Check(details.IsKeyboardFocusWithin, $"keyboard focus moved into the Details list ({Keyboard.FocusedElement?.GetType().Name})");

            Vm.NextTab();
            await Settle();
            Check(b.SelectedItem?.Name == "file_0200.txt" && SelectionShown(thumbs, b) && thumbs.SelectedItems.Count == 1,
                $"Details -> Thumbnails: B's tile is highlighted ({Names(b)}, list {thumbs.SelectedItems.Count})");
            Check(Math.Abs(tsv.VerticalOffset - bOffset) < 1, $"and B is scrolled where it was left ({tsv.VerticalOffset:0}, left at {bOffset:0})");
            Check(thumbs.IsKeyboardFocusWithin, $"and keyboard focus is in the Thumbnails list ({Keyboard.FocusedElement?.GetType().Name})");

            // 2b. The focus that follows into the list does not scroll it: a focused tile one wheel notch above the visible
            // part still exists (the panel keeps a line beyond it), and focusing it would bring it back into view.
            double line = FindDescendant<VirtualizingWrapPanel>(thumbs)!.ItemBounds(0).Height;
            tsv.ScrollToVerticalOffset(line * 3);
            await Settle();
            var topTile = thumbs.Items.OfType<FileEntryItem>().First(i => RowInView(thumbs, i));
            thumbs.SelectedItems.Clear();
            thumbs.SelectedItems.Add(topTile);
            await Settle();
            Win.Activate();
            (thumbs.ItemContainerGenerator.ContainerFromItem(topTile) as ListViewItem)?.Focus();
            await Settle(200);
            tsv.ScrollToVerticalOffset(tsv.VerticalOffset + line);
            await Settle();
            double nudged = tsv.VerticalOffset;
            Check(ReferenceEquals(b.SelectedItem, topTile) && !RowInView(thumbs, topTile) &&
                  thumbs.ItemContainerGenerator.ContainerFromItem(topTile) is ListViewItem { IsKeyboardFocused: true },
                $"setup: B's focused tile {topTile.Name} is one line above the visible part and still exists (offset {nudged:0})");
            Vm.PreviousTab();
            await Settle();
            Vm.NextTab();
            await Settle();
            Check(Math.Abs(tsv.VerticalOffset - nudged) < 1 && thumbs.IsKeyboardFocusWithin && SelectionShown(thumbs, b),
                $"entering B again keeps it where it was left, focus in the list ({tsv.VerticalOffset:0}, left at {nudged:0}; {Keyboard.FocusedElement?.GetType().Name})");

            // A focused tile on screen gets the focus back, and nothing moves.
            tsv.ScrollToVerticalOffset(nudged - line);
            await Settle();
            double onScreen = tsv.VerticalOffset;
            (thumbs.ItemContainerGenerator.ContainerFromItem(topTile) as ListViewItem)?.Focus();
            await Settle(200);
            Vm.PreviousTab();
            await Settle();
            Vm.NextTab();
            await Settle();
            Check(Keyboard.FocusedElement is ListViewItem { DataContext: FileEntryItem focusedTile } && ReferenceEquals(focusedTile, topTile) &&
                  Math.Abs(tsv.VerticalOffset - onScreen) < 1,
                $"a focused tile on screen gets keyboard focus back ({((Keyboard.FocusedElement as FrameworkElement)?.DataContext as FileEntryItem)?.Name}, offset {tsv.VerticalOffset:0}, left at {onScreen:0})");

            // 3. Closing the active tab (Ctrl+W) goes through "no tab" before the next one (the tab strip clears its
            // selection first): focus still follows. The closed tab is in List view with a row focused, so the "no tab"
            // step looks at another list, which never had focus.
            await Vm.LeftPane.NewTabAsync(x);
            var c = Vm.LeftPane.ActiveTab!;
            c.ViewMode = BrowserViewMode.List;
            await WaitTabLoaded();
            compact.SelectedItems.Clear();
            compact.SelectedItems.Add(Item(c, "file_0000.txt"));
            await Settle(200);
            Win.Activate();
            (compact.ItemContainerGenerator.ContainerFromItem(c.SelectedItem!) as ListViewItem)?.Focus();
            await Settle(200);
            Check(Keyboard.FocusedElement is ListViewItem && compact.IsKeyboardFocusWithin, $"setup: focus on a row of the third tab's list ({Keyboard.FocusedElement?.GetType().Name})");
            Vm.CloseTab();
            await Settle();
            Check(ReferenceEquals(Vm.ActiveTab, b) && SelectionShown(thumbs, b) && thumbs.SelectedItems.Count == 1,
                $"after closing the active tab, B shows its selection ({Names(b)})");
            Check(thumbs.IsKeyboardFocusWithin, $"and keyboard focus is in its list ({Keyboard.FocusedElement?.GetType().Name})");

            // 4. A copy into the folder of a background tab selects what it made; entering the tab shows those items.
            Vm.PreviousTab();
            await Settle();
            Check(ReferenceEquals(Vm.ActiveTab, a), "setup: A is active during the copy");
            var job = await RunJob([Path.Combine(src, "p.txt"), Path.Combine(src, "q.txt")], y, move: false);
            await WaitFor(() => !b.IsLoading && b.SelectedCount == 2);
            // The folder watcher's reload of Y (the copy changed it) lands while B is still hidden; landing after the
            // switch, it would sync the list itself and hide what the switch does.
            await Settle(1500);
            await WaitFor(() => !b.IsLoading);
            Check(job.Status == JobStatus.Completed && SameSet(b.SelectedItems.Select(i => i.Name), ["p.txt", "q.txt"]),
                $"the background tab selected the copied items ({job.Status}; {Names(b)})");
            Vm.NextTab();
            await Settle();
            Check(SelectionShown(thumbs, b) && thumbs.SelectedItems.Count == 2, $"entering it highlights them ({thumbs.SelectedItems.Count})");
            Check(RowInView(thumbs, b.SelectedItem), $"and scrolls them into view (the selection changed while hidden; offset {tsv.VerticalOffset:0})");

            // 5. A restored session: the hidden tab's saved selection shows when it is entered.
            var session = Vm.BuildCurrentSessionState();
            session.LeftPane = new PaneSessionState
            {
                ActiveTabIndex = 0,
                Tabs =
                [
                    new TabSessionState { Path = y, ViewMode = BrowserViewMode.Details },
                    new TabSessionState { Path = x, ViewMode = BrowserViewMode.Details, SelectedPath = Path.Combine(x, "file_0350.txt") }
                ]
            };
            await Vm.ApplySessionStateAsync(session);
            await WaitFor(() => Vm.LeftPane.Tabs.Count == 2 && Vm.LeftPane.Tabs.All(t => !t.IsLoading));
            await Settle();
            var restored = Vm.LeftPane.Tabs[1];
            Check(restored.SelectedItem?.Name == "file_0350.txt", $"setup: the restored hidden tab holds its saved selection ({Names(restored)})");
            Vm.NextTab();
            await Settle();
            Check(ReferenceEquals(Vm.ActiveTab, restored) && SelectionShown(details, restored) && details.SelectedItems.Count == 1,
                $"entering the restored tab highlights file_0350 ({details.SelectedItems.Count} highlighted)");
            Check(RowInView(details, restored.SelectedItem), $"and it is scrolled into view (offset {sv.VerticalOffset:0})");

            // 6. Clicks made while a reload lists the folder are kept. Same synchronous block: the load cannot land first.
            var t = restored;
            details.SelectedItems.Clear();
            details.SelectedItems.Add(Item(t, "file_0010.txt"));
            await Settle();
            Task reload = t.RefreshAsync();
            details.SelectedItems.Clear();
            details.SelectedItems.Add(Item(t, "file_0020.txt"));
            var clickedInstance = t.SelectedItem;
            Check(t.IsLoading && clickedInstance?.Name == "file_0020.txt", $"setup: the click during the reload reached the tab ({Names(t)})");
            await reload;
            await Settle();
            Check(t.SelectedCount == 1 && t.SelectedItem?.Name == "file_0020.txt" && !ReferenceEquals(t.SelectedItem, clickedInstance),
                $"the reload keeps the click made while it listed ({Names(t)})");
            Check(SelectionShown(details, t) && details.SelectedItems.Count == 1, $"and the list highlights the new row ({details.SelectedItems.Count})");

            details.SelectedItems.Clear();
            details.SelectedItems.Add(Item(t, "file_0010.txt"));
            await Settle();
            reload = t.RefreshAsync();
            details.SelectedItems.Clear();
            Check(t.IsLoading && t.SelectedCount == 0, "setup: a click on empty space during the reload reached the tab");
            await reload;
            await Settle();
            Check(t.SelectedCount == 0 && details.SelectedItems.Count == 0, $"a selection cleared while the reload listed stays cleared ({Names(t)})");

            // 7. A reload that keeps the same selection leaves the list where it is; a changed selection is shown.
            details.SelectedItems.Clear();
            details.SelectedItems.Add(Item(t, "file_0300.txt"));
            await Settle();
            // At the bottom: replacing the rows by itself moves a Details list scrolled to its end, which must not show either.
            sv.ScrollToBottom();
            await Settle();
            double userOffset = sv.VerticalOffset;
            Check(userOffset > 320 && !RowInView(details, t.SelectedItem), $"setup: file_0300 selected, list scrolled to the end ({userOffset:0})");
            await t.RefreshAsync();
            await Settle();
            Check(t.SelectedItem?.Name == "file_0300.txt" && SelectionShown(details, t) && Math.Abs(sv.VerticalOffset - userOffset) < 1,
                $"a reload with the same selection leaves the list where it was (offset {sv.VerticalOffset:0}, was {userOffset:0})");
            await t.RefreshAsync(preserveSelection: false, explicitSelectPath: Path.Combine(x, "file_0350.txt"));
            await Settle();
            Check(t.SelectedItem?.Name == "file_0350.txt" && RowInView(details, t.SelectedItem),
                $"a reload that selects another item scrolls to it (offset {sv.VerticalOffset:0})");

            // 7b. The same after the user widened the selection around the focused item (Ctrl-click, a rectangle, Ctrl+A).
            // The focused item stays first, so no SelectedItem change syncs the list: the reload used to compare against
            // the count synced before and scrolled back to the focused item once.
            async Task SameSelectionReloadStays(string how, Action widen, int expectedCount)
            {
                string focused = t.SelectedItem!.Name;
                widen();
                await Settle();
                sv.ScrollToVerticalOffset(100);
                await Settle();
                double offset = sv.VerticalOffset;
                Check(t.SelectedCount == expectedCount && t.SelectedItem?.Name == focused && SelectionShown(details, t) && !RowInView(details, t.SelectedItem),
                    $"setup: {how} selects {t.SelectedCount} with {focused} first, list scrolled away to {offset:0}");
                await t.RefreshAsync();
                await Settle();
                Check(t.SelectedCount == expectedCount && t.SelectedItem?.Name == focused && SelectionShown(details, t) &&
                      Math.Abs(sv.VerticalOffset - offset) < 1,
                    $"after {how}, a reload with the same selection leaves the list where it was (offset {sv.VerticalOffset:0}, was {offset:0})");
            }

            await SameSelectionReloadStays("a Ctrl-click", () =>
            {
                details.SelectedItems.Add(Item(t, "file_0351.txt"));
                details.SelectedItems.Add(Item(t, "file_0352.txt"));
            }, 3);
            var applyMarquee = typeof(BrowserPaneControl).GetMethod("ApplyMarqueeSelection",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            await SameSelectionReloadStays("a selection rectangle", () => applyMarquee.Invoke(LeftPane,
                [details, new List<FileEntryItem> { Item(t, "file_0350.txt")!, Item(t, "file_0351.txt")!, Item(t, "file_0352.txt")!, Item(t, "file_0353.txt")! }]), 4);
            await SameSelectionReloadStays("Ctrl+A", () => LeftPane.SelectAllItems(), 400);
            details.SelectedItems.Clear();
            details.SelectedItems.Add(Item(t, "file_0350.txt"));
            await Settle();

            // 8. List view: its sideways position is remembered per tab.
            t.ViewMode = BrowserViewMode.List;
            await Settle();
            var lsv = FindDescendant<ScrollViewer>(compact)!;
            lsv.ScrollToHorizontalOffset(660);
            await Settle();
            double listOffset = lsv.HorizontalOffset;
            Vm.PreviousTab();
            await Settle();
            Vm.NextTab();
            await Settle();
            Check(listOffset > 100 && Math.Abs(lsv.HorizontalOffset - listOffset) < 1 && SelectionShown(compact, t),
                $"List view comes back at its sideways position ({lsv.HorizontalOffset:0}, left at {listOffset:0})");
            t.ViewMode = BrowserViewMode.Details;
            await Settle();

            // 9. A search tab opening its scope folder keeps the path. When that open lands while the tab is hidden, the
            // folder starts at the top, not at the results' scroll position (the position remembered for the tab matched
            // its path, selection and view).
            var s = Vm.LeftPane.CreateTabInstance();
            s.ViewMode = BrowserViewMode.Details;
            s.InitializeAsSearchTab("tabselect", x);
            Vm.LeftPane.Tabs.Add(s);
            Vm.LeftPane.ActiveTab = s;
            var found = Directory.GetFiles(y).Select(f => new FileEntryItem
            {
                Name = Path.GetFileName(f), FullPath = f, Extension = ".txt", TypeDescription = "Text Document",
                AttributesSummary = string.Empty, FormattedSize = "0 bytes", SizeBytes = 0
            }).ToList();
            s.AppendSearchResults(found);
            await Settle();
            sv.ScrollToVerticalOffset(100);
            await Settle();
            double resultsOffset = sv.VerticalOffset;
            Check(ReferenceEquals(Vm.ActiveTab, s) && s.IsSearchTab && s.DisplayedItems.Count == found.Count && found.Count >= 300 &&
                  s.SelectedCount == 0 && resultsOffset > 50,
                $"setup: a search tab rooted at X lists {s.DisplayedItems.Count} results, none selected, scrolled to {resultsOffset:0}");
            Task<bool> scopeOpen = s.NavigateAsync(x, addressEditAtRequest: null);
            Vm.PreviousTab(); // the folder is listed on another thread: the listing cannot land before the tab is left
            Check(s.IsLoading && !ReferenceEquals(Vm.ActiveTab, s), "setup: the search tab is left while its scope folder is listed");
            bool scopeOpened = await scopeOpen;
            await Settle();
            Check(scopeOpened && !s.IsSearchTab && PathsEq(s.CurrentPath, x) && s.DisplayedItems.Count == 400 && s.SelectedCount == 0,
                $"setup: the scope folder landed while the tab was hidden ({s.CurrentPath}, {s.DisplayedItems.Count} rows, {s.SelectedCount} selected)");
            Vm.NextTab();
            await Settle();
            Check(ReferenceEquals(Vm.ActiveTab, s) && sv.VerticalOffset < 1,
                $"entering it shows the folder from the top, not at the results' position (offset {sv.VerticalOffset:0}, results were at {resultsOffset:0})");
            Vm.LeftPane.CloseTab(s);
            await Settle();

            // 10. An open from a search tab failed: the tab still lists the results, at its scope folder. Open Containing
            // Folder on a result in that folder opens it in the same tab and selects the item. That is another listing, not
            // a reload of the same items: the item is brought into view although the user had that path selected.
            var f = Vm.LeftPane.CreateTabInstance();
            f.ViewMode = BrowserViewMode.Details;
            f.InitializeAsSearchTab("tabselect-failed", x);
            Vm.LeftPane.Tabs.Add(f);
            Vm.LeftPane.ActiveTab = f;
            string inScope = Path.Combine(x, "file_0010.txt");
            var results = Directory.GetFiles(y).Select(p => new FileEntryItem
            {
                Name = Path.GetFileName(p), FullPath = p, Extension = ".txt", TypeDescription = "Text Document",
                AttributesSummary = string.Empty, FormattedSize = "0 bytes", SizeBytes = 0
            }).ToList();
            results.Insert(150, new FileEntryItem
            {
                Name = "file_0010.txt", FullPath = inScope, Extension = ".txt", TypeDescription = "Text Document",
                AttributesSummary = string.Empty, FormattedSize = "0 bytes", SizeBytes = 0
            });
            f.AppendSearchResults(results);
            await Settle();
            bool goneOpened = await f.NavigateAsync(Path.Combine(root, "gone"), addressEditAtRequest: null);
            await Settle();
            Check(!goneOpened && !f.IsSearchTab && f.ShowsSearchResults && PathsEq(f.CurrentPath, x) && f.DisplayedItems.Count == results.Count,
                $"setup: an open from the search tab failed and it still lists its {f.DisplayedItems.Count} results at {f.CurrentPath}");
            sv.ScrollToVerticalOffset(140);
            await Settle();
            var hit = f.DisplayedItems.First(i => PathsEq(i.FullPath, inScope));
            details.SelectedItems.Clear();
            details.SelectedItems.Add(hit);
            await Settle();
            double atResults = sv.VerticalOffset;
            Check(ReferenceEquals(f.SelectedItem, hit) && f.SelectedCount == 1 && RowInView(details, hit) && atResults > 100,
                $"setup: the result X\\file_0010.txt is selected on screen, results scrolled to {atResults:0}");
            await Vm.OpenContainingFolderAsync();
            await WaitFor(() => !f.IsLoading && !f.ShowsSearchResults, 20000);
            await Settle();
            Check(ReferenceEquals(Vm.ActiveTab, f) && PathsEq(f.CurrentPath, x) && !f.ShowsSearchResults && f.DisplayedItems.Count == 400 &&
                  f.SelectedCount == 1 && f.SelectedItem?.Name == "file_0010.txt" && SelectionShown(details, f),
                $"setup: Open Containing Folder lists X in the same tab with file_0010 selected ({f.CurrentPath}, {f.DisplayedItems.Count} rows, {Names(f)})");
            Check(RowInView(details, f.SelectedItem),
                $"and brings it into view, not left at the results' position (offset {sv.VerticalOffset:0}, results were at {atResults:0})");
            // The listing it opened is reloaded with the same selection: that still leaves the list where the user has it.
            sv.ScrollToVerticalOffset(200);
            await Settle();
            double away = sv.VerticalOffset;
            await f.RefreshAsync();
            await Settle();
            Check(away > 100 && f.SelectedItem?.Name == "file_0010.txt" && SelectionShown(details, f) && Math.Abs(sv.VerticalOffset - away) < 1,
                $"a reload of that folder with the same selection then leaves the list where it was (offset {sv.VerticalOffset:0}, was {away:0})");
            Vm.LeftPane.CloseTab(f);
            await Settle();

            Check(DispatcherErrors == errorsBefore, "no unexpected-error dialog was raised");
        }
        finally
        {
            foreach (var tab in Vm.LeftPane.Tabs) tab.ViewMode = BrowserViewMode.Details;
            await ResetPanes(root);
        }
    }

    // ── Tile views on the virtualizing wrap panel ──
    static int RealizedTiles(DependencyObject root)
    {
        int n = 0;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is ListViewItem) n++; else n += RealizedTiles(c);
        }
        return n;
    }

    static void PressKey(UIElement target, Key key)
    {
        // Like real input: one event object; KeyDown is not raised once PreviewKeyDown was handled.
        var source = PresentationSource.FromVisual(target)!;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(args);
        if (args.Handled) return;
        args.RoutedEvent = Keyboard.KeyDownEvent;
        target.RaiseEvent(args);
    }

    /// <summary>The item's tile exists and lies fully inside the visible part of the list.</summary>
    static bool TileInView(ListView lv, object item)
    {
        if (lv.ItemContainerGenerator.ContainerFromItem(item) is not ListViewItem c || !c.IsVisible) return false;
        var panel = FindDescendant<VirtualizingWrapPanel>(lv)!;
        Rect b = c.TransformToAncestor(panel).TransformBounds(new Rect(c.RenderSize));
        return b.Left >= -1 && b.Top >= -1 && b.Right <= panel.ViewportWidth + 1 && b.Bottom <= panel.ViewportHeight + 1;
    }

    static async Task TilesTest()
    {
        if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync(); // a saved dual-pane session would halve the pane
        await Settle(300);
        int errorsBefore = DispatcherErrors;
        string dir = MakeBigFolder(5000);
        var tab = Vm.ActiveTab!;
        tab.ViewMode = BrowserViewMode.LargeIcons;
        await tab.NavigateAsync(dir);
        await WaitTabLoaded();
        await Settle(500);

        var large = (ListView)LeftPane.FindName("LargeIconsListView");
        var panel = FindDescendant<VirtualizingWrapPanel>(large);
        var sv = FindDescendant<ScrollViewer>(large)!;
        Check(panel is not null, "Large icons use the virtualizing wrap panel");
        if (panel is null) return;
        int count = large.Items.Count;
        Check(count == tab.DisplayedItems.Count && RealizedTiles(large) < 300, $"only on-screen tiles exist: {RealizedTiles(large)} of {count}");
        int perRow = (int)(panel.ViewportWidth / 122);
        double expectedExtent = Math.Ceiling(count / (double)perRow) * 112;
        Check(Math.Abs(sv.ExtentHeight - expectedExtent) < 1 && sv.ScrollableHeight > 0, $"scroll height covers the folder: {sv.ExtentHeight:0} px ({perRow} per row)");
        ShotFull(Win, "tiles-large-top");

        // The view model selects an item far down: the list scrolls to it and shows it selected.
        var far = tab.DisplayedItems[4000];
        tab.UpdateSelection([far]);
        await Settle(600);
        Check(TileInView(large, far) && large.SelectedItems.Count == 1 && ReferenceEquals(large.SelectedItem, far),
            $"selecting item 4,000 scrolls it into view (offset {sv.VerticalOffset:0}, tiles {RealizedTiles(large)})");
        ShotFull(Win, "tiles-large-far");

        // Keyboard: End, Home, Down, Right
        var farTile = (ListViewItem)large.ItemContainerGenerator.ContainerFromItem(far);
        farTile.Focus();
        await Settle(150);
        PressKey(farTile, Key.End);
        await Settle(500);
        var last = tab.DisplayedItems[^1];
        Check(ReferenceEquals(large.SelectedItem, last) && TileInView(large, last), $"End selects and shows the last item ({(large.SelectedItem as OrbitFileManager.Models.FileEntryItem)?.Name})");

        PressKey((UIElement)Keyboard.FocusedElement, Key.Home);
        await Settle(500);
        var first = tab.DisplayedItems[0];
        Check(ReferenceEquals(large.SelectedItem, first) && TileInView(large, first) && sv.VerticalOffset < 1, $"Home selects and shows the first item (offset {sv.VerticalOffset:0})");

        PressKey((UIElement)Keyboard.FocusedElement, Key.Down);
        await Settle(300);
        Check(ReferenceEquals(large.SelectedItem, tab.DisplayedItems[perRow]), $"Down moves one row ({large.Items.IndexOf(large.SelectedItem)}, expected {perRow})");
        PressKey((UIElement)Keyboard.FocusedElement, Key.Right);
        await Settle(300);
        Check(ReferenceEquals(large.SelectedItem, tab.DisplayedItems[perRow + 1]), $"Right moves one tile ({large.Items.IndexOf(large.SelectedItem)})");

        // Down repeatedly past the bottom edge: the list follows.
        for (int i = 0; i < 12; i++) { PressKey((UIElement)Keyboard.FocusedElement, Key.Down); await Settle(60); }
        await Settle(300);
        int expectedIdx = perRow + 1 + 12 * perRow;
        Check(large.Items.IndexOf(large.SelectedItem) == expectedIdx && TileInView(large, large.SelectedItem), $"12x Down past the edge keeps the tile in view (index {large.Items.IndexOf(large.SelectedItem)}, expected {expectedIdx}, offset {sv.VerticalOffset:0})");

        // Page Down
        int before = large.Items.IndexOf(large.SelectedItem);
        PressKey((UIElement)Keyboard.FocusedElement, Key.PageDown);
        await Settle(400);
        Check(large.Items.IndexOf(large.SelectedItem) > before && TileInView(large, large.SelectedItem), $"Page Down moves further down ({before} -> {large.Items.IndexOf(large.SelectedItem)})");

        // Mouse wheel
        sv.ScrollToTop();
        await Settle(300);
        panel.MouseWheelDown();
        await Settle(300);
        Check(sv.VerticalOffset > 50 && sv.VerticalOffset <= 150, $"one wheel notch scrolls about a row ({sv.VerticalOffset:0} px)");
        sv.ScrollToTop();
        await Settle(300);

        // Rubber band: 3 columns x 2 rows, then scroll 3 rows while dragging -> 3 x 5
        var picked = new List<OrbitFileManager.Models.FileEntryItem>();
        Point start = panel.TranslatePoint(new Point(2, 2), large);
        Point end = panel.TranslatePoint(new Point(122 * 2 + 10, 112 + 10), large);
        var marquee = MarqueeSelector.Begin(large, start, byRows: false, ModifierKeys.None, [], items => picked = items);
        Check(marquee is not null, "rubber band starts in Large icons");
        if (marquee is not null)
        {
            marquee.Update(end);
            await Settle(200);
            var expect6 = new[] { 0, 1, 2, perRow, perRow + 1, perRow + 2 }.Select(i => tab.DisplayedItems[i]).ToHashSet();
            Check(picked.Count == 6 && expect6.SetEquals(picked), $"band over 3x2 tiles selects those 6 ({picked.Count}: {string.Join(",", picked.Select(p => large.Items.IndexOf(p)))}; perRow {perRow}, offset {sv.VerticalOffset:0}/{sv.HorizontalOffset:0}, start {start}, end {end})");
            sv.ScrollToVerticalOffset(112 * 3);
            await Settle(300);
            marquee.Update(end);
            await Settle(200);
            Check(picked.Count == 15, $"after scrolling 3 rows during the drag, the band covers 3x5 tiles ({picked.Count})");
            ShotFull(Win, "tiles-marquee");
            marquee.End();
        }
        large.SelectedItems.Clear();
        await Settle(200);

        // Narrower window: fewer tiles per row, the layout follows.
        double oldWidth = Win.Width;
        Win.Width = Math.Max(900, oldWidth - 500);
        await Settle(600);
        int perRowNarrow = (int)(panel.ViewportWidth / 122);
        Check(perRowNarrow < perRow && Math.Abs(sv.ExtentHeight - Math.Ceiling(count / (double)perRowNarrow) * 112) < 1, $"narrower window: {perRowNarrow} per row, height {sv.ExtentHeight:0}");
        Win.Width = oldWidth;
        await Settle(600);

        // Small icons and Thumbnails
        tab.ViewMode = BrowserViewMode.SmallIcons;
        await WaitTabLoaded();
        var small = (ListView)LeftPane.FindName("SmallIconsListView");
        Check(RealizedTiles(small) > 20 && RealizedTiles(small) < 600, $"Small icons: {RealizedTiles(small)} tiles built of {small.Items.Count}");
        ShotFull(Win, "tiles-small");

        // List view: columns, scrolls sideways; the wheel scrolls sideways too.
        tab.ViewMode = BrowserViewMode.List;
        await WaitTabLoaded();
        var list = (ListView)LeftPane.FindName("CompactListView");
        var lsv = FindDescendant<ScrollViewer>(list)!;
        var lpanel = FindDescendant<VirtualizingWrapPanel>(list)!;
        Check(RealizedTiles(list) > 20 && RealizedTiles(list) < 600, $"List: {RealizedTiles(list)} rows built of {list.Items.Count}");
        Check(lsv.ExtentWidth > lsv.ViewportWidth * 5 && lsv.ScrollableHeight < 1, $"List scrolls sideways (width {lsv.ExtentWidth:0}, viewport {lsv.ViewportWidth:0}, scrollable height {lsv.ScrollableHeight:0})");
        var firstRow = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0);
        var secondRow = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(1);
        Point p0 = firstRow.TranslatePoint(new Point(), lpanel), p1 = secondRow.TranslatePoint(new Point(), lpanel);
        Check(Math.Abs(p0.X - p1.X) < 0.5 && p1.Y > p0.Y, $"List fills top to bottom first (row 2 at {p1.Y - p0.Y:0} px below row 1, height {firstRow.ActualHeight:0})");
        ShotFull(Win, "tiles-list");
        lpanel.MouseWheelDown();
        await Settle(300);
        Check(Math.Abs(lsv.HorizontalOffset - 220) < 1, $"a wheel notch in List moves one column sideways ({lsv.HorizontalOffset:0} px)");
        var lastItem = tab.DisplayedItems[^1];
        tab.UpdateSelection([lastItem]);
        await Settle(600);
        Check(TileInView(list, lastItem), $"selecting the last item scrolls the List to it (offset {lsv.HorizontalOffset:0} of {lsv.ScrollableWidth:0})");
        ShotFull(Win, "tiles-list-end");

        tab.ViewMode = BrowserViewMode.Thumbnails;
        await WaitTabLoaded();
        var thumbs = (ListView)LeftPane.FindName("ThumbnailsListView");
        Check(RealizedTiles(thumbs) > 5 && RealizedTiles(thumbs) < 300, $"Thumbnails: {RealizedTiles(thumbs)} tiles built of {thumbs.Items.Count}");

        tab.ViewMode = BrowserViewMode.Details;
        await WaitTabLoaded();
        Check(DispatcherErrors == errorsBefore, $"no unexpected-error dialog ({DispatcherErrors - errorsBefore})");
        await tab.NavigateAsync(Path.GetTempPath());
        await WaitTabLoaded();
    }

    // ── List view (columns, scrolls sideways): Home / End from the middle ──
    static (List<string> Paths, bool IsCut) ReadClipboardFiles()
    {
        if (!Clipboard.ContainsFileDropList())
            return ([], false);
        var paths = Clipboard.GetFileDropList().Cast<string>().ToList();
        bool cut = Clipboard.GetData("Preferred DropEffect") is MemoryStream ms && ms.Length >= 4 &&
                   (BitConverter.ToInt32(ms.ToArray(), 0) & 3) == 2;
        return (paths, cut);
    }

    static bool SameSet(IEnumerable<string> a, IEnumerable<string> b) =>
        new HashSet<string>(a, StringComparer.OrdinalIgnoreCase).SetEquals(b);

    /// <summary>
    /// Waits for the move of <paramref name="sources"/> and then, for a pasted cut, for Orbit's clipboard update after it
    /// (ReleaseCutAfterMoveAsync, done when the job leaves <c>_cutPastesRunning</c>). Each clipboard call there can wait
    /// about 2.5 s for another program that holds the clipboard, so a fixed pause after the move is not enough.
    /// </summary>
    static async Task<FileOperationJob> WaitMoveFinished(List<string> sources)
    {
        FileOperationJob? job = null;
        for (int i = 0; i < 200 && job is null; i++)
        {
            job = Vm.OperationQueue.Jobs.FirstOrDefault(j => j.IsMove && SameSet(j.SourcePaths, sources) && j.IsActive)
                  ?? Vm.OperationQueue.Jobs.FirstOrDefault(j => j.IsMove && SameSet(j.SourcePaths, sources));
            if (job is null) await Task.Delay(25);
        }
        await job!.Finished;
        var cutPastesRunning = VmField<List<FileOperationJob>>("_cutPastesRunning");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (cutPastesRunning.Contains(job) && sw.ElapsedMilliseconds < 20000)
            await Task.Delay(25);
        if (cutPastesRunning.Contains(job))
            Log($"  the clipboard update after the move is still running after {sw.ElapsedMilliseconds} ms");
        await Settle(200);
        return job;
    }

    // ── 1.3.4: keys handled before their work awaits; a cut stays on the clipboard until its move is done ──
    static async Task SmallFixesTest()
    {
        if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
        string root = Path.Combine(Path.GetTempPath(), "orbit_fixes_" + DateTime.Now.Ticks);
        var queue = Vm.OperationQueue;
        var originalResolver = queue.ConflictResolver;
        int dispatcherErrorsBefore = DispatcherErrors;
        try
        {
            // Keys: the event must come back handled from the raise itself, before the awaited work is done.
            string sub1 = Path.Combine(root, "keys", "sub1"), sub2 = Path.Combine(sub1, "sub2");
            Directory.CreateDirectory(sub2);
            File.WriteAllText(Path.Combine(sub1, "note.txt"), "n");
            var tab = Vm.ActiveTab!;
            tab.ViewMode = BrowserViewMode.Details;
            await tab.NavigateAsync(sub2);
            await WaitTabLoaded();
            Win.Activate();
            var list = (ListView)LeftPane.FindName("DetailsListView");
            list.Focus();
            await Settle(200);

            static bool HandledAtOnce(Key key)
            {
                var target = (UIElement)Keyboard.FocusedElement;
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                target.RaiseEvent(args);
                return args.Handled;
            }

            Check(Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase, $"focus is in the file list ({Keyboard.FocusedElement?.GetType().Name})");
            Check(HandledAtOnce(Key.F5), "F5 is marked handled before the refresh finishes");
            await WaitTabLoaded();
            Check(HandledAtOnce(Key.Back), "Backspace is marked handled before the folder above has loaded");
            await WaitTabLoaded();
            Check(PathValidator.PathsEqual(tab.CurrentPath, sub1), $"Backspace went up to sub1 ({tab.CurrentPath})");
            var sub2Item = tab.DisplayedItems.First(i => i.Name == "sub2");
            tab.UpdateSelection([sub2Item]);
            await Settle(300);
            (list.ItemContainerGenerator.ContainerFromItem(sub2Item) as ListViewItem)?.Focus();
            await Settle(150);
            Check(HandledAtOnce(Key.Enter), "Enter on a folder is marked handled before it has opened");
            await WaitTabLoaded();
            Check(PathValidator.PathsEqual(tab.CurrentPath, sub2), $"Enter opened sub2 once ({tab.CurrentPath}, back possible: {tab.CanGoBack})");

            // 1. A move that waits on a name clash: the cut stays on the clipboard until it is done.
            string src = Path.Combine(root, "src"), dst = Path.Combine(root, "dst");
            Directory.CreateDirectory(src); Directory.CreateDirectory(dst);
            File.WriteAllText(Path.Combine(src, "one.txt"), "1");
            File.WriteAllText(Path.Combine(src, "two.txt"), "2 new");
            File.WriteAllText(Path.Combine(dst, "two.txt"), "2 old");
            var gate = new TaskCompletionSource<ConflictDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
            int asked = 0;
            queue.ConflictResolver = _ => { asked++; return gate.Task; };

            await tab.NavigateAsync(src); await WaitTabLoaded();
            tab.UpdateSelection(tab.DisplayedItems.ToList());
            var cut1 = tab.DisplayedItems.Select(i => i.FullPath).ToList();
            await Vm.CutSelectedAsync();
            await tab.NavigateAsync(dst); await WaitTabLoaded();
            await Vm.PasteAsync();
            for (int i = 0; i < 200 && asked == 0; i++) await Task.Delay(25);
            Check(asked == 1, "the move waits at the name clash");
            var (during, duringCut) = ReadClipboardFiles();
            Check(duringCut && SameSet(during, cut1), $"while the move runs the clipboard still holds the cut ({during.Count} items, cut {duringCut})");
            int jobsBefore = queue.Jobs.Count;
            await Vm.PasteAsync();
            Check(queue.Jobs.Count == jobsBefore && Vm.StatusMessage.Contains("already being moved", StringComparison.Ordinal),
                $"a second Ctrl+V of the same cut is refused ('{Vm.StatusMessage}', jobs {jobsBefore} -> {queue.Jobs.Count})");
            gate.SetResult(new ConflictDecision(ConflictResolution.Overwrite, ApplyToAll: false));
            await WaitMoveFinished(cut1);
            Check(!Clipboard.ContainsFileDropList(), "once the move is done the cut is gone from the clipboard");
            Check(VmField<HashSet<string>?>("_activeCutPaths") is null, "nothing is shown as cut any more");
            Check(File.Exists(Path.Combine(dst, "one.txt")) && File.ReadAllText(Path.Combine(dst, "two.txt")) == "2 new" && Directory.GetFiles(src).Length == 0, "both files moved");
            queue.ConflictResolver = originalResolver;

            // 2. One file cannot move (in use): just that file stays cut, and pasting again moves it.
            string src2 = Path.Combine(root, "src2"), dst2 = Path.Combine(root, "dst2");
            Directory.CreateDirectory(src2); Directory.CreateDirectory(dst2);
            File.WriteAllText(Path.Combine(src2, "x.txt"), "x");
            File.WriteAllText(Path.Combine(src2, "y.txt"), "y");
            string y = Path.Combine(src2, "y.txt");
            await tab.NavigateAsync(src2); await WaitTabLoaded();
            tab.UpdateSelection(tab.DisplayedItems.ToList());
            var cut2 = tab.DisplayedItems.Select(i => i.FullPath).ToList();
            await Vm.CutSelectedAsync();
            await tab.NavigateAsync(dst2); await WaitTabLoaded();
            using (new FileStream(y, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await Vm.PasteAsync();
                var job2 = await WaitMoveFinished(cut2);
                Log($"move with a locked file: {job2.Status}, {job2.SummaryText}");
            }
            var (left, leftCut) = ReadClipboardFiles();
            Check(leftCut && left.Count == 1 && PathValidator.PathsEqual(left[0], y), $"after a move where one file failed, just that file stays cut ({string.Join(", ", left.Select(Path.GetFileName))}, cut {leftCut})");
            var shown = VmField<HashSet<string>?>("_activeCutPaths");
            Check(shown is { Count: 1 } && shown.Contains(y), $"and only it is still shown as cut ({shown?.Count ?? 0})");
            await Vm.PasteAsync();
            await WaitMoveFinished([y]);
            Check(File.Exists(Path.Combine(dst2, "y.txt")) && File.Exists(Path.Combine(dst2, "x.txt")) && !Clipboard.ContainsFileDropList(),
                "pasting again moves it and then empties the clipboard");

            // 2b. As 2, but another program (clipboard history, remote-desktop sync) holds the clipboard as the move ends:
            // Orbit's update after the move waits for it (over 0.7 s here), and the checks wait for that update to end.
            string src2b = Path.Combine(root, "src2b"), dst2b = Path.Combine(root, "dst2b");
            Directory.CreateDirectory(src2b); Directory.CreateDirectory(dst2b);
            File.WriteAllText(Path.Combine(src2b, "x.txt"), "x new");
            File.WriteAllText(Path.Combine(dst2b, "x.txt"), "x old");
            File.WriteAllText(Path.Combine(src2b, "y.txt"), "y");
            string y2b = Path.Combine(src2b, "y.txt");
            gate = new TaskCompletionSource<ConflictDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
            asked = 0;
            queue.ConflictResolver = _ => { asked++; return gate.Task; };
            await tab.NavigateAsync(src2b); await WaitTabLoaded();
            tab.UpdateSelection(tab.DisplayedItems.ToList());
            var cut2b = tab.DisplayedItems.Select(i => i.FullPath).ToList();
            await Vm.CutSelectedAsync();
            await tab.NavigateAsync(dst2b); await WaitTabLoaded();
            Task heldClipboard = Task.CompletedTask;
            using (new FileStream(y2b, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await Vm.PasteAsync();
                for (int i = 0; i < 200 && asked == 0; i++) await Task.Delay(25);
                heldClipboard = await HoldClipboard(1200);
                Check(asked == 1 && !ClipboardAccess.IsFreeNow(), $"setup: the move waits at the name clash (asked {asked}) and another program now holds the clipboard");
                gate.SetResult(new ConflictDecision(ConflictResolution.Overwrite, ApplyToAll: false));
                var job2b = await WaitMoveFinished(cut2b);
                Log($"move with a locked file and a held clipboard: {job2b.Status}, {job2b.SummaryText}");
            }
            var shown2b = VmField<HashSet<string>?>("_activeCutPaths");
            Check(shown2b is { Count: 1 } && shown2b.Contains(y2b), $"clipboard held as the move ends: once it frees, only the file that did not move is shown as cut ({shown2b?.Count ?? 0})");
            await heldClipboard;
            var (left2b, left2bCut) = ReadClipboardFiles();
            Check(left2bCut && left2b.Count == 1 && PathValidator.PathsEqual(left2b[0], y2b), $"and just that file stays cut on the clipboard ({string.Join(", ", left2b.Select(Path.GetFileName))}, cut {left2bCut})");
            queue.ConflictResolver = originalResolver;

            // 3. Something copied while the move runs is never wiped by it.
            string src3 = Path.Combine(root, "src3"), dst3 = Path.Combine(root, "dst3");
            Directory.CreateDirectory(src3); Directory.CreateDirectory(dst3);
            File.WriteAllText(Path.Combine(src3, "p.txt"), "new");
            File.WriteAllText(Path.Combine(dst3, "p.txt"), "old");
            gate = new TaskCompletionSource<ConflictDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
            asked = 0;
            queue.ConflictResolver = _ => { asked++; return gate.Task; };
            await tab.NavigateAsync(src3); await WaitTabLoaded();
            tab.UpdateSelection(tab.DisplayedItems.ToList());
            var cut3 = tab.DisplayedItems.Select(i => i.FullPath).ToList();
            await Vm.CutSelectedAsync();
            await tab.NavigateAsync(dst3); await WaitTabLoaded();
            await Vm.PasteAsync();
            for (int i = 0; i < 200 && asked == 0; i++) await Task.Delay(25);
            Clipboard.SetText("copied during the move");
            gate.SetResult(new ConflictDecision(ConflictResolution.Overwrite, ApplyToAll: false));
            await WaitMoveFinished(cut3);
            Check(Clipboard.ContainsText() && Clipboard.GetText() == "copied during the move", "text copied during the move is still on the clipboard afterwards");

            // 4. A copy into the folder on screen finishes while a missing folder is being opened: the tab stays, the reload
            // put off until the open ends shows the new file and keeps the reason; a later F5 clears it.
            await tab.NavigateAsync(dst3); await WaitTabLoaded();
            Task<bool> opening = tab.NavigateAsync(Path.Combine(root, "gone"));
            File.WriteAllText(Path.Combine(dst3, "made-during-open.txt"), "x");
            await tab.RefreshAsync(preserveSelection: true); // what the finished copy asks for
            bool opened = await opening;
            Check(!opened && tab.ErrorMessage is not null && PathValidator.PathsEqual(tab.CurrentPath, dst3), $"opening a missing folder says why and the tab stays ({tab.ErrorMessage})");
            bool Listed() => tab.DisplayedItems.Any(i => i.Name == "made-during-open.txt");
            for (int i = 0; i < 120 && !Listed(); i++) await Task.Delay(25);
            Check(Listed() && tab.ErrorMessage is not null, $"the folder on screen is reloaded afterwards and the message stays (listed {Listed()})");
            await Vm.RefreshAsync();
            await WaitTabLoaded();
            Check(tab.ErrorMessage is null && !tab.IsUnavailable, $"a later F5 clears it ({tab.ErrorMessage ?? "no message"})");
            Check(DispatcherErrors == dispatcherErrorsBefore, "no unexpected-error dialog was raised");
        }
        finally
        {
            queue.ConflictResolver = originalResolver;
            try { Clipboard.Clear(); } catch { }
            await Vm.NavigateToPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            await WaitLoaded();
            try { Directory.Delete(root, recursive: true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    static async Task ListKeysTest()
    {
        if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync(); // a saved dual-pane session would halve the pane
        await Settle(300);
        string dir = MakeBigFolder(5000);
        var tab = Vm.ActiveTab!;
        tab.ViewMode = BrowserViewMode.List;
        await tab.NavigateAsync(dir);
        await WaitTabLoaded();
        var list = (ListView)LeftPane.FindName("CompactListView");
        var mid = tab.DisplayedItems[2000];
        tab.UpdateSelection([mid]);
        await Settle(600);
        var tile = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(mid);
        tile.Focus();
        await Settle(150);
        PressKey(tile, Key.Home);
        await Settle(500);
        int afterHome = list.Items.IndexOf(list.SelectedItem);
        Check(afterHome == 0, $"List: Home from item 2000 selects item 0 (got {afterHome})");
        PressKey((UIElement)Keyboard.FocusedElement, Key.End);
        await Settle(500);
        int afterEnd = list.Items.IndexOf(list.SelectedItem);
        Check(afterEnd == list.Items.Count - 1 && TileInView(list, list.SelectedItem), $"List: End selects the last item {list.Items.Count - 1} (got {afterEnd})");

        // Shift / Ctrl (a raised key event cannot fake held modifiers, so call the panel's handler with them).
        var edgePanel = FindDescendant<VirtualizingWrapPanel>(list)!;
        list.SelectedItem = list.Items[list.Items.Count - 1];
        await Settle(200);
        edgePanel.GoToEdge(list, 0, ModifierKeys.Shift);
        await Settle(400);
        Check(list.SelectedItems.Count == list.Items.Count && TileInView(list, list.Items[0]), $"List: Shift+Home from the last item selects all {list.Items.Count} ({list.SelectedItems.Count})");
        edgePanel.GoToEdge(list, list.Items.Count - 1, ModifierKeys.Control);
        await Settle(400);
        Check(list.SelectedItems.Count == list.Items.Count && ReferenceEquals(Keyboard.FocusedElement, list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count - 1)),
            $"List: Ctrl+End moves the focus only (selected {list.SelectedItems.Count})");
        PressKey((UIElement)Keyboard.FocusedElement, Key.Home);
        await Settle(400);
        Check(list.SelectedItems.Count == 1 && list.SelectedIndex == 0 && TileInView(list, list.SelectedItem), $"List: Home leaves only item 0 selected ({list.SelectedItems.Count})");
        PressKey((UIElement)Keyboard.FocusedElement, Key.Right);
        await Settle(300);
        Check(list.SelectedItems.Count == 1 && list.SelectedIndex > 0, $"List: arrow keys continue from there ({list.SelectedIndex})");

        // Mouse wheel: a touchpad-sized event (delta 30 = a quarter notch) moves a quarter column.
        var lsv = FindDescendant<ScrollViewer>(list)!;
        var lpanel = FindDescendant<VirtualizingWrapPanel>(list)!;
        lsv.ScrollToLeftEnd();
        await Settle(300);
        list.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -30) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        lpanel.MouseWheelDown();
        await Settle(300);
        double expectQuarter = 220 * 0.25 * Math.Max(1, SystemParameters.WheelScrollLines) / 3.0;
        Check(Math.Abs(lsv.HorizontalOffset - expectQuarter) < 1, $"List: a quarter-notch wheel event scrolls {lsv.HorizontalOffset:0} px (expected {expectQuarter:0})");
        lpanel.MouseWheelDown();
        await Settle(300);
        Check(Math.Abs(lsv.HorizontalOffset - expectQuarter - 220 * Math.Max(1, SystemParameters.WheelScrollLines) / 3.0) < 1, $"List: a full notch after it scrolls one more column ({lsv.HorizontalOffset:0} px)");

        // Up from a folder far to the right: the List keeps that folder in view.
        string parent = Path.Combine(Path.GetTempPath(), "orbit-big", "dirs1000");
        if (!Directory.Exists(parent) || Directory.GetDirectories(parent).Length != 1000)
        {
            try { Directory.Delete(parent, true); } catch { }
            for (int i = 0; i < 1000; i++) Directory.CreateDirectory(Path.Combine(parent, $"sub_{i:0000}"));
        }
        await tab.NavigateAsync(Path.Combine(parent, "sub_0900"));
        await WaitTabLoaded();
        await tab.GoUpAsync();
        await WaitTabLoaded();
        await Settle(800);
        var sel = list.SelectedItem as OrbitFileManager.Models.FileEntryItem;
        Check(sel?.Name == "sub_0900" && TileInView(list, sel), $"List: Up selects sub_0900 and keeps it in view (selected {sel?.Name}, offset {lsv.HorizontalOffset:0})");
        ShotFull(Win, "list-up-keeps-folder");

        // Leaving Thumbnails stops the thumbnail work at once.
        string imgs = MakeImages(400);
        tab.ViewMode = BrowserViewMode.Thumbnails;
        await tab.NavigateAsync(imgs);
        for (int i = 0; i < 200 && !tab.DisplayedItems.Any(x => x.Thumbnail is not null); i++) await Task.Delay(10);
        tab.ViewMode = BrowserViewMode.Details;
        int atSwitch = tab.DisplayedItems.Count(x => x.Thumbnail is not null);
        await Settle(2000);
        int later = tab.DisplayedItems.Count(x => x.Thumbnail is not null);
        Check(atSwitch < 400 && later - atSwitch <= OrbitFileManager.Services.Thumbnails.ThumbnailService.MaxParallelThumbnails + 1,
            $"Thumbnails stop when leaving the view: {atSwitch} at the switch, {later} two seconds later");
        await WaitTabLoaded();

        // A drive refresh during a full rebuild no longer drops the rebuild.
        var oldRoot = Vm.FolderTreeRoots.FirstOrDefault();
        Task rebuild = Vm.RefreshDrivesAndTreeAsync();
        await Vm.RefreshDrivesInPlaceAsync();
        await rebuild;
        await Settle(500);
        Check(Vm.FolderTreeRoots.Count > 0 && !ReferenceEquals(Vm.FolderTreeRoots.FirstOrDefault(), oldRoot) && !Vm.StatusMessage.StartsWith("Drive connected", StringComparison.Ordinal),
            $"F5 rebuild survives a drive refresh during it (tree rebuilt: {!ReferenceEquals(Vm.FolderTreeRoots.FirstOrDefault(), oldRoot)}, status '{Vm.StatusMessage}')");

        tab.ViewMode = BrowserViewMode.Details;
        await WaitTabLoaded();
        await tab.NavigateAsync(Path.GetTempPath());
        await WaitTabLoaded();
    }

    // ── Performance scan: everyday actions on big folders ──
    static async Task<(double total, double maxStall)> TimeOp(Func<Task> op, Func<bool> done, int timeoutMs = 120000)
    {
        var disp = Application.Current.Dispatcher;
        bool finished = false;
        double maxStall = 0;
        var probe = Task.Run(async () =>
        {
            while (!Volatile.Read(ref finished))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await disp.InvokeAsync(() => { }, DispatcherPriority.Input);
                maxStall = Math.Max(maxStall, sw.Elapsed.TotalMilliseconds);
                await Task.Delay(5);
            }
        });
        var total = System.Diagnostics.Stopwatch.StartNew();
        await op();
        while (!done() && total.ElapsedMilliseconds < timeoutMs) await Task.Delay(10);
        await disp.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        double t = total.Elapsed.TotalMilliseconds;
        Volatile.Write(ref finished, true);
        await probe;
        return (t, maxStall);
    }

    static void Report(string what, (double total, double maxStall) r) =>
        Log($"PERF {what,-46} {r.total,8:0} ms total   UI stuck up to {r.maxStall,6:0} ms");

    static bool _autoConfirm;
    static void StartAutoConfirm()
    {
        _autoConfirm = true;
        _ = Task.Run(async () =>
        {
            while (_autoConfirm)
            {
                await Task.Delay(50);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var c = Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.ConfirmActionDialog>().FirstOrDefault(w => w.IsLoaded);
                    ((Button?)c?.FindName("ConfirmBtn"))?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
            }
        });
    }

    static string MakeFilesWithContent(string name, int count, int bytes)
    {
        string dir = Path.Combine(Path.GetTempPath(), "orbit-big", name);
        try { Directory.Delete(dir, true); } catch { }
        Directory.CreateDirectory(dir);
        var data = new byte[bytes];
        for (int i = 0; i < count; i++) File.WriteAllBytes(Path.Combine(dir, $"file_{i:D5}.dat"), data);
        return dir;
    }

    static string MakeImages(int count)
    {
        string dir = Path.Combine(Path.GetTempPath(), "orbit-big", $"img{count}");
        if (Directory.Exists(dir) && Directory.EnumerateFiles(dir).Count() == count) return dir;
        try { Directory.Delete(dir, true); } catch { }
        Directory.CreateDirectory(dir);
        var rnd = new Random(1);
        for (int i = 0; i < count; i++)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256))), null, new Rect(0, 0, 1600, 1200));
                for (int k = 0; k < 12; k++)
                    dc.DrawEllipse(new SolidColorBrush(Color.FromRgb((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256))), null, new Point(rnd.Next(1600), rnd.Next(1200)), 200, 150);
            }
            var rtb = new RenderTargetBitmap(1600, 1200, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new JpegBitmapEncoder { QualityLevel = 85 };
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(Path.Combine(dir, $"photo_{i:D4}.jpg"));
            enc.Save(fs);
        }
        return dir;
    }

    static async Task PerfScan()
    {
        var tab = Vm.ActiveTab!;
        tab.ViewMode = BrowserViewMode.Details;
        string big = MakeBigFolder(15000);
        string big5 = MakeBigFolder(5000);
        await tab.NavigateAsync(big);
        await WaitTabLoaded();

        // select all and back
        Report("Select all, 15,000 rows (Details)", await TimeOp(() => { Vm.SelectAll(); return Task.CompletedTask; }, () => tab.SelectedCount >= 15000));
        var details = (ListView)LeftPane.FindName("DetailsListView");
        Report("Click one row after select all", await TimeOp(() => { details.SelectedItems.Clear(); details.SelectedItems.Add(tab.DisplayedItems[5]); return Task.CompletedTask; }, () => tab.SelectedCount == 1));

        // quick filter typing
        Report("Type 'shot_01' into quick filter, 15,000", await TimeOp(async () =>
        {
            // a fast typist: one key every 60 ms
            foreach (string t in new[] { "s", "sh", "sho", "shot", "shot_", "shot_0", "shot_01" }) { tab.QuickFilterText = t; await Task.Delay(60); }
        }, () => tab.DisplayedItems.Count > 0 && tab.DisplayedItems.Count < 15020 && tab.DisplayedItems.All(i => i.Name.Contains("shot_01", StringComparison.OrdinalIgnoreCase))));
        Report("Clear quick filter, 15,000", await TimeOp(() => { tab.QuickFilterText = ""; return Task.CompletedTask; }, () => tab.DisplayedItems.Count == 15020));

        // back / forward between two big folders
        await tab.NavigateAsync(big5); await WaitTabLoaded();
        Report("Back to the 15,000 folder", await TimeOp(() => tab.GoBackAsync(), () => !tab.IsLoading && tab.DisplayedItems.Count == 15020));
        Report("Forward to the 5,000 folder", await TimeOp(() => tab.GoForwardAsync(), () => !tab.IsLoading && tab.DisplayedItems.Count == 5020));

        // icon views
        foreach (var mode in new[] { BrowserViewMode.List, BrowserViewMode.SmallIcons, BrowserViewMode.LargeIcons })
        {
            Report($"Switch to {mode}, 5,000", await TimeOp(() => { tab.ViewMode = mode; return Task.CompletedTask; }, () => !tab.IsLoading));
            Report($"Select all in {mode}, 5,000", await TimeOp(() => { Vm.SelectAll(); return Task.CompletedTask; }, () => tab.SelectedCount >= 5000));
        }
        tab.ViewMode = BrowserViewMode.Details;
        await WaitTabLoaded();

        // copy 2,000 small files through the queue
        string src = MakeFilesWithContent("copysrc", 2000, 4096);
        string dst = Path.Combine(Path.GetTempPath(), "orbit-big", "copydst");
        try { Directory.Delete(dst, true); } catch { }
        Directory.CreateDirectory(dst);
        await tab.NavigateAsync(dst); await WaitTabLoaded();
        var sources = Directory.GetFiles(src).ToList();
        Report("Copy 2,000 files (4 KB) via the queue", await TimeOp(() => { Vm.QueueTransfer(sources, dst, false); return Task.CompletedTask; },
            () => Directory.GetFiles(dst).Length >= 2000 && !tab.IsLoading && tab.DisplayedItems.Count >= 2000));
        await Settle(1500);
        Log($"rows in destination after copy: {tab.DisplayedItems.Count}");

        // delete them permanently
        StartAutoConfirm();
        Vm.SelectAll(); await Settle(300);
        Report("Delete 2,000 files permanently", await TimeOp(() => Vm.DeletePermanentlyAsync(), () => Directory.GetFiles(dst).Length == 0 && tab.DisplayedItems.Count == 0));
        _autoConfirm = false;

        // thumbnails
        string imgs = MakeImages(400);
        tab.ViewMode = BrowserViewMode.Thumbnails;
        await Settle(300);
        int Thumbs() => tab.DisplayedItems.Count(i => i.Thumbnail is not null);
        Report("Open 400 photos in Thumbnails, first 20 shown", await TimeOp(() => tab.NavigateAsync(imgs), () => !tab.IsLoading && Thumbs() >= 20));
        Report("... all 400 thumbnails", await TimeOp(() => Task.CompletedTask, () => Thumbs() >= 400, 180000));
        ShotFull(Win, "perf-thumbnails");
        tab.ViewMode = BrowserViewMode.Details;
        await tab.NavigateAsync(Path.GetTempPath());
        await WaitTabLoaded();
        Log($"working set {Environment.WorkingSet / 1048576} MB");
    }

    static async Task AddProfile()
    {
        string dir = MakeBigFolder(5000);
        await Vm.ActiveTab!.NavigateAsync(dir);
        await Settle(800);
        var tab = Vm.ActiveTab!;
        var items = tab.DisplayedItems.ToList();
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(tab.DisplayedItems);
        Log($"rows {items.Count}, groups {view.GroupDescriptions.Count}, sorts {view.SortDescriptions.Count}, view {view.GetType().Name}");
        string[] names = ["DetailsListView", "CompactListView", "SmallIconsListView", "LargeIconsListView", "ThumbnailsListView"];
        foreach (string n in names)
        {
            var lv = (ListView)LeftPane.FindName(n);
            Log($"{n}: visible={lv.IsVisible} panel={(FindDescendant<Panel>(lv)?.GetType().Name ?? "none")} virtualizing={VirtualizingPanel.GetIsVirtualizing(lv)}");
        }

        double Refill()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            tab.DisplayedItems.Clear();
            foreach (var it in items) tab.DisplayedItems.Add(it);
            return sw.Elapsed.TotalMilliseconds;
        }

        Log($"refill, all bound: {Refill():0} ms"); await Settle(300);
        var saved = new Dictionary<ListView, System.Windows.Data.BindingExpression?>();
        foreach (string n in names)
        {
            var lv = (ListView)LeftPane.FindName(n);
            saved[lv] = lv.GetBindingExpression(ItemsControl.ItemsSourceProperty);
            lv.ItemsSource = null;
        }
        await Settle(300);
        Log($"refill, none bound: {Refill():0} ms"); await Settle(300);
        foreach (string n in names)
        {
            var lv = (ListView)LeftPane.FindName(n);
            lv.ItemsSource = tab.DisplayedItems;
            await Settle(300);
            Log($"refill, only {n} bound: {Refill():0} ms");
            await Settle(300);
            lv.ItemsSource = null;
            await Settle(300);
        }
        // selection cost
        var details = (ListView)LeftPane.FindName("DetailsListView");
        details.ItemsSource = tab.DisplayedItems;
        await Settle(300);
        details.SelectedItems.Add(items[10]);
        await Settle(300);
        Log($"refill, details bound + 1 selected: {Refill():0} ms");
        await Settle(300);
        var sw2 = System.Diagnostics.Stopwatch.StartNew();
        var col = new System.Collections.ObjectModel.ObservableCollection<OrbitFileManager.Models.FileEntryItem>(items);
        details.ItemsSource = col;
        Log($"swap in a new filled collection: {sw2.Elapsed.TotalMilliseconds:0} ms");
        await Settle(300);
        Log($"after layout: {sw2.Elapsed.TotalMilliseconds:0} ms");
    }

    // ── Settings: data folder in AppData + Clear Temp Files ──
    static async Task SettingsTempTest()
    {
        Check(Vm.StorageModeBadge == "Portable", $"harness runs portable because of portable.txt (badge={Vm.StorageModeBadge})");

        string root = Path.Combine(Path.GetTempPath(), "orbit-settings-harness");
        try { Directory.Delete(root, true); } catch { }
        string install = Path.Combine(root, "Downloads");
        string appData = Path.Combine(root, "LocalAppData", "OrbitFileManager");
        Directory.CreateDirectory(Path.Combine(install, "Data"));
        File.WriteAllText(Path.Combine(install, "Data", "favorites.json"), "[{\"name\":\"Jobs\",\"path\":\"C:\\\\Windows\",\"category\":\"Favorite\"}]");

        var paths = new OrbitFileManager.Services.Settings.AppPathsService(install, appData);
        Check(!paths.IsPortable && paths.StorageRoot == appData, $"data folder is AppData: {paths.StorageRoot}");
        Check(paths.Migration?.CopiedFiles.Contains("favorites.json") == true, "old portable favorites.json was brought over");

        void Put(string path, int bytes) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, new byte[bytes]); }
        // Orbit never writes to Cache: whatever is there belongs to someone else and must be kept.
        string notOurs = Path.Combine(paths.CacheDirectory, "thumbs", "a.bin");
        Put(notOurs, 250_000);
        Put(Path.Combine(paths.LogsDirectory, "orbit-20261101.jsonl"), 3_000_000);
        string todaysLog = Path.Combine(paths.LogsDirectory, $"orbit-{DateTime.Now:yyyyMMdd}.jsonl");
        Put(todaysLog, 1000);

        var settings = new AppSettings();
        var dialog = new OrbitFileManager.Views.Dialogs.SettingsDialog(settings, null, paths, useDarkTitleBar: true) { Owner = Win };
        dialog.Show();
        var tempText = (TextBlock)dialog.FindName("TempSizeText");
        var clearButton = (Button)dialog.FindName("ClearTempButton");
        for (int i = 0; i < 50 && !tempText.Text.StartsWith("Temporary files: 3"); i++) await Task.Delay(100);
        await Settle();
        Log("temp text: " + tempText.Text);
        Check(tempText.Text.StartsWith("Temporary files: 3") && clearButton.IsEnabled, "Settings shows the temp size and the button is on");
        Log("header: " + ((TextBlock)dialog.FindName("StorageModeHeader")).Text + " | " + ((TextBlock)dialog.FindName("StoragePathText")).Text);
        FindDescendant<ScrollViewer>(dialog)?.ScrollToEnd();
        await Settle();
        ShotFull(dialog, "settings-before");

        bool confirmed = false;
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 100 && !confirmed; i++)
            {
                await Task.Delay(100);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var confirm = Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.ConfirmActionDialog>().FirstOrDefault();
                    if (confirm is null || !confirm.IsLoaded) return;
                    Log("confirm says: " + ((TextBlock)confirm.FindName("MessageBodyText")).Text.Replace("\n", " / "));
                    ShotFull(confirm, "settings-confirm");
                    confirmed = true;
                    ((Button)confirm.FindName("ConfirmBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
            }
        });
        clearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 100 && !tempText.Text.StartsWith("Cleared"); i++) await Task.Delay(100);
        await Settle();
        Log("after: " + tempText.Text);
        Check(confirmed, "a confirmation was shown first");
        Check(tempText.Text.StartsWith("Cleared 3") && !clearButton.IsEnabled, "cleared and the button is off");
        Check(!File.Exists(Path.Combine(paths.LogsDirectory, "orbit-20261101.jsonl")), "the old log is gone");
        Check(File.Exists(notOurs), "a file in Cache (not Orbit's) is kept");
        Check(File.Exists(todaysLog) && File.Exists(paths.FavoritesFilePath), "today's log and favorites.json are kept");
        FindDescendant<ScrollViewer>(dialog)?.ScrollToEnd();
        await Settle();
        ShotFull(dialog, "settings-after");
        ((RadioButton)dialog.FindName("LightThemeRadio")).IsChecked = true;
        Application.Current.Resources.MergedDictionaries.ToList(); // no live theme preview without the callback; shot stays dark
        dialog.Close();
        try { Directory.Delete(root, true); } catch { }
    }

    // ── A drive plugged in / removed while Orbit runs (simulated with subst) ──
    static int RunSubst(string args)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("subst.exe", args)
            { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit(10000);
        return p.ExitCode;
    }

    static async Task DrivesTest()
    {
        string folder = Path.Combine(Path.GetTempPath(), "orbit_drive_" + DateTime.Now.Ticks);
        Directory.CreateDirectory(Path.Combine(folder, "Shots"));
        string used = string.Join("", Environment.GetLogicalDrives().Select(d => d[0]));
        char letter = "ZYXWVUTSRQPONMLKJIHGFE".First(c => !used.Contains(c));
        string root = $"{letter}:\\";
        bool mounted = false;
        try
        {
            Vm.ShowSidebar = true;
            if (Vm.MiniTreeMode) Vm.ToggleMiniTreeModeCommand.Execute(null);
            await Settle(500);
            var cNode = Vm.FolderTreeRoots.First(n => n.FullPath.StartsWith("C:", StringComparison.OrdinalIgnoreCase));
            cNode.IsExpanded = true;
            await Settle(1500);
            Log($"tree has {Vm.FolderTreeRoots.Count} drives, C: expanded with {cNode.Children.Count} children; using {root}");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            Check(RunSubst($"{letter}: \"{folder}\"") == 0, $"simulated drive {root} created (subst)");
            mounted = true;
            while (!Vm.FolderTreeRoots.Any(n => n.FullPath.Equals(root, StringComparison.OrdinalIgnoreCase)) && sw.ElapsedMilliseconds < 8000)
                await Task.Delay(100);
            await Settle(300);
            Check(Vm.Drives.Any(d => d.RootPath.Equals(root, StringComparison.OrdinalIgnoreCase)), $"new drive appears in DRIVES by itself ({sw.ElapsedMilliseconds} ms)");
            Check(Vm.FolderTreeRoots.Any(n => n.FullPath.Equals(root, StringComparison.OrdinalIgnoreCase)), "and in the folder tree");
            Check(Vm.StatusMessage.Contains("Drive connected", StringComparison.Ordinal), $"status bar says so: {Vm.StatusMessage}");
            var cAfter = Vm.FolderTreeRoots.First(n => n.FullPath.StartsWith("C:", StringComparison.OrdinalIgnoreCase));
            Check(ReferenceEquals(cAfter, cNode) && cAfter.IsExpanded, "C: in the tree is the same node and still expanded");
            var order = Vm.FolderTreeRoots.Select(n => n.FullPath.Substring(0, 1)).ToList();
            Check(order.SequenceEqual(order.OrderBy(x => x, StringComparer.Ordinal)), $"tree stays in drive order ({string.Join(" ", order)})");
            ShotFull(Win, "drive_connected");

            await Vm.NavigateToPathAsync(root);
            await WaitLoaded();
            Check(Vm.ActiveTab!.DisplayedItems.Any(i => i.Name == "Shots"), "the new drive opens");

            sw.Restart();
            Check(RunSubst($"{letter}: /D") == 0, $"simulated drive {root} removed");
            mounted = false;
            while (Vm.Drives.Any(d => d.RootPath.Equals(root, StringComparison.OrdinalIgnoreCase)) && sw.ElapsedMilliseconds < 8000)
                await Task.Delay(100);
            await Settle(300);
            Check(!Vm.Drives.Any(d => d.RootPath.Equals(root, StringComparison.OrdinalIgnoreCase)) &&
                  !Vm.FolderTreeRoots.Any(n => n.FullPath.Equals(root, StringComparison.OrdinalIgnoreCase)),
                $"removed drive disappears from DRIVES and the tree ({sw.ElapsedMilliseconds} ms)");
            Check(Vm.StatusMessage.Contains("Drive removed", StringComparison.Ordinal), $"status bar says so: {Vm.StatusMessage}");
            Check(ReferenceEquals(Vm.FolderTreeRoots.First(n => n.FullPath.StartsWith("C:", StringComparison.OrdinalIgnoreCase)), cNode) && cNode.IsExpanded,
                "C: is still the same expanded node");
        }
        finally
        {
            if (mounted) RunSubst($"{letter}: /D");
            await Vm.NavigateToPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            await WaitLoaded();
            try { Directory.Delete(folder, recursive: true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    // ── Favorites dock pinned at the top of the sidebar ──
    static async Task FavoritesDockTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit_fav_" + DateTime.Now.Ticks);
        var folders = Enumerable.Range(0, 30).Select(i => Path.Combine(root, $"Project {i:D2} - Board refs")).ToList();
        foreach (string d in folders) Directory.CreateDirectory(d);
        var originalFavorites = Vm.FavoriteItems.Select(f => f.Path).ToList();
        var dock = (Border)Win.FindName("FavoritesDock");
        var sidebarRoot = (Grid)Win.FindName("SidebarRoot");
        var rest = (ScrollViewer)Win.FindName("SidebarScrollViewer");
        var favScroll = (ScrollViewer)Win.FindName("FavoritesScrollViewer");
        var content = (UIElement)Win.Content;
        Point TopOf(FrameworkElement e) => e.TranslatePoint(new Point(0, 0), content);
        try
        {
            Vm.ShowSidebar = true;
            if (Vm.MiniTreeMode) Vm.ToggleMiniTreeModeCommand.Execute(null);
            foreach (var f in Vm.FavoriteItems.ToList()) Vm.RemoveFavoriteCommand.Execute(f);
            await Settle(500);
            Check(Vm.FavoriteItems.Count == 0 && FindDescendants<TextBlock>(dock).Any(t => t.IsVisible && t.Text.StartsWith("Drag folders here", StringComparison.Ordinal)),
                "no favorites: the dock shows the 'Drag folders here' hint");

            await Vm.DropPathsIntoFavoritesAsync(folders.Take(4));
            await Settle(600);
            Point dockTop = TopOf(dock), sidebarTop = TopOf(sidebarRoot);
            Check(Math.Abs(dockTop.Y - sidebarTop.Y) < 1 && Math.Abs(dockTop.X - sidebarTop.X) < 1, $"Favorites dock sits at the top-left of the sidebar ({dockTop.X:0},{dockTop.Y:0})");
            var firstFav = FindDescendants<Button>(dock).First(b => b.IsVisible && b.ToolTip is string tip && tip == folders[0]);
            Point favBefore = TopOf(firstFav);
            Log($"rest of the sidebar can scroll {rest.ScrollableHeight:0} px");
            Check(rest.ScrollableHeight > 0, "the rest of the sidebar is long enough to scroll");
            ShotFull(Win, "favdock_top");
            rest.ScrollToBottom();
            await Settle(500);
            Point favAfter = TopOf(firstFav);
            Check(rest.VerticalOffset > 0 && Math.Abs(favAfter.Y - favBefore.Y) < 0.5,
                $"scrolling the sidebar to the bottom ({rest.VerticalOffset:0} px) leaves the favorites where they were (y {favBefore.Y:0} -> {favAfter.Y:0})");
            Check(TopOf(rest).Y >= TopOf(dock).Y + dock.ActualHeight - 0.5, "the scrolling part starts below the dock");
            ShotFull(Win, "favdock_scrolled");
            rest.ScrollToTop();

            await Vm.DropPathsIntoFavoritesAsync(folders.Skip(4));
            await Settle(700);
            Check(Vm.FavoriteItems.Count == 30, $"30 favorites ({Vm.FavoriteItems.Count})");
            double limit = sidebarRoot.ActualHeight * 0.45;
            Check(favScroll.ActualHeight <= limit + 0.5 && favScroll.ScrollableHeight > 0,
                $"with 30 favorites the list stays within 45% ({favScroll.ActualHeight:0} of {limit:0} px) and scrolls inside ({favScroll.ScrollableHeight:0} px)");
            var treeSection = (FrameworkElement)Win.FindName("FolderTreeSection");
            double below = rest.ActualHeight + (treeSection?.IsVisible == true ? treeSection.ActualHeight : 0);
            Check(below > sidebarRoot.ActualHeight * 0.4, $"the rest of the sidebar keeps its room ({below:0} px: lists {rest.ActualHeight:0}, tree {treeSection?.ActualHeight ?? 0:0})");
            ShotFull(Win, "favdock_many");
        }
        finally
        {
            foreach (var f in Vm.FavoriteItems.ToList()) Vm.RemoveFavoriteCommand.Execute(f);
            if (originalFavorites.Count > 0) await Vm.DropPathsIntoFavoritesAsync(originalFavorites);
            try { Directory.Delete(root, recursive: true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    // ── File operation queue: one bar by default ──
    static List<OrbitFileManager.Services.FileOperations.FileOperationJob> VisibleQueueRows() =>
        FindDescendants<Border>(Win)
            .Where(b => b.DataContext is OrbitFileManager.Services.FileOperations.FileOperationJob && b.ToolTip is string && b.IsVisible)
            .Select(b => (OrbitFileManager.Services.FileOperations.FileOperationJob)b.DataContext)
            .Distinct().ToList();

    static string ShowAllButtonText()
    {
        var button = (Button)Win.FindName("QueueShowAllButton");
        return button.IsVisible
            ? string.Join("", FindDescendants<TextBlock>(button).Where(t => t.IsVisible).Select(t => t.Text))
            : "(hidden)";
    }

    static async Task QueueBarTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit_queue_" + DateTime.Now.Ticks);
        string src = Path.Combine(root, "src"), dst = Path.Combine(root, "dst"), many = Path.Combine(root, "many");
        Directory.CreateDirectory(src); Directory.CreateDirectory(dst); Directory.CreateDirectory(many);
        for (int i = 0; i < 3; i++) File.WriteAllBytes(Path.Combine(src, $"clip_{i}.mp4"), new byte[4096]);
        for (int i = 0; i < 300; i++) File.WriteAllBytes(Path.Combine(many, $"frame_{i:D4}.png"), new byte[65536]);
        var queue = Vm.OperationQueue;
        try
        {
            queue.ClearFinishedJobs();
            await Vm.NavigateToPathAsync(dst);
            await WaitLoaded();
            Check(!Vm.ShowAllQueueJobs, "one-bar view is the default");

            // Three finished jobs: the bar shows the newest one only.
            for (int i = 0; i < 3; i++)
            {
                Vm.QueueTransfer([Path.Combine(src, $"clip_{i}.mp4")], dst, isMove: false);
                var sw0 = System.Diagnostics.Stopwatch.StartNew();
                while (queue.Jobs.Any(j => j.IsActive) && sw0.ElapsedMilliseconds < 8000) await Task.Delay(50);
            }
            await Settle(600);
            var rows = VisibleQueueRows();
            Check(rows.Count == 1 && ReferenceEquals(rows[0], queue.Jobs[0]), $"three jobs, one bar: the newest ({rows.Count} row(s): {string.Join(" | ", rows.Select(r => r.Title))})");
            Check(ShowAllButtonText() == "Show all (3)", $"header offers 'Show all (3)' ({ShowAllButtonText()})");
            ShotFull(Win, "queue_one_bar");

            Vm.ToggleShowAllQueueJobs();
            await Settle(500);
            rows = VisibleQueueRows();
            Check(rows.Count == 3 && ShowAllButtonText() == "Latest only", $"Show all lists all three ({rows.Count} rows, button '{ShowAllButtonText()}')");
            ShotFull(Win, "queue_all");
            Vm.ToggleShowAllQueueJobs();
            await Settle(500);
            Check(VisibleQueueRows().Count == 1, "Latest only goes back to one bar");

            // A running (here: paused) job wins over a newer one that is still waiting.
            Vm.QueueTransfer([many], dst, isMove: false);
            var big = queue.Jobs[0];
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (big.Status != OrbitFileManager.Services.FileOperations.JobStatus.Running && sw.ElapsedMilliseconds < 5000) await Task.Delay(5);
            big.TogglePause();
            Vm.QueueTransfer([Path.Combine(src, "clip_0.mp4")], Path.Combine(root, "src"), isMove: false);
            var waiting = queue.Jobs[0];
            await Settle(600);
            rows = VisibleQueueRows();
            Check(rows.Count == 1 && ReferenceEquals(rows[0], big),
                $"while a job copies (paused: {big.Status}), the bar shows it, not the newer waiting one ({string.Join(" | ", rows.Select(r => $"{r.Title} [{r.Status}]"))})");
            Check(ShowAllButtonText().StartsWith("Show all (", StringComparison.Ordinal), $"the others are one click away ({ShowAllButtonText()})");
            ShotFull(Win, "queue_running");
            big.TogglePause();
            sw.Restart();
            while (queue.Jobs.Any(j => j.IsActive) && sw.ElapsedMilliseconds < 20000) await Task.Delay(50);
            await Settle(600);
            rows = VisibleQueueRows();
            Check(rows.Count == 1 && ReferenceEquals(rows[0], waiting), $"when all are done, the bar shows the newest again ({string.Join(" | ", rows.Select(r => $"{r.Title} [{r.Status}]"))})");

            queue.ClearFinishedJobs();
            await Settle(400);
            Check(VisibleQueueRows().Count == 0 && ShowAllButtonText() == "(hidden)", "Clear Finished empties the bar and hides the toggle");
        }
        finally
        {
            await Vm.NavigateToPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            await WaitLoaded();
            try { Directory.Delete(root, recursive: true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    // ── Sideways jump after Rename / New Folder in many situations ──
    /// <summary>The command <see cref="AnswerNameDialog"/> started (set once it awaits for the first time).</summary>
    static Task? LastDialogCommand;

    /// <param name="afterOk">
    /// Runs once OK has closed the dialog and the command awaits its file operation, before the command goes on: the
    /// moment a click in the other pane lands while a slow disk creates or renames the item. It is queued (at Normal
    /// priority) as the dialog closes, so it is ahead of the operation's continuation, which is queued only when the
    /// operation, started after it, ends.
    /// </param>
    static async Task<bool> AnswerNameDialog(Func<Task> open, string name, Action? afterOk = null)
    {
        LastDialogCommand = null;
        _ = Application.Current.Dispatcher.BeginInvoke(() => { LastDialogCommand = open(); });
        Window? dlg = null;
        for (int i = 0; i < 40 && dlg is null; i++)
        {
            await Task.Delay(100);
            dlg = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w != Win && w.IsVisible);
        }
        if (dlg is null) return false;
        await Settle(300);
        ((TextBox)dlg.FindName("InputBox")).Text = name;
        if (afterOk is not null)
            dlg.Closed += (_, _) => _ = Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Normal, afterOk);
        var ok = (Button)dlg.FindName("OkButton");
        ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(ok)
            .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
        return true;
    }

    static async Task RenameJumpTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit_rename_" + DateTime.Now.Ticks);
        Directory.CreateDirectory(root);
        for (int i = 0; i < 30; i++) Directory.CreateDirectory(Path.Combine(root, $"Folder {i:D2}"));
        for (int i = 0; i < 60; i++) File.WriteAllText(Path.Combine(root, $"shot_{i:D3}_with_a_fairly_long_file_name_for_the_name_column.txt"), "x");
        bool dual = Environment.GetEnvironmentVariable("RJ_DUAL") == "1";
        try
        {
            if (Vm.FitDetailsColumns) Vm.ToggleFitDetailsColumns();
            Vm.SetViewMode(BrowserViewMode.Details);
            if (Vm.IsDualPane != dual) await Vm.ToggleDualPaneAsync();
            await Vm.LeftPane.ActiveTab!.NavigateAsync(root);
            Vm.ActivatePane(Vm.LeftPane);
            await WaitLoaded();
            await Settle(800);
            var lv = LeftPane.GetActiveListView();
            var sv = DetailsScroll;
            Log($"{(dual ? "dual" : "single")} pane: viewport {sv.ViewportWidth:0} px, can scroll sideways {sv.ScrollableWidth:0} px, {lv.Items.Count} rows");

            int n = 0;
            double startX = double.TryParse(Environment.GetEnvironmentVariable("RJ_START_X"), out double sx) ? sx : 0;
            async Task Case(string label, Func<Task> scrollSetup, string? selectName, Func<Task> action)
            {
                n++;
                await scrollSetup();
                if (selectName is not null)
                {
                    var item = Vm.ActiveTab!.DisplayedItems.First(i => i.Name == selectName);
                    lv.SelectedItems.Clear();
                    lv.SelectedItem = item;
                    (lv.ItemContainerGenerator.ContainerFromItem(item) as ListViewItem)?.Focus();
                }
                await Settle(500);
                sv.ScrollToHorizontalOffset(startX);
                await Settle(300);
                double max = 0;
                var log = new List<string>();
                ScrollChangedEventHandler track = (_, e) =>
                {
                    if (!ReferenceEquals(e.OriginalSource, sv) || e.HorizontalChange == 0) return;
                    max = Math.Max(max, sv.HorizontalOffset);
                    log.Add(Environment.GetEnvironmentVariable("RJ_VERBOSE") == "1" ? $"{sv.HorizontalOffset:0}(extent {sv.ExtentWidth:0}, rows {lv.Items.Count}, realized {FindDescendants<ListViewItem>(lv).Count()})" : $"{sv.HorizontalOffset:0}");
                };
                // What the user sees: the offset at every frame WPF renders.
                var framesOff = new List<string>();
                int frames = 0;
                EventHandler onFrame = (_, _) =>
                {
                    frames++;
                    if (Math.Abs(sv.HorizontalOffset - startX) > 3 && (framesOff.Count == 0 || framesOff[^1] != $"{sv.HorizontalOffset:0}"))
                        framesOff.Add($"{sv.HorizontalOffset:0}");
                };
                sv.ScrollChanged += track;
                CompositionTarget.Rendering += onFrame;
                if (Environment.GetEnvironmentVariable("RJ_ONLY") is { } only && !label.StartsWith(only, StringComparison.Ordinal))
                {
                    CompositionTarget.Rendering -= onFrame;
                    sv.ScrollChanged -= track;
                    return;
                }
                Log($"  -- {label}");
                await action();
                await Settle(2500);
                CompositionTarget.Rendering -= onFrame;
                sv.ScrollChanged -= track;
                Check(Math.Abs(sv.HorizontalOffset - startX) < (label.Contains(" key ") ? 3 : 1),
                    $"{n}. {label}: ends at {startX:0} px sideways (now {sv.HorizontalOffset:0}; internal moves [{string.Join(" ", log)}])");
                Check(framesOff.Count == 0,
                    $"{n}. {label}: no frame on screen shows a sideways jump ({frames} frames; off-position frames [{string.Join(" ", framesOff)}])");

                // The selected row must still be scrolled into view vertically (item scrolling: offsets are row indexes).
                if (lv.SelectedItem is { } sel)
                {
                    int index = lv.Items.IndexOf(sel);
                    bool inView = index >= Math.Floor(sv.VerticalOffset) && index < sv.VerticalOffset + sv.ViewportHeight;
                    Check(inView, $"{n}. {label}: selected row {index} is in view (rows {sv.VerticalOffset:0}–{sv.VerticalOffset + sv.ViewportHeight:0})");
                }
            }

            Func<Task> top = async () => { sv.ScrollToTop(); await Settle(200); };
            Func<Task> bottom = async () => { sv.ScrollToBottom(); await Settle(200); };

            await Case("New Folder, list at top, lands below the visible rows", top, null,
                () => AnswerNameDialog(() => Vm.CreateNewFolderAsync(), "Zz new folder"));
            await Case("New Folder, list scrolled to the bottom, lands above", bottom, "shot_059_with_a_fairly_long_file_name_for_the_name_column.txt",
                () => AnswerNameDialog(() => Vm.CreateNewFolderAsync(), "Aa new folder"));
            await Case("Rename a visible file, stays in place", bottom, "shot_055_with_a_fairly_long_file_name_for_the_name_column.txt",
                () => AnswerNameDialog(() => Vm.RenameSelectedAsync(), "shot_055_renamed_with_a_fairly_long_file_name.txt"));
            await Case("Rename a file at the bottom to a name that sorts to the top", bottom, "shot_058_with_a_fairly_long_file_name_for_the_name_column.txt",
                () => AnswerNameDialog(() => Vm.RenameSelectedAsync(), "aaa_now_first_file.txt"));
            await Case("Rename a folder at the top to a name that sorts to the bottom", top, "Folder 01",
                () => AnswerNameDialog(() => Vm.RenameSelectedAsync(), "Zzz renamed folder"));
            await Case("F2 rename via keyboard focus on the row", top, "Folder 02",
                () => AnswerNameDialog(() => Vm.RenameSelectedAsync(), "Folder 02 b"));

            // Focus coming back to the list (what happens when a dialog closes) while the focused row is off screen.
            Log($"window active: {Win.IsActive}");
            await Case("Focus returns to the list, focused row scrolled out of view", bottom, "Folder 03", async () =>
            {
                ((TextBox)LeftPane.FindName("PaneQuickFilterBox")).Focus();
                await Settle(200);
                sv.ScrollToTop();
                await Settle(200);
                sv.ScrollToHorizontalOffset(startX);
                await Settle(200);
                lv.Focus();
            });

            // Arrow / End / Home keys move the focused row; the list brings it into view.
            static void Press(UIElement target, Key key)
            {
                var source = PresentationSource.FromVisual(target)!;
                target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
            }
            await Case("End key from the top", top, "Folder 04", async () =>
            {
                var focusTarget = (UIElement?)lv.ItemContainerGenerator.ContainerFromItem(lv.SelectedItem) ?? lv;
                Press(focusTarget, Key.End);
                await Task.CompletedTask;
            });
            await Case("Home key from the bottom", bottom, "shot_050_with_a_fairly_long_file_name_for_the_name_column.txt", async () =>
            {
                var focusTarget = (UIElement?)lv.ItemContainerGenerator.ContainerFromItem(lv.SelectedItem) ?? lv;
                Press(focusTarget, Key.Home);
                await Task.CompletedTask;
            });
        }
        finally
        {
            if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Vm.NavigateToPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            await WaitLoaded();
            try { Directory.Delete(root, recursive: true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    // ── Fit columns to pane (no side scrolling) ──
    static async Task FitColumnsTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit_fit_" + DateTime.Now.Ticks);
        Directory.CreateDirectory(root);
        string[] names =
        [
            "00000000-0000-0000-0000-000000000000_render_final.mp4", "01_Sample_Long_Image_Name_For_Column_Fit_v03.png",
            "02_Sample_Long_Clip_Name_0101_final_grade.mp4", "sample_texture_settings_with_a_long_name.json",
            "Untitled Project.proj", "zzzz.png"
        ];
        foreach (string n in names) File.WriteAllBytes(Path.Combine(root, n), new byte[1500]);
        Directory.CreateDirectory(Path.Combine(root, "Engine Projects"));

        var settings = VmField<OrbitFileManager.Services.Settings.SettingsService>("_settingsService");
        bool originalFit = Vm.FitDetailsColumns;
        var rightPane = (BrowserPaneControl)Win.FindName("RightPaneControl");
        try
        {
            Vm.SetViewMode(BrowserViewMode.Details);
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Vm.LeftPane.ActiveTab!.NavigateAsync(root);
            await Vm.RightPane.ActiveTab!.NavigateAsync(root);
            Vm.RightPane.ActiveTab.ViewMode = BrowserViewMode.Details;
            await Settle(800);

            if (Vm.FitDetailsColumns) Vm.ToggleFitDetailsColumns();
            Win.Width = 1420;
            await Settle(800);
            var leftSv = FindDescendant<ScrollViewer>((ListView)LeftPane.FindName("DetailsListView"))!;
            Log($"fit OFF, 1420 px dual pane: left pane can scroll sideways {leftSv.ScrollableWidth:0} px");
            Check(leftSv.ScrollableWidth > 0, "without the mode, a dual pane at 1420 px scrolls sideways (the reported problem)");

            Vm.ToggleFitDetailsColumns();
            Check(Vm.FitDetailsColumns && settings.Current.FitDetailsColumns, "toolbar toggle turns the mode on and saves it");
            var fitToggle = (System.Windows.Controls.Primitives.ToggleButton)Win.FindName("FitColumnsToggle");
            await Settle(600);
            Check(fitToggle.IsChecked == true, "toolbar button shows as on");

            double dateText = new FormattedText("2026-11-19 10:01", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12, Brushes.White, 1.0).Width;
            // This PC's screen is ~800 px wide (the window cannot grow past it), so pane widths come from the
            // sidebar/preview panels, single vs dual pane and the splitter.
            Log($"screen {SystemParameters.PrimaryScreenWidth:0} px, window {Win.ActualWidth:0} px");
            var layouts = new (string Name, bool Dual, bool Panels, double Split)[]
            {
                ("single, no side panels", false, false, 0.5),
                ("dual 75/25, no side panels", true, false, 0.75),
                ("dual 50/50, no side panels", true, false, 0.5),
                ("dual 50/50 with side panels", true, true, 0.5)
            };
            foreach (var layout in layouts)
            {
                if (Vm.IsDualPane != layout.Dual) await Vm.ToggleDualPaneAsync();
                Vm.ShowSidebar = layout.Panels;
                Vm.ShowPreviewPanel = layout.Panels;
                Vm.VerticalSplitRatio = layout.Split;
                await Settle(900);
                string width = layout.Name;
                var panes = layout.Dual ? new[] { ("left", LeftPane), ("right", rightPane) } : new[] { ("left", LeftPane) };
                foreach (var (label, pane) in panes)
                {
                    var lv = (ListView)pane.FindName("DetailsListView");
                    var sv = FindDescendant<ScrollViewer>(lv)!;
                    var gv = (GridView)lv.View;
                    double total = gv.Columns.Sum(c => c.ActualWidth);
                    var shown = gv.Columns.Where(c => c.ActualWidth > 0).Select(c => $"{((GridViewColumnHeader)c.Header).Content}:{c.ActualWidth:0}");
                    double modified = gv.Columns.First(c => (string)((GridViewColumnHeader)c.Header).Content == "Date Modified").ActualWidth;
                    Log($"  {width} | {label}: viewport {sv.ViewportWidth:0}, columns {total:0} [{string.Join(" ", shown)}]");
                    Check(sv.ExtentWidth <= sv.ViewportWidth + 0.5 && sv.ComputedHorizontalScrollBarVisibility != Visibility.Visible,
                        $"{width} | {label}: no sideways scrolling (extent {sv.ExtentWidth:0} / viewport {sv.ViewportWidth:0})");
                    Check(gv.Columns[0].ActualWidth >= 120, $"{width} | {label}: Name keeps at least 120 px ({gv.Columns[0].ActualWidth:0})");
                    Check(modified == 0 || modified - 12 >= dateText, $"{width} | {label}: dates are not cut off (column {modified:0}, text {dateText:0} + padding)");
                }
                ShotFull(Win, "fit_" + width.Replace(" ", "_").Replace(",", "").Replace("/", "-"));
            }

            // Dragging a column in this mode: it keeps that width while there is room, nothing scrolls sideways.
            if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            Vm.ShowSidebar = false;
            Vm.ShowPreviewPanel = false;
            await Settle(800);
            var colType = ((GridView)((ListView)LeftPane.FindName("DetailsListView")).View).Columns.First(c => (string)((GridViewColumnHeader)c.Header).Content == "Type");
            colType.Width = 150;
            await Settle(600);
            Check(colType.ActualWidth >= 140 && leftSv.ExtentWidth <= leftSv.ViewportWidth + 0.5,
                $"a Type column dragged to 150 px stays wide ({colType.ActualWidth:0}) and the list still fits (extent {leftSv.ExtentWidth:0} / {leftSv.ViewportWidth:0})");

            Vm.ToggleFitDetailsColumns();
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(900);
            Check(!settings.Current.FitDetailsColumns && leftSv.ComputedHorizontalScrollBarVisibility == Visibility.Visible,
                "turning the mode off brings the sideways scrollbar back");
        }
        finally
        {
            if (Vm.FitDetailsColumns != originalFit) Vm.ToggleFitDetailsColumns();
            Vm.ShowSidebar = true;
            Vm.ShowPreviewPanel = true;
            Vm.VerticalSplitRatio = 0.5;
            if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Vm.NavigateToPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            await WaitLoaded();
            try { Directory.Delete(root, recursive: true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    static T VmField<T>(string name) =>
        (T)typeof(MainViewModel).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(Vm)!;

    /// <summary>Replaces a private MainViewModel service (instance readonly fields can be set this way). Restore it in a finally.</summary>
    static void SetVmField(string name, object value) =>
        typeof(MainViewModel).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(Vm, value);

    // ── Reproduce: Ctrl+C on a folder in REPRO_LEFT with REPRO_RIGHT in the other pane (read-only use) ──
    static async Task CopyReproTest()
    {
        // Real folders come from the environment; nothing is hard-coded here.
        string? left = Environment.GetEnvironmentVariable("REPRO_LEFT");
        string? right = Environment.GetEnvironmentVariable("REPRO_RIGHT");
        string? pick = Environment.GetEnvironmentVariable("REPRO_PICK");
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right) || string.IsNullOrEmpty(pick))
        {
            Log("SKIP copyrepro: set REPRO_LEFT, REPRO_RIGHT and REPRO_PICK (a folder name in REPRO_LEFT)");
            return;
        }
        string? savedText = null;
        try { if (Clipboard.ContainsText()) savedText = Clipboard.GetText(); } catch { }
        int before = DispatcherErrors;
        try
        {
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(800);
            await Vm.RightPane.ActiveTab!.NavigateAsync(right);
            await Vm.LeftPane.ActiveTab!.NavigateAsync(left);
            Vm.ActivatePane(Vm.LeftPane);
            await WaitLoaded();
            await Settle(1500);
            Log($"left {Vm.LeftPane.ActiveTab.CurrentPath} ({Vm.LeftPane.ActiveTab.DisplayedItems.Count} items), right {Vm.RightPane.ActiveTab.CurrentPath} ({Vm.RightPane.ActiveTab.DisplayedItems.Count} items)");

            var list = LeftPane.GetActiveListView();
            var item = Vm.LeftPane.ActiveTab.DisplayedItems.FirstOrDefault(i => i.Name == pick);
            Check(item is not null, $"found {pick}");
            if (item is null) return;
            list.SelectedItems.Clear();
            list.SelectedItems.Add(item);
            list.ScrollIntoView(item);
            await Settle(3000); // preview / details load for the folder
            Log($"after select: errors {DispatcherErrors - before}, status '{Vm.StatusMessage}'");

            await Vm.CopySelectedAsync();
            await Settle(5000);
            Log($"after Ctrl+C: errors {DispatcherErrors - before}, status '{Vm.StatusMessage}'");
            Check(DispatcherErrors == before, "no unexpected-error dialog around Ctrl+C on that folder");
        }
        finally
        {
            try { if (savedText is not null) Clipboard.SetText(savedText); } catch { }
        }
    }

    // ── Busy clipboard + queue tooltip ──
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    static extern bool OpenClipboard(IntPtr owner);
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    static extern bool CloseClipboard();

    /// <summary>A separate program (PowerShell) opens the clipboard and keeps it open for <paramref name="ms"/>.</summary>
    static async Task<Task> HoldClipboard(int ms)
    {
        string script =
            "Add-Type -Name C -Namespace W -MemberDefinition '[DllImport(\"user32.dll\")] public static extern bool OpenClipboard(IntPtr h); [DllImport(\"user32.dll\")] public static extern bool CloseClipboard();'\n" +
            "$ok=$false; for($i=0; $i -lt 100 -and -not ($ok=[W.C]::OpenClipboard([IntPtr]::Zero)); $i++){ Start-Sleep -Milliseconds 20 }\n" +
            "[Console]::Out.WriteLine(\"opened $ok\"); [Console]::Out.Flush()\n" +
            $"Start-Sleep -Milliseconds {ms}\n" +
            "if($ok){ [void][W.C]::CloseClipboard() }\n";
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe",
            "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)))
        { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        var p = System.Diagnostics.Process.Start(psi)!;
        string? line = await p.StandardOutput.ReadLineAsync();
        Log($"  other program holds the clipboard for {ms} ms: {line}");
        return p.WaitForExitAsync();
    }

    static async Task ClipboardTest()
    {
        string? savedText = null;
        try { if (Clipboard.ContainsText()) savedText = Clipboard.GetText(); } catch { }

        string root = Path.Combine(Path.GetTempPath(), "orbit_clip_" + DateTime.Now.Ticks);
        string src = Path.Combine(root, "src"), dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(src); Directory.CreateDirectory(dst);
        string[] names = ["BG Golden Hour.png", "BG Rain.png", "BG Sofa.png"];
        foreach (string n in names) File.WriteAllBytes(Path.Combine(src, n), new byte[4096]);
        int dispatcherErrorsBefore = DispatcherErrors;

        try
        {
            await Vm.NavigateToPathAsync(src);
            await WaitLoaded();
            Vm.ActiveTab!.UpdateSelection(Vm.ActiveTab.DisplayedItems.ToList());
            await Settle(300);

            // 0. Held for 5 s: no error dialog, a status-bar message instead.
            var hold = await HoldClipboard(5000);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long longestGap = 0, lastTick = 0;
            var uiTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Input, (_, _) =>
            {
                long now = sw.ElapsedMilliseconds;
                longestGap = Math.Max(longestGap, now - lastTick);
                lastTick = now;
            }, Application.Current.Dispatcher);
            await Vm.CopySelectedAsync();
            uiTimer.Stop();
            Check(Vm.StatusMessage.Contains("in use by another program", StringComparison.Ordinal),
                $"clipboard busy too long: message after {sw.ElapsedMilliseconds} ms, no dialog: {Vm.StatusMessage}");
            Check(longestGap < 250, $"window stays responsive while waiting (longest UI pause {longestGap} ms)");
            await hold;

            // 1. What the old code did: a direct WPF call while another program holds the clipboard.
            hold = await HoldClipboard(1500);
            try
            {
                Clipboard.SetDataObject(new DataObject(DataFormats.Text, "x"), copy: true);
                Check(false, "a plain WPF clipboard call fails while another program holds the clipboard");
            }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                Check(ex.HResult == unchecked((int)0x800401D0), $"a plain WPF clipboard call fails while another program holds it: {ex.Message}");
            }
            await hold;

            // 2. Ctrl+C while the clipboard is held for 1.5 s: Orbit waits and copies.
            hold = await HoldClipboard(1500);
            sw.Restart();
            await Vm.CopySelectedAsync();
            await hold;
            var drop = Clipboard.GetFileDropList().Cast<string>().Select(Path.GetFileName).OrderBy(n => n).ToList();
            Check(drop.SequenceEqual(names.OrderBy(n => n)), $"Ctrl+C succeeds after the clipboard frees ({sw.ElapsedMilliseconds} ms): {string.Join(", ", drop)}");
            Check(Vm.StatusMessage.StartsWith("Copied 3 items", StringComparison.Ordinal), $"status: {Vm.StatusMessage}");


            // 4. Ctrl+V while the clipboard is held for 1 s: pastes once it frees.
            await Vm.CopySelectedAsync();
            await Vm.NavigateToPathAsync(dst);
            await WaitLoaded();
            hold = await HoldClipboard(1000);
            await Vm.PasteAsync();
            await hold;
            sw.Restart();
            while (Directory.GetFiles(dst).Length < 3 && sw.ElapsedMilliseconds < 8000) await Task.Delay(100);
            Check(Directory.GetFiles(dst).Length == 3, $"Ctrl+V pasted after the clipboard freed ({string.Join(", ", Directory.GetFiles(dst).Select(Path.GetFileName))})");
            Check(DispatcherErrors == dispatcherErrorsBefore, "no unexpected-error dialog was raised");

            // 5. Paste into the folder the files came from: the copies get new names; hover text of that queue job.
            await Vm.NavigateToPathAsync(src);
            await WaitLoaded();
            await Vm.PasteAsync();
            sw.Restart();
            while ((Vm.OperationQueue.Jobs.FirstOrDefault()?.IsActive ?? true) && sw.ElapsedMilliseconds < 8000) await Task.Delay(100);
            await Settle(800);
            var job = Vm.OperationQueue.Jobs.First();
            Log("queue tooltip:\n" + job.ItemsToolTip);
            Check(names.All(n => job.ItemsToolTip.Contains(n, StringComparison.Ordinal)) && job.ItemsToolTip.Contains("→", StringComparison.Ordinal),
                "queue row hover lists all three files and the renamed copy");
            var row = FindDescendants<Border>(Win).FirstOrDefault(b => ReferenceEquals(b.DataContext, job) && b.ToolTip is string);
            Check(row is not null && (string)row.ToolTip == job.ItemsToolTip, "the job's row in the queue panel carries that hover text");
            if (row is not null)
            {
                var tip = new ToolTip { Content = row.ToolTip, PlacementTarget = row, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                tip.IsOpen = true;
                await Settle(600);
                ShotElement(tip, "queue_tooltip");
                tip.IsOpen = false;
                ShotFull(Win, "queue_panel");
            }
        }
        finally
        {
            try { if (savedText is not null) Clipboard.SetText(savedText); else Clipboard.Clear(); } catch (Exception ex) { Log("clipboard restore: " + ex.Message); }
            await Vm.NavigateToPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            await WaitLoaded();
            try { Directory.Delete(root, recursive: true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deeper in FindDescendants<T>(child)) yield return deeper;
        }
    }

    static void ShotElement(FrameworkElement el, string name)
    {
        el.UpdateLayout();
        int w = (int)Math.Ceiling(el.ActualWidth), h = (int)Math.Ceiling(el.ActualHeight);
        if (w == 0 || h == 0) { Log($"shot {name}: element has no size"); return; }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(el);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(OutDir, name + ".png"));
        enc.Save(fs);
        Log($"shot {name} {w}x{h}");
    }

    // ── New Folder scroll + selection after paste ──
    static ScrollViewer DetailsScroll => FindDescendant<ScrollViewer>((ListView)LeftPane.FindName("DetailsListView"))!;

    static List<string> SelectedNames() => Vm.ActiveTab!.SelectedItems.Select(i => i.Name).OrderBy(n => n).ToList();

    static List<string> HighlightedNames() =>
        LeftPane.GetActiveListView().SelectedItems.OfType<FileEntryItem>().Select(i => i.Name).OrderBy(n => n).ToList();

    static async Task NewFolderAndPasteTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit_newfolder_" + DateTime.Now.Ticks);
        string dest = Path.Combine(root, "dest");
        string src = Path.Combine(root, "src");
        Directory.CreateDirectory(dest);
        Directory.CreateDirectory(src);
        int folderCount = int.TryParse(Environment.GetEnvironmentVariable("NF_FOLDERS"), out int fc) ? fc : 80;
        string newFolderName = Environment.GetEnvironmentVariable("NF_NAME") ?? "Zz new folder";
        for (int i = 0; i < folderCount; i++) Directory.CreateDirectory(Path.Combine(dest, $"Folder {i:D2}"));
        for (int i = 0; i < 40; i++) File.WriteAllText(Path.Combine(dest, $"shot_{i:D3}_with_a_fairly_long_file_name_for_the_name_column.txt"), "x");
        string[] pasteNames = ["paste_a.mp4", "paste_b.png", "paste_c.txt"];
        foreach (string name in pasteNames) File.WriteAllBytes(Path.Combine(src, name), new byte[2048]);

        try
        {
            Vm.SetViewMode(BrowserViewMode.Details);
            Win.Width = 1000;
            await Vm.NavigateToPathAsync(dest);
            await WaitLoaded();
            await Settle(800);
            var sv = DetailsScroll;
            Log($"details scrollable width {sv.ScrollableWidth:0}, offset {sv.HorizontalOffset:0}");
            Check(sv.ScrollableWidth > 20, $"list is wider than the pane, so it can scroll sideways ({sv.ScrollableWidth:0} px)");

            // 1. New Folder through the real command and its name dialog.
            double maxOffset = 0;
            ScrollChangedEventHandler track = (_, e) =>
            {
                if (!ReferenceEquals(e.OriginalSource, sv))
                    return;
                maxOffset = Math.Max(maxOffset, sv.HorizontalOffset);
                if (e.HorizontalChange != 0)
                    Log($"  horizontal offset -> {sv.HorizontalOffset:0} (of {sv.ScrollableWidth:0}); vertical {sv.VerticalOffset:0}");
            };
            sv.ScrollChanged += track;
            _ = Application.Current.Dispatcher.BeginInvoke(() => { _ = Vm.CreateNewFolderAsync(); });
            Window? dlg = null;
            for (int i = 0; i < 40 && dlg is null; i++)
            {
                await Task.Delay(100);
                dlg = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w != Win && w.IsVisible);
            }
            Check(dlg is not null, "New Folder asks for a name");
            if (dlg is null) return;
            await Settle(300);
            ((TextBox)dlg.FindName("InputBox")).Text = newFolderName;
            var ok = (Button)dlg.FindName("OkButton");
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(ok)
                .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            await Settle(2000);
            sv.ScrollChanged -= track;
            Check(SelectedNames().SequenceEqual([newFolderName]), $"new folder is selected ({string.Join(", ", SelectedNames())})");
            Check(HighlightedNames().SequenceEqual([newFolderName]), $"new folder is highlighted ({string.Join(", ", HighlightedNames())}), list scrolled down to row {sv.VerticalOffset:0}");
            // WPF may nudge the row 2 px while bringing it into view; it is put back in the same layout pass.
            Check(sv.HorizontalOffset < 1 && maxOffset <= 3, $"list stays scrolled to the left after New Folder (now {sv.HorizontalOffset:0}, max seen {maxOffset:0})");
            ShotFull(Win, "newfolder_after");

            // 2. Copy files in (same path as Ctrl+V and drag-drop): the copied files end up selected and stay selected.
            Vm.QueueTransfer(pasteNames.Select(name => Path.Combine(src, name)).ToList(), dest, isMove: false);
            var expected = pasteNames.OrderBy(name => name).ToList();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!SelectedNames().SequenceEqual(expected) && sw.ElapsedMilliseconds < 8000)
                await Task.Delay(100);
            Check(SelectedNames().SequenceEqual(expected), $"copied files are selected after the copy ({string.Join(", ", SelectedNames())}) in {sw.ElapsedMilliseconds} ms");
            await Settle(2500); // folder watcher reloads after the copy
            Check(SelectedNames().SequenceEqual(expected), $"still selected after the folder reloads by itself ({string.Join(", ", SelectedNames())})");
            Check(HighlightedNames().SequenceEqual(expected), $"and highlighted in the list ({string.Join(", ", HighlightedNames())})");
            Check(DetailsScroll.HorizontalOffset < 1, $"list still scrolled to the left after the copy ({DetailsScroll.HorizontalOffset:0})");
            await Vm.ActiveTab!.RefreshAsync(preserveSelection: true);
            await Settle(800);
            Check(SelectedNames().SequenceEqual(expected) && HighlightedNames().SequenceEqual(expected), $"F5 keeps all three selected ({string.Join(", ", HighlightedNames())})");
            ShotFull(Win, "paste_after");

            // 3. Copying the same files again into the same folder makes "- Copy" files; those become the selection.
            Vm.QueueTransfer(pasteNames.Select(name => Path.Combine(dest, name)).ToList(), dest, isMove: false);
            sw.Restart();
            while (!(SelectedNames().Count == 3 && SelectedNames().All(name => name.Contains("Copy", StringComparison.OrdinalIgnoreCase))) && sw.ElapsedMilliseconds < 8000)
                await Task.Delay(100);
            await Settle(1500);
            Check(SelectedNames().Count == 3 && SelectedNames().All(name => name.Contains("Copy", StringComparison.OrdinalIgnoreCase)),
                $"duplicating in place selects the new copies ({string.Join(", ", SelectedNames())})");
        }
        finally
        {
            Win.Width = 1420;
            await Vm.NavigateToPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            await WaitLoaded();
            try { Directory.Delete(root, recursive: true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    // ── Batch 2: offline paths, move fallback across volumes, close prompt ──

    /// <summary>Starts <paramref name="start"/> without awaiting it and reports the longest UI-thread stall over the window.</summary>
    static async Task<double> StallDuring(Func<Task> start, int windowMs)
    {
        var disp = Application.Current.Dispatcher;
        bool finished = false;
        double maxStall = 0;
        var probe = Task.Run(async () =>
        {
            while (!Volatile.Read(ref finished))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await disp.InvokeAsync(() => { }, DispatcherPriority.Input);
                maxStall = Math.Max(maxStall, sw.Elapsed.TotalMilliseconds);
                await Task.Delay(5);
            }
        });
        var sw0 = System.Diagnostics.Stopwatch.StartNew();
        Task op = start();
        while (sw0.ElapsedMilliseconds < windowMs) await Task.Delay(20);
        Volatile.Write(ref finished, true);
        await probe;
        _ = op.ContinueWith(t => { if (t.Exception is not null) Log("op error: " + t.Exception.GetBaseException().Message); });
        return maxStall;
    }

    static async Task OfflineTest()
    {
        if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
        const string offline = @"\\192.0.2.1\projects";
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var settings = VmField<OrbitFileManager.Services.Settings.SettingsService>("_settingsService");
        string oldStart = settings.Current.DefaultStartPath;

        // Reference: how long the plain check takes here, on a worker thread.
        var raw = Task.Run(() => { var sw = System.Diagnostics.Stopwatch.StartNew(); bool e = Directory.Exists(offline + @"\x"); return (e, sw.ElapsedMilliseconds); });

        try
        {
            // Warm up the navigation code on a local folder first: the first navigation of a fresh process (JIT, page
            // faults after other heavy runs) once took ~440 ms, which is not what this check is about.
            await Vm.NavigateToPathAsync(home);
            await WaitLoaded();
            double s1 = await StallDuring(() => Vm.NavigateToPathAsync(offline + @"\shots"), 4000);
            Check(s1 < 300, $"offline: address-bar navigation keeps the UI responsive (stuck up to {s1:0} ms)");
            Log($"  tab: loading {Vm.ActiveTab!.IsLoading}, error '{Vm.ActiveTab.ErrorMessage}', status '{Vm.StatusMessage}'");

            double s2 = await StallDuring(() => Vm.NavigateToPathAsync(offline + @"\other"), 1500);
            // Orbit remembers a server that did not answer within its time limit. Windows itself remembers a failed
            // server for a while and then answers "not found" in time: Orbit's memory is then not used, so that part is
            // reported as SKIP (not tested) rather than PASS, and only the stall is checked.
            bool windowsAnsweredInTime = raw.IsCompleted && raw.Result.ElapsedMilliseconds < OrbitFileManager.Utilities.PathProbe.DefaultTimeout.TotalMilliseconds;
            if (windowsAnsweredInTime)
            {
                Check(s2 < 300, $"offline: second click on that server keeps the UI responsive (stuck up to {s2:0} ms)");
                Log($"SKIP offline: remembering an unreachable server not tested (Windows answered in {raw.Result.ElapsedMilliseconds} ms); run this mode alone after about 2 minutes without touching that server");
            }
            else
            {
                Check(s2 < 300 && OrbitFileManager.Utilities.PathProbe.IsKnownUnreachable(offline),
                    $"offline: second click on that server is not asked again (stuck up to {s2:0} ms)");
            }

            settings.Current.DefaultStartPath = offline;
            double s3 = await StallDuring(async () =>
            {
                Vm.ActiveTab!.ViewMode = BrowserViewMode.List;      // saves the settings
                await Task.Delay(300);
                Vm.ActiveTab!.ViewMode = BrowserViewMode.Details;
            }, 1500);
            Check(s3 < 300 && settings.Current.DefaultStartPath == offline, $"offline start folder: view switch (settings save) does not stall and keeps it (stuck up to {s3:0} ms, start '{settings.Current.DefaultStartPath}')");

            await Vm.ActiveTab!.NavigateAsync(home);
            await WaitLoaded();
            int tabs = Vm.ActivePane.Tabs.Count;
            double s4 = await StallDuring(() => Vm.ActivePane.NewTabAsync(offline + @"\fav"), 1500);
            Check(s4 < 300 && Vm.ActivePane.Tabs.Count == tabs + 1, $"offline: open in new tab does not stall (stuck up to {s4:0} ms)");
            Vm.ActivePane.CloseTab(Vm.ActivePane.ActiveTab);
            await Settle();

            int favs = Vm.FavoriteItems.Count;
            double s5 = await StallDuring(() => Vm.DropPathsIntoFavoritesAsync([offline + @"\drop"]), 1000);
            Check(s5 < 300 && Vm.FavoriteItems.Count == favs, $"offline: dropping onto Favorites does not stall or add it (stuck up to {s5:0} ms, '{Vm.StatusMessage}')");

            // Copy to the other pane when that pane shows an offline folder.
            await Vm.ToggleDualPaneAsync();
            await Settle(600);
            var other = Vm.InactivePane.ActiveTab!;
            _ = other.NavigateAsync(offline + @"\dest");
            await Settle(300);
            other.IsUnavailable = true; // as after the failed load (which takes ~20 s here)
            var first = Vm.ActiveTab!.DisplayedItems.FirstOrDefault(i => !i.IsDirectory) ?? Vm.ActiveTab.DisplayedItems.First();
            Vm.ActiveTab.UpdateSelection([first]);
            int jobs = Vm.OperationQueue.Jobs.Count;
            double s6 = await StallDuring(() => { Vm.CopyToOtherPaneCommand.Execute(null); return Task.CompletedTask; }, 1000);
            Check(s6 < 300 && Vm.OperationQueue.Jobs.Count == jobs, $"offline: copy to an offline other pane stops at once (stuck up to {s6:0} ms, '{Vm.StatusMessage}')");
            await Vm.ToggleDualPaneAsync();
            await Settle(600);

            var (exists, ms) = await raw;
            Log($"  reference: Directory.Exists on {offline} took {ms} ms on a worker thread (exists {exists})");
        }
        finally
        {
            settings.Current.DefaultStartPath = oldStart;
            settings.Save();
            OrbitFileManager.Utilities.PathProbe.Reset();
            await Vm.ActiveTab!.NavigateAsync(home);
            await WaitLoaded();
        }
    }

    static string? FreeDriveLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        for (char c = 'Y'; c >= 'P'; c--)
            if (!used.Contains(c)) return c + ":";
        return null;
    }


    static async Task<OrbitFileManager.Services.FileOperations.FileOperationJob> RunJob(IReadOnlyList<string> sources, string dst, bool move, Action<OrbitFileManager.Services.FileOperations.FileOperationJob>? whileRunning = null)
    {
        var job = Vm.OperationQueue.EnqueueTransfer(sources, dst, move);
        whileRunning?.Invoke(job);
        await job.Finished.WaitAsync(TimeSpan.FromSeconds(120));
        await Settle(300);
        return job;
    }

    static async Task MoveFallbackTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit-move");
        try { Directory.Delete(root, true); } catch { }
        string src = Path.Combine(root, "src");
        string dstReal = Path.Combine(root, "dstvol");
        Directory.CreateDirectory(Path.Combine(src, "scene", ".git", "objects"));
        Directory.CreateDirectory(dstReal);
        string ro = Path.Combine(src, "scene", ".git", "objects", "pack.idx");
        File.WriteAllText(ro, "read-only object");
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        File.WriteAllText(Path.Combine(src, "scene", "shot.txt"), "shot");
        string roFile = Path.Combine(src, "lonely.txt");
        File.WriteAllText(roFile, "read-only single file");
        File.SetAttributes(roFile, FileAttributes.ReadOnly);

        string? letter = FreeDriveLetter();
        if (letter is null) { Check(false, "no free drive letter for subst"); return; }
        Check(RunSubst($"{letter} \"{dstReal}\"") == 0, $"subst {letter} -> {dstReal}");
        try
        {
            string dst = letter + @"\";
            // Same volume, different drive letter: the rename is refused across roots, so this is the copy path.
            // A tab inside the folder being moved follows it to the other drive; the tab on the source updates.
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(600);
            await Vm.LeftPane.ActiveTab!.NavigateAsync(src);
            await Vm.RightPane.ActiveTab!.NavigateAsync(Path.Combine(src, "scene", ".git"));
            await Settle(500);
            var job = await RunJob([Path.Combine(src, "scene"), roFile], dst, move: true);
            Check(job.Status == OrbitFileManager.Services.FileOperations.JobStatus.Completed && job.Errors.Count == 0,
                $"move to another drive letter completes ({job.Status}, {job.SummaryText}, errors: {string.Join(" | ", job.Errors)})");
            string followedTo = Path.Combine(dst, "scene", ".git");
            bool followed = false;
            for (int i = 0; i < 60 && !(followed = PathsEq(Vm.RightPane.ActiveTab!.CurrentPath, followedTo) && !Vm.RightPane.ActiveTab.IsLoading); i++) await Task.Delay(100);
            Check(followed && !Vm.RightPane.ActiveTab!.IsUnavailable && Vm.RightPane.ActiveTab.DisplayedItems.Count == 1,
                $"the tab inside the moved folder follows it to the other drive ({Vm.RightPane.ActiveTab!.CurrentPath}, unavailable {Vm.RightPane.ActiveTab.IsUnavailable})");
            Check(!Vm.LeftPane.ActiveTab!.DisplayedItems.Any(i => i.Name is "scene" or "lonely.txt"), "the source tab no longer lists the moved items");
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await Vm.RightPane.ActiveTab.NavigateAsync(home);
            await Vm.LeftPane.ActiveTab.NavigateAsync(home);
            await Vm.ToggleDualPaneAsync();
            await Settle(400);
            Check(!Directory.Exists(Path.Combine(src, "scene")) && !File.Exists(roFile),
                "the sources are removed, read-only files included");
            Check(File.ReadAllText(Path.Combine(dstReal, "scene", ".git", "objects", "pack.idx")) == "read-only object" &&
                  File.ReadAllText(Path.Combine(dstReal, "lonely.txt")) == "read-only single file", "the copies are complete");

            // Cancel in the middle of a cross-drive move: the source must be left whole.
            string big = Path.Combine(src, "big");
            Directory.CreateDirectory(big);
            var data = new byte[64 * 1024 * 1024];
            for (int i = 0; i < 4; i++) File.WriteAllBytes(Path.Combine(big, $"part{i}.bin"), data);
            var cancelJob = await RunJob([big], dst, move: true, j =>
            {
                j.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(j.CompletedBytes) && j.CompletedBytes > 0 && j.IsActive)
                        j.Cancel();
                };
            });
            Check(cancelJob.Status == OrbitFileManager.Services.FileOperations.JobStatus.Cancelled, $"cross-drive move cancelled ({cancelJob.Status})");
            Check(Directory.GetFiles(big).Length == 4 && Directory.GetFiles(big).All(f => new FileInfo(f).Length == data.Length),
                $"cancelling leaves the source whole ({Directory.GetFiles(big).Length} files)");
            Check(PartFiles(dstReal) == 0, "no half-written files left");
        }
        finally
        {
            Log($"subst /D: {RunSubst($"{letter} /D")}");
            foreach (string f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            try { Directory.Delete(root, true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    static async Task ClosePromptTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit-close");
        try { Directory.Delete(root, true); } catch { }
        string src = Path.Combine(root, "src");
        string dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dst);
        string big = Path.Combine(src, "big.bin");
        File.WriteAllBytes(big, new byte[512 * 1024 * 1024]);
        try
        {
            // A copy paused halfway, with its part file on disk.
            var job = Vm.OperationQueue.EnqueueTransfer([big], dst, isMove: false);
            bool paused = false;
            job.PropertyChanged += (_, e) =>
            {
                if (!paused && e.PropertyName == nameof(job.CompletedBytes) && job.CompletedBytes > 0 && job.Status == OrbitFileManager.Services.FileOperations.JobStatus.Running)
                {
                    paused = true;
                    job.TogglePause();
                }
            };
            for (int i = 0; i < 200 && !(paused && PartFiles(dst) > 0); i++) await Task.Delay(50);
            Check(paused && PartFiles(dst) == 1, $"a copy is paused halfway with its part file ({job.Status}, {job.CompletedBytes:N0} bytes)");

            // 1. Close -> prompt -> Keep Orbit Open.
            string? title = null, message = null, confirm = null, cancel = null;
            void Answer(bool closeIt) => _ = Task.Run(async () =>
            {
                for (int i = 0; i < 100; i++)
                {
                    await Task.Delay(50);
                    bool done = await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        var d = Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.ConfirmActionDialog>().FirstOrDefault(w => w.IsLoaded);
                        if (d is null) return false;
                        title = d.Title;
                        message = ((TextBlock)d.FindName("MessageBodyText")).Text;
                        confirm = ((Button)d.FindName("ConfirmBtn")).Content?.ToString();
                        cancel = ((Button)d.FindName("CancelBtn")).Content?.ToString();
                        ShotFull(d, closeIt ? "close-prompt-2" : "close-prompt-1");
                        d.DialogResult = closeIt;
                        return true;
                    });
                    if (done) return;
                }
            });

            Answer(closeIt: false);
            Win.Close();
            await Settle(500);
            Check(title == "Close Orbit" && confirm == "Cancel and Close" && cancel == "Keep Orbit Open",
                $"closing asks first: '{title}' [{cancel}] [{confirm}]");
            Log($"  message: {message?.Replace("\n", " / ")}");
            Check(Win.IsVisible && job.Status == OrbitFileManager.Services.FileOperations.JobStatus.Paused,
                $"Keep Orbit Open: the window stays and the copy keeps its place ({job.Status})");

            // 2. Update -> asked the same way, and answering "keep" changes nothing.
            title = null;
            Answer(closeIt: false);
            bool go = Vm.ConfirmStopRunningWork(forUpdate: true);
            Check(!go && title == "Update Orbit" && confirm == "Cancel and Update", $"updating asks first: '{title}' [{confirm}] -> {go}");

            // 3. Close -> Cancel and Close: the copy stops and its part file is removed before the window goes.
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            title = null;
            Answer(closeIt: true);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var window = Win; // Application.MainWindow is cleared once it closes
            window.Close();
            for (int i = 0; i < 100 && window.IsVisible; i++) await Task.Delay(50);
            Check(!window.IsVisible, $"Cancel and Close closes the window ({sw.ElapsedMilliseconds} ms)");
            Check(job.Status == OrbitFileManager.Services.FileOperations.JobStatus.Cancelled && job.Finished.IsCompleted,
                $"the copy was cancelled ({job.Status})");
            Check(PartFiles(dst) == 0, "no half-written file left after closing");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    static async Task MoveWatchedTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit-watched");
        try { Directory.Delete(root, true); } catch { }
        string src = Path.Combine(root, "src", "scene");
        string dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(Path.Combine(src, "shots"));
        Directory.CreateDirectory(dst);
        File.WriteAllText(Path.Combine(src, "shots", "a.txt"), "a");
        var stamp = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        Directory.SetCreationTimeUtc(src, stamp);
        try
        {
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(600);
            await Vm.LeftPane.ActiveTab!.NavigateAsync(Path.Combine(root, "src"));
            await Vm.RightPane.ActiveTab!.NavigateAsync(Path.Combine(src, "shots"));
            await Settle(600);
            var job = await RunJob([src], dst, move: true);
            await Settle(800);
            string moved = Path.Combine(dst, "scene");
            Check(job.Status == OrbitFileManager.Services.FileOperations.JobStatus.Completed,
                $"moving a folder another tab is showing works ({job.Status}, {job.SummaryText}, {string.Join(" | ", job.Errors)})");
            Check(Directory.Exists(moved) && Directory.GetCreationTimeUtc(moved) == stamp && !Directory.Exists(src),
                "it was renamed, not copied (creation date kept)");
            Check(PathsEq(Vm.RightPane.ActiveTab!.CurrentPath, Path.Combine(moved, "shots")) && Vm.RightPane.ActiveTab.DisplayedItems.Count == 1,
                $"the other tab follows the folder ({Vm.RightPane.ActiveTab.CurrentPath})");

            // The followed tab watches its new place again.
            File.WriteAllText(Path.Combine(moved, "shots", "b.txt"), "b");
            for (int i = 0; i < 60 && Vm.RightPane.ActiveTab.DisplayedItems.Count < 2; i++) await Task.Delay(100);
            Check(Vm.RightPane.ActiveTab.DisplayedItems.Count == 2, $"and sees new files there ({Vm.RightPane.ActiveTab.DisplayedItems.Count})");
        }
        finally
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await Vm.RightPane.ActiveTab!.NavigateAsync(home);
            await Vm.LeftPane.ActiveTab!.NavigateAsync(home);
            if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(400);
            try { Directory.Delete(root, true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    // ── 1.2.13: only the tabs a file operation touched reload; tags follow renames and moves ──
    static object? TabField(BrowserTabViewModel tab, string name) =>
        typeof(BrowserTabViewModel).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(tab);

    static OrbitFileManager.Services.Settings.MetadataStoreService Tags => VmField<OrbitFileManager.Services.Settings.MetadataStoreService>("_metadataService");

    /// <summary>Starts from no tags (the harness's own Data folder, not the user's).</summary>
    static void ClearTags()
    {
        File.WriteAllText(Tags.MetadataFilePath, "{}");
        Tags.Load();
    }

    /// <summary>Clicks OK on every message box (ConfirmActionDialog) and remembers what it said.</summary>
    static List<string> CollectMessages(Func<bool> keepGoing)
    {
        var seen = new List<string>();
        _ = Task.Run(async () =>
        {
            while (keepGoing())
            {
                await Task.Delay(50);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var c = Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.ConfirmActionDialog>().FirstOrDefault(w => w.IsLoaded);
                    if (c is null) return;
                    lock (seen) seen.Add(c.Title);
                    ((Button?)c.FindName("ConfirmBtn"))?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
            }
        });
        return seen;
    }

    static async Task<bool> WaitFor(Func<bool> condition, int timeoutMs = 6000)
    {
        for (int waited = 0; waited < timeoutMs && !condition(); waited += 50) await Task.Delay(50);
        return condition();
    }

    static FileEntryItem? Item(BrowserTabViewModel tab, string name) =>
        tab.DisplayedItems.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));

    static async Task ResetPanes(string root)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var pane in new[] { Vm.LeftPane, Vm.RightPane })
        {
            while (pane.Tabs.Count > 1) pane.CloseTab(pane.Tabs[^1]);
            await pane.ActiveTab!.NavigateAsync(home);
        }
        if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
        await Settle(400);
        try { Directory.Delete(root, true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
    }

    static async Task TargetRefreshTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit-target");
        try { Directory.Delete(root, true); } catch { }
        string src = Path.Combine(root, "src"), dst = Path.Combine(root, "dst"), other = Path.Combine(root, "other");
        foreach (string d in new[] { src, dst, other }) Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(src, "plate.exr"), "plate");
        for (int i = 0; i < 5; i++) File.WriteAllText(Path.Combine(other, $"o{i}.txt"), "o");
        const string offline = @"\\192.0.2.1\projects\shots";
        try
        {
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(600);
            // Left pane: an offline share first (it used to be reloaded first, holding up the rest), then an unrelated folder.
            var offlineTab = Vm.LeftPane.ActiveTab!;
            _ = offlineTab.NavigateAsync(offline);
            await Vm.LeftPane.NewTabAsync(other);
            var otherTab = Vm.LeftPane.ActiveTab!;
            await Vm.RightPane.ActiveTab!.NavigateAsync(dst);
            var dstTab = Vm.RightPane.ActiveTab!;
            await Settle(800);
            if (!offlineTab.IsLoading)
                Log($"  offline tab: path '{offlineTab.CurrentPath}', items {offlineTab.DisplayedItems.Count}, same tab as other: {ReferenceEquals(offlineTab, otherTab)}, left tabs {Vm.LeftPane.Tabs.Count}, status '{Vm.StatusMessage}'");
            Check(offlineTab.IsLoading, "setup: the offline tab is still waiting for the share");

            int otherLoads = 0;
            otherTab.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BrowserTabViewModel.IsLoading) && otherTab.IsLoading) otherLoads++; };
            object? offlineLoad = TabField(offlineTab, "_loadCts");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var job = await RunJob([Path.Combine(src, "plate.exr")], dst, move: false);
            bool shown = await WaitFor(() => dstTab.SelectedItem?.Name == "plate.exr", 5000);
            Log($"  copy finished; destination showed and selected the copy {sw.ElapsedMilliseconds} ms after the copy started");
            Check(job.Status == OrbitFileManager.Services.FileOperations.JobStatus.Completed && shown && sw.ElapsedMilliseconds < 3000,
                $"the destination tab shows and selects the copied file at once ({sw.ElapsedMilliseconds} ms)");
            await Settle(600);
            Check(otherLoads == 0, $"an unrelated tab is not reloaded ({otherLoads} loads)");
            Check(ReferenceEquals(offlineLoad, TabField(offlineTab, "_loadCts")), "the offline tab is left alone (its pending load was not restarted)");

            // A move reloads where the item came from too.
            await otherTab.NavigateAsync(src);
            await Settle(400);
            File.WriteAllText(Path.Combine(src, "move-me.txt"), "m");
            await otherTab.RefreshAsync();
            await Settle(300);
            int srcCount = otherTab.DisplayedItems.Count;
            sw.Restart();
            await RunJob([Path.Combine(src, "move-me.txt")], dst, move: true);
            bool gone = await WaitFor(() => Item(otherTab, "move-me.txt") is null && dstTab.SelectedItem?.Name == "move-me.txt", 5000);
            Check(gone, $"a move updates both the source and the destination tab ({sw.ElapsedMilliseconds} ms, source {srcCount} -> {otherTab.DisplayedItems.Count})");

            await F5ShownFirstChecks(root, other);
        }
        finally
        {
            await ResetPanes(root);
        }
    }

    /// <summary>
    /// 1.3.6: F5 reloads the tabs on screen first and is done when they are; the other tabs follow. Tabs opened, moved
    /// or closed while it runs break nothing, and a tab closed meanwhile is not loaded or watched again.
    /// </summary>
    static async Task F5ShownFirstChecks(string root, string other)
    {
        string vis = Path.Combine(root, "vis"), closing = Path.Combine(root, "closing");
        Directory.CreateDirectory(vis);
        Directory.CreateDirectory(closing);
        File.WriteAllText(Path.Combine(vis, "v.txt"), "v");
        string big = MakeBigFolder(15000);
        var pane = Vm.LeftPane;
        await pane.NewTabAsync(big);
        var bigTab = pane.ActiveTab!;
        pane.MoveTab(bigTab, pane.Tabs[0]); // the first tab F5 used to reload, and wait for
        await pane.NewTabAsync(vis);
        var visTab = pane.ActiveTab!;
        await WaitFor(() => !bigTab.IsLoading && !visTab.IsLoading, 30000);
        await Settle(600);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        long visStart = -1, bigStart = -1, bigEnd = -1, f5End = -1;
        void OnLoading(object? s, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(BrowserTabViewModel.IsLoading))
                return;
            if (ReferenceEquals(s, visTab) && visTab.IsLoading && visStart < 0) visStart = sw.ElapsedMilliseconds;
            if (ReferenceEquals(s, bigTab) && bigTab.IsLoading && bigStart < 0) bigStart = sw.ElapsedMilliseconds;
            if (ReferenceEquals(s, bigTab) && !bigTab.IsLoading && bigStart >= 0 && bigEnd < 0) bigEnd = sw.ElapsedMilliseconds;
        }
        visTab.PropertyChanged += OnLoading;
        bigTab.PropertyChanged += OnLoading;
        try
        {
            visTab.ReleaseWatcher(); // only F5 can show the new file
            File.WriteAllText(Path.Combine(vis, "f5-new.txt"), "n");
            int errorsBefore = DispatcherErrors;
            sw.Restart();
            Task f5 = Vm.RefreshAsync();
            _ = f5.ContinueWith(_ => f5End = sw.ElapsedMilliseconds, TaskContinuationOptions.ExecuteSynchronously);
            bool shown = await WaitFor(() => Item(visTab, "f5-new.txt") is not null, 10000);
            long rowAt = sw.ElapsedMilliseconds;
            await WaitFor(() => bigEnd >= 0 && f5.IsCompleted, 60000);
            Check(visStart >= 0 && bigStart >= 0 && visStart <= bigStart,
                $"F5 reloads the tab on screen before a hidden tab listed before it (on screen at {visStart} ms, hidden 15,000-file tab at {bigStart} ms)");
            Check(f5End >= 0 && bigEnd >= 0 && f5End <= bigEnd,
                $"F5 is done when the tabs on screen are, not after the hidden tab (done at {f5End} ms, hidden tab done at {bigEnd} ms)");
            Check(shown && rowAt < 1000, $"F5 shows the new file in the tab on screen within a second ({rowAt} ms)");
            Check(Vm.StatusMessage == "Refreshed workspace." && DispatcherErrors == errorsBefore,
                $"and reports it (status '{Vm.StatusMessage}', {DispatcherErrors - errorsBefore} unexpected errors)");
        }
        finally
        {
            visTab.PropertyChanged -= OnLoading;
            bigTab.PropertyChanged -= OnLoading;
        }

        // Tabs opened, moved and closed while F5 runs. The closed one is closed before anything awaits, so before the
        // hidden tabs' turn: it must be skipped, not loaded and watched again.
        await pane.NewTabAsync(closing);
        var closingTab = pane.ActiveTab!;
        pane.ActiveTab = visTab;
        await Settle(400);
        bool closed = false, loadedAfterClose = false;
        int bigLoads = 0;
        closingTab.PropertyChanged += (_, e) =>
        {
            if (closed && e.PropertyName == nameof(BrowserTabViewModel.IsLoading) && closingTab.IsLoading) loadedAfterClose = true;
        };
        bigTab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BrowserTabViewModel.IsLoading) && bigTab.IsLoading) bigLoads++;
        };
        int errors = DispatcherErrors;
        Exception? thrown = null;
        Task f5b = Vm.RefreshAsync();
        pane.CloseTab(closingTab);
        closed = true;
        try
        {
            await pane.NewTabAsync(other); // a tab opened during F5 ...
            pane.MoveTab(pane.ActiveTab!, pane.Tabs[0]); // ... and moved
            pane.ActiveTab = visTab;
            await f5b;
        }
        catch (Exception ex)
        {
            thrown = ex;
        }
        Check(thrown is null && DispatcherErrors == errors && Vm.StatusMessage == "Refreshed workspace.",
            $"tabs opened, moved and closed during F5 break nothing ({thrown?.GetType().Name} {thrown?.Message}, status '{Vm.StatusMessage}')");
        await WaitFor(() => bigLoads > 0 && !bigTab.IsLoading, 20000);
        await Settle(1500);
        Check(closingTab.IsClosed && !loadedAfterClose && TabField(closingTab, "_watcherPath") is null,
            $"a tab closed during F5 is not loaded or watched again (loaded {loadedAfterClose}, watching '{TabField(closingTab, "_watcherPath")}')");
        Check(bigLoads > 0, $"the tabs not on screen are still reloaded ({bigLoads} reload(s) of the hidden 15,000-file tab)");
    }

    // ── 1.3.6: one thumbnail job per tab, for the tabs on screen only ──

    /// <summary>
    /// Holds every thumbnail slot of ThumbnailService while <paramref name="body"/> runs, so no thumbnail is made until it
    /// is done: what the body does to the jobs decides the result, not how warm the system's thumbnail cache is.
    /// </summary>
    static async Task WithThumbnailsPaused(Func<Task> body)
    {
        var service = VmField<OrbitFileManager.Services.Thumbnails.ThumbnailService>("_thumbnailService");
        var gate = (SemaphoreSlim)typeof(OrbitFileManager.Services.Thumbnails.ThumbnailService)
            .GetField("_concurrencyGate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(service)!;
        int slots = OrbitFileManager.Services.Thumbnails.ThumbnailService.MaxParallelThumbnails;
        await Task.WhenAll(Enumerable.Range(0, slots).Select(_ => gate.WaitAsync()));
        try
        {
            await body();
        }
        finally
        {
            gate.Release(slots);
        }
    }

    static int Thumbs(BrowserTabViewModel tab) => tab.DisplayedItems.Count(i => i.Thumbnail is not null);

    /// <summary>A new tab on <paramref name="dir"/> in Thumbnails view, listed for the big icons.</summary>
    static async Task<BrowserTabViewModel> OpenThumbnailsTab(BrowserPaneViewModel pane, string dir)
    {
        await pane.NewTabAsync(dir);
        var tab = pane.ActiveTab!;
        tab.ViewMode = BrowserViewMode.Thumbnails;
        await Settle(100);
        await WaitFor(() => !tab.IsLoading, 30000);
        return tab;
    }

    static async Task ThumbJobsTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit-thumbjobs");
        try { Directory.Delete(root, true); } catch { }
        string small = Path.Combine(root, "small");
        Directory.CreateDirectory(small);
        string imgs = MakeImages(400);
        foreach (string f in Directory.GetFiles(imgs).Take(10))
            File.Copy(f, Path.Combine(small, Path.GetFileName(f)));
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var screen = VmField<ThumbnailsOnScreen>("_thumbnails");
        int slack = OrbitFileManager.Services.Thumbnails.ThumbnailService.MaxParallelThumbnails + 1;
        try
        {
            // T1: dual pane, both panes in Thumbnails. The other pane's reloads (its watcher, here) do not stop this pane's.
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(600);
            var r = await OpenThumbnailsTab(Vm.RightPane, small);
            var a = await OpenThumbnailsTab(Vm.LeftPane, imgs);
            await WithThumbnailsPaused(async () =>
            {
                await a.RefreshAsync(); // new items, a new job waiting for the slots
                for (int i = 0; i < 3; i++)
                    await r.RefreshAsync();
            });
            bool done = await WaitFor(() => Thumbs(a) == 400, 30000);
            Check(done, $"T1: the other pane's reloads do not stop this pane's thumbnails ({Thumbs(a)} of 400)");

            // T2: one pane. A hidden tab's load does not stop the thumbnails of the tab on screen, and makes none itself.
            await Vm.ToggleDualPaneAsync();
            await Settle(400);
            var b = await OpenThumbnailsTab(Vm.LeftPane, small);
            Vm.LeftPane.ActiveTab = a;
            await Settle(400);
            await WithThumbnailsPaused(async () =>
            {
                await a.RefreshAsync();
                await b.RefreshAsync(); // hidden
            });
            done = await WaitFor(() => Thumbs(a) == 400, 30000);
            Check(done, $"T2: a hidden tab's load does not stop the thumbnails of the tab on screen ({Thumbs(a)} of 400)");
            await Settle(1000);
            Check(Thumbs(b) == 0 && !screen.Jobs.IsRunning(b), $"T2: the hidden tab makes no thumbnails ({Thumbs(b)} of 10)");
            Vm.LeftPane.ActiveTab = b;
            done = await WaitFor(() => Thumbs(b) == 10, 15000);
            Check(done, $"T2: shown again, it makes them ({Thumbs(b)} of 10)");

            // T3: switched away while its thumbnails are made, and back: they are finished.
            Vm.LeftPane.ActiveTab = a;
            await Settle(400);
            bool stoppedWhileHidden = false;
            await WithThumbnailsPaused(async () =>
            {
                await a.RefreshAsync();
                Vm.LeftPane.ActiveTab = b;
                await b.RefreshAsync();
                await Settle(500);
                stoppedWhileHidden = !screen.Jobs.IsRunning(a);
                Vm.LeftPane.ActiveTab = a;
            });
            done = await WaitFor(() => Thumbs(a) == 400, 30000);
            Check(stoppedWhileHidden && done, $"T3: hidden, its thumbnails stop (stopped {stoppedWhileHidden}); shown again, they are finished ({Thumbs(a)} of 400)");

            // T4: a closed tab's thumbnails stop, and the jobs let go of it.
            BrowserTabViewModel? c = null;
            await WithThumbnailsPaused(async () =>
            {
                c = await OpenThumbnailsTab(Vm.LeftPane, imgs);
                Vm.LeftPane.CloseTab(c);
            });
            int atClose = Thumbs(c!);
            await Settle(1500);
            int later = Thumbs(c!);
            Check(c!.IsClosed && later - atClose <= slack && !screen.Jobs.IsRunning(c),
                $"T4: closing a tab stops its thumbnails ({atClose} at the close, {later} 1.5 s later; running {screen.Jobs.IsRunning(c)})");

            // T5: restored tabs load at once; a hidden one that finishes listing last does not take the visible one's job.
            string big = MakeBigFolder(15000);
            BrowserTabViewModel? vis = null;
            long visEnd = -1, hidEnd = -1;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await WithThumbnailsPaused(async () =>
            {
                await Vm.LeftPane.RestoreSessionAsync(new PaneSessionState
                {
                    Tabs =
                    [
                        new TabSessionState { Path = imgs, ViewMode = BrowserViewMode.Thumbnails },
                        new TabSessionState { Path = big, ViewMode = BrowserViewMode.Thumbnails }
                    ],
                    ActiveTabIndex = 0
                }, home, waitForLoads: false);
                var v = Vm.LeftPane.Tabs[0];
                var h = Vm.LeftPane.Tabs[1];
                vis = v;
                v.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BrowserTabViewModel.IsLoading) && !v.IsLoading && visEnd < 0) visEnd = sw.ElapsedMilliseconds; };
                h.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BrowserTabViewModel.IsLoading) && !h.IsLoading && hidEnd < 0) hidEnd = sw.ElapsedMilliseconds; };
                await WaitFor(() => !v.IsLoading && !h.IsLoading, 60000);
                await Settle(300);
            });
            done = await WaitFor(() => Thumbs(vis!) == 400, 30000);
            if (visEnd > hidEnd)
                Log($"SKIP T5: the visible restored tab finished listing after the hidden one ({visEnd} ms vs {hidEnd} ms), so the hidden one could not have taken its job");
            Check(done, $"T5: a restored hidden tab does not take the visible tab's thumbnails ({Thumbs(vis!)} of 400; listed at {visEnd} ms, hidden at {hidEnd} ms)");
        }
        finally
        {
            foreach (var tab in Vm.LeftPane.Tabs.Concat(Vm.RightPane.Tabs))
                tab.ViewMode = BrowserViewMode.Details;
            await ResetPanes(root);
        }
    }

    // ── 1.3.6: commands that await act on the pane and tab they were given ──
    static async Task TargetCaptureTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit-targetcapture");
        try { Directory.Delete(root, true); } catch { }
        string dirL = Path.Combine(root, "L"), dirR = Path.Combine(root, "R"), dirX = Path.Combine(root, "X"), dirL2 = Path.Combine(root, "L2");
        string subL = Path.Combine(dirL, "sub");
        foreach (string d in new[] { dirL, dirR, dirX, dirL2, subL, Path.Combine(dirR, "sub") })
            Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(dirL, "old.txt"), "o");
        File.WriteAllText(Path.Combine(dirR, "r.txt"), "r");
        File.WriteAllText(Path.Combine(dirL2, "l2.txt"), "l");
        var rightCtl = (BrowserPaneControl)Win.FindName("RightPaneControl");
        int errors = DispatcherErrors;
        try
        {
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(600);
            var a = Vm.LeftPane.ActiveTab!;
            var b = Vm.RightPane.ActiveTab!;
            await a.NavigateAsync(dirL);
            await b.NavigateAsync(dirR);
            await Settle(600);
            rightCtl.GetActiveListView().SelectedItem = Item(b, "r.txt");
            await Settle(300);
            string? RightSelection() => b.SelectedItem?.Name;
            Check(RightSelection() == "r.txt", $"setup: the right pane selects r.txt ({RightSelection()})");

            // C1: a typed path opens in the pane it was typed in, though a click in the other pane lands while it is checked.
            bool tested = false;
            for (int attempt = 1; attempt <= 5 && !tested; attempt++)
            {
                Vm.ActivatePane(Vm.LeftPane);
                await a.NavigateAsync(dirL);
                await Settle(200);
                Task nav = Vm.NavigateToPathAsync(dirX);
                // A local check can end on a worker thread before the command awaits it: then the folder opens at once
                // and a click now comes too late to test anything.
                if (nav.IsCompleted || a.IsLoading)
                {
                    await nav;
                    Log($"  C1 attempt {attempt}: the check finished at once; trying again");
                    continue;
                }
                Vm.SwitchActivePane();
                await nav;
                await Settle(300);
                tested = true;
                Check(PathsEq(a.CurrentPath, dirX) && PathsEq(b.CurrentPath, dirR),
                    $"C1: a typed path opens in the pane it was typed in, not in the pane clicked meanwhile (left '{a.CurrentPath}', right '{b.CurrentPath}')");
                Check(ReferenceEquals(Vm.ActivePane, Vm.RightPane), "C1: the pane clicked meanwhile stays active");
            }
            if (!tested)
                Log("SKIP C1: the path check never waited");

            // C1b: another tab of the same pane shown while the path is checked: it opens in the tab it was typed in (now
            // hidden), and that hidden tab's step into a subfolder does not move the other pane (synchronized navigation).
            Vm.ActivatePane(Vm.LeftPane);
            await Vm.LeftPane.NewTabAsync(dirL2);
            var a2 = Vm.LeftPane.ActiveTab!;
            tested = false;
            try
            {
                for (int attempt = 1; attempt <= 5 && !tested; attempt++)
                {
                    Vm.IsSyncNavigationEnabled = false;
                    Vm.LeftPane.ActiveTab = a;
                    await a.NavigateAsync(dirL);
                    await b.NavigateAsync(dirR);
                    Vm.IsSyncNavigationEnabled = true;
                    await Settle(300);
                    Task nav = Vm.NavigateToPathAsync(subL);
                    if (nav.IsCompleted || a.IsLoading)
                    {
                        await nav;
                        Log($"  C1b attempt {attempt}: the check finished at once; trying again");
                        continue;
                    }
                    Vm.LeftPane.ActiveTab = a2;
                    await nav;
                    await Settle(1000);
                    tested = true;
                    Check(PathsEq(a.CurrentPath, subL) && PathsEq(a2.CurrentPath, dirL2),
                        $"C1b: a typed path opens in the tab it was typed in, though another tab was shown meanwhile ('{a.CurrentPath}', shown tab '{a2.CurrentPath}')");
                    Check(PathsEq(b.CurrentPath, dirR), $"C1b: that hidden tab's step does not move the other pane ('{b.CurrentPath}')");
                }
                if (!tested)
                    Log("SKIP C1b: the path check never waited");
            }
            finally
            {
                Vm.IsSyncNavigationEnabled = false;
                Vm.LeftPane.ActiveTab = a;
                Vm.LeftPane.CloseTab(a2);
                await a.NavigateAsync(dirL);
                await b.NavigateAsync(dirR);
                rightCtl.GetActiveListView().SelectedItem = Item(b, "r.txt");
                await Settle(400);
            }

            // C2-C4: New Folder, New Text File and Rename, with a click in the other pane while the item is made or renamed.
            async Task<string?> RunNameCommand(string what, Func<Task> open, Func<int, string> name)
            {
                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    Vm.ActivatePane(Vm.LeftPane);
                    await Settle(300);
                    bool inWindow = false;
                    string state = "the click was never made";
                    string used = name(attempt);
                    bool answered = await AnswerNameDialog(open, used, afterOk: () =>
                    {
                        // The command is still waiting for the disk, and has not reloaded the left tab yet.
                        inWindow = LastDialogCommand is { IsCompleted: false } && !a.IsLoading;
                        state = $"command {(LastDialogCommand is null ? "not started" : LastDialogCommand.IsCompleted ? "done" : "waiting")}, left tab loading {a.IsLoading}";
                        Vm.SwitchActivePane();
                    });
                    if (!answered)
                    {
                        Check(false, $"{what}: the name dialog opened");
                        return null;
                    }
                    await WaitFor(() => LastDialogCommand is { IsCompleted: true }, 10000);
                    await Settle(800);
                    if (inWindow)
                        return used;
                    Log($"  {what} attempt {attempt}: the command went on before the click ({state}); trying again");
                }
                Log($"SKIP {what}: the click never landed while the command waited");
                return null;
            }

            if (await RunNameCommand("C2 New Folder", () => Vm.CreateNewFolderAsync(), n => n == 1 ? "made" : $"made {n}") is { } folder)
            {
                await WaitFor(() => a.SelectedItem?.Name == folder, 5000);
                Check(Directory.Exists(Path.Combine(dirL, folder)) && a.SelectedItem?.Name == folder && RightSelection() == "r.txt",
                    $"C2: New Folder selects '{folder}' in the tab it was made in ({a.SelectedItem?.Name}); the other pane keeps its selection ({RightSelection()})");
            }

            if (await RunNameCommand("C3 New Text File", () => Vm.CreateNewFileAsync(), n => n == 1 ? "made.txt" : $"made {n}.txt") is { } file)
            {
                await WaitFor(() => a.SelectedItem?.Name == file, 5000);
                Check(File.Exists(Path.Combine(dirL, file)) && a.SelectedItem?.Name == file && RightSelection() == "r.txt",
                    $"C3: New Text File selects '{file}' in the tab it was made in ({a.SelectedItem?.Name}); the other pane keeps its selection ({RightSelection()})");
            }

            string? renamed = await RunNameCommand("C4 Rename", async () =>
            {
                // old.txt, or what an attempt that came too late renamed it to
                LeftPane.GetActiveListView().SelectedItem =
                    a.DisplayedItems.First(i => i.Name == "old.txt" || i.Name.StartsWith("renamed ", StringComparison.Ordinal));
                await Settle(200);
                await Vm.RenameSelectedAsync();
            }, n => $"renamed {n}.txt");
            if (renamed is not null)
            {
                await WaitFor(() => a.SelectedItem?.Name == renamed, 5000);
                Check(a.SelectedItem?.Name == renamed && RightSelection() == "r.txt",
                    $"C4: Rename selects '{renamed}' in the tab F2 was pressed in ({a.SelectedItem?.Name}); the other pane keeps its selection ({RightSelection()})");
            }

            // C5: Swap: the two tabs on screen when it was asked swap folders, though another right tab is shown meanwhile.
            Vm.ActivatePane(Vm.LeftPane);
            await a.NavigateAsync(dirL);
            await b.NavigateAsync(dirR);
            await Vm.RightPane.NewTabAsync(dirX);
            var b2 = Vm.RightPane.ActiveTab!;
            Vm.RightPane.ActiveTab = b;
            await Settle(400);
            Task swap = Vm.SwapPanesAsync();
            Vm.RightPane.ActiveTab = b2;
            await swap;
            await Settle(400);
            Check(PathsEq(a.CurrentPath, dirR) && PathsEq(b.CurrentPath, dirL) && PathsEq(b2.CurrentPath, dirX),
                $"C5: Swap swaps the tabs on screen when it was asked (left '{a.CurrentPath}', right '{b.CurrentPath}', tab shown meanwhile '{b2.CurrentPath}')");

            // C6: Open Containing Folder, and the tab it was asked from is closed while the folder is checked: nothing
            // opens in the tab shown next or in a new tab, and the status line says why.
            Vm.ActivatePane(Vm.LeftPane);
            int leftTabs = Vm.LeftPane.Tabs.Count;
            tested = false;
            for (int attempt = 1; attempt <= 5 && !tested; attempt++)
            {
                await Vm.LeftPane.NewTabAsync(dirL2);
                var a3 = Vm.LeftPane.ActiveTab!;
                await Settle(400);
                LeftPane.GetActiveListView().SelectedItem = Item(a3, "l2.txt");
                await Settle(200);
                Vm.StatusMessage = "C6 not answered";
                Task open = Vm.OpenContainingFolderAsync();
                if (open.IsCompleted || a3.IsLoading)
                {
                    await open;
                    Vm.LeftPane.CloseTab(a3);
                    await Settle(300);
                    Log($"  C6 attempt {attempt}: the check finished at once; trying again");
                    continue;
                }
                Vm.LeftPane.CloseTab(a3);
                var shownNext = Vm.LeftPane.ActiveTab!;
                string shownPath = shownNext.CurrentPath;
                await WaitFor(() => open.IsCompleted, 10000);
                await open;
                await Settle(600);
                tested = true;
                Check(a3.IsClosed && Vm.LeftPane.Tabs.Count == leftTabs && ReferenceEquals(Vm.LeftPane.ActiveTab, shownNext) && PathsEq(shownNext.CurrentPath, shownPath),
                    $"C6: Open Containing Folder from a tab closed during the check opens nothing ({Vm.LeftPane.Tabs.Count} of {leftTabs} tabs, tab shown next '{shownNext.CurrentPath}', was '{shownPath}')");
                Check(Vm.StatusMessage.StartsWith("Not opened:", StringComparison.Ordinal) && Vm.StatusMessage.Contains("was closed", StringComparison.Ordinal),
                    $"C6: the status line says why nothing opened ('{Vm.StatusMessage}')");
            }
            if (!tested)
                Log("SKIP C6: the folder check never waited");
            Check(DispatcherErrors == errors, "no unexpected-error dialog was raised");
        }
        finally
        {
            Vm.IsSyncNavigationEnabled = false;
            await ResetPanes(root);
        }
    }

    static async Task RenameWatchedTest()
    {
        ClearTags();
        string root = Path.Combine(Path.GetTempPath(), "orbit-renamew");
        try { Directory.Delete(root, true); } catch { }
        string scene = Path.Combine(root, "scene");
        Directory.CreateDirectory(Path.Combine(scene, "shots"));
        Directory.CreateDirectory(Path.Combine(root, "taken"));
        File.WriteAllText(Path.Combine(scene, "shots", "a.txt"), "a");
        bool collecting = true;
        var messages = CollectMessages(() => Volatile.Read(ref collecting));
        try
        {
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(600);
            var left = Vm.LeftPane.ActiveTab!;
            var right = Vm.RightPane.ActiveTab!;
            await right.NavigateAsync(Path.Combine(scene, "shots"));
            await left.NavigateAsync(root);
            Vm.ActivePane = Vm.LeftPane;
            await Settle(500);
            Tags.SetColorTag(Path.Combine(scene, "shots", "a.txt"), "#3E63DD");
            left.UpdateSelection([Item(left, "scene")!]);
            Vm.SetColorTag("#E5484D");
            Check(Item(left, "scene")?.ColorTagHex == "#E5484D", "setup: the folder is tagged");

            // Rename to a taken name: refused, and the other tab keeps watching its folder.
            Check(await AnswerNameDialog(() => Vm.RenameSelectedAsync(), "taken"), "rename dialog answered (taken name)");
            await WaitFor(() => messages.Count > 0, 3000);
            Check(messages.Contains("Rename Failed") && Directory.Exists(scene), $"a taken name is refused ({string.Join(", ", messages)})");
            await Settle(500);
            File.WriteAllText(Path.Combine(scene, "shots", "b.txt"), "b");
            Check(await WaitFor(() => right.DisplayedItems.Count == 2), $"after the refusal the other tab still sees new files ({right.DisplayedItems.Count})");

            // Rename for real while the other tab is inside the folder.
            lock (messages) messages.Clear();
            left.UpdateSelection([Item(left, "scene")!]);
            Check(await AnswerNameDialog(() => Vm.RenameSelectedAsync(), "scene_v2"), "rename dialog answered");
            string renamed = Path.Combine(root, "scene_v2");
            bool followed = await WaitFor(() => PathsEq(right.CurrentPath, Path.Combine(renamed, "shots")) && !right.IsLoading);
            await Settle(500);
            Check(messages.Count == 0 && Directory.Exists(renamed) && !Directory.Exists(scene),
                $"renaming a folder another tab is inside works ({(messages.Count == 0 ? "no error" : string.Join(", ", messages))}, status '{Vm.StatusMessage}')");
            Check(followed, $"the other tab follows the renamed folder ({right.CurrentPath})");
            Check(left.SelectedItem?.Name == "scene_v2" && left.SelectedItem.ColorTagHex == "#E5484D", $"the renamed folder is selected and keeps its tag ({left.SelectedItem?.Name}, {left.SelectedItem?.ColorTagHex})");
            Check(Item(right, "a.txt")?.ColorTagHex == "#3E63DD", $"a file inside keeps its tag ({Item(right, "a.txt")?.ColorTagHex})");
            File.WriteAllText(Path.Combine(renamed, "shots", "c.txt"), "c");
            Check(await WaitFor(() => right.DisplayedItems.Count == 3), $"the followed tab watches its new place ({right.DisplayedItems.Count})");

            // 1.3.6: the folder on screen is renamed or moved (here as a queued move reports it) while the tab opens
            // another folder. Started in one dispatcher turn, so the open is still under way when the follow comes.
            var followRenamed = typeof(MainViewModel).GetMethod("FollowRenamedFolder", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            void MoveFolderOnScreen(string from, string to)
            {
                right.ReleaseWatcher();
                for (int attempt = 1; ; attempt++)
                {
                    try { Directory.Move(from, to); break; }
                    catch (IOException) when (attempt < 20) { Thread.Sleep(50); } // blocks the UI thread: the open stays under way
                }
                followRenamed.Invoke(Vm, [from, to]);
            }

            string taken = Path.Combine(root, "taken"), v3 = Path.Combine(root, "scene_v3");
            Task<bool> opening = right.NavigateAsync(taken);
            MoveFolderOnScreen(renamed, v3);
            bool opened = await opening;
            await Settle(300);
            Check(opened && PathsEq(right.CurrentPath, taken) && !right.IsLoading,
                $"a move of the folder on screen does not cancel the open of another folder (opened {opened}, at {right.CurrentPath})");

            // That open fails: the tab reloads the moved folder at its new place and keeps the reason once.
            await right.NavigateAsync(Path.Combine(v3, "shots"));
            await Settle(400);
            string v4 = Path.Combine(root, "scene_v4");
            Task<bool> missing = right.NavigateAsync(Path.Combine(root, "gone"));
            MoveFolderOnScreen(v3, v4);
            bool failed = !await missing;
            bool reloaded = await WaitFor(() => !right.IsLoading && Item(right, "a.txt") is { } it && PathsEq(Path.GetDirectoryName(it.FullPath), Path.Combine(v4, "shots")));
            await Settle(300);
            Check(failed && reloaded && PathsEq(right.CurrentPath, Path.Combine(v4, "shots")) && right.ErrorMessage is not null && !right.IsUnavailable,
                $"if that open fails, the tab shows the moved folder at its new place with the reason (failed {failed}, reloaded {reloaded}, at {right.CurrentPath}, message '{right.ErrorMessage}')");

            // An open heading into the moved folder (Up from shots) goes on to its new place.
            string v5 = Path.Combine(root, "scene_v5");
            Task<bool> up = right.NavigateAsync(v4);
            MoveFolderOnScreen(v4, v5);
            bool landed = await WaitFor(() => !right.IsLoading && PathsEq(right.CurrentPath, v5) && Item(right, "shots") is not null);
            await Settle(300);
            Check(landed && right.ErrorMessage is null && !right.IsUnavailable,
                $"an open heading into the moved folder lands at its new place (at {right.CurrentPath}, message '{right.ErrorMessage}')");
            _ = up;

            // F2 or Batch Rename in the right pane of a folder no tab shows, while the left tab is opening it (or a folder
            // inside it): that open goes on to the new name. The rename released no watcher, and AfterFolderRenames then
            // skipped the follow, so the open failed with 'does not exist' (or, listed just before the rename, landed on
            // the old path, which is gone). Done as RenameSelectedAsync and
            // AfterBatchRenameAsync do it, in the open's dispatcher turn: a real rename cannot be made to land while a
            // local folder is still being listed.
            var releaseInside = typeof(MainViewModel).GetMethod("ReleaseWatchersInside", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var afterRenames = typeof(MainViewModel).GetMethod("AfterFolderRenames", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            int RenameFoldersNoTabShows(params (string From, string To)[] pairs)
            {
                var released = (List<BrowserTabViewModel>)releaseInside.Invoke(Vm, [pairs.Select(p => p.From).ToList()])!;
                foreach (var (from, to) in pairs)
                {
                    for (int attempt = 1; ; attempt++)
                    {
                        try { Directory.Move(from, to); break; }
                        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 20) { Thread.Sleep(50); } // the open stays under way
                    }
                }
                afterRenames.Invoke(Vm, [released, pairs.ToList()]);
                return released.Count;
            }

            string parent = Path.Combine(root, "renamed-elsewhere");
            string shotX = Path.Combine(parent, "shot_x"), shotY = Path.Combine(parent, "shot_y");
            string b1 = Path.Combine(parent, "b1"), b2 = Path.Combine(parent, "b2");
            Directory.CreateDirectory(shotX);
            File.WriteAllText(Path.Combine(shotX, "x.txt"), "x");
            Directory.CreateDirectory(b1);
            Directory.CreateDirectory(Path.Combine(b2, "comp"));
            File.WriteAllText(Path.Combine(b2, "comp", "c.txt"), "c");
            await right.NavigateAsync(parent);
            await left.NavigateAsync(root);
            await Settle(400);

            Task<bool> openX = left.NavigateAsync(shotX);
            int releasedF2 = RenameFoldersNoTabShows((shotX, shotY));
            bool atY = await WaitFor(() => !left.IsLoading && PathsEq(left.CurrentPath, shotY) && Item(left, "x.txt") is not null);
            await Settle(300);
            Check(releasedF2 == 0 && atY && left.ErrorMessage is null,
                $"F2 of a folder no tab shows sends the open of it on to the new name (released {releasedF2}, at {left.CurrentPath}, message '{left.ErrorMessage}')");
            _ = openX;

            await left.NavigateAsync(root);
            await Settle(300);
            string v2b1 = Path.Combine(parent, "v2_b1"), v2b2 = Path.Combine(parent, "v2_b2");
            Task<bool> openComp = left.NavigateAsync(Path.Combine(b2, "comp"));
            int releasedBatch = RenameFoldersNoTabShows((b1, v2b1), (b2, v2b2));
            bool inComp = await WaitFor(() => !left.IsLoading && PathsEq(left.CurrentPath, Path.Combine(v2b2, "comp")) && Item(left, "c.txt") is not null);
            await Settle(300);
            Check(releasedBatch == 0 && inComp && left.ErrorMessage is null,
                $"a batch rename of folders no tab shows sends an open into one of them on to its new name (released {releasedBatch}, at {left.CurrentPath}, message '{left.ErrorMessage}')");
            _ = openComp;
        }
        finally
        {
            Volatile.Write(ref collecting, false);
            await ResetPanes(root);
        }
    }

    static async Task TagFollowTest()
    {
        ClearTags();
        string root = Path.Combine(Path.GetTempPath(), "orbit-tags");
        try { Directory.Delete(root, true); } catch { }
        string src = Path.Combine(root, "src"), dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(Path.Combine(src, "scene", "comp"));
        Directory.CreateDirectory(dst);
        File.WriteAllText(Path.Combine(src, "hero.mov"), "hero");
        File.WriteAllText(Path.Combine(src, "scene", "comp", "v001.nk"), "nk");
        for (int i = 0; i < 400; i++) File.WriteAllText(Path.Combine(src, $"frame_{i:D4}.exr"), "f");
        string chain = Path.Combine(root, "chain");
        for (int i = 1; i <= 3; i++)
        {
            Directory.CreateDirectory(Path.Combine(chain, $"shot_{i:D2}"));
            File.WriteAllText(Path.Combine(chain, $"shot_{i:D2}", $"in_{i:D2}.txt"), "s");
        }
        bool collecting = true;
        var messages = CollectMessages(() => Volatile.Read(ref collecting));
        try
        {
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(600);
            var left = Vm.LeftPane.ActiveTab!;
            var right = Vm.RightPane.ActiveTab!;
            await left.NavigateAsync(src);
            await right.NavigateAsync(dst);
            Vm.ActivePane = Vm.LeftPane;
            await Settle(500);

            // Tagging 400 frames writes the tag file once.
            int saves = Tags.SaveCount;
            left.UpdateSelection(left.DisplayedItems.Where(i => i.Name.StartsWith("frame_")).ToList());
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Vm.SetColorTag("#30A46C");
            Check(Tags.SaveCount == saves + 1, $"tagging 400 files saves once ({Tags.SaveCount - saves} saves, {sw.ElapsedMilliseconds} ms)");
            Check(left.DisplayedItems.Count(i => i.ColorTagHex == "#30A46C") == 400, "all 400 show the tag");

            left.UpdateSelection([Item(left, "hero.mov")!, Item(left, "scene")!]);
            Vm.SetColorTag("#E5484D");
            Tags.SetNote(Path.Combine(src, "scene", "comp", "v001.nk"), "final comp");

            // Move them through the queue: the tags arrive with them.
            var job = await RunJob([Path.Combine(src, "hero.mov"), Path.Combine(src, "scene")], dst, move: true);
            await WaitFor(() => Item(right, "hero.mov") is not null && Item(right, "scene") is not null);
            await Settle(400);
            Check(job.Status == OrbitFileManager.Services.FileOperations.JobStatus.Completed, $"move done ({job.SummaryText})");
            Check(Item(right, "hero.mov")?.ColorTagHex == "#E5484D" && Item(right, "scene")?.ColorTagHex == "#E5484D",
                $"moved file and folder keep their tags ({Item(right, "hero.mov")?.ColorTagHex}, {Item(right, "scene")?.ColorTagHex})");
            Check(Tags.GetMetadata(Path.Combine(dst, "scene", "comp", "v001.nk"))?.Note == "final comp" &&
                  Tags.GetMetadata(Path.Combine(src, "hero.mov")) is null, "a note inside the moved folder moved with it");

            // Batch rename through the dialog, with the left tab inside one of the folders being renamed.
            await left.NavigateAsync(Path.Combine(dst, "scene", "comp"));
            Vm.ActivePane = Vm.RightPane;
            await Settle(400);
            right.UpdateSelection([Item(right, "hero.mov")!, Item(right, "scene")!]);
            _ = Application.Current.Dispatcher.BeginInvoke(() => { _ = Vm.OpenBatchRenameAsync(); });
            OrbitFileManager.Views.Dialogs.BatchRenameDialog? dlg = null;
            await WaitFor(() => (dlg = Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.BatchRenameDialog>().FirstOrDefault(w => w.IsLoaded)) is not null, 4000);
            Check(dlg is not null, "batch rename dialog opened");
            if (dlg is null) return;
            await Settle(300);
            ((TextBox)dlg.FindName("PrefixBox")).Text = "sc01_";
            await Settle(400);
            ((Button)dlg.FindName("ApplyBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string renamedScene = Path.Combine(dst, "sc01_scene");
            bool done = await WaitFor(() => Item(right, "sc01_hero.mov") is not null && PathsEq(left.CurrentPath, Path.Combine(renamedScene, "comp")) && !left.IsLoading);
            await Settle(500);
            Check(done && messages.Count == 0, $"batch rename of a folder another tab is inside works ({(messages.Count == 0 ? "no error" : string.Join(", ", messages))}, left at {left.CurrentPath}, status '{Vm.StatusMessage}')");
            Check(Item(right, "sc01_hero.mov")?.ColorTagHex == "#E5484D" && Item(right, "sc01_scene")?.ColorTagHex == "#E5484D",
                "batch renamed items keep their tags");
            Check(Item(left, "v001.nk")?.Note == "final comp", $"the tab inside followed and the note is still there ({Item(left, "v001.nk")?.Note})");

            // Undo, again with the tab inside the renamed folder.
            await Vm.UndoLastBatchRenameAsync();
            bool undone = await WaitFor(() => Item(right, "hero.mov") is not null && PathsEq(left.CurrentPath, Path.Combine(dst, "scene", "comp")) && !left.IsLoading);
            await Settle(500);
            Check(undone && messages.Count == 0, $"undo works with a tab inside the folder ({(messages.Count == 0 ? "no error" : string.Join(", ", messages))}, left at {left.CurrentPath}, status '{Vm.StatusMessage}')");
            Check(Item(right, "hero.mov")?.ColorTagHex == "#E5484D" && Item(left, "v001.nk")?.Note == "final comp", "tags come back with the old names");
            File.WriteAllText(Path.Combine(dst, "scene", "comp", "v002.nk"), "nk");
            Check(await WaitFor(() => Item(left, "v002.nk") is not null), "the followed tab watches its folder again");

            // 1.3.6: a batch rename that shifts numbered folders along (shot_01 -> shot_02, shot_02 -> shot_03,
            // shot_03 -> shot_04) while the left tab is inside shot_01. Followed pair by pair, the open of shot_02 that
            // the first pair started was sent on to shot_03, then shot_04: the tab landed in another shot's folder.
            await left.NavigateAsync(Path.Combine(chain, "shot_01"));
            await right.NavigateAsync(chain);
            Vm.ActivePane = Vm.RightPane;
            await Settle(400);
            right.UpdateSelection([Item(right, "shot_01")!, Item(right, "shot_02")!, Item(right, "shot_03")!]);
            _ = Application.Current.Dispatcher.BeginInvoke(() => { _ = Vm.OpenBatchRenameAsync(); });
            dlg = null;
            await WaitFor(() => (dlg = Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.BatchRenameDialog>().FirstOrDefault(w => w.IsLoaded)) is not null, 4000);
            Check(dlg is not null, "batch rename dialog opened (numbered folders)");
            if (dlg is not { } shiftDlg) return;
            await Settle(300);
            ((TextBox)shiftDlg.FindName("BaseNameBox")).Text = "shot";
            ((TextBox)shiftDlg.FindName("NumStartBox")).Text = "2";
            ((TextBox)shiftDlg.FindName("NumDigitsBox")).Text = "2";
            ((CheckBox)shiftDlg.FindName("NumberingCheck")).IsChecked = true;
            const string shiftPlan = "shot_01>shot_02, shot_02>shot_03, shot_03>shot_04";
            string plan = "";
            await WaitFor(() => (plan = string.Join(", ",
                (((ListView)shiftDlg.FindName("PreviewListView")).ItemsSource as IEnumerable<OrbitFileManager.Services.FileOperations.BatchRenamePreviewItem>
                    ?? Enumerable.Empty<OrbitFileManager.Services.FileOperations.BatchRenamePreviewItem>()).Select(p => $"{p.OriginalName}>{p.NewName}"))) == shiftPlan, 4000);
            Check(plan == shiftPlan, $"setup: the plan shifts the names along in list order ({plan})");
            ((Button)shiftDlg.FindName("ApplyBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool shifted = await WaitFor(() => Item(right, "shot_04") is not null && Item(right, "shot_01") is null &&
                                               !PathsEq(left.CurrentPath, Path.Combine(chain, "shot_01")) && !left.IsLoading);
            await Settle(500);
            Check(shifted && PathsEq(left.CurrentPath, Path.Combine(chain, "shot_02")) && Item(left, "in_01.txt") is not null && messages.Count == 0,
                $"a batch that shifts folder names along takes a tab inside one to that folder's new name (shifted {shifted}, at {left.CurrentPath}, " +
                $"lists {string.Join(", ", left.DisplayedItems.Select(i => i.Name))}, {(messages.Count == 0 ? "no error" : string.Join(", ", messages))})");

            await Vm.UndoLastBatchRenameAsync();
            bool unshifted = await WaitFor(() => Item(right, "shot_01") is not null && Item(right, "shot_04") is null &&
                                                 PathsEq(left.CurrentPath, Path.Combine(chain, "shot_01")) && !left.IsLoading);
            await Settle(400);
            Check(unshifted && Item(left, "in_01.txt") is not null, $"its undo takes the tab back to shot_01 (at {left.CurrentPath})");
        }
        finally
        {
            Volatile.Write(ref collecting, false);
            await ResetPanes(root);
        }
    }

    // ── 1.3.6: a dialog that changes files cannot close while it does; cancelling is allowed only before anything
    // changed, and the main window learns what really changed ──
    static async Task DialogBusyTest()
    {
        ClearTags();
        string root = Path.Combine(Path.GetTempPath(), "orbit-dialogbusy");
        try { Directory.Delete(root, true); } catch { }
        string ren = Path.Combine(root, "ren"), scene = Path.Combine(ren, "scene"), dups = Path.Combine(root, "dups");
        Directory.CreateDirectory(scene);
        Directory.CreateDirectory(dups);
        for (int i = 1; i <= 40; i++) File.WriteAllText(Path.Combine(ren, $"a{i:D2}.txt"), "a");
        File.WriteAllText(Path.Combine(scene, "shot.txt"), "s");
        var renameService = VmField<BatchRenameService>("_batchRenameService");
        var fileOperations = VmField<FileOperationService>("_fileOperationService");
        try
        {
            await BatchRenameBusyChecks(ren, scene);
            await DuplicateFinderBusyChecks(dups);
        }
        finally
        {
            SetVmField("_batchRenameService", renameService);
            SetVmField("_fileOperationService", fileOperations);
            await ResetPanes(root);
        }
    }

    /// <summary>Opens Batch Rename on the active tab's selection, types a prefix and waits for its preview.</summary>
    static async Task<OrbitFileManager.Views.Dialogs.BatchRenameDialog?> OpenBatchRenameDialog(string prefix, int expected)
    {
        _ = Application.Current.Dispatcher.BeginInvoke(() => { _ = Vm.OpenBatchRenameAsync(); });
        OrbitFileManager.Views.Dialogs.BatchRenameDialog? dlg = null;
        await WaitFor(() => (dlg = Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.BatchRenameDialog>()
            .FirstOrDefault(w => w.IsLoaded && w.IsVisible)) is not null, 4000);
        if (dlg is null)
            return null;
        ((TextBox)dlg.FindName("PrefixBox")).Text = prefix;
        var summary = (TextBlock)dlg.FindName("PlanSummaryText");
        var apply = (Button)dlg.FindName("ApplyBtn");
        await WaitFor(() => apply.IsEnabled && summary.Text.StartsWith($"{expected} of"), 4000);
        return dlg;
    }

    static async Task BatchRenameBusyChecks(string ren, string scene)
    {
        const string Red = "#E5484D";
        var logger = VmField<OrbitFileManager.Services.Settings.StructuredLogger>("_logger");
        var entered = new ManualResetEventSlim();
        var gate = new ManualResetEventSlim();
        var failEntered = new ManualResetEventSlim();
        var failGate = new ManualResetEventSlim();
        bool collecting = true;
        var messages = CollectMessages(() => Volatile.Read(ref collecting));
        try
        {
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(600);
            var left = Vm.LeftPane.ActiveTab!;
            var right = Vm.RightPane.ActiveTab!;
            await left.NavigateAsync(ren);
            await right.NavigateAsync(scene);
            Vm.ActivePane = Vm.LeftPane;
            await Settle(500);
            List<FileEntryItem> Files() => left.DisplayedItems.Where(i => !i.IsDirectory).ToList();
            int OnDisk(string prefix) => Directory.GetFileSystemEntries(ren, prefix + "*").Length;
            static Button ApplyOf(Window d) => (Button)d.FindName("ApplyBtn");
            static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // What Esc and Cancel do. A dialog that has closed already (a regression) only gets Close().
            static void Esc(Window d) { try { d.DialogResult = false; } catch (InvalidOperationException) { d.Close(); } }

            // B1: Cancel while Apply still checks the names (nothing renamed yet) closes the dialog and renames nothing.
            int errors = DispatcherErrors;
            left.UpdateSelection(Files());
            var dlg = await OpenBatchRenameDialog("x_", 40);
            Check(dlg is not null, "B1 setup: Batch Rename opened with 40 files planned");
            if (dlg is null) return;
            var apply = ApplyOf(dlg);
            var rules = dlg.FindName("RulesPanel") as FrameworkElement;
            Click(apply);
            string applyText = $"{apply.Content}";
            bool rulesOff = rules is { IsEnabled: false };
            Esc(dlg);
            await Task.Delay(1500);
            await Settle(300);
            Check(applyText == "Checking…" && rulesOff,
                $"B1: Apply says it checks the names, with the rules off ('{applyText}', rules {(rules is null ? "missing" : rulesOff ? "off" : "on")})");
            Check(!dlg.IsVisible && OnDisk("x_") == 0 && DispatcherErrors == errors && !Vm.CanUndoBatchRename,
                $"B1: closed while checking: nothing renamed, no error ({OnDisk("x_")} renamed, {DispatcherErrors - errors} error(s), undo offered {Vm.CanUndoBatchRename})");
            if (OnDisk("x_") > 0)
            {
                // A regression renamed them: give the names back so the next checks start from the same fixture.
                foreach (string f in Directory.GetFiles(ren, "x_*")) File.Move(f, Path.Combine(ren, Path.GetFileName(f)[2..]));
                await WaitFor(() => Item(left, "a01.txt") is not null && !left.IsLoading, 5000);
                await Settle(300);
            }

            // B2: while the names change on disk (held after the first move), the dialog says so and refuses to close.
            int moves = 0;
            SetVmField("_batchRenameService", new BatchRenameService(logger, _ =>
            {
                if (Interlocked.Increment(ref moves) == 2)
                {
                    entered.Set();
                    gate.Wait(TimeSpan.FromSeconds(30));
                }
            }));
            left.UpdateSelection([Item(left, "a01.txt")!]);
            Vm.SetColorTag(Red);
            left.UpdateSelection([.. Files(), Item(left, "scene")!]);
            errors = DispatcherErrors;
            dlg = await OpenBatchRenameDialog("sc_", 41);
            Check(dlg is not null, "B2 setup: Batch Rename opened with 40 files and the folder another tab is inside");
            if (dlg is null) return;
            apply = ApplyOf(dlg);
            Click(apply);
            bool held = await Task.Run(() => entered.Wait(10000));
            var cancel = dlg.FindName("CancelBtn") as Button;
            rules = dlg.FindName("RulesPanel") as FrameworkElement;
            Check(held && cancel is { IsEnabled: false } && rules is { IsEnabled: false } && $"{apply.Content}" == "Renaming…",
                $"B2: while renaming, Apply says so and Cancel and the rules are off (held {held}, '{apply.Content}', cancel {(cancel is null ? "missing" : cancel.IsEnabled ? "on" : "off")}, rules {(rules is null ? "missing" : rules.IsEnabled ? "on" : "off")})");
            Esc(dlg);
            bool? resultAfterEsc = dlg.DialogResult;
            dlg.Close(); // the close box, Alt+F4
            await Settle(300);
            string summaryText = ((TextBlock)dlg.FindName("PlanSummaryText")).Text;
            Check(dlg.IsVisible && resultAfterEsc is null && dlg.DialogResult is null,
                $"B2: Esc and the close box are refused while renaming, and leave no result behind (visible {dlg.IsVisible}, result {resultAfterEsc?.ToString() ?? "none"}, '{summaryText}')");

            // B3: the held rename finishes after that Esc: the app learns what it renamed (tags, the tab inside, Undo).
            gate.Set();
            bool closedByItself = await WaitFor(() => !dlg.IsVisible, 10000);
            string sceneNew = Path.Combine(ren, "sc_scene");
            bool landed = await WaitFor(() => Item(left, "sc_a01.txt") is not null && PathsEq(right.CurrentPath, sceneNew) &&
                !right.IsLoading && !left.IsLoading && Vm.StatusMessage.StartsWith("Batch renamed"), 10000);
            await Settle(400);
            Check(closedByItself && landed && OnDisk("sc_") == 41,
                $"B3: the rename finished and the dialog closed by itself ({OnDisk("sc_")} of 41 renamed, right tab at {right.CurrentPath}, '{Vm.StatusMessage}')");
            Check(Item(left, "sc_a01.txt")?.ColorTagHex == Red, $"B3: the tag followed its file ({Item(left, "sc_a01.txt")?.ColorTagHex ?? "none"})");
            var undoButton = FindAll<Button>(Win).First(b => ReferenceEquals(b.Command, Vm.UndoLastBatchRenameCommand));
            Check(Vm.CanUndoBatchRename && undoButton.Visibility == Visibility.Visible,
                $"B3: Undo is offered (undo {Vm.CanUndoBatchRename}, button {undoButton.Visibility})");
            File.WriteAllText(Path.Combine(sceneNew, "new.txt"), "n");
            Check(await WaitFor(() => Item(right, "new.txt") is not null), "B3: the tab inside the renamed folder followed it and watches it");
            Check(DispatcherErrors == errors && messages.Count == 0,
                $"B3: no error ({DispatcherErrors - errors} dispatcher error(s), messages: {string.Join(", ", messages)})");
            await Vm.UndoLastBatchRenameAsync();
            bool undone = await WaitFor(() => Item(left, "a01.txt") is not null && PathsEq(right.CurrentPath, scene) && !right.IsLoading && !left.IsLoading, 10000);
            await Settle(400);
            Check(undone && OnDisk("sc_") == 0 && Item(left, "a01.txt")?.ColorTagHex == Red,
                $"B3: Undo gives the names and the tag back ({OnDisk("sc_")} left renamed, '{Vm.StatusMessage}')");

            // B4: Esc refused while renaming, then the rename fails and rolls back: the error shows in the dialog, and
            // Cancel closes it afterwards (WPF cleared the refused Esc's result).
            int failMoves = 0;
            SetVmField("_batchRenameService", new BatchRenameService(logger, _ =>
            {
                if (Interlocked.Increment(ref failMoves) == 2)
                {
                    failEntered.Set();
                    failGate.Wait(TimeSpan.FromSeconds(30));
                    throw new IOException("The harness made this move fail.");
                }
            }));
            left.UpdateSelection(Files());
            errors = DispatcherErrors;
            dlg = await OpenBatchRenameDialog("zz_", 40);
            Check(dlg is not null, "B4 setup: Batch Rename opened with 40 files planned");
            if (dlg is null) return;
            apply = ApplyOf(dlg);
            Click(apply);
            held = await Task.Run(() => failEntered.Wait(10000));
            Esc(dlg); // refused: renaming
            failGate.Set();
            var banner = (TextBlock)dlg.FindName("ErrorBannerText");
            bool failed = await WaitFor(() => banner.Text.Contains("The harness made this move fail") && $"{apply.Content}" == "Apply Batch Rename", 10000);
            await Settle(200);
            Check(held && failed && dlg.IsVisible && OnDisk("zz_") == 0 && OnDisk("a") == 40 && OnDisk(".orbit_ren_") == 0,
                $"B4: the failed rename shows its error in the dialog, which is still open, and every name is back (visible {dlg.IsVisible}, '{banner.Text}', {OnDisk("zz_")} renamed)");
            Esc(dlg); // allowed again
            bool cancelled = await WaitFor(() => !dlg.IsVisible, 3000);
            await Settle(300);
            Check(cancelled && !Vm.CanUndoBatchRename && !Vm.StatusMessage.StartsWith("Batch renamed") && DispatcherErrors == errors && messages.Count == 0,
                $"B4: Cancel then closes it and nothing counts as renamed (closed {cancelled}, undo {Vm.CanUndoBatchRename}, '{Vm.StatusMessage}', {DispatcherErrors - errors} error(s))");
        }
        finally
        {
            gate.Set();
            failGate.Set();
            Volatile.Write(ref collecting, false);
            await Task.Delay(150); // lets the message clicker's last round finish
        }
    }

    static async Task DuplicateFinderBusyChecks(string dups)
    {
        var data = new byte[64 * 1024];
        new Random(7).NextBytes(data);
        string d1 = Path.Combine(dups, "d1.bin"), d2 = Path.Combine(dups, "d2.bin"), d3 = Path.Combine(dups, "d3.bin");
        File.WriteAllBytes(Path.Combine(dups, "u.bin"), data.Select(b => (byte)(b ^ 0xFF)).ToArray());
        // Three copies; Keep Oldest keeps d1.
        void MakeCopies()
        {
            int age = 3;
            foreach (string d in new[] { d1, d2, d3 })
            {
                if (!File.Exists(d)) File.WriteAllBytes(d, data);
                File.SetLastWriteTime(d, DateTime.Now.AddHours(-age--));
            }
        }
        MakeCopies();
        bool AllThere() => File.Exists(d1) && File.Exists(d2) && File.Exists(d3);

        var entered = new ManualResetEventSlim();
        var gate = new ManualResetEventSlim();
        // The dialog gets the service when it opens. The Recycle Bin is played by a delete of the fixture's own files.
        SetVmField("_fileOperationService", new FileOperationService(
            VmField<OrbitFileManager.Services.Settings.StructuredLogger>("_logger"),
            hasNoRecycleBin: _ => false,
            shellRecycle: paths =>
            {
                entered.Set();
                gate.Wait(TimeSpan.FromSeconds(30));
                foreach (string p in paths.Where(p => p.StartsWith(dups, StringComparison.OrdinalIgnoreCase)))
                    File.Delete(p);
                return (0, false);
            }));
        OrbitFileManager.Views.Dialogs.DuplicateFinderDialog? dlg = null;
        System.ComponentModel.DependencyPropertyDescriptor? textProp = null;
        TextBlock? footer = null;
        var lateWrites = new List<string>();
        bool answering = true;
        EventHandler onFooter = (_, _) => { if (dlg is { IsVisible: false }) lock (lateWrites) lateWrites.Add(footer?.Text ?? ""); };
        try
        {
            if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            var tab = Vm.ActiveTab!;
            await tab.NavigateAsync(dups);
            tab.UpdateSelection([]);
            await Settle(400);
            static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Button KeepOldest() => FindAll<Button>(dlg!).First(b => Equals(b.Content, "Keep Oldest per Group"));
            Button recycle = null!, scan = null!;
            ListView list = null!;
            // Opens the Duplicate Finder on the fixture with the 2 newest copies checked. Called again before a step
            // when a regression closed the dialog, so each step checks its own rule.
            async Task<bool> OpenFinder(string step)
            {
                if (dlg is { IsVisible: true })
                    return true;
                MakeCopies();
                _ = Application.Current.Dispatcher.BeginInvoke(() => { _ = Vm.OpenDuplicateFinderAsync(); });
                await WaitFor(() => (dlg = Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.DuplicateFinderDialog>()
                    .FirstOrDefault(w => w.IsLoaded && w.IsVisible)) is not null, 5000);
                if (dlg is null)
                {
                    Check(false, $"{step} setup: Duplicate Finder opened");
                    return false;
                }
                footer = (TextBlock)dlg.FindName("StatusFooterText");
                recycle = (Button)dlg.FindName("RecycleSelectedButton");
                scan = (Button)dlg.FindName("StartScanButton");
                list = (ListView)dlg.FindName("DuplicatesListView");
                await WaitFor(() => footer.Text.StartsWith("Scanned"), 10000);
                Click(KeepOldest());
                await Settle(200);
                Check(recycle.IsEnabled && list.Items.Count == 3, $"{step} setup: one group of 3 copies, the 2 newest checked ('{footer.Text}', '{recycle.Content}')");
                return true;
            }
            // Answers each question with Cancel and keeps its text. From the background: should the check not wait
            // after all, the question opens inside the click, and nothing else could answer it.
            var questions = new List<string>();
            int Asked() { lock (questions) return questions.Count; }
            _ = Task.Run(async () =>
            {
                while (Volatile.Read(ref answering))
                {
                    await Task.Delay(50);
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        if (!Volatile.Read(ref answering)) return;
                        var c = Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.ConfirmActionDialog>().FirstOrDefault(w => w.IsLoaded && w.IsVisible);
                        if (c is null) return;
                        lock (questions) questions.Add((c.FindName("MessageBodyText") as TextBlock)?.Text ?? "");
                        c.DialogResult = false;
                    });
                }
            });
            if (!await OpenFinder("D1"))
                return;

            // D1: closing while the click checks for a Recycle Bin (the drive types are forgotten, so it waits) neither
            // crashes nor deletes; the question still comes and can be answered.
            int errors = DispatcherErrors;
            NetworkPaths.Reset();
            Click(recycle);
            dlg!.Close();
            bool asked = await WaitFor(() => Asked() == 1, 5000);
            await Settle(300);
            Check(asked && dlg!.IsVisible && AllThere() && DispatcherErrors == errors && recycle.IsEnabled,
                $"D1: closing during the Recycle Bin check is refused, no error, nothing deleted, Recycle on again (asked {asked}, visible {dlg.IsVisible}, {DispatcherErrors - errors} error(s), recycle {recycle.IsEnabled})");

            // D2: the 'EVERY copy checked' warning is about the ticks at the click, though Scan Folder is pressed during
            // the check (a click raised on it reaches it even though it is off).
            if (!await OpenFinder("D2"))
                return;
            foreach (var entry in list.Items.OfType<OrbitFileManager.Services.Productivity.DuplicateFileEntry>())
                entry.IsMarkedForRemoval = true;
            await Settle(200);
            int asksBefore = Asked();
            NetworkPaths.Reset();
            Click(recycle);
            Click(scan);
            asked = await WaitFor(() => Asked() == asksBefore + 1, 5000);
            string body;
            lock (questions) body = questions.Count > asksBefore ? questions[asksBefore] : "";
            await Settle(300);
            Check(asked && body.StartsWith("WARNING: At least one duplicate group has EVERY copy checked") && AllThere(),
                $"D2: the question warns that every copy is checked, and Cancel deletes nothing ('{body.Split('\n')[0]}')");
            var entries = list.Items.OfType<OrbitFileManager.Services.Productivity.DuplicateFileEntry>().ToList();
            Check(entries.Count == 3 && entries.All(e => e.IsMarkedForRemoval),
                $"D2: Scan Folder pressed during the check did not scan (the list and its ticks are as they were: {entries.Count(e => e.IsMarkedForRemoval)} of {entries.Count} checked)");

            // D3: during the delete (held in the Recycle Bin step) the dialog cannot close, scan or change ticks; when it
            // is done the main window refreshes, and nothing runs behind the closed dialog.
            Volatile.Write(ref answering, false);
            await Task.Delay(150);
            if (!await OpenFinder("D3"))
                return;
            Click(KeepOldest());
            await Settle(200);
            textProp = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
            textProp.AddValueChanged(footer, onFooter);
            errors = DispatcherErrors;
            StartAutoConfirm();
            Click(recycle);
            bool held = await Task.Run(() => entered.Wait(10000));
            _autoConfirm = false;
            var panel = dlg.FindName("ScanControlsPanel") as FrameworkElement;
            var close = dlg.FindName("CloseButton") as Button;
            var ticks = FindAll<CheckBox>(list);
            Check(held && !scan.IsEnabled && panel is { IsEnabled: false } && close is { IsEnabled: false } && !recycle.IsEnabled &&
                  $"{recycle.Content}" == "Moving to Recycle Bin…" && ticks.Count > 0 && ticks.All(t => !t.IsEnabled),
                $"D3: during the delete Scan Folder, the scan controls, Close, Recycle and the ticks are off (held {held}, scan {scan.IsEnabled}, panel {(panel is null ? "missing" : panel.IsEnabled ? "on" : "off")}, close {(close is null ? "missing" : close.IsEnabled ? "on" : "off")}, '{recycle.Content}', {ticks.Count(t => t.IsEnabled)} of {ticks.Count} ticks on)");
            // A tick event (from any path) during the delete must not switch Recycle back on for a second delete.
            if (ticks.Count > 0) ticks[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent));
            Check(!recycle.IsEnabled && $"{recycle.Content}" == "Moving to Recycle Bin…",
                $"D3: a tick event during the delete leaves Recycle off and saying what it does ('{recycle.Content}', {recycle.IsEnabled})");
            dlg!.Close();
            await Settle(300);
            Check(dlg.IsVisible, $"D3: the dialog cannot close during the delete ('{footer!.Text}')");
            gate.Set();
            bool done = await WaitFor(() => footer.Text == "Moved 2 duplicate files to the Recycle Bin.", 10000);
            Check(done && dlg.IsVisible && File.Exists(d1) && !File.Exists(d2) && !File.Exists(d3),
                $"D3: the delete finishes and says so in the open dialog ('{footer.Text}', visible {dlg.IsVisible})");

            // D4: after a delete whose rescan cannot run (the folder box holds a folder that is not there), the list does
            // not offer the deleted files again.
            MakeCopies();
            var folderBox = (TextBox)dlg.FindName("TargetFolderBox");
            folderBox.Text = dups;
            Click(scan);
            bool rescanned = await WaitFor(() => footer.Text.StartsWith("Scanned") && list.Items.Count == 3, 10000);
            Click(KeepOldest());
            await Settle(200);
            folderBox.Text = Path.Combine(dups, "not-there");
            StartAutoConfirm();
            Click(recycle);
            bool deleted = await WaitFor(() => footer.Text == "Moved 2 duplicate files to the Recycle Bin." && !File.Exists(d2) && !File.Exists(d3), 10000);
            _autoConfirm = false;
            await Settle(200);
            Check(rescanned && deleted && list.Items.Count == 0 && !recycle.IsEnabled,
                $"D4: deleted files that cannot be rescanned are not listed again (rescanned {rescanned}, deleted {deleted}, {list.Items.Count} listed, recycle {recycle.IsEnabled})");
            try { dlg.Close(); } catch (InvalidOperationException) { }
            bool gone = await WaitFor(() => !dlg.IsVisible, 3000);
            bool refreshed = await WaitFor(() => Vm.StatusMessage == "Refreshed tabs after duplicate cleanup.", 3000);
            await Task.Delay(1000);
            await Settle(200);
            Check(gone && refreshed, $"D3: closed afterwards, the main window refreshes from what was deleted ('{Vm.StatusMessage}')");
            List<string> late;
            lock (lateWrites) late = [.. lateWrites];
            Check(late.Count == 0, $"D3: nothing scans or writes behind the closed dialog ({string.Join(" | ", late)})");
            Check(DispatcherErrors == errors, $"D3: no error ({DispatcherErrors - errors})");
        }
        finally
        {
            Volatile.Write(ref answering, false);
            _autoConfirm = false;
            gate.Set();
            if (textProp is not null && footer is not null) textProp.RemoveValueChanged(footer, onFooter);
            if (dlg is { IsVisible: true })
            {
                try { dlg.Close(); } catch (InvalidOperationException) { }
            }
            await Settle(200);
        }
    }

    // ── 1.3.6: a key goes to the control that has it and acts on the active pane; a held key acts once; a second
    // Ctrl+Z while an undo runs is refused ──
    static BrowserPaneControl RightPaneCtl => (BrowserPaneControl)Win.FindName("RightPaneControl");

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] state);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] state);

    /// <summary>
    /// Sets the modifier keys this thread sees held. WPF reads Keyboard.Modifiers from the thread's key state table, so
    /// a chord can be raised without sending any input to the desktop.
    /// </summary>
    static void HoldModifiers(ModifierKeys mods)
    {
        var state = new byte[256];
        GetKeyboardState(state);
        void Set(bool down, params int[] keys) { foreach (int vk in keys) state[vk] = (byte)(down ? 0x80 : 0); }
        Set((mods & ModifierKeys.Control) != 0, 0x11, 0xA2, 0xA3);
        Set((mods & ModifierKeys.Shift) != 0, 0x10, 0xA0, 0xA1);
        Set((mods & ModifierKeys.Alt) != 0, 0x12, 0xA4, 0xA5);
        SetKeyboardState(state);
    }

    static readonly System.Reflection.MethodInfo SetRepeatMethod =
        typeof(KeyEventArgs).GetMethod("SetRepeat", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

    /// <summary>
    /// A key press on <paramref name="target"/> as real input delivers it: PreviewKeyDown, then KeyDown unless that was
    /// handled, with <paramref name="mods"/> held. <paramref name="repeat"/> makes it the auto-repeat of a held key.
    /// Returns whether PreviewKeyDown was handled (the window took the key; the focused control did not get it).
    /// </summary>
    static bool PressChord(UIElement target, Key key, ModifierKeys mods = ModifierKeys.None, bool repeat = false)
    {
        HoldModifiers(mods);
        try
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            if (repeat) SetRepeatMethod.Invoke(args, [true]);
            target.RaiseEvent(args);
            if (args.Handled)
                return true;
            args.RoutedEvent = Keyboard.KeyDownEvent;
            target.RaiseEvent(args);
            return false;
        }
        finally
        {
            HoldModifiers(ModifierKeys.None);
        }
    }

    /// <summary>
    /// A key going down (or up) through WPF's input manager to the element with keyboard focus, as real keyboard input
    /// arrives: PreviewKeyDown, KeyDown, then a dialog's default (IsDefault) button, which a raised event
    /// (<see cref="PressChord"/>) never reaches. WPF counts a key that goes down again before it went up as the
    /// auto-repeat of a held key. Returns whether PreviewKeyDown was handled.
    /// </summary>
    static bool SendKey(Key key, bool up = false)
    {
        var source = (Keyboard.FocusedElement is Visual focused ? PresentationSource.FromVisual(focused) : null) ?? PresentationSource.FromVisual(Win)!;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
        {
            RoutedEvent = up ? Keyboard.PreviewKeyUpEvent : Keyboard.PreviewKeyDownEvent
        };
        InputManager.Current.ProcessInput(args);
        return args.Handled;
    }

    /// <summary>
    /// The dialog of type <typeparamref name="T"/> once it is open, with keyboard focus in it (a dialog without a focused
    /// control takes the keys itself, as when Windows activates it), or null.
    /// </summary>
    static async Task<T?> OpenedDialog<T>() where T : Window
    {
        T? dialog = null;
        await WaitFor(() => (dialog = Application.Current.Windows.OfType<T>().FirstOrDefault(w => w.IsLoaded && w.IsVisible)) is not null, 4000);
        if (dialog is null)
            return null;
        await Settle(200);
        bool FocusInDialog() => Keyboard.FocusedElement is DependencyObject focused && ReferenceEquals(Window.GetWindow(focused), dialog);
        if (!FocusInDialog())
        {
            dialog.Activate();
            Keyboard.Focus(dialog);
        }
        if (!FocusInDialog())
        {
            // Keys sent now would reach the main window instead.
            Log($"'{dialog.Title}' did not take keyboard focus ({Keyboard.FocusedElement?.GetType().Name ?? "none"}); closed without an answer");
            try { dialog.DialogResult = false; } catch (InvalidOperationException) { dialog.Close(); }
            return null;
        }
        return dialog;
    }

    /// <summary>Closes the dialogs <paramref name="close"/> picks as soon as they open (Cancel) and remembers their titles.</summary>
    static List<string> CancelDialogs(Func<bool> keepGoing, Func<Window, bool> close)
    {
        var seen = new List<string>();
        _ = Task.Run(async () =>
        {
            while (keepGoing())
            {
                await Task.Delay(50);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    foreach (var w in Application.Current.Windows.OfType<Window>().Where(w => w != Win && w.IsLoaded && w.IsVisible && close(w)).ToList())
                    {
                        lock (seen) seen.Add(w.Title);
                        try { w.DialogResult = false; } catch (InvalidOperationException) { w.Close(); }
                    }
                });
            }
        });
        return seen;
    }

    static async Task KeyScopeTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit_keys_" + DateTime.Now.Ticks);
        string a = Path.Combine(root, "a"), inner = Path.Combine(a, "inner");
        string leftDir = Path.Combine(root, "left"), rightDir = Path.Combine(root, "right");
        string l = Path.Combine(leftDir, "L"), r = Path.Combine(rightDir, "R");
        string pasteDir = Path.Combine(root, "paste"), undoDir = Path.Combine(root, "undo"), holdDir = Path.Combine(root, "hold");
        foreach (string d in new[] { inner, l, r, pasteDir, undoDir, holdDir }) Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(a, "file.txt"), "f");
        File.WriteAllText(Path.Combine(pasteDir, "one.txt"), "1");
        string two = Path.Combine(holdDir, "two.txt");
        File.WriteAllText(two, "2");
        string clipFile = Path.Combine(root, "clip.txt");
        File.WriteAllText(clipFile, "c");
        const int UndoCount = 300;
        for (int i = 0; i < UndoCount; i++) File.WriteAllText(Path.Combine(undoDir, $"f{i:D3}.txt"), "u");

        var settings = VmField<OrbitFileManager.Services.Settings.SettingsService>("_settingsService");
        bool confirmBefore = settings.Current.ConfirmRecycleBinDelete;
        var queue = Vm.OperationQueue;
        var originalResolver = queue.ConflictResolver;
        int resolverCalls = 0;
        bool collecting = true, closeRenameDialog = false, keepQuestions = false;
        var dialogs = CancelDialogs(() => Volatile.Read(ref collecting),
            w => !Volatile.Read(ref keepQuestions) &&
                 (w is not OrbitFileManager.Views.Dialogs.BatchRenameDialog || Volatile.Read(ref closeRenameDialog)));
        int Dialogs() { lock (dialogs) return dialogs.Count; }
        int errorsBefore = DispatcherErrors;
        ContextMenu? openMenu = null;

        static void SetClipboardFiles(params string[] paths)
        {
            var list = new System.Collections.Specialized.StringCollection();
            list.AddRange(paths);
            Clipboard.SetFileDropList(list);
        }
        static string ClipboardText() { try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; } catch { return "(busy)"; } }
        static Button ToolbarButton(ICommand command) => FindAll<Button>(Win).First(b => ReferenceEquals(b.Command, command));
        static ListViewItem? Row(ListView lv, BrowserTabViewModel t, string name)
        {
            lv.UpdateLayout();
            return Item(t, name) is { } item ? lv.ItemContainerGenerator.ContainerFromItem(item) as ListViewItem : null;
        }
        static async Task Open(BrowserTabViewModel t, string path)
        {
            await t.NavigateAsync(path);
            for (int i = 0; i < 200 && t.IsLoading; i++) await Task.Delay(20);
            await Settle(300);
        }
        // Selects one item and puts keyboard focus on its row; the settle clears the navigation-key note of an earlier press.
        static async Task<ListViewItem> SelectAndFocus(ListView lv, BrowserTabViewModel t, string name)
        {
            t.UpdateSelection([Item(t, name)!]);
            await Settle(200);
            var row = Row(lv, t, name)!;
            row.Focus();
            await Settle(150);
            return row;
        }

        try
        {
            if (Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            if (!Vm.ShowSidebar) Vm.ShowSidebar = true;
            if (Vm.MiniTreeMode) Vm.MiniTreeMode = false;
            settings.Current.ConfirmRecycleBinDelete = true; // a Delete that reaches the list asks first (and is cancelled)
            Win.Activate();
            await Settle(300);
            var tab = Vm.ActiveTab!;
            tab.ViewMode = BrowserViewMode.Details;
            var details = (ListView)LeftPane.FindName("DetailsListView");
            Check(SetRepeatMethod is not null && Win.IsActive, $"setup: the window is active ({Win.IsActive}) and key repeats can be raised");

            // K1. A toolbar button reached with Tab takes Enter: Back goes back, the selected folder is not opened.
            await Open(tab, root);
            await Open(tab, a);
            var innerRow = await SelectAndFocus(details, tab, "inner");
            var back = ToolbarButton(Vm.NavigateBackCommand);
            PressChord(innerRow, Key.Tab); // raised, so WPF moves nothing: the window only notes a navigation key
            back.Focus();                  // where a real Tab would have put focus
            bool handled = PressChord(back, Key.Enter);
            await WaitTabLoaded();
            Check(!handled && PathsEq(tab.CurrentPath, root) && tab.CanGoForward,
                $"K1: Enter on the Back button reached with Tab goes back ({tab.CurrentPath}; the window took the key: {handled})");

            // K2. A button that only kept focus after a click does not take Enter: it still opens the list's selection.
            await Open(tab, a);
            await SelectAndFocus(details, tab, "inner");
            back = ToolbarButton(Vm.NavigateBackCommand);
            back.Focus(); // what a click on it leaves behind
            PressChord(back, Key.Enter);
            await WaitTabLoaded();
            Check(PathsEq(tab.CurrentPath, inner), $"K2: Enter after a click on Back opens the selected folder ({tab.CurrentPath})");
            await Open(tab, a);
            await SelectAndFocus(details, tab, "inner");
            SetClipboardFiles(clipFile);
            int jobs = queue.Jobs.Count;
            var paste = ToolbarButton(Vm.PasteCommand);
            paste.Focus();
            PressChord(paste, Key.Enter);
            await WaitTabLoaded();
            await Settle(300);
            Check(queue.Jobs.Count == jobs && PathsEq(tab.CurrentPath, inner) && !File.Exists(Path.Combine(a, "clip.txt")),
                $"K2: Enter after a click on Paste opens the selection and does not paste again (jobs {jobs} -> {queue.Jobs.Count}, at {tab.CurrentPath})");

            // K3. Enter in the file list's menu runs the menu item, not the list's Open.
            await Open(tab, a);
            await SelectAndFocus(details, tab, "inner");
            var menu = details.ContextMenu!;
            menu.PlacementTarget = details;
            menu.IsOpen = true;
            openMenu = menu;
            await Settle(300);
            var copyPath = menu.Items.OfType<MenuItem>().First(m => Equals(m.Header, "Copy Full Path"));
            try { Clipboard.SetText("before K3"); } catch { }
            copyPath.Focus();
            bool windowSawMenuKey = false;
            KeyEventHandler sawKey = (_, _) => windowSawMenuKey = true;
            Win.AddHandler(Keyboard.PreviewKeyDownEvent, sawKey, true);
            PressChord(copyPath, Key.Enter);
            Win.RemoveHandler(Keyboard.PreviewKeyDownEvent, sawKey);
            Log($"K3: the main window's PreviewKeyDown {(windowSawMenuKey ? "sees" : "does not see")} keys in the file list's menu");
            await Settle(500);
            string clip = ClipboardText();
            Check(PathsEq(clip.Trim(), inner) && PathsEq(tab.CurrentPath, a) && !menu.IsOpen,
                $"K3: Enter in the file menu runs 'Copy Full Path' (clipboard '{clip}', tab at {tab.CurrentPath}, menu open {menu.IsOpen})");
            menu.IsOpen = false;
            openMenu = null;

            // K4. Delete, Shift+Delete, F2, Ctrl+C and Ctrl+X in the folder tree do nothing to the list's selected file.
            var tree = SidebarTree();
            string driveRoot = Path.GetPathRoot(Environment.SystemDirectory)!;
            var driveNode = Vm.FolderTreeRoots.First(n => PathsEq(n.FullPath, driveRoot));
            await Open(tab, a);
            await SelectAndFocus(details, tab, "file.txt");
            var driveRow = await TreeContainer(tree, driveNode);
            Check(driveRow is not null, $"setup: the row of {driveRoot} is in the folder tree");
            if (driveRow is null) return;
            driveRow.Focus();
            await Settle(200);
            try { Clipboard.SetText("before K4"); } catch { }
            int dialogsBefore = Dialogs();
            PressChord(driveRow, Key.Delete);
            PressChord(driveRow, Key.Delete, ModifierKeys.Shift);
            PressChord(driveRow, Key.F2);
            PressChord(driveRow, Key.C, ModifierKeys.Control);
            PressChord(driveRow, Key.X, ModifierKeys.Control);
            await Settle(800);
            clip = ClipboardText();
            Check(Dialogs() == dialogsBefore && File.Exists(Path.Combine(a, "file.txt")) && clip == "before K4" && PathsEq(tab.CurrentPath, a),
                $"K4: Delete, Shift+Delete, F2, Ctrl+C, Ctrl+X in the tree leave the list's file alone (dialogs {Dialogs() - dialogsBefore}, clipboard '{clip}')");

            // K9. Ctrl+V in the tree on a folder the tab does not show pastes nothing and says why.
            SetClipboardFiles(clipFile);
            jobs = queue.Jobs.Count;
            driveRow.Focus();
            PressChord(driveRow, Key.V, ModifierKeys.Control);
            await Settle(600);
            Check(queue.Jobs.Count == jobs && !File.Exists(Path.Combine(a, "clip.txt")) && Vm.StatusMessage.StartsWith("Nothing pasted", StringComparison.Ordinal),
                $"K9: Ctrl+V in the tree on another folder than the tab's pastes nothing (jobs {jobs} -> {queue.Jobs.Count}, '{Vm.StatusMessage}')");

            // K9b. The "Loading..." row a folder shows while its subfolders are read is no folder (Enter on it opens
            // nothing): Ctrl+V on it says to open a folder first, not to press Enter on it. The row is put in by hand, as
            // a folder on a slow share shows it.
            bool driveWasExpanded = driveNode.IsExpanded;
            driveNode.IsExpanded = true;
            await WaitFor(() => driveNode.ChildrenLoaded, 6000);
            var loadingNode = (FolderTreeNodeViewModel)Activator.CreateInstance(typeof(FolderTreeNodeViewModel), nonPublic: true)!;
            driveNode.Children.Insert(0, loadingNode);
            var loadingRow = await TreeContainer(tree, loadingNode);
            Check(loadingRow is not null && string.IsNullOrEmpty(loadingNode.FullPath), $"setup: the row '{loadingNode.Name}' is in the folder tree under {driveRoot}");
            if (loadingRow is not null)
            {
                loadingRow.Focus();
                await Settle(200);
                jobs = queue.Jobs.Count;
                Vm.StatusMessage = "before K9b";
                PressChord(loadingRow, Key.V, ModifierKeys.Control);
                await Settle(500);
                string loadingPasteMessage = Vm.StatusMessage;
                Check(queue.Jobs.Count == jobs && loadingPasteMessage == "Nothing pasted. Open a folder first, then paste.",
                    $"K9: Ctrl+V on the tree's '{loadingNode.Name}' row pastes nothing and says to open a folder first (jobs {jobs} -> {queue.Jobs.Count}, '{loadingPasteMessage}')");
            }
            driveNode.Children.Remove(loadingNode);
            driveNode.IsExpanded = driveWasExpanded;
            await Settle(300);

            // K5. Enter on a tree row opens that folder, not the list's selection.
            await SelectAndFocus(details, tab, "inner");
            driveRow = (await TreeContainer(tree, driveNode))!;
            driveRow.Focus();
            await Settle(200);
            PressChord(driveRow, Key.Enter);
            await WaitTabLoaded();
            Check(PathsEq(tab.CurrentPath, driveRoot), $"K5: Enter on the tree row of {driveRoot} opens it ({tab.CurrentPath})");

            // K10. A keyboard user's trip through a menu: Tab to Tools, Enter opens its menu, Escape closes it, and Enter on
            // Tools still belongs to the button (it opens the menu again instead of the list's selection).
            await Open(tab, a);
            innerRow = await SelectAndFocus(details, tab, "inner");
            var tools = (Button)Win.FindName("ToolsMenuButton");
            var toolsMenu = tools.ContextMenu!;
            PressChord(innerRow, Key.Tab);
            tools.Focus();
            PressChord(tools, Key.Enter);
            await Settle(300);
            Check(toolsMenu.IsOpen && PathsEq(tab.CurrentPath, a),
                $"K10: Enter on Tools reached with Tab opens its menu (open {toolsMenu.IsOpen}, tab at {tab.CurrentPath})");
            bool menuTookFocus = toolsMenu.IsOpen && toolsMenu.IsKeyboardFocusWithin;
            toolsMenu.IsOpen = false; // what Escape does
            await Settle(300);
            if (!menuTookFocus || !tools.IsKeyboardFocused)
            {
                Log($"SKIP K10: the Tools menu did not take keyboard focus and give it back (took {menuTookFocus}, back on Tools {tools.IsKeyboardFocused})");
            }
            else
            {
                PressChord(tools, Key.Enter);
                await Settle(300);
                Check(toolsMenu.IsOpen && PathsEq(tab.CurrentPath, a),
                    $"K10: after the menu closed, Enter on Tools opens it again (open {toolsMenu.IsOpen}, tab at {tab.CurrentPath})");
                toolsMenu.IsOpen = false;
                await Settle(200);
            }

            // K7. Holding Ctrl+V pastes once (the auto-repeats are swallowed).
            await Open(tab, pasteDir);
            var oneRow = await SelectAndFocus(details, tab, "one.txt");
            await Vm.CopySelectedAsync();
            queue.ConflictResolver = _ =>
            {
                Interlocked.Increment(ref resolverCalls);
                return Task.FromResult(new ConflictDecision(ConflictResolution.Skip, ApplyToAll: true));
            };
            jobs = queue.Jobs.Count;
            PressChord(oneRow, Key.V, ModifierKeys.Control);
            PressChord(oneRow, Key.V, ModifierKeys.Control, repeat: true);
            PressChord(oneRow, Key.V, ModifierKeys.Control, repeat: true);
            await WaitFor(() => queue.Jobs.Count > jobs && queue.Jobs.Skip(jobs).All(j => !j.IsActive), 6000);
            await Settle(800);
            var made = Directory.GetFiles(pasteDir).Select(Path.GetFileName).ToList();
            Check(queue.Jobs.Count == jobs + 1 && made.Count == 2 && resolverCalls == 0,
                $"K7: holding Ctrl+V pastes once ({queue.Jobs.Count - jobs} job(s), files: {string.Join(", ", made)}, conflicts asked {resolverCalls})");
            queue.ConflictResolver = originalResolver;

            // K8. A second Ctrl+Z while the undo runs is refused, and so is Batch Rename; the undo runs once, without errors.
            await Open(tab, undoDir);
            tab.UpdateSelection(tab.DisplayedItems.ToList());
            await Settle(200);
            _ = Application.Current.Dispatcher.BeginInvoke(() => { _ = Vm.OpenBatchRenameAsync(); });
            OrbitFileManager.Views.Dialogs.BatchRenameDialog? dlg = null;
            await WaitFor(() => (dlg = Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.BatchRenameDialog>().FirstOrDefault(w => w.IsLoaded)) is not null, 4000);
            Check(dlg is not null, "setup: batch rename dialog opened");
            if (dlg is null) return;
            await Settle(300);
            ((TextBox)dlg.FindName("PrefixBox")).Text = "u_";
            await Settle(400);
            ((Button)dlg.FindName("ApplyBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool renamed = await WaitFor(() => Item(tab, "u_f000.txt") is not null && Vm.CanUndoBatchRename && !tab.IsLoading, 20000);
            await Settle(300);
            Check(renamed, $"setup: {UndoCount} files batch renamed ('{Vm.StatusMessage}')");
            Volatile.Write(ref closeRenameDialog, true);

            var uRow = await SelectAndFocus(details, tab, "u_f000.txt");
            int dialogsBeforeUndo = Dialogs();
            PressChord(uRow, Key.Z, ModifierKeys.Control);
            bool undoRunning = Vm.UndoLastBatchRenameCommand.IsRunning;
            PressChord(uRow, Key.Z, ModifierKeys.Control);
            string secondStatus = Vm.StatusMessage;
            Vm.StatusMessage = string.Empty;
            Task batchDuringUndo = Vm.OpenBatchRenameAsync(); // a dialog it opened would be cancelled and counted
            string batchStatus = Vm.StatusMessage;
            Check(undoRunning && secondStatus == MainViewModel.UndoStillRunningMessage,
                $"K8: a second Ctrl+Z while the undo runs is refused (running {undoRunning}, '{secondStatus}')");
            Check(batchDuringUndo.IsCompleted && batchStatus == MainViewModel.UndoStillRunningMessage && Dialogs() == dialogsBeforeUndo,
                $"K8: Batch Rename while the undo runs is refused ('{batchStatus}', dialogs {Dialogs() - dialogsBeforeUndo})");
            bool undone = await WaitFor(() => !Vm.UndoLastBatchRenameCommand.IsRunning && Item(tab, "f000.txt") is not null && !tab.IsLoading, 20000);
            await Settle(400);
            var names = Directory.GetFiles(undoDir).Select(Path.GetFileName).ToList();
            int restored = names.Count(n => n!.StartsWith('f'));
            Check(undone && Dialogs() == dialogsBeforeUndo && restored == UndoCount && names.Count == UndoCount &&
                  Vm.StatusMessage.StartsWith("Undid batch rename", StringComparison.Ordinal),
                $"K8: the undo ran once and gave every name back, no error ({restored} of {UndoCount}, dialogs {Dialogs() - dialogsBeforeUndo}, '{Vm.StatusMessage}')");
            uRow = await SelectAndFocus(details, tab, "f000.txt");
            handled = PressChord(uRow, Key.Z, ModifierKeys.Control);
            Check(handled && Vm.StatusMessage == "Nothing to undo." && Dialogs() == dialogsBeforeUndo,
                $"K8: Ctrl+Z with nothing to undo says so ('{Vm.StatusMessage}')");

            // K13. Ctrl+M runs the Batch Rename command, as the toolbar button and the menus do. After Apply the batch rename
            // reloads its folder, and until then the list shows the old names: a second Ctrl+M opened the dialog on them,
            // and its Apply failed ('Could not find file'). The button and menu items now stay off until that reload is
            // done, and Ctrl+M is refused with a reason. The second press goes in as soon as the dialog has closed.
            var shortcuts = VmField<OrbitFileManager.Services.Settings.ShortcutService>("_shortcutService");
            (ModifierKeys Mods, Key Key) Shortcut(OrbitFileManager.Services.Settings.OrbitShortcutAction action)
            {
                var binding = shortcuts.GetAllBindings().First(entry => entry.Action == action);
                return (binding.Modifiers, binding.Key);
            }
            static List<OrbitFileManager.Views.Dialogs.BatchRenameDialog> RenameDialogs() =>
                Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.BatchRenameDialog>().Where(w => w.IsLoaded && w.IsVisible).ToList();
            Volatile.Write(ref closeRenameDialog, false); // answered here
            var (mMods, mKey) = Shortcut(OrbitFileManager.Services.Settings.OrbitShortcutAction.BatchRename);
            var mRow = await SelectAndFocus(details, tab, "f000.txt");
            tab.UpdateSelection(tab.DisplayedItems.ToList());
            await Settle(200);
            int dialogsBeforeM = Dialogs();
            bool firstMReturned = false, secondMPressed = false, secondMReturned = false, runningAtSecondM = false, offAtSecondM = false;
            string secondMStatus = "";
            _ = Application.Current.Dispatcher.BeginInvoke(() =>
            {
                PressChord(mRow, mKey, mMods); // returns once the dialog has closed and the reload has started
                firstMReturned = true;
            });
            var mDlg = await WaitFor(() => RenameDialogs().Count > 0, 4000) ? RenameDialogs()[0] : null;
            Check(mDlg is not null, $"setup: {OrbitFileManager.Services.Settings.ShortcutService.FormatGesture(mMods, mKey)} opened Batch Rename");
            if (mDlg is null) return;
            ((TextBox)mDlg.FindName("PrefixBox")).Text = "m_";
            var mApply = (Button)mDlg.FindName("ApplyBtn");
            var mSummary = (TextBlock)mDlg.FindName("PlanSummaryText");
            Check(await WaitFor(() => mApply.IsEnabled && mSummary.Text.StartsWith($"{UndoCount} of", StringComparison.Ordinal), 4000),
                $"setup: Batch Rename plans {UndoCount} files ('{mSummary.Text}')");
            List<OrbitFileManager.Views.Dialogs.BatchRenameDialog> MoreRenameDialogs() => RenameDialogs().Where(w => !ReferenceEquals(w, mDlg)).ToList();
            void SecondM()
            {
                if (!firstMReturned)
                {
                    // The dialog's modal loop is still unwinding inside the first press: go again behind it.
                    _ = Application.Current.Dispatcher.BeginInvoke(SecondM);
                    return;
                }
                runningAtSecondM = Vm.OpenBatchRenameCommand.IsRunning;
                offAtSecondM = !Vm.OpenBatchRenameCommand.CanExecute(null);
                Vm.StatusMessage = string.Empty;
                secondMPressed = true;
                PressChord(mRow, mKey, mMods); // a dialog this opens holds the call until it closes
                secondMStatus = Vm.StatusMessage;
                secondMReturned = true;
            }
            mDlg.Closed += (_, _) => Application.Current.Dispatcher.BeginInvoke(SecondM);
            mApply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => secondMReturned || (secondMPressed && MoreRenameDialogs().Count > 0), 30000);
            int secondMDialogs = MoreRenameDialogs().Count;
            foreach (var extra in Enumerable.Reverse(MoreRenameDialogs()))
            {
                try { extra.DialogResult = false; } catch (InvalidOperationException) { extra.Close(); }
            }
            bool mDone = await WaitFor(() => firstMReturned && secondMReturned && !Vm.OpenBatchRenameCommand.IsRunning &&
                                             Item(tab, "m_f000.txt") is not null && !tab.IsLoading, 20000);
            await Settle(300);
            int mRenamed = Directory.GetFiles(undoDir).Count(f => Path.GetFileName(f).StartsWith("m_f", StringComparison.Ordinal));
            Check(runningAtSecondM && offAtSecondM,
                $"K13: a batch rename started with Ctrl+M keeps the Batch Rename button and menu items off until its folder has reloaded (running {runningAtSecondM}, off {offAtSecondM})");
            Check(secondMPressed && secondMDialogs == 0 && secondMStatus == "The last batch rename is still finishing.",
                $"K13: a second Ctrl+M during that reload is refused and says why (dialogs opened {secondMDialogs}, '{secondMStatus}')");
            Check(mDone && mRenamed == UndoCount && Dialogs() == dialogsBeforeM && Vm.StatusMessage.StartsWith("Batch renamed", StringComparison.Ordinal),
                $"K13: the batch rename itself finished: every file renamed once, no error ({mRenamed} of {UndoCount}, dialogs {Dialogs() - dialogsBeforeM}, '{Vm.StatusMessage}')");
            Volatile.Write(ref closeRenameDialog, true);

            // K14. The tool shortcuts run their commands too: while a tool runs (checking the folder, its window, what
            // follows) its menu items are off and its shortcut is refused with a reason. A real second press lands while
            // the folder is checked (seconds on an offline share); here it is raised while the tool's window is open, when
            // its command surely runs. Each press used to open one more window.
            Volatile.Write(ref keepQuestions, true); // the tools' windows stay open until this check closes them
            var toolRow = await SelectAndFocus(details, tab, "m_f000.txt"); // the checksum tool needs a selected file
            async Task ToolShortcutRunsOnce<TDialog>(OrbitFileManager.Services.Settings.OrbitShortcutAction action,
                CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command, string refusal) where TDialog : Window
            {
                var (mods, key) = Shortcut(action);
                static List<TDialog> ToolWindows() => Application.Current.Windows.OfType<TDialog>().Where(w => w.IsLoaded && w.IsVisible).ToList();
                bool firstReturned = false, secondReturned = false;
                string status = "";
                _ = Application.Current.Dispatcher.BeginInvoke(() => { PressChord(toolRow, key, mods); firstReturned = true; });
                bool opened = await WaitFor(() => ToolWindows().Count > 0, 8000);
                bool running = command.IsRunning && !command.CanExecute(null);
                if (opened)
                {
                    Vm.StatusMessage = string.Empty;
                    _ = Application.Current.Dispatcher.BeginInvoke(() => { PressChord(toolRow, key, mods); status = Vm.StatusMessage; secondReturned = true; });
                    await WaitFor(() => ToolWindows().Count > 1, 2000); // a second window comes after its own folder check
                }
                int windows = ToolWindows().Count;
                foreach (var w in Enumerable.Reverse(ToolWindows()))
                {
                    try { w.DialogResult = false; } catch (InvalidOperationException) { w.Close(); }
                }
                bool ended = await WaitFor(() => firstReturned && (secondReturned || !opened) && !command.IsRunning && ToolWindows().Count == 0, 8000);
                Check(opened && running && windows == 1 && status == refusal && ended,
                    $"K14: {OrbitFileManager.Services.Settings.ShortcutService.FormatGesture(mods, key)} ({action}) runs once: its menu items are off while it runs ({running}), a second press opens no second window ({windows}) and says why ('{status}'), all closed {ended}");
            }
            await ToolShortcutRunsOnce<OrbitFileManager.Views.Dialogs.AdvancedSearchDialog>(
                OrbitFileManager.Services.Settings.OrbitShortcutAction.AdvancedSearch, Vm.OpenAdvancedSearchCommand, "Advanced Search is still opening.");
            await ToolShortcutRunsOnce<OrbitFileManager.Views.Dialogs.DuplicateFinderDialog>(
                OrbitFileManager.Services.Settings.OrbitShortcutAction.DuplicateFinder, Vm.OpenDuplicateFinderCommand, "The Duplicate File Finder is still running.");
            await ToolShortcutRunsOnce<OrbitFileManager.Views.Dialogs.FolderSizeDialog>(
                OrbitFileManager.Services.Settings.OrbitShortcutAction.FolderSizeAnalyzer, Vm.OpenFolderSizeAnalyzerCommand, "The Folder Size Analyzer is still running.");
            await ToolShortcutRunsOnce<OrbitFileManager.Views.Dialogs.ChecksumDialog>(
                OrbitFileManager.Services.Settings.OrbitShortcutAction.CalculateChecksums, Vm.OpenChecksumToolCommand, "The checksum calculator is still running.");
            Volatile.Write(ref keepQuestions, false);
            Win.Activate();
            await Settle(300);

            // K11. Enter held on a toolbar button reached with Tab clicks it once: a button clicks on every Enter it gets,
            // so Paste pasted on every repeat, and the repeats went on into the question Delete asks and answered it.
            await Open(tab, holdDir);
            var twoRow = await SelectAndFocus(details, tab, "two.txt");
            await Vm.CopySelectedAsync();
            int heldConflicts = 0;
            queue.ConflictResolver = _ =>
            {
                Interlocked.Increment(ref heldConflicts);
                return Task.FromResult(new ConflictDecision(ConflictResolution.Skip, ApplyToAll: true));
            };
            jobs = queue.Jobs.Count;
            paste = ToolbarButton(Vm.PasteCommand);
            PressChord(twoRow, Key.Tab);
            paste.Focus();
            bool pasteTook = !PressChord(paste, Key.Enter);
            bool heldTaken1 = PressChord(paste, Key.Enter, repeat: true);
            bool heldTaken2 = PressChord(paste, Key.Enter, repeat: true);
            await WaitFor(() => queue.Jobs.Count > jobs && queue.Jobs.Skip(jobs).All(j => !j.IsActive), 6000);
            await Settle(800);
            made = Directory.GetFiles(holdDir).Select(Path.GetFileName).ToList();
            Check(pasteTook && heldTaken1 && heldTaken2 && queue.Jobs.Count == jobs + 1 && made.Count == 2 && heldConflicts == 0,
                $"K11: Enter held on toolbar Paste reached with Tab pastes once (the button took the first press {pasteTook}, the window the repeats {heldTaken1}/{heldTaken2}; {queue.Jobs.Count - jobs} job(s), files: {string.Join(", ", made)})");
            queue.ConflictResolver = originalResolver;

            Volatile.Write(ref keepQuestions, true);
            twoRow = await SelectAndFocus(details, tab, "two.txt");
            var deleteButton = ToolbarButton(Vm.DeleteToRecycleBinCommand);
            PressChord(twoRow, Key.Tab);
            deleteButton.Focus();
            SendKey(Key.Enter, up: true); // no key held yet
            // Enter goes down on the button. The click asks first in a modal dialog, which would hold this script inside
            // the call; Enter stays down (held) from here on.
            _ = Application.Current.Dispatcher.BeginInvoke(() => SendKey(Key.Enter));
            var question = await OpenedDialog<OrbitFileManager.Views.Dialogs.ConfirmActionDialog>();
            Check(question is not null, "setup: Enter on toolbar Delete reached with Tab asks first");
            if (question is not null)
            {
                bool repeatTaken1 = SendKey(Key.Enter); // the auto-repeats of the held Enter land in the question
                bool repeatTaken2 = SendKey(Key.Enter);
                await Settle(400);
                bool stillAsking = question.IsVisible;
                Check(stillAsking && repeatTaken1 && repeatTaken2 && File.Exists(two),
                    $"K11: the repeats of that Enter do not answer the question Delete asks (open {stillAsking}, repeats taken {repeatTaken1}/{repeatTaken2}, file kept {File.Exists(two)})");
                if (stillAsking) question.DialogResult = false; // Enter is still held
                await Settle(400);
            }

            // The same for the questions the app asks through its dialog service; a new press of Enter answers each.
            var dialogService = VmField<OrbitFileManager.Services.IUserDialogService>("_dialogService");
            async Task HeldEnterLeavesOpen<TDialog>(string name, Func<Task<object?>> ask, object? defaultAnswer) where TDialog : Window
            {
                object? answer = null;
                bool answered = false;
                _ = Application.Current.Dispatcher.BeginInvoke(async () => { answer = await ask(); answered = true; });
                var asking = await OpenedDialog<TDialog>();
                if (asking is null)
                {
                    Check(false, $"setup: the {name} opened");
                    return;
                }
                bool repeatTaken = SendKey(Key.Enter); // Enter, held since before the dialog opened, repeats into it
                await Settle(300);
                bool open = asking.IsVisible && !answered;
                SendKey(Key.Enter, up: true);
                if (open)
                    SendKey(Key.Enter); // a new press, held on into the next question
                bool closed = await WaitFor(() => answered, 3000);
                Check(open && repeatTaken && closed && Equals(answer, defaultAnswer),
                    $"K11: a held Enter leaves the {name} open ({open}, repeat taken {repeatTaken}); a new press presses its default button ({closed}, '{answer}')");
                if (!closed)
                {
                    try { asking.DialogResult = false; } catch (InvalidOperationException) { asking.Close(); }
                    await WaitFor(() => answered, 3000);
                }
            }
            await HeldEnterLeavesOpen<OrbitFileManager.Views.Dialogs.ConfirmActionDialog>("question",
                () => Task.FromResult<object?>(dialogService.ConfirmAction("K11", "A held Enter must not answer this.", "Confirm")), true);
            await HeldEnterLeavesOpen<OrbitFileManager.Views.Dialogs.TextPromptDialog>("name prompt",
                () => Task.FromResult<object?>(dialogService.PromptTextInput("K11", "Name", "held")), "held");
            await HeldEnterLeavesOpen<OrbitFileManager.Views.Dialogs.ConflictResolutionDialog>("name clash prompt",
                async () => (await dialogService.ResolveConflictAsync(new FileConflictContext(clipFile, two, false, 1, DateTime.Now, 1, DateTime.Now))).Resolution,
                ConflictResolution.KeepBoth);
            SendKey(Key.Enter, up: true);
            Volatile.Write(ref keepQuestions, false);

            // K12. Enter on a tree row whose folder is still being opened does not open it again. Arrow keys open a row at
            // once and the user then presses Enter: that started a slow share's listing over, and a locked tab got a
            // second new tab. Read from the window: the open the tree started last.
            var treeOpenField = typeof(MainWindow).GetField("_treeOpen", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            Task TreeOpen() => (Task)((System.Runtime.CompilerServices.ITuple)treeOpenField.GetValue(Win)!)[2]!; // (tab, path, open, ...)
            var markTreeSelectionByUser = typeof(MainWindow).GetMethod("MarkTreeSelectionByUser", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            void ArrowOnto(TreeViewItem row)
            {
                row.IsSelected = false;
                markTreeSelectionByUser.Invoke(Win, null);
                row.IsSelected = true; // what Down does: the tree selects the row and opens its folder at once
            }
            async Task DropExtraTabs()
            {
                foreach (var extra in Vm.LeftPane.Tabs.Where(t => !ReferenceEquals(t, tab)).ToList()) Vm.LeftPane.CloseTab(extra);
                Vm.LeftPane.ActiveTab = tab;
                await Settle(300);
            }
            await Open(tab, a);
            driveRow = (await TreeContainer(tree, driveNode))!;
            driveRow.Focus();
            await Settle(200);
            Task lastTreeOpen = TreeOpen();
            Task<bool> listing = tab.NavigateAsync(driveRoot); // an open of that folder, already listing it
            PressChord(driveRow, Key.Enter);
            bool openedAgain = !ReferenceEquals(TreeOpen(), lastTreeOpen);
            bool listed = await listing;
            await TreeOpen();
            await WaitTabLoaded();
            Check(driveRow.IsKeyboardFocused && !openedAgain && listed && PathsEq(tab.CurrentPath, driveRoot),
                $"K12: Enter on the tree row of the folder the tab is listing does not open it again (again {openedAgain}, the listing finished {listed}, at {tab.CurrentPath})");

            await Open(tab, a);
            tab.LockedRootPath = a;
            tab.IsLocked = true;
            int tabsBefore = Vm.LeftPane.Tabs.Count;
            driveRow = (await TreeContainer(tree, driveNode))!;
            driveRow.Focus();
            await Settle(200);
            ArrowOnto(driveRow);
            Task arrowOpen = TreeOpen();
            bool arrowOpening = !arrowOpen.IsCompleted;
            PressChord(driveRow, Key.Enter);
            Task enterOpen = TreeOpen();
            await arrowOpen;
            await enterOpen;
            await WaitFor(() => Vm.ActiveTab is { IsLoading: false } t && PathsEq(t.CurrentPath, driveRoot), 6000);
            await Settle(300);
            int newTabs = Vm.LeftPane.Tabs.Count - tabsBefore;
            Check(arrowOpening && ReferenceEquals(enterOpen, arrowOpen) && newTabs == 1 && PathsEq(Vm.ActiveTab?.CurrentPath, driveRoot),
                $"K12: Enter right after an arrow key opened a row (still checking the path) in a locked tab gives one new tab ({newTabs}; the arrow's open running {arrowOpening}, Enter opened again {!ReferenceEquals(enterOpen, arrowOpen)})");
            await DropExtraTabs();

            // K12e. Another open that lands in the tab while the row's open still checks the path (an earlier row's open,
            // Backspace, a favorite) does not end the hold: Enter on the row still gives the locked tab one new tab.
            await Open(tab, a);
            tabsBefore = Vm.LeftPane.Tabs.Count;
            driveRow = (await TreeContainer(tree, driveNode))!;
            driveRow.Focus();
            await Settle(200);
            ArrowOnto(driveRow);
            arrowOpen = TreeOpen();
            arrowOpening = !arrowOpen.IsCompleted;
            Task<bool> otherOpen = tab.NavigateAsync(inner); // reaches the tab at once, before the row's check is over
            bool otherLanded = tab.IsOpening(inner);
            PressChord(driveRow, Key.Enter);
            enterOpen = TreeOpen();
            await otherOpen;
            await arrowOpen;
            await enterOpen;
            await WaitFor(() => Vm.ActiveTab is { IsLoading: false } t && !ReferenceEquals(t, tab) && PathsEq(t.CurrentPath, driveRoot), 6000);
            await Settle(300);
            newTabs = Vm.LeftPane.Tabs.Count - tabsBefore;
            Check(arrowOpening && otherLanded && ReferenceEquals(enterOpen, arrowOpen) && newTabs == 1 && PathsEq(Vm.ActiveTab?.CurrentPath, driveRoot),
                $"K12: Enter on a row whose open still checks the path, after another open reached the locked tab, gives one new tab ({newTabs}; the row's open running {arrowOpening}, the other open listing {otherLanded}, Enter opened again {!ReferenceEquals(enterOpen, arrowOpen)})");
            await DropExtraTabs();

            // K12f. Once the row's open has reached a new tab (the locked tab's), the locked tab no longer holds Enter on
            // the row: the user closes that new tab while it still lists the folder (a share that does not answer keeps
            // the open unfinished), and Enter on the row, still highlighted, opens it again. The new tab is closed by
            // work queued when it is added, so before its listing can end.
            await Open(tab, a);
            tabsBefore = Vm.LeftPane.Tabs.Count;
            TreeViewItem lockedTabRow = (await TreeContainer(tree, driveNode))!;
            lockedTabRow.Focus();
            await Settle(200);
            BrowserTabViewModel lockedTab = tab;
            BrowserTabViewModel? spawned = null;
            bool spawnedListing = false, firstOpenRunning = false, openedAgain2 = false;
            var closedAndPressed = new TaskCompletionSource();
            void CloseSpawnedThenEnter(object? _, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
            {
                if (spawned is not null || e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add)
                    return;
                var newTab = (BrowserTabViewModel)e.NewItems![0]!;
                spawned = newTab;
                // Runs before anything at Normal priority, the end of the new tab's listing included.
                _ = Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Task first = TreeOpen();
                    spawnedListing = newTab.IsOpening(driveRoot);
                    Vm.LeftPane.CloseTab(newTab);
                    Vm.LeftPane.ActiveTab = lockedTab;
                    firstOpenRunning = !first.IsCompleted;
                    PressChord(lockedTabRow, Key.Enter);
                    openedAgain2 = !ReferenceEquals(TreeOpen(), first);
                    closedAndPressed.TrySetResult();
                }, DispatcherPriority.Send);
            }
            Vm.LeftPane.Tabs.CollectionChanged += CloseSpawnedThenEnter;
            try
            {
                ArrowOnto(lockedTabRow);
                arrowOpen = TreeOpen();
                await Task.WhenAny(closedAndPressed.Task, Task.Delay(8000));
            }
            finally
            {
                Vm.LeftPane.Tabs.CollectionChanged -= CloseSpawnedThenEnter;
            }
            await arrowOpen;
            await TreeOpen();
            await WaitFor(() => Vm.ActiveTab is { IsLoading: false } t && !ReferenceEquals(t, tab) && PathsEq(t.CurrentPath, driveRoot), 6000);
            await Settle(300);
            newTabs = Vm.LeftPane.Tabs.Count - tabsBefore;
            Check(closedAndPressed.Task.IsCompleted && spawnedListing && firstOpenRunning && openedAgain2 && newTabs == 1 &&
                  !ReferenceEquals(Vm.ActiveTab, spawned) && PathsEq(Vm.ActiveTab?.CurrentPath, driveRoot),
                $"K12: Enter on the row in the locked tab, after the new tab its open made was closed while listing, opens it again (opened again {openedAgain2}, first open running {firstOpenRunning}, new tab was listing {spawnedListing}, new tabs {newTabs})");
            tab.IsLocked = false;
            tab.LockedRootPath = null;
            await DropExtraTabs();

            // K12c. The tree's open of a row holds Enter on that row only while it checks the path. Once it has reached the
            // tab and the tab has opened another folder, that open is over even if its cancelled listing is still stuck on
            // a share that does not answer (its task stays unfinished): Enter opens the row again. The stuck open is put
            // in by hand, as OpenFromTree records it.
            await Open(tab, a);
            driveRow = (await TreeContainer(tree, driveNode))!;
            driveRow.Focus();
            await Settle(200);
            var stuckOpen = new TaskCompletionSource();
            var stuckOpenChecked = new TaskCompletionSource();
            treeOpenField.SetValue(Win, (tab, driveRoot, stuckOpen.Task, stuckOpenChecked.Task));
            PressChord(driveRow, Key.Enter);
            await Settle(300);
            bool heldWhileChecking = ReferenceEquals(TreeOpen(), stuckOpen.Task) && PathsEq(tab.CurrentPath, a);
            stuckOpenChecked.SetResult(); // the path is checked: the open reaches the tab, and its listing gets stuck
            await Open(tab, inner); // the user moves on in the tab (Backspace, a double-click, a favorite)
            driveRow = (await TreeContainer(tree, driveNode))!;
            driveRow.Focus();
            await Settle(200);
            PressChord(driveRow, Key.Enter);
            bool openedAfterMove = !ReferenceEquals(TreeOpen(), stuckOpen.Task);
            stuckOpen.SetResult(); // the share answers at last; done before the wait below, which would wait for it otherwise
            await TreeOpen();
            await WaitTabLoaded();
            Check(heldWhileChecking && openedAfterMove && PathsEq(tab.CurrentPath, driveRoot),
                $"K12: Enter on a tree row whose earlier open the tab has moved on from opens it again, though that open is still stuck (held while checking {heldWhileChecking}, opened after the move {openedAfterMove}, at {tab.CurrentPath})");

            // K12d. A search tab rooted at the folder of a tree row shows its results, not the folder: Ctrl+V on the row
            // pastes nothing and says why, and Enter on the row opens the folder in that tab.
            var searchTab = Vm.LeftPane.CreateTabInstance();
            searchTab.InitializeAsSearchTab("K12", driveRoot);
            Vm.LeftPane.Tabs.Add(searchTab);
            Vm.LeftPane.ActiveTab = searchTab;
            await Settle(300);
            int tabsWithSearch = Vm.LeftPane.Tabs.Count;
            driveRow = (await TreeContainer(tree, driveNode))!;
            driveRow.Focus();
            await Settle(200);
            SetClipboardFiles(clipFile);
            jobs = queue.Jobs.Count;
            Vm.StatusMessage = "before K12d";
            PressChord(driveRow, Key.V, ModifierKeys.Control);
            await Settle(500);
            string pasteMessage = Vm.StatusMessage;
            Check(queue.Jobs.Count == jobs && pasteMessage.StartsWith("Nothing pasted", StringComparison.Ordinal),
                $"K12: Ctrl+V on the tree row of the folder a search tab is rooted at pastes nothing and says why (jobs {jobs} -> {queue.Jobs.Count}, '{pasteMessage}')");
            // The results' quick filter is not the folder's: the open clears it and starts the folder at the top left
            // (FolderNavigated), as any other folder opened. It was taken for a reload of the folder on screen.
            searchTab.QuickFilterText = "k12d-matches-nothing";
            int searchTabNavigated = 0;
            void CountSearchTabNavigated(bool _) => searchTabNavigated++;
            searchTab.FolderNavigated += CountSearchTabNavigated;
            PressChord(driveRow, Key.Enter);
            await TreeOpen();
            await WaitFor(() => !searchTab.IsSearchTab && !searchTab.IsLoading, 6000);
            await Settle(300);
            searchTab.FolderNavigated -= CountSearchTabNavigated;
            Check(ReferenceEquals(Vm.ActiveTab, searchTab) && !searchTab.IsSearchTab && PathsEq(searchTab.CurrentPath, driveRoot) &&
                  searchTab.DisplayedItems.Count > 0 && Vm.LeftPane.Tabs.Count == tabsWithSearch,
                $"K12: Enter on the tree row of the folder a search tab is rooted at opens the folder in that tab (search {searchTab.IsSearchTab}, at {searchTab.CurrentPath}, rows {searchTab.DisplayedItems.Count}, tabs {tabsWithSearch} -> {Vm.LeftPane.Tabs.Count})");
            Check(searchTab.QuickFilterText.Length == 0 && searchTabNavigated == 1,
                $"K12: that open clears the results' quick filter and starts the folder at the top left (filter '{searchTab.QuickFilterText}', FolderNavigated x{searchTabNavigated})");
            Vm.LeftPane.CloseTab(searchTab);
            Vm.LeftPane.ActiveTab = tab;
            await Settle(300);

            // K12g. An open from the results that fails (a result folder deleted since the search, a mistyped path) resets
            // IsSearchTab, but the results stay on screen and the tab at its scope folder: Ctrl+V on that folder's tree row
            // still pastes nothing and says why, and Enter on the row opens the folder. Enter did nothing: the tab was
            // taken to show the folder. The clipboard holds no files, so a paste let through would only say so.
            var failedSearchTab = Vm.LeftPane.CreateTabInstance();
            failedSearchTab.InitializeAsSearchTab("K12g", driveRoot);
            Vm.LeftPane.Tabs.Add(failedSearchTab);
            Vm.LeftPane.ActiveTab = failedSearchTab;
            await Settle(300);
            bool failedOpen = await failedSearchTab.NavigateAsync(Path.Combine(a, "k12g-deleted-since-the-search"));
            Check(!failedOpen && !failedSearchTab.IsSearchTab && failedSearchTab.ShowsSearchResults && !failedSearchTab.IsUnavailable &&
                  PathsEq(failedSearchTab.CurrentPath, driveRoot),
                $"setup: an open from the search tab's results failed (opened {failedOpen}, search {failedSearchTab.IsSearchTab}, results {failedSearchTab.ShowsSearchResults}, unavailable {failedSearchTab.IsUnavailable}, at {failedSearchTab.CurrentPath})");
            tabsWithSearch = Vm.LeftPane.Tabs.Count;
            driveRow = (await TreeContainer(tree, driveNode))!;
            driveRow.Focus();
            await Settle(200);
            try { Clipboard.Clear(); } catch { }
            Vm.StatusMessage = "before K12g";
            PressChord(driveRow, Key.V, ModifierKeys.Control);
            await Settle(500);
            pasteMessage = Vm.StatusMessage;
            Check(pasteMessage.StartsWith("Nothing pasted. The tab does not show", StringComparison.Ordinal),
                $"K12: after a failed open from its results, Ctrl+V on the tree row of the folder the search tab is rooted at pastes nothing and says why ('{pasteMessage}')");
            Task treeOpenBefore = TreeOpen();
            int failedTabNavigated = 0;
            void CountFailedTabNavigated(bool _) => failedTabNavigated++;
            failedSearchTab.FolderNavigated += CountFailedTabNavigated;
            PressChord(driveRow, Key.Enter);
            bool enterOpened = !ReferenceEquals(TreeOpen(), treeOpenBefore);
            await TreeOpen();
            await WaitFor(() => !failedSearchTab.IsLoading && !failedSearchTab.ShowsSearchResults, 6000);
            await Settle(300);
            failedSearchTab.FolderNavigated -= CountFailedTabNavigated;
            Check(enterOpened && ReferenceEquals(Vm.ActiveTab, failedSearchTab) && !failedSearchTab.ShowsSearchResults &&
                  PathsEq(failedSearchTab.CurrentPath, driveRoot) && failedSearchTab.DisplayedItems.Count > 0 &&
                  failedTabNavigated == 1 && Vm.LeftPane.Tabs.Count == tabsWithSearch,
                $"K12: after a failed open from its results, Enter on the tree row of the folder the search tab is rooted at opens the folder in that tab (opened {enterOpened}, results {failedSearchTab.ShowsSearchResults}, at {failedSearchTab.CurrentPath}, rows {failedSearchTab.DisplayedItems.Count}, FolderNavigated x{failedTabNavigated}, tabs {tabsWithSearch} -> {Vm.LeftPane.Tabs.Count})");
            Vm.LeftPane.CloseTab(failedSearchTab);
            Vm.LeftPane.ActiveTab = tab;
            await Settle(300);

            // K6. Focus moved into the other pane's list (Tab) makes that pane active, and the keys act there.
            if (!Vm.IsDualPane) await Vm.ToggleDualPaneAsync();
            await Settle(600);
            var left = Vm.LeftPane.ActiveTab!;
            var right = Vm.RightPane.ActiveTab!;
            left.ViewMode = BrowserViewMode.Details;
            right.ViewMode = BrowserViewMode.Details;
            await Open(left, leftDir);
            await Open(right, rightDir);
            var leftList = (ListView)LeftPane.FindName("DetailsListView");
            var rightList = (ListView)RightPaneCtl.FindName("DetailsListView");
            Vm.ActivatePane(Vm.LeftPane);
            right.UpdateSelection([Item(right, "R")!]);
            var lRow = await SelectAndFocus(leftList, left, "L");
            var rRow = Row(rightList, right, "R")!;
            Check(ReferenceEquals(Vm.ActivePane, Vm.LeftPane) && lRow.IsKeyboardFocused, "setup: left pane active, focus on its row L, R selected on the right");
            PressChord(lRow, Key.Tab);
            rRow.Focus();
            await Settle(200);
            Check(ReferenceEquals(Vm.ActivePane, Vm.RightPane), "K6: focus moved into the right pane's list makes the right pane active");
            PressChord(rRow, Key.Enter);
            await WaitFor(() => PathsEq(right.CurrentPath, r) && !right.IsLoading, 4000);
            await Settle(300);
            Check(PathsEq(right.CurrentPath, r) && PathsEq(left.CurrentPath, leftDir),
                $"K6: Enter then opens the right pane's selection (right {right.CurrentPath}, left {left.CurrentPath})");

            // K6b. A press on the empty part of the left list makes the left pane active while focus stays on the right
            // list's row: the keys act on the pane pressed last, not on the list that has focus.
            await Open(right, rightDir);
            rRow = await SelectAndFocus(rightList, right, "R");
            left.UpdateSelection([Item(left, "L")!]);
            await Settle(200);
            var leftBlank = FindDescendant<ScrollViewer>(leftList)!;
            leftBlank.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseDownEvent });
            await Settle(200);
            Check(ReferenceEquals(Vm.ActivePane, Vm.LeftPane) && rRow.IsKeyboardFocused,
                $"setup: the press made the left pane active, focus still on R ({Keyboard.FocusedElement?.GetType().Name})");
            PressChord(rRow, Key.Enter);
            await WaitFor(() => PathsEq(left.CurrentPath, l) && !left.IsLoading, 4000);
            await Settle(300);
            Check(PathsEq(left.CurrentPath, l) && PathsEq(right.CurrentPath, rightDir) && ReferenceEquals(Vm.ActivePane, Vm.LeftPane),
                $"K6b: Enter acts on the pane pressed last (left {left.CurrentPath}, right {right.CurrentPath})");

            // K6c. Shift+F10 or the menu key in the right list while the left pane is active: the menu opens on the right
            // pane's items, so the right pane becomes the active one (its items act there).
            Check(ReferenceEquals(Vm.ActivePane, Vm.LeftPane) && rRow.IsKeyboardFocused, "setup: left pane active, focus on the right list's row R");
            var cmCtor = typeof(ContextMenuEventArgs).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .OrderBy(c => c.GetParameters().Length).First();
            var cmArgs = (ContextMenuEventArgs)cmCtor.Invoke(cmCtor.GetParameters()
                .Select(p => p.ParameterType == typeof(bool) ? true : p.ParameterType == typeof(double) ? -1.0 : (object)rRow).ToArray());
            cmArgs.RoutedEvent = FrameworkElement.ContextMenuOpeningEvent;
            rRow.RaiseEvent(cmArgs);
            await Settle(200);
            Check(ReferenceEquals(Vm.ActivePane, Vm.RightPane), "K6c: a menu opened with the keyboard in the right list makes the right pane active");
            await Vm.CopyFullPathAsync();
            clip = ClipboardText();
            Check(PathsEq(clip.Trim(), r), $"K6c: and its Copy Full Path copies the right pane's item ('{clip}')");

            Check(DispatcherErrors == errorsBefore, "no unexpected-error dialog was raised");
        }
        finally
        {
            Volatile.Write(ref collecting, false);
            HoldModifiers(ModifierKeys.None);
            if (openMenu is not null) openMenu.IsOpen = false;
            foreach (var lockedTab in Vm.LeftPane.Tabs.Where(t => t.IsLocked).ToList())
            {
                lockedTab.IsLocked = false; // K12 locks a tab; the session file must not keep it for the next mode
                lockedTab.LockedRootPath = null;
            }
            settings.Current.ConfirmRecycleBinDelete = confirmBefore;
            queue.ConflictResolver = originalResolver;
            try { Clipboard.Clear(); } catch { }
            await ResetPanes(root);
        }
    }

    // ── 1.3.6: a reload of the folder on screen keeps what the user is typing and the preview they look at; the note box
    // saves to the item it was typed for ──
    static TextBox NoteTextBox() =>
        FindAll<TextBox>(Win).First(t => System.Windows.Data.BindingOperations.GetBinding(t, TextBox.TextProperty)?.Path.Path == "NoteBox.Text");

    /// <summary>The note item_metadata.json holds for the item, not the store's memory (which keeps a note it failed to write).</summary>
    static string? NoteOnDisk(string path)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Tags.MetadataFilePath));
            string key = OrbitFileManager.Utilities.PathValidator.NormalizePath(path);
            foreach (var entry in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(entry.Name, key, StringComparison.OrdinalIgnoreCase) && entry.Value.TryGetProperty("note", out var note))
                    return note.GetString();
            }
            return null;
        }
        catch (IOException ex)
        {
            return $"(unreadable: {ex.Message})";
        }
    }

    /// <summary>Types at the end of the box, as a person does after clicking into it.</summary>
    static void TypeInto(TextBox box, string text)
    {
        box.Focus();
        Keyboard.Focus(box);
        box.CaretIndex = box.Text.Length;
        box.SelectedText = text;
        box.CaretIndex = box.Text.Length; // SelectedText leaves the inserted text selected
    }

    static void WriteSmallPng(string path)
    {
        const int W = 64, H = 48;
        var pixels = new byte[W * H * 4];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i % 4 == 3 ? 255 : i * 7 % 251);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, pixels, W * 4)));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    static async Task ReloadKeepTest()
    {
        ClearTags();
        await ResetPanes(Path.Combine(Path.GetTempPath(), "orbit-no-such-folder"));
        string root = Path.Combine(Path.GetTempPath(), "orbit-reloadkeep");
        try { Directory.Delete(root, true); } catch { }
        string movedTo = Path.Combine(root, "moved");
        Directory.CreateDirectory(movedTo);
        string aPath = Path.Combine(root, "a.png"), bPath = Path.Combine(root, "b.txt"), cPath = Path.Combine(root, "c.txt"), dPath = Path.Combine(root, "d.txt");
        WriteSmallPng(aPath);
        File.WriteAllText(bPath, "b");
        File.WriteAllText(cPath, "c");
        File.WriteAllText(dPath, "d");
        bool previewWasShown = Vm.ShowPreviewPanel;
        System.ComponentModel.PropertyChangedEventHandler? onPreview = null;
        try
        {
            Vm.ShowPreviewPanel = true;
            Vm.ActivatePane(Vm.LeftPane);
            var tab = Vm.LeftPane.ActiveTab!;
            tab.ViewMode = BrowserViewMode.Details;
            await tab.NavigateAsync(root);
            await WaitTabLoaded();
            var lv = LeftPane.GetActiveListView();
            var address = (TextBox?)LeftPane.FindName("PaneAddressTextBox") ?? FindDescendants<TextBox>(LeftPane).First(t => t.Name == "PaneAddressTextBox");

            // 1. An address being typed survives a reload of the folder on screen (here the watcher's).
            Vm.BeginAddressEdit();
            await Settle(200);
            address.Focus();
            Keyboard.Focus(address);
            address.SelectAll();
            address.SelectedText = @"C:\typ";
            await Settle(100);
            File.WriteAllText(Path.Combine(root, "new1.txt"), "n");
            bool listed = await WaitFor(() => Item(tab, "new1.txt") is not null);
            await Settle(500);
            Check(listed && tab.IsAddressEditing && address.IsVisible && address.IsKeyboardFocused && address.Text == @"C:\typ",
                $"an address being typed survives a reload of the folder on screen (listed {listed}, editing {tab.IsAddressEditing}, visible {address.IsVisible}, focused {address.IsKeyboardFocused}, text '{address.Text}')");

            // 2. Enter on the unchanged address reloads the folder and ends the edit.
            tab.AddressInputText = tab.CurrentPath;
            await Settle(100);
            Vm.StatusMessage = string.Empty;
            PressKey(address, Key.Enter);
            await WaitFor(() => Vm.StatusMessage.StartsWith("Opened", StringComparison.Ordinal), 5000);
            await Settle(300);
            Check(!tab.IsAddressEditing && !address.IsVisible && Vm.StatusMessage.StartsWith("Opened", StringComparison.Ordinal),
                $"Enter on the folder on screen ends the edit (editing {tab.IsAddressEditing}, status '{Vm.StatusMessage}')");

            // 2b. A tree row, a favorite or a Recent folder is clicked (NavigateToPathAsync): the path is checked, up to
            // 2.5 s on a share, then listed. An address the user begins typing meanwhile stays when the folder lands,
            // whether another folder opens or the one on screen reloads: the click submitted no edit. The typing begins
            // right after the click (during the check), or once the tab lists (posted when its load starts, so it runs
            // before the listing can land).
            foreach (var (target, what) in new[] { (movedTo, "another folder"), (root, "the folder on screen") })
            foreach (bool whileListing in new[] { false, true })
            {
                bool tried = false;
                for (int attempt = 1; attempt <= 5 && !tried; attempt++)
                {
                    await tab.NavigateAsync(root);
                    await Settle(200);
                    string? during = null;
                    void TypeAddress()
                    {
                        during = tab.IsLoading ? "the listing" : "the path check";
                        Vm.BeginAddressEdit(); // Ctrl+L
                        tab.AddressInputText = @"C:\typed meanwhile";
                    }
                    System.ComponentModel.PropertyChangedEventHandler? onLoad = null;
                    if (whileListing)
                    {
                        onLoad = (_, e) =>
                        {
                            if (e.PropertyName != nameof(BrowserTabViewModel.IsLoading) || !tab.IsLoading) return;
                            tab.PropertyChanged -= onLoad;
                            _ = Application.Current.Dispatcher.BeginInvoke(TypeAddress);
                        };
                        tab.PropertyChanged += onLoad;
                    }
                    Task open = Vm.NavigateToPathAsync(target);
                    if (!whileListing && !open.IsCompleted)
                        TypeAddress();
                    await open;
                    if (onLoad is not null) tab.PropertyChanged -= onLoad;
                    await Settle(300);
                    if (during is null || (whileListing && during != "the listing"))
                    {
                        Log($"  2b attempt {attempt}: the open of {what} ended before the typing ({during ?? "not begun"}); trying again");
                        PressKey(address, Key.Escape);
                        continue;
                    }
                    tried = true;
                    Check(PathsEq(tab.CurrentPath, target) && tab.IsAddressEditing && address.IsVisible && address.Text == @"C:\typed meanwhile",
                        $"2b: an address begun during {during} of {what} stays when it lands (at '{tab.CurrentPath}', editing {tab.IsAddressEditing}, visible {address.IsVisible}, text '{address.Text}')");
                    PressKey(address, Key.Escape);
                    await Settle(200);
                }
                if (!tried)
                    Log($"SKIP 2b ({what}, {(whileListing ? "listing" : "path check")}): the open never waited");
            }
            await tab.NavigateAsync(root);
            await WaitTabLoaded();

            // 3. Switching tabs ends the edit of the tab left; coming back shows the breadcrumb.
            Vm.BeginAddressEdit();
            await Settle(200);
            address.SelectedText = @"D:\half";
            await Vm.LeftPane.NewTabAsync(root);
            await WaitTabLoaded();
            var second = Vm.LeftPane.ActiveTab!;
            Check(!ReferenceEquals(second, tab) && !tab.IsAddressEditing && PathsEq(tab.AddressInputText, tab.CurrentPath),
                $"switching tabs ends the address edit of the tab left (editing {tab.IsAddressEditing}, text '{tab.AddressInputText}')");
            Vm.LeftPane.ActiveTab = tab;
            await Settle(300);
            Check(!address.IsVisible, "coming back to it shows the breadcrumb, not the old typing");
            Vm.LeftPane.CloseTab(second);
            await Settle(300);

            // 4. The note being typed (text, focus, caret) and the preview (not decoded again, zoom kept) survive a reload.
            var a = Item(tab, "a.png")!;
            lv.SelectedItem = a;
            lv.UpdateLayout();
            (lv.ItemContainerGenerator.ContainerFromItem(a) as ListViewItem)?.Focus();
            bool previewed = await WaitFor(() => Vm.CurrentPreview.Name == "a.png" && Vm.CurrentPreview.Kind == PreviewKind.Image, 8000);
            await Settle(300);
            Vm.IsFitToPanel = false;
            Vm.ImageZoom = 2;
            var note = NoteTextBox();
            int previews = 0;
            onPreview = (_, e) => { if (e.PropertyName == nameof(MainViewModel.CurrentPreview)) previews++; };
            Vm.PropertyChanged += onPreview;
            TypeInto(note, "draft");
            await Settle(200);
            int caret = note.SelectionStart, selected = note.SelectionLength;
            Check(previewed && note.IsKeyboardFocused && Vm.NoteBox.Text == "draft" && Vm.NoteBox.OwnerLabel == "Note for a.png",
                $"setup: a.png previewed ({Vm.CurrentPreview.Kind}), 'draft' typed in its note box ({Vm.NoteBox.OwnerLabel}, focused {note.IsKeyboardFocused})");
            File.WriteAllText(Path.Combine(root, "new2.txt"), "n");
            listed = await WaitFor(() => Item(tab, "new2.txt") is not null);
            await Settle(600);
            var aAfter = Item(tab, "a.png");
            Check(listed && Vm.NoteBox.Text == "draft" && note.Text == "draft" && note.IsKeyboardFocused && note.SelectionStart == caret && note.SelectionLength == selected,
                $"the note being typed keeps its text, focus and caret through a reload (text '{note.Text}', focused {note.IsKeyboardFocused}, caret {note.SelectionStart}/{caret})");
            Check(previews == 0 && Vm.ImageZoom == 2 && !Vm.IsFitToPanel,
                $"the preview is not decoded again and keeps its zoom ({previews} preview changes, zoom {Vm.ImageZoom}, fit {Vm.IsFitToPanel})");
            Check(aAfter is not null && !ReferenceEquals(aAfter, a) && ReferenceEquals(tab.SelectedItem, aAfter) && ReferenceEquals(lv.SelectedItem, aAfter),
                "the tab and the list select the reloaded a.png");
            Check(Tags.GetMetadata(aPath) is null, "the reload saved nothing");

            // 5. A selection cleared and put back within one dispatcher operation is previewed once, as it ends.
            var current = tab.SelectedItems.ToList();
            tab.UpdateSelection([]);
            tab.UpdateSelection(current);
            await Settle(500);
            Check(previews == 0 && note.IsKeyboardFocused && Vm.NoteBox.Text == "draft" && Tags.GetMetadata(aPath) is null,
                $"a selection cleared and restored in one step leaves the preview, the note and its focus alone ({previews} preview changes, focused {note.IsKeyboardFocused}, saved '{Tags.GetMetadata(aPath)?.Note}')");

            // 6. F5 decodes the preview again (the file may have changed without its size or date changing); the note stays.
            await Vm.RefreshAsync();
            bool decoded = await WaitFor(() => previews >= 1 && Vm.CurrentPreview.Name == "a.png" && Vm.CurrentPreview.Kind == PreviewKind.Image, 8000);
            await Settle(300);
            Check(decoded && Vm.ImageZoom == 1 && Vm.NoteBox.Text == "draft",
                $"F5 decodes the preview again ({previews} preview changes, zoom {Vm.ImageZoom}) and keeps the note being typed ('{Vm.NoteBox.Text}')");

            // 7. The selection moves on (the focus stays in the note box): the text is saved to the item it was typed for.
            TypeInto(note, " 1");
            lv.SelectedItem = Item(tab, "b.txt");
            await WaitFor(() => PathsEq(Vm.NoteBox.ItemPath, bPath), 3000);
            await Settle(300);
            Check(Tags.GetMetadata(aPath)?.Note == "draft 1" && Tags.GetMetadata(bPath) is null && Vm.NoteBox.Text == "" && Vm.StatusMessage == "Saved note for 'a.png'.",
                $"selecting another item saves the note to a.png, not to b.txt (a '{Tags.GetMetadata(aPath)?.Note}', b '{Tags.GetMetadata(bPath)?.Note}', box '{Vm.NoteBox.Text}', status '{Vm.StatusMessage}')");
            TypeInto(note, "for-b");
            lv.SelectedItem = Item(tab, "c.txt");
            await WaitFor(() => PathsEq(Vm.NoteBox.ItemPath, cPath), 3000);
            await Settle(300);
            Check(Tags.GetMetadata(bPath)?.Note == "for-b" && Tags.GetMetadata(cPath) is null,
                $"and the next one to b.txt (b '{Tags.GetMetadata(bPath)?.Note}', c '{Tags.GetMetadata(cPath)?.Note}')");
            lv.SelectedItem = Item(tab, "a.png");
            await WaitFor(() => PathsEq(Vm.NoteBox.ItemPath, aPath), 3000);
            await Settle(200);
            Check(Vm.NoteBox.Text == "draft 1", $"back on a.png the box shows its note ('{Vm.NoteBox.Text}')");

            // 8. Clicking away from the note box saves it.
            TypeInto(note, " v2");
            await Settle(100);
            Check(Tags.GetMetadata(aPath)?.Note == "draft 1", "setup: ' v2' typed, not saved yet");
            lv.UpdateLayout();
            (lv.ItemContainerGenerator.ContainerFromItem(lv.SelectedItem) as ListViewItem)?.Focus();
            await Settle(200);
            Check(Tags.GetMetadata(aPath)?.Note == "draft 1 v2", $"clicking away from the note box saves it ('{Tags.GetMetadata(aPath)?.Note}')");

            // 9. A rename takes the note along; the box follows its item.
            Check(await AnswerNameDialog(() => Vm.RenameSelectedAsync(), "a2.png"), "rename dialog answered");
            string a2Path = Path.Combine(root, "a2.png");
            await WaitFor(() => Item(tab, "a2.png") is not null && PathsEq(Vm.NoteBox.ItemPath, a2Path), 5000);
            await Settle(300);
            Check(Tags.GetMetadata(a2Path)?.Note == "draft 1 v2" && Tags.GetMetadata(aPath) is null && Vm.NoteBox.Text == "draft 1 v2" && PathsEq(Vm.NoteBox.ItemPath, a2Path),
                $"a rename takes the note along (a2 '{Tags.GetMetadata(a2Path)?.Note}', a '{Tags.GetMetadata(aPath)?.Note}', box '{Vm.NoteBox.Text}' for {Vm.NoteBox.ItemPath})");

            // 10. A queued move of the item while its note is being typed: the text is saved where the item went.
            lv.SelectedItem = Item(tab, "d.txt");
            await WaitFor(() => PathsEq(Vm.NoteBox.ItemPath, dPath), 3000);
            await Settle(200);
            TypeInto(note, "typed while moving");
            await Settle(100);
            await RunJob([dPath], movedTo, move: true);
            await WaitFor(() => Item(tab, "d.txt") is null, 5000);
            await Settle(600);
            string dMoved = Path.Combine(movedTo, "d.txt");
            Check(Tags.GetMetadata(dMoved)?.Note == "typed while moving" && Tags.GetMetadata(dPath) is null,
                $"a note typed while its item is moved is saved where the item went (moved '{Tags.GetMetadata(dMoved)?.Note}', old place '{Tags.GetMetadata(dPath)?.Note}')");

            // 11. Exit saves the note being typed.
            lv.SelectedItem = Item(tab, "a2.png");
            await WaitFor(() => PathsEq(Vm.NoteBox.ItemPath, a2Path), 3000);
            await Settle(200);
            TypeInto(note, "!");
            await Settle(100);
            Check(Tags.GetMetadata(a2Path)?.Note == "draft 1 v2", "setup: '!' typed, not saved yet");
            Win.SaveWindowAndSession();
            Check(Tags.GetMetadata(a2Path)?.Note == "draft 1 v2!", $"closing the window saves the note being typed ('{Tags.GetMetadata(a2Path)?.Note}')");

            // 11b. item_metadata.json cannot be written (another program holds it): Save Note says so and tries again.
            // A click focuses the button on mouse down (the note box commits on losing the focus), then runs the command.
            var saveNote = FindAll<Button>(Win).First(b => "Save Note".Equals(b.Content));
            TypeInto(note, " +");
            await Settle(100);
            bool focusMoved;
            string statusLocked;
            using (new FileStream(Tags.MetadataFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                focusMoved = saveNote.Focus();
                await Settle(100);
                saveNote.Command.Execute(saveNote.CommandParameter);
                await Settle(100);
                statusLocked = Vm.StatusMessage;
            }
            Check(focusMoved && statusLocked.StartsWith("Could not write the note for 'a2.png'", StringComparison.Ordinal) && Vm.NoteBox.IsDirty && NoteOnDisk(a2Path) == "draft 1 v2!",
                $"Save Note while the notes file is held reports the failure, not 'Saved note' (focus moved {focusMoved}, status '{statusLocked}', unsaved {Vm.NoteBox.IsDirty}, on disk '{NoteOnDisk(a2Path)}')");
            saveNote.Command.Execute(saveNote.CommandParameter);
            await Settle(100);
            Check(Vm.StatusMessage == "Saved note for 'a2.png'." && !Vm.NoteBox.IsDirty && NoteOnDisk(a2Path) == "draft 1 v2! +",
                $"once the file is free, Save Note writes it (status '{Vm.StatusMessage}', unsaved {Vm.NoteBox.IsDirty}, on disk '{NoteOnDisk(a2Path)}')");

            // 11c. A file moved onto the item in the box (a paste with Replace): the untouched box kept the replaced
            // file's note, and an edit of that text was written over the note that moved in.
            string rPath = Path.Combine(root, "r.txt"), rSource = Path.Combine(movedTo, "r.txt");
            File.WriteAllText(rPath, "r old");
            File.WriteAllText(rSource, "r new");
            Tags.SetNote(rPath, "approved v1");
            Tags.SetNote(rSource, "needs fix");
            await WaitFor(() => Item(tab, "r.txt") is not null, 5000);
            lv.SelectedItem = Item(tab, "r.txt");
            await WaitFor(() => PathsEq(Vm.NoteBox.ItemPath, rPath), 3000);
            await Settle(200);
            Check(Vm.NoteBox.Text == "approved v1", $"setup: the box shows the note of r.txt ('{Vm.NoteBox.Text}')");
            var replaceResolver = Vm.OperationQueue.ConflictResolver;
            Vm.OperationQueue.ConflictResolver = _ => Task.FromResult(new ConflictDecision(ConflictResolution.Overwrite, ApplyToAll: false));
            try { await RunJob([rSource], root, move: true); }
            finally { Vm.OperationQueue.ConflictResolver = replaceResolver; }
            bool replacedNote = await WaitFor(() => !File.Exists(rSource) && !tab.IsLoading && Vm.NoteBox.Text == "needs fix", 5000);
            await Settle(300);
            Check(replacedNote && PathsEq(Vm.NoteBox.ItemPath, rPath) && !Vm.NoteBox.IsDirty && Tags.GetMetadata(rPath)?.Note == "needs fix",
                $"a file moved onto the item in the box shows the note that moved in (box '{Vm.NoteBox.Text}' for {Vm.NoteBox.ItemPath}, unsaved {Vm.NoteBox.IsDirty}, stored '{Tags.GetMetadata(rPath)?.Note}')");

            // 12. A preview that failed (here: the file was locked) is tried again by the next reload, though the file
            // has the same size and date.
            using (var locked = new FileStream(cPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                lv.SelectedItem = Item(tab, "c.txt");
                bool failedPreview = await WaitFor(() => Vm.CurrentPreview.Name == "c.txt" && Vm.CurrentPreview.Kind == PreviewKind.Error, 5000);
                Check(failedPreview, $"setup: the preview of a locked file fails ({Vm.CurrentPreview.Name}, {Vm.CurrentPreview.Kind})");
            }
            File.WriteAllText(Path.Combine(root, "new3.txt"), "n");
            bool retried = await WaitFor(() => Item(tab, "new3.txt") is not null && Vm.CurrentPreview.Name == "c.txt" && Vm.CurrentPreview.Kind == PreviewKind.Text, 8000);
            Check(retried, $"once the file is free, the next reload previews it again ({Vm.CurrentPreview.Name}, {Vm.CurrentPreview.Kind})");

            // 13. The same for an image: a locked one gives no picture, and its stand-in is a Binary preview, not an Error.
            using (new FileStream(a2Path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                lv.SelectedItem = Item(tab, "a2.png");
                bool fellBack = await WaitFor(() => Vm.CurrentPreview.Name == "a2.png" && Vm.CurrentPreview.Kind == PreviewKind.Binary, 5000);
                Check(fellBack && Vm.CurrentPreview.IsFallback, $"setup: a locked image falls back to a Binary preview ({Vm.CurrentPreview.Name}, {Vm.CurrentPreview.Kind}, fallback {Vm.CurrentPreview.IsFallback})");
            }
            File.WriteAllText(Path.Combine(root, "new4.txt"), "n");
            bool pictured = await WaitFor(() => Item(tab, "new4.txt") is not null && Vm.CurrentPreview.Name == "a2.png" && Vm.CurrentPreview.Kind == PreviewKind.Image, 8000);
            Check(pictured, $"once the image is free, the next reload shows it ({Vm.CurrentPreview.Name}, {Vm.CurrentPreview.Kind})");
            ShotFull(Win, "reloadkeep");
        }
        finally
        {
            if (onPreview is not null) Vm.PropertyChanged -= onPreview;
            Vm.LeftPane.ActiveTab?.UpdateSelection([]);
            await Settle(300);
            Vm.ShowPreviewPanel = previewWasShown;
            await ResetPanes(root);
            ClearTags();
        }
    }

    // ── Copy speed, a busy UI thread, and what a copy keeps (attributes, dates, download mark, long names) ──
    static int PartFiles(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Count(f => f.Contains(".orbit_part"));

    static async Task CopyPerfTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit-copyperf");
        try { Directory.Delete(root, true); } catch { }
        string small = Path.Combine(root, "small"), dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(small); Directory.CreateDirectory(dst);
        var four = new byte[4096];
        for (int i = 0; i < 2000; i++) File.WriteAllBytes(Path.Combine(small, $"file_{i:D5}.dat"), four);
        var sources = Directory.GetFiles(small).ToList();
        var tab = Vm.ActiveTab!;
        var disp = Application.Current.Dispatcher;
        string? letter = null;
        try
        {
            async Task<(double, double)> Copy(List<string> from, string to, bool move = false)
            {
                Directory.CreateDirectory(to);
                await tab.NavigateAsync(to); await WaitTabLoaded();
                OrbitFileManager.Services.FileOperations.FileOperationJob? job = null;
                var r = await TimeOp(() => { job = Vm.OperationQueue.EnqueueTransfer(from, to, move); return Task.CompletedTask; },
                    () => job!.Finished.IsCompleted, 300000);
                Check(job!.Status == OrbitFileManager.Services.FileOperations.JobStatus.Completed, $"job completed ({job.Status}, {job.SummaryText}, {string.Join(" | ", job.Errors)})");
                return r;
            }

            for (int run = 1; run <= 2; run++)
                Report($"Copy 2,000 files (4 KB), UI idle #{run}", await Copy(sources, Path.Combine(dst, $"idle{run}")));
            Check(Directory.GetFiles(Path.Combine(dst, "idle2")).Length == 2000, "2,000 files copied");

            // The UI thread busy 30 ms out of every 40 (a big list being rebuilt, say): the copy must not wait for it.
            bool busy = true;
            var hog = Task.Run(async () => { while (Volatile.Read(ref busy)) { disp.Invoke(() => Thread.Sleep(30)); await Task.Delay(10); } });
            var busyRun = await Copy(sources, Path.Combine(dst, "busy"));
            Volatile.Write(ref busy, false); await hog;
            Report("Copy 2,000 files (4 KB), UI busy 75 %", busyRun);

            // One big file.
            string bigDir = Path.Combine(root, "bigsrc"); Directory.CreateDirectory(bigDir);
            string bigFile = Path.Combine(bigDir, "plate.bin");
            using (var fs = new FileStream(bigFile, FileMode.Create))
            {
                var mb = new byte[1 << 20]; new Random(7).NextBytes(mb);
                for (int i = 0; i < 1024; i++) fs.Write(mb);
            }
            var slowOps = new List<string>();
            var started = new Dictionary<DispatcherOperation, System.Diagnostics.Stopwatch>();
            DispatcherHookEventHandler onStart = (_, e) => started[e.Operation] = System.Diagnostics.Stopwatch.StartNew();
            DispatcherHookEventHandler onDone = (_, e) =>
            {
                if (started.Remove(e.Operation, out var sw) && sw.ElapsedMilliseconds > 40)
                    slowOps.Add($"{sw.ElapsedMilliseconds} ms {e.Operation.Priority} {DescribeOp(e.Operation)}");
            };
            disp.Hooks.OperationStarted += onStart; disp.Hooks.OperationCompleted += onDone;
            var bigRun = await Copy([bigFile], Path.Combine(dst, "big"));
            disp.Hooks.OperationStarted -= onStart; disp.Hooks.OperationCompleted -= onDone;
            foreach (string op in slowOps) Log("SLOW UI op during 1 GB copy: " + op);
            Report("Copy one 1 GB file", bigRun);
            Log($"PERF 1 GB file: {1024.0 / (bigRun.Item1 / 1000.0):0} MB/s");
            File.Delete(bigFile); Directory.Delete(Path.Combine(dst, "big"), true);

            // What a copy keeps.
            string meta = Path.Combine(root, "meta"); Directory.CreateDirectory(meta);
            var created = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            var written = new DateTime(2002, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            const string zone = "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.com/setup.exe\r\n";
            string setup = Path.Combine(meta, "setup.exe");
            File.WriteAllText(setup, "installer");
            File.WriteAllText(setup + ":Zone.Identifier", zone);
            File.SetCreationTimeUtc(setup, created); File.SetLastWriteTimeUtc(setup, written);
            File.SetAttributes(setup, FileAttributes.Hidden | FileAttributes.ReadOnly | FileAttributes.Archive);
            string folder = Path.Combine(meta, ".git");
            Directory.CreateDirectory(Path.Combine(folder, "refs"));
            File.WriteAllText(Path.Combine(folder, "HEAD"), "ref: refs/heads/main");
            Directory.SetCreationTimeUtc(Path.Combine(folder, "refs"), created); Directory.SetLastWriteTimeUtc(Path.Combine(folder, "refs"), written);
            Directory.SetCreationTimeUtc(folder, created); Directory.SetLastWriteTimeUtc(folder, written);
            File.SetAttributes(folder, FileAttributes.Directory | FileAttributes.Hidden);
            string longName = Path.Combine(meta, new string('n', 226) + ".exr");
            File.WriteAllText(longName, "long");

            void CheckKept(string where, string label)
            {
                string s = Path.Combine(where, "setup.exe"), g = Path.Combine(where, ".git");
                bool exists = File.Exists(s) && Directory.Exists(g);
                Check(exists, $"{label}: items arrived");
                if (!exists) return;
                var a = File.GetAttributes(s);
                Check((a & (FileAttributes.Hidden | FileAttributes.ReadOnly)) == (FileAttributes.Hidden | FileAttributes.ReadOnly), $"{label}: file keeps Hidden + ReadOnly ({a})");
                Check(File.GetCreationTimeUtc(s) == created && File.GetLastWriteTimeUtc(s) == written, $"{label}: file keeps created and modified dates ({File.GetCreationTimeUtc(s):yyyy-MM-dd}, {File.GetLastWriteTimeUtc(s):yyyy-MM-dd})");
                string? kept = null; try { kept = File.ReadAllText(s + ":Zone.Identifier"); } catch { }
                Check(kept == zone, $"{label}: file keeps its downloaded-from-the-internet mark ({(kept is null ? "missing" : "present")})");
                Check((File.GetAttributes(g) & FileAttributes.Hidden) != 0, $"{label}: folder keeps Hidden");
                Check(Directory.GetCreationTimeUtc(g) == created && Directory.GetLastWriteTimeUtc(g) == written &&
                      Directory.GetLastWriteTimeUtc(Path.Combine(g, "refs")) == written, $"{label}: folder dates kept ({Directory.GetCreationTimeUtc(g):yyyy-MM-dd}, {Directory.GetLastWriteTimeUtc(g):yyyy-MM-dd})");
                Check(File.Exists(Path.Combine(where, Path.GetFileName(longName))), $"{label}: a 230-character name copies");
                Check(PartFiles(where) == 0, $"{label}: no half-written files left");
            }

            var items = new List<string> { setup, folder, longName };
            await Copy(items, Path.Combine(dst, "meta"));
            CheckKept(Path.Combine(dst, "meta"), "copy");

            // Moving to another drive (same disk, other letter via subst) copies, then deletes the source.
            letter = FreeDriveLetter();
            string otherReal = Path.Combine(root, "othervol"); Directory.CreateDirectory(otherReal);
            Check(letter is not null && RunSubst($"{letter} \"{otherReal}\"") == 0, $"subst {letter} -> {otherReal}");
            if (letter is not null)
            {
                await Copy(items, letter + @"\", move: true);
                CheckKept(otherReal, "move to another drive");
                Check(!File.Exists(setup) && !Directory.Exists(folder) && !File.Exists(longName), "the moved sources are gone");
            }
        }
        finally
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await tab.NavigateAsync(home); await Settle(300);
            if (letter is not null) Log($"subst /D: {RunSubst($"{letter} /D")}");
            foreach (string f in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)) try { File.SetAttributes(f, File.GetAttributes(f) & ~(FileAttributes.ReadOnly | FileAttributes.Hidden)); } catch { }
            try { Directory.Delete(root, true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    static string DescribeOp(DispatcherOperation op)
    {
        try
        {
            var f = typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var a = typeof(DispatcherOperation).GetField("_args", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            object? arg = a?.GetValue(op);
            string argText = arg switch
            {
                Delegate ad when ad.Target is System.Runtime.CompilerServices.IAsyncStateMachine sm => sm.GetType().FullName ?? "?",
                Delegate ad => $"{ad.Method.DeclaringType?.FullName}.{ad.Method.Name} target={ad.Target?.GetType().FullName}",
                null => "",
                _ => arg.GetType().FullName ?? "?"
            };
            if (f?.GetValue(op) is Delegate d) return $"{d.Method.DeclaringType?.FullName}.{d.Method.Name} [{argText}]";
            return op.ToString() ?? "?";
        }
        catch { return "?"; }
    }

    // ── Item 5: Advanced Search ──

    /// <summary>A tree of <paramref name="folders"/> × <paramref name="files"/> empty files, built once and reused.</summary>
    static string MakeSearchTree(int folders, int files)
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit-big", $"search{folders}x{files}");
        string marker = Path.Combine(root, ".complete");
        if (File.Exists(marker)) return root;
        try { Directory.Delete(root, true); } catch { }
        for (int f = 0; f < folders; f++)
        {
            string dir = Path.Combine(root, $"seq{f:D3}");
            Directory.CreateDirectory(dir);
            for (int i = 0; i < files; i++)
                File.WriteAllBytes(Path.Combine(dir, $"take_{f:D3}_{i:D4}.exr"), Array.Empty<byte>());
        }
        File.WriteAllText(marker, "");
        File.SetAttributes(marker, FileAttributes.Hidden);
        return root;
    }

    /// <summary>Opens Advanced Search, fills in the dialog and starts it. Returns once the search tab exists.</summary>
    static long SearchAnsweredAt;

    static async Task<(BrowserTabViewModel Tab, Task Command)> StartSearch(string root, string query)
    {
        int before = Vm.ActivePane.Tabs.Count;
        bool answered = false;
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 200 && !Volatile.Read(ref answered); i++)
            {
                await Task.Delay(50);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var d = Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.AdvancedSearchDialog>().FirstOrDefault(w => w.IsLoaded);
                    if (d is null) return;
                    ((TextBox)d.FindName("QueryTextBox")).Text = query;
                    ((TextBox)d.FindName("LocationsTextBox")).Text = root;
                    Volatile.Write(ref SearchAnsweredAt, System.Diagnostics.Stopwatch.GetTimestamp());
                    ((Button)d.FindName("StartSearchBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Volatile.Write(ref answered, true);
                });
            }
        });
        Task command = Vm.OpenAdvancedSearchAsync();
        await WaitFor(() => Vm.ActivePane.Tabs.Count > before && Vm.ActiveTab!.IsSearchTab, 10000);
        return (Vm.ActiveTab!, command);
    }

    static bool SearchFinished() =>
        Vm.StatusMessage.StartsWith("Search complete", StringComparison.Ordinal) ||
        Vm.StatusMessage.StartsWith("Search stopped", StringComparison.Ordinal) ||
        Vm.StatusMessage.StartsWith("Search error", StringComparison.Ordinal) ||
        Vm.StatusMessage.StartsWith("Search aborted", StringComparison.Ordinal);

    static async Task SearchTest()
    {
        const int Folders = 100, Files = 500;
        var build = System.Diagnostics.Stopwatch.StartNew();
        string root = MakeSearchTree(Folders, Files);
        Log($"tree {root} ready in {build.ElapsedMilliseconds} ms");
        int expected = Folders * Files + Folders;

        ClearTags();
        var tagged = Enumerable.Range(0, Folders).Select(f => Path.Combine(root, $"seq{f:D3}", $"take_{f:D3}_{f % Files:D4}.exr")).ToList();
        Tags.SetColorTags(tagged, "#E5484D");

        await Vm.NavigateToPathAsync(root);
        await WaitLoaded();
        Vm.ActiveTab!.ViewMode = BrowserViewMode.Details;
        await Settle();

        // Reference: the longest stall when a plain new tab opens a folder of 1,500 files (its first layout).
        string refDir = MakeBigFolder(1500);
        for (int r = 0; r < 2; r++)
        {
            double refStall = await StallDuring(() => Vm.NewTabAsync(refDir), 1500);
            Log($"  reference: new tab on 1,500 files, longest stall {refStall:N0} ms");
            Vm.ActivePane.CloseTab(Vm.ActiveTab!);
            await Settle();
        }

        // 1. A search over 50,000 files with some tagged: total time and the longest UI stall.
        var disp = Application.Current.Dispatcher;
        bool done = false;
        double maxStall = 0;
        var probe = Task.Run(async () =>
        {
            while (!Volatile.Read(ref done))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await disp.InvokeAsync(() => { }, DispatcherPriority.Input);
                maxStall = Math.Max(maxStall, sw.Elapsed.TotalMilliseconds);
                await Task.Delay(5);
            }
        });
        var total = new System.Diagnostics.Stopwatch();
        var slowOps = new List<string>();
        var started = new Dictionary<DispatcherOperation, System.Diagnostics.Stopwatch>();
        DispatcherHookEventHandler onStart = (_, e) => started[e.Operation] = System.Diagnostics.Stopwatch.StartNew();
        DispatcherHookEventHandler onDone = (_, e) =>
        {
            if (started.Remove(e.Operation, out var sw) && sw.ElapsedMilliseconds > 40)
                slowOps.Add($"{sw.ElapsedMilliseconds} ms {e.Operation.Priority} at {total.ElapsedMilliseconds} ms, rows {(Vm.ActiveTab is { IsSearchTab: true } st ? st.DisplayedItems.Count : -1)}: {DescribeOp(e.Operation)[..Math.Min(90, DescribeOp(e.Operation).Length)]}");
        };
        total.Start();
        disp.Hooks.OperationStarted += onStart; disp.Hooks.OperationCompleted += onDone;
        var (tab, command) = await StartSearch(root, "*");
        long lastLog = 0;
        while ((tab.IsSearching || !SearchFinished()) && total.ElapsedMilliseconds < 300_000)
        {
            await Task.Delay(50);
            if (total.ElapsedMilliseconds - lastLog >= 10_000) { lastLog = total.ElapsedMilliseconds; Log($"  ... {tab.TotalItemCount:N0} found after {lastLog / 1000} s"); }
        }
        await disp.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(Volatile.Read(ref SearchAnsweredAt)).TotalMilliseconds;
        Volatile.Write(ref done, true);
        await probe;
        disp.Hooks.OperationStarted -= onStart; disp.Hooks.OperationCompleted -= onDone;
        foreach (string op in slowOps) Log("SLOW UI op during the search: " + op);
        int decorated = tab.GetAllLoadedItems().Count(i => i.ColorTagHex is not null);
        Log($"search '*' over {expected:N0}: {ms:N0} ms from Search, longest UI stall {maxStall:N0} ms, {tab.TotalItemCount:N0} found, {decorated} tagged, status '{Vm.StatusMessage}'");
        Check(tab.TotalItemCount == expected && tab.DisplayedItems.Count == expected, $"search: finds all {expected:N0} items ({tab.TotalItemCount:N0} listed, {tab.DisplayedItems.Count:N0} shown)");
        Check(decorated == Folders, $"search: the {Folders} tagged files show their tag ({decorated})");
        Check(maxStall < 250, $"search: the window stays responsive (longest stall {maxStall:N0} ms)");
        try { await command.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception ex) { Log("command: " + ex.Message); }
        Vm.ActivePane.CloseTab(tab);
        await Settle();
        var folderTab = Vm.ActiveTab!;
        var searches = VmField<List<SearchSession>>("_searches");
        // The checks below need a search that is still running: a few matches over the whole Windows folder.
        string slowRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        const string SlowQuery = "*.ini";

        // 2. Delete works while a search runs (it silently did nothing before), and the search is not disturbed.
        string delDir = Path.Combine(Path.GetTempPath(), "orbit-big", "search-delete");
        Directory.CreateDirectory(delDir);
        string victim = Path.Combine(delDir, "delete_me.txt");
        File.WriteAllText(victim, "x");
        await Vm.NavigateToPathAsync(delDir);
        await WaitLoaded();
        var (s2, _) = await StartSearch(slowRoot, SlowQuery);
        await WaitFor(() => s2.TotalItemCount > 0, 5000);
        ShotFull(Win, "search-running");
        Vm.ActivePane.ActiveTab = folderTab;
        await Settle(200);
        folderTab.UpdateSelection([Item(folderTab, "delete_me.txt")!]);
        bool confirming = true;
        CollectMessages(() => Volatile.Read(ref confirming));
        bool searchingAtDelete = s2.IsSearching;
        var delSw = System.Diagnostics.Stopwatch.StartNew();
        await Vm.DeletePermanentlyAsync();
        Volatile.Write(ref confirming, false);
        Check(searchingAtDelete && !File.Exists(victim) && Item(folderTab, "delete_me.txt") is null,
            $"search: Delete works while a search runs (searching at delete: {searchingAtDelete}, {delSw.ElapsedMilliseconds} ms, status '{Vm.StatusMessage}')");
        await WaitFor(() => !s2.IsSearching, 120000);
        Check(s2.TotalItemCount > 0 && Vm.StatusMessage.StartsWith("Search complete", StringComparison.Ordinal),
            $"search: the delete did not disturb the search ({s2.TotalItemCount:N0} found, status '{Vm.StatusMessage}')");
        Vm.ActivePane.CloseTab(s2);
        await Settle();

        // 3. Closing a searching tab ends its search.
        var (s3, _) = await StartSearch(slowRoot, SlowQuery);
        await WaitFor(() => s3.TotalItemCount > 0, 5000);
        bool wasSearching = s3.IsSearching && searches.Count == 1;
        var closeSw = System.Diagnostics.Stopwatch.StartNew();
        Vm.ActivePane.CloseTab(s3);
        while (searches.Count > 0 && closeSw.ElapsedMilliseconds < 3000) await Task.Delay(5);
        long closeMs = closeSw.ElapsedMilliseconds;
        Check(wasSearching && searches.Count == 0 && closeMs < 300, $"search: closing a searching tab ends its search ({closeMs} ms)");
        await Settle();

        // 4. Stop search keeps what was found.
        var (s4, _) = await StartSearch(slowRoot, SlowQuery);
        await WaitFor(() => s4.TotalItemCount > 0, 5000);
        Vm.ActiveTab!.StopSearchCommand.Execute(null);
        await WaitFor(() => !s4.IsSearching, 3000);
        int kept = s4.TotalItemCount;
        await Settle(300);
        Check(!s4.IsSearching && kept > 0 && s4.TotalItemCount == kept && Vm.StatusMessage.StartsWith("Search stopped", StringComparison.Ordinal),
            $"search: Stop search keeps what was found ({kept:N0} kept, status '{Vm.StatusMessage}')");
        Vm.ActivePane.CloseTab(s4);
        await Settle();

        // 5. A search that finds little shows its first match long before it ends.
        var (s5, _) = await StartSearch(slowRoot, SlowQuery);
        while (s5.TotalItemCount == 0 && s5.IsSearching) await Task.Delay(5);
        double firstMs = System.Diagnostics.Stopwatch.GetElapsedTime(Volatile.Read(ref SearchAnsweredAt)).TotalMilliseconds;
        await WaitFor(() => !s5.IsSearching, 120000);
        double allMs = System.Diagnostics.Stopwatch.GetElapsedTime(Volatile.Read(ref SearchAnsweredAt)).TotalMilliseconds;
        Check(s5.TotalItemCount > 0 && firstMs < allMs / 2,
            $"search: few matches show while searching (first after {firstMs:N0} ms, all {s5.TotalItemCount} after {allMs:N0} ms)");
        Vm.ActivePane.CloseTab(s5);
        await Settle();

        ClearTags();
    }

    // ── Item 9: batch-rename preview and the preview pane ──

    /// <summary>Starts a probe of the longest UI-thread stall; stop it with the returned function.</summary>
    static Func<Task<double>> StartStallProbe()
    {
        var disp = Application.Current.Dispatcher;
        bool done = false;
        double maxStall = 0;
        var probe = Task.Run(async () =>
        {
            while (!Volatile.Read(ref done))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await disp.InvokeAsync(() => { }, DispatcherPriority.Input);
                maxStall = Math.Max(maxStall, sw.Elapsed.TotalMilliseconds);
                await Task.Delay(5);
            }
        });
        return async () => { Volatile.Write(ref done, true); await probe; return maxStall; };
    }

    static async Task RenamePerfTest()
    {
        string dir = MakeBigFolder(5000);
        await Vm.NavigateToPathAsync(dir);
        await WaitLoaded();
        Vm.ActiveTab!.ViewMode = BrowserViewMode.Details;
        await Settle();
        Vm.SelectAll();
        await Settle(500);
        int selected = Vm.ActiveTab.SelectedItems.Count;
        Log($"selected {selected:N0}");

        const string Typed = "plate_v01_";
        var result = new TaskCompletionSource<(double MaxStall, double LastKeyToPreview, double FirstPreview)>();
        _ = Task.Run(async () =>
        {
            try
            {
                OrbitFileManager.Views.Dialogs.BatchRenameDialog? d = null;
                var opened = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 400 && d is null; i++)
                {
                    await Task.Delay(25);
                    d = await Application.Current.Dispatcher.InvokeAsync(() =>
                        Application.Current.Windows.OfType<OrbitFileManager.Views.Dialogs.BatchRenameDialog>().FirstOrDefault(w => w.IsLoaded));
                }
                if (d is null) { result.SetException(new Exception("dialog did not open")); return; }

                string FirstNewName() => d.Dispatcher.Invoke(() =>
                    (((ListView)d.FindName("PreviewListView")).ItemsSource as IEnumerable<OrbitFileManager.Services.FileOperations.BatchRenamePreviewItem>)?.FirstOrDefault()?.NewName ?? "");
                while (FirstNewName() == "" && opened.ElapsedMilliseconds < 30000) await Task.Delay(10);
                double firstPreview = opened.Elapsed.TotalMilliseconds;
                await Task.Delay(300);

                var stop = StartStallProbe();
                var prefix = (TextBox)d.Dispatcher.Invoke(() => d.FindName("PrefixBox"));
                long lastKey = 0;
                foreach (char c in Typed)
                {
                    await d.Dispatcher.InvokeAsync(() => { prefix.Text += c; prefix.CaretIndex = prefix.Text.Length; }, DispatcherPriority.Input);
                    lastKey = System.Diagnostics.Stopwatch.GetTimestamp();
                    await Task.Delay(80);
                }
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (!FirstNewName().StartsWith(Typed, StringComparison.Ordinal) && wait.ElapsedMilliseconds < 60000) await Task.Delay(5);
                double lastKeyToPreview = System.Diagnostics.Stopwatch.GetElapsedTime(lastKey).TotalMilliseconds;
                double maxStall = await stop();
                string summary = d.Dispatcher.Invoke(() => ((TextBlock)d.FindName("PlanSummaryText")).Text);
                Log($"  final preview: first name '{FirstNewName()}', summary '{summary}'");
                await d.Dispatcher.InvokeAsync(() => d.DialogResult = false);
                result.SetResult((maxStall, lastKeyToPreview, firstPreview));
            }
            catch (Exception ex) { result.TrySetException(ex); }
        });

        await Vm.OpenBatchRenameAsync();
        var (stall, toPreview, first) = await result.Task;
        Log($"batch rename over {selected:N0}: first preview {first:N0} ms after opening; typing {Typed.Length} keys: longest stall {stall:N0} ms, last key to final preview {toPreview:N0} ms");
        Check(stall < 150, $"rename: typing stays responsive (longest stall {stall:N0} ms)");
        Check(toPreview < 1000, $"rename: the preview follows the typing ({toPreview:N0} ms after the last key)");
        Check(Directory.EnumerateFiles(dir).Count() == 5000 && File.Exists(Path.Combine(dir, "shot_00000.txt")), "rename: cancelling renames nothing");
    }

    static string MakeBigJpegs(int count)
    {
        string dir = Path.Combine(Path.GetTempPath(), "orbit-big", $"jpg{count}");
        if (Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.jpg").Count() == count) return dir;
        try { Directory.Delete(dir, true); } catch { }
        Directory.CreateDirectory(dir);
        const int W = 6000, H = 4000;
        var pixels = new byte[W * H * 3];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = (y * W + x) * 3;
                pixels[i] = (byte)(x * 255 / W); pixels[i + 1] = (byte)(y * 255 / H); pixels[i + 2] = (byte)(((x / 200) + (y / 200)) % 2 * 200);
            }
        var bmp = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgr24, null, pixels, W * 3);
        string first = Path.Combine(dir, "plate_0000.jpg");
        using (var fs = File.Create(first))
        {
            var enc = new JpegBitmapEncoder { QualityLevel = 80 };
            enc.Frames.Add(BitmapFrame.Create(bmp));
            enc.Save(fs);
        }
        for (int i = 1; i < count; i++)
            File.Copy(first, Path.Combine(dir, $"plate_{i:D4}.jpg"));
        return dir;
    }

    static async Task PreviewPerfTest()
    {
        // Works in the left pane: start from one pane, one tab (an earlier run may have left two panes, right active).
        await ResetPanes(Path.Combine(Path.GetTempPath(), "orbit-no-such-folder"));
        var build = System.Diagnostics.Stopwatch.StartNew();
        string dir = MakeBigJpegs(200);
        Log($"200 JPEGs (6000x4000, {new FileInfo(Path.Combine(dir, "plate_0000.jpg")).Length / 1024:N0} KB each) ready in {build.ElapsedMilliseconds:N0} ms");
        Vm.ShowPreviewPanel = true;
        await Vm.NavigateToPathAsync(dir);
        await WaitLoaded();
        var tab = Vm.ActiveTab!;
        tab.ViewMode = BrowserViewMode.Details;
        await Settle();
        var lv = (ListView)LeftPane.FindName("DetailsListView");
        lv.SelectedItem = tab.DisplayedItems[0];
        lv.UpdateLayout();
        ((ListViewItem)lv.ItemContainerGenerator.ContainerFromIndex(0)).Focus();
        await WaitFor(() => Vm.CurrentPreview.Name == tab.DisplayedItems[0].Name && Vm.CurrentPreview.Kind == OrbitFileManager.Models.PreviewKind.Image, 10000);
        var firstPreview = Vm.CurrentPreview;
        Log($"  first preview: {firstPreview.Name}, {firstPreview.PixelWidth}x{firstPreview.PixelHeight}, bitmap {(firstPreview.ImagePreview as BitmapSource)?.PixelWidth}x{(firstPreview.ImagePreview as BitmapSource)?.PixelHeight}");
        await Settle(500);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();

        int previews = 0;
        System.ComponentModel.PropertyChangedEventHandler onChange = (_, e) => { if (e.PropertyName == nameof(MainViewModel.CurrentPreview)) previews++; };
        Vm.PropertyChanged += onChange;
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        proc.Refresh();
        long baseMem = proc.PrivateMemorySize64, peakMem = baseMem;
        int peakThreads = ThreadPool.ThreadCount;
        bool sampling = true;
        var sampler = Task.Run(async () =>
        {
            while (Volatile.Read(ref sampling))
            {
                proc.Refresh();
                peakMem = Math.Max(peakMem, proc.PrivateMemorySize64);
                peakThreads = Math.Max(peakThreads, ThreadPool.ThreadCount);
                await Task.Delay(20);
            }
        });

        var stop = StartStallProbe();
        var hold = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 1; i < tab.DisplayedItems.Count; i++)
        {
            PressKey((UIElement)Keyboard.FocusedElement, Key.Down);
            await Task.Delay(33);
        }
        double holdMs = hold.Elapsed.TotalMilliseconds;
        string lastName = tab.DisplayedItems[^1].Name;
        var settle = System.Diagnostics.Stopwatch.StartNew();
        await WaitFor(() => Vm.CurrentPreview.Name == lastName && Vm.CurrentPreview.Kind == OrbitFileManager.Models.PreviewKind.Image, 60000);
        double toFinal = settle.Elapsed.TotalMilliseconds;
        double maxStall = await stop();
        await Settle(1500);
        Volatile.Write(ref sampling, false);
        await sampler;
        Vm.PropertyChanged -= onChange;
        string selectedName = (lv.SelectedItem as FileEntryItem)?.Name ?? "?";

        Log($"hold Down through 200 JPEGs ({holdMs:N0} ms): longest stall {maxStall:N0} ms, previews shown {previews}, peak memory +{(peakMem - baseMem) / (1024 * 1024):N0} MB, peak pool threads {peakThreads}, last key to final preview {toFinal:N0} ms, selected '{selectedName}'");
        Check(selectedName == lastName, $"preview: Down reached the last file ({selectedName})");
        Check(Vm.CurrentPreview.Name == lastName, $"preview: shows the last file ({Vm.CurrentPreview.Name})");
        Check(maxStall < 150, $"preview: holding Down stays responsive (longest stall {maxStall:N0} ms)");
        Check(previews <= 10, $"preview: only settled selections are previewed ({previews} previews for 199 moves)");
        Check(peakMem - baseMem < 400L * 1024 * 1024, $"preview: memory stays bounded (+{(peakMem - baseMem) / (1024 * 1024):N0} MB)");

        // One key press after a pause: previewed at once, not after the settle wait.
        var singles = new List<double>();
        for (int n = 0; n < 3; n++)
        {
            await Settle(600);
            PressKey((UIElement)Keyboard.FocusedElement, Key.Up);
            string target = (lv.SelectedItem as FileEntryItem)?.Name ?? "?";
            var one = System.Diagnostics.Stopwatch.StartNew();
            await WaitFor(() => Vm.CurrentPreview.Name == target && Vm.CurrentPreview.Kind == OrbitFileManager.Models.PreviewKind.Image, 10000);
            singles.Add(one.Elapsed.TotalMilliseconds);
        }
        Log($"single key press to its preview: {string.Join(", ", singles.Select(x => $"{x:N0} ms"))}");
        Check(singles.Max() < 400, $"preview: a single move previews promptly ({singles.Max():N0} ms)");
        Vm.ShowPreviewPanel = false;
    }

    // ── Folder tree: expanding big folders, retry after a failed expand, click/keyboard/scroll navigation ──
    static bool TreeChildrenLoaded(FolderTreeNodeViewModel n) => n.Children.Count == 0 || !string.IsNullOrEmpty(n.Children[0].FullPath);

    static FolderTreeNodeViewModel? TreeChild(FolderTreeNodeViewModel n, string name) =>
        n.Children.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    static async Task<FolderTreeNodeViewModel> TreeExpandTo(string path, bool expandLast = false)
    {
        string root = Path.GetPathRoot(path)!;
        var node = Vm.FolderTreeRoots.First(r => string.Equals(r.FullPath.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        foreach (string part in path.Substring(root.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            node.IsExpanded = true;
            if (!await WaitFor(() => TreeChildrenLoaded(node), 60000)) throw new Exception("tree: no children for " + node.FullPath);
            node = TreeChild(node, part) ?? throw new Exception($"tree: no '{part}' under {node.FullPath}");
        }
        if (expandLast)
        {
            node.IsExpanded = true;
            await WaitFor(() => TreeChildrenLoaded(node), 60000);
        }
        return node;
    }

    static List<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var list = new List<T>();
        void Walk(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is T t) list.Add(t);
                Walk(c);
            }
        }
        Walk(root);
        return list;
    }

    static TreeView SidebarTree() => FindAll<TreeView>(Win).First(t => t.ItemsSource == Vm.FolderTreeRoots);

    /// <summary>The scroll viewer that actually scrolls the tree: its own one when it virtualizes, else the sidebar's.</summary>
    static ScrollViewer TreeScroller(TreeView tv)
    {
        var own = FindDescendant<ScrollViewer>(tv);
        if (own is not null && own.ScrollableHeight > 0) return own;
        return (ScrollViewer)Win.FindName("SidebarScrollViewer");
    }

    static async Task<TreeViewItem?> TreeContainer(TreeView tv, FolderTreeNodeViewModel node)
    {
        TreeViewItem? Find() => FindAll<TreeViewItem>(tv).FirstOrDefault(i => ReferenceEquals(i.DataContext, node) && i.IsVisible);
        if (Find() is { } hit) { hit.BringIntoView(); await Settle(150); return Find(); }
        var sv = TreeScroller(tv);
        sv.ScrollToHome();
        await Settle(100);
        for (int i = 0; i < 4000; i++)
        {
            if (Find() is { } c) { c.BringIntoView(); await Settle(150); return Find(); }
            if (sv.VerticalOffset >= sv.ScrollableHeight - 0.5) break;
            sv.ScrollToVerticalOffset(sv.VerticalOffset + Math.Max(20, sv.ViewportHeight * 0.8));
            await Settle(30);
        }
        return null;
    }

    static readonly System.Reflection.PropertyInfo ClickCountProp = typeof(MouseButtonEventArgs).GetProperty("ClickCount")!;

    static void ClickTreeHeader(TreeViewItem tvi)
    {
        // A press on the folder name, like a real click: preview + bubbling down, then up. Not on the expander arrow.
        var header = (tvi.Template.FindName("PART_Header", tvi) as FrameworkElement) ?? tvi;
        UIElement target = header is ContentPresenter cp && VisualTreeHelper.GetChildrenCount(cp) > 0 ? (UIElement)VisualTreeHelper.GetChild(cp, 0) : header;
        foreach (var ev in new[] { Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent, Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent })
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = ev, Source = target };
            ClickCountProp.SetValue(args, 1);
            target.RaiseEvent(args);
        }
    }

    // The tree is built in the user's profile, not %TEMP%: the folder tree hides AppData (hidden) by default, so it could
    // not be walked to. It is removed on every exit except a harness timeout (the next run reuses or rebuilds it).
    static async Task TreePerfTest()
    {
        string testRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "orbit-tree-test");
        try
        {
            await TreePerfTestBody(testRoot);
        }
        finally
        {
            try { await Vm.NavigateToPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)); await WaitLoaded(); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
            try { if (Directory.Exists(testRoot)) Directory.Delete(testRoot, true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    static async Task TreePerfTestBody(string testRoot)
    {
        if (!Vm.ShowSidebar) Vm.ShowSidebar = true;
        if (Vm.MiniTreeMode) Vm.MiniTreeMode = false;
        string wide = Path.Combine(testRoot, "wide");
        string retry = Path.Combine(testRoot, "retry");
        var build = System.Diagnostics.Stopwatch.StartNew();
        if (!Directory.Exists(wide) || Directory.GetDirectories(wide).Length != 3000)
        {
            try { Directory.Delete(testRoot, true); } catch { }
            for (int i = 0; i < 3000; i++)
            {
                string d = Directory.CreateDirectory(Path.Combine(wide, $"folder_{i:D4}")).FullName;
                if (i % 10 == 0) Directory.CreateDirectory(Path.Combine(d, "inner"));
            }
        }
        try { Directory.Delete(retry + "-away", true); } catch { } // left by a run stopped during the retry step
        Directory.CreateDirectory(Path.Combine(retry, "sub"));
        Log($"test tree ready in {build.ElapsedMilliseconds:N0} ms ({testRoot})");
        await Settle(300);

        var tv = SidebarTree();
        var proc = System.Diagnostics.Process.GetCurrentProcess();

        async Task Measure(string label, string path, int expectChildrenAtLeast)
        {
            var node = await TreeExpandTo(path);
            await Settle(300);
            if (await TreeContainer(tv, node) is { } row)
            {
                var sc = TreeScroller(tv);
                var at = row.TranslatePoint(new Point(0, 0), sc);
                sc.ScrollToVerticalOffset(sc.VerticalOffset + at.Y);
                await Settle(300);
            }
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            proc.Refresh();
            long mem0 = proc.PrivateMemorySize64;
            int before = FindAll<TreeViewItem>(tv).Count;
            var stop = StartStallProbe();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            node.IsExpanded = true;
            await WaitFor(() => TreeChildrenLoaded(node) && node.Children.Count >= expectChildrenAtLeast, 120000);
            double shown = sw.Elapsed.TotalMilliseconds;
            await Settle(1500);
            double stall = await stop();
            proc.Refresh();
            int realized = FindAll<TreeViewItem>(tv).Count;
            bool firstOnScreen = FindAll<TreeViewItem>(tv).Any(i => i.IsVisible && ReferenceEquals(i.DataContext, node.Children[0]));
            var scroller = TreeScroller(tv);
            var stop2 = StartStallProbe();
            scroller.ScrollToEnd();
            await Settle(300);
            scroller.ScrollToHome();
            await Settle(300);
            double scrollStall = await stop2();
            Log($"{label}: {node.Children.Count:N0} subfolders shown after {shown:N0} ms, longest stall {stall:N0} ms, tree items created {realized - before:N0} (total {realized:N0}), memory +{(proc.PrivateMemorySize64 - mem0) / (1024 * 1024):N0} MB, scroll end/home longest stall {scrollStall:N0} ms");
            Check(stall < 100, $"tree: expanding {label} keeps the window responsive (longest stall {stall:N0} ms)");
            Check(realized < 400, $"tree: {label} creates rows only for what is on screen ({realized:N0} rows)");
            Check(firstOnScreen, $"tree: {label}: its first subfolder is on screen right after expanding");
            if (label == "WinSxS")
            {
                // The last of 25,000 rows can be scrolled to: the virtualized extent is right.
                var last = node.Children[^1];
                scroller.ScrollToEnd();
                await Settle(300);
                bool seen = false;
                for (int i = 0; i < 300 && !seen; i++)
                {
                    seen = FindAll<TreeViewItem>(tv).Any(t => t.IsVisible && ReferenceEquals(t.DataContext, last));
                    if (!seen) { scroller.ScrollToVerticalOffset(Math.Max(0, scroller.VerticalOffset - scroller.ViewportHeight * 0.8)); await Settle(30); }
                }
                Check(seen, $"tree: scrolling reaches the last of WinSxS's folders ({last.Name})");
                scroller.ScrollToHome();
                await Settle(200);
            }
            node.IsExpanded = false;
            await Settle(300);
        }

        await Measure("3,000 folders", wide, 3000);

        // The arrows are right: only the folders with a folder inside keep an expander (eventually).
        var wideNode = await TreeExpandTo(wide, expandLast: true);
        bool arrowsRight = await WaitFor(() => wideNode.Children.All(c => (c.Children.Count > 0) == c.Name.EndsWith("0")), 15000);
        int wrong = wideNode.Children.Count(c => (c.Children.Count > 0) != c.Name.EndsWith("0"));
        Check(arrowsRight, $"tree: expander arrows match the folders that have subfolders ({wrong} wrong)");
        wideNode.IsExpanded = false;

        string winsxs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "WinSxS");
        await Measure("WinSxS", winsxs, 1000);

        // A folder that cannot be read when expanded keeps its arrow and loads on the next expand.
        var retryNode = await TreeExpandTo(retry);
        string away = retry + "-away";
        Directory.Move(retry, away);
        retryNode.IsExpanded = true;
        await Settle(1500);
        Check(retryNode.Children.Count > 0, $"tree: a folder that failed to load keeps its expander ({retryNode.Children.Count} children, expanded={retryNode.IsExpanded})");
        Directory.Move(away, retry);
        retryNode.IsExpanded = false;
        await Settle(100);
        retryNode.IsExpanded = true;
        bool retried = await WaitFor(() => TreeChild(retryNode, "sub") is not null, 10000);
        Check(retried, "tree: expanding it again after it came back shows its subfolders");

        // Navigation: a click opens the folder, a second click on the same (still selected) folder opens it again,
        // scrolling the tree never navigates, Down moves to the next folder.
        wideNode = await TreeExpandTo(wide, expandLast: true);
        await Settle(800);
        var target = wideNode.Children[5];
        Win.Activate();
        await Settle(200);
        Log($"  window active={Win.IsActive}");
        var tvi = await TreeContainer(tv, target);
        if (tvi is null) { Check(false, "tree: found the row to click"); return; }
        ClickTreeHeader(tvi);
        Log($"  after click: selected={tvi.IsSelected}, tree.SelectedItem={(tv.SelectedItem as FolderTreeNodeViewModel)?.Name}, focus={Keyboard.FocusedElement?.GetType().Name}, tabs={Vm.ActiveTab?.CurrentPath}");
        bool opened = await WaitFor(() => string.Equals(Vm.ActiveTab?.CurrentPath, target.FullPath, StringComparison.OrdinalIgnoreCase), 8000);
        Check(opened, $"tree: a click opens the folder ({Vm.ActiveTab?.CurrentPath})");
        await WaitLoaded();
        await Vm.NavigateToPathAsync(testRoot);
        await WaitLoaded();
        tvi = await TreeContainer(tv, target);
        if (tvi is not null) ClickTreeHeader(tvi);
        bool reopened = await WaitFor(() => string.Equals(Vm.ActiveTab?.CurrentPath, target.FullPath, StringComparison.OrdinalIgnoreCase), 4000);
        Check(reopened, $"tree: clicking the already selected folder opens it again ({Vm.ActiveTab?.CurrentPath})");
        await WaitLoaded();
        await Vm.NavigateToPathAsync(testRoot);
        await WaitLoaded();
        var scroller = TreeScroller(tv);
        for (int i = 0; i < 3; i++)
        {
            scroller.ScrollToEnd(); await Settle(200);
            scroller.ScrollToHome(); await Settle(200);
        }
        tvi = await TreeContainer(tv, target);
        await Settle(500);
        Check(string.Equals(Vm.ActiveTab?.CurrentPath, testRoot, StringComparison.OrdinalIgnoreCase), $"tree: scrolling the tree does not open folders ({Vm.ActiveTab?.CurrentPath})");
        if (tvi is not null)
        {
            ClickTreeHeader(tvi);
            await WaitFor(() => string.Equals(Vm.ActiveTab?.CurrentPath, target.FullPath, StringComparison.OrdinalIgnoreCase), 4000);
            await WaitLoaded();
            if (Keyboard.FocusedElement is UIElement focused)
            {
                PressKey(focused, Key.Down);
                var next = wideNode.Children[6];
                bool down = await WaitFor(() => string.Equals(Vm.ActiveTab?.CurrentPath, next.FullPath, StringComparison.OrdinalIgnoreCase), 4000);
                Check(down, $"tree: Down opens the next folder ({Vm.ActiveTab?.CurrentPath})");
                await WaitLoaded();

                // Holding Down past the bottom of the tree's view: it scrolls, and the folder it stops on opens.
                for (int i = 0; i < 20; i++)
                {
                    PressKey((UIElement)Keyboard.FocusedElement, Key.Down);
                    await Task.Delay(40);
                }
                var held = wideNode.Children[26];
                bool heldOk = await WaitFor(() => string.Equals(Vm.ActiveTab?.CurrentPath, held.FullPath, StringComparison.OrdinalIgnoreCase), 6000);
                Check(heldOk, $"tree: Down past the bottom of the view keeps going and opens where it stops ({Vm.ActiveTab?.CurrentPath})");
                await WaitLoaded();
                PressKey((UIElement)Keyboard.FocusedElement, Key.PageDown);
                await Settle(400);
                var paged = tv.SelectedItem as FolderTreeNodeViewModel;
                bool pagedOk = paged is not null && !ReferenceEquals(paged, held) &&
                               await WaitFor(() => string.Equals(Vm.ActiveTab?.CurrentPath, paged.FullPath, StringComparison.OrdinalIgnoreCase), 6000);
                Check(pagedOk, $"tree: Page Down opens the folder it lands on ({paged?.Name} / {Vm.ActiveTab?.CurrentPath})");
                await WaitLoaded();

                // Pick a folder, scroll far away (its row is reused for another folder), pick another, scroll back:
                // the first one must not take the highlight back.
                var first = (FolderTreeNodeViewModel)tv.SelectedItem!;
                var far = wideNode.Children[1500];
                var farRow = await TreeContainer(tv, far);
                if (farRow is null) Check(false, "tree: reached a folder 1,500 rows down");
                else
                {
                    ClickTreeHeader(farRow);
                    await WaitFor(() => string.Equals(Vm.ActiveTab?.CurrentPath, far.FullPath, StringComparison.OrdinalIgnoreCase), 6000);
                    await WaitLoaded();
                    var backRow = await TreeContainer(tv, first);
                    await Settle(300);
                    Check(!first.IsSelected && backRow is { IsSelected: false } && far.IsSelected,
                        $"tree: a folder picked earlier does not take the highlight back when scrolled into view (earlier: {first.IsSelected}/{backRow?.IsSelected}, picked: {far.IsSelected})");
                    Check(string.Equals(Vm.ActiveTab?.CurrentPath, far.FullPath, StringComparison.OrdinalIgnoreCase), $"tree: and scrolling back did not open it ({Vm.ActiveTab?.CurrentPath})");
                }
            }
            else Check(false, "tree: a tree row has keyboard focus after the click");
        }
        ShotFull(Win, "tree-sidebar");
        await WaitLoaded();
        wideNode.IsExpanded = false;

        var section = (FrameworkElement)Win.FindName("FolderTreeSection");
        var splitter = (System.Windows.Controls.GridSplitter)Win.FindName("SidebarTreeSplitter");
        var lists = (ScrollViewer)Win.FindName("SidebarScrollViewer");
        if (section is null || splitter is null) { Check(false, "tree: the folder tree has its own sidebar area"); }
        else
        {
            Vm.ToggleMiniTreeModeCommand.Execute(null);
            await Settle(300);
            double listsMini = lists.ActualHeight;
            Check(!section.IsVisible && !splitter.IsVisible, $"tree: Mini mode hides the folder tree and its splitter (lists {listsMini:0} px)");
            Vm.ToggleMiniTreeModeCommand.Execute(null);
            await Settle(300);
            Check(section.IsVisible && splitter.IsVisible && lists.ActualHeight < listsMini - 50, $"tree: leaving Mini mode shows it again (lists {lists.ActualHeight:0} px, tree {section.ActualHeight:0} px)");

            double treeBefore = section.ActualHeight;
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0));
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(0, -120));
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0, -120, false));
            await Settle(300);
            string settingsFile = Path.Combine(AppContext.BaseDirectory, "Data", "settings.json");
            string saved = File.Exists(settingsFile) ? File.ReadAllText(settingsFile) : "";
            var shareMatch = System.Text.RegularExpressions.Regex.Match(saved, @"""sidebarTreeShare"":\s*([0-9.]+)");
            Check(section.ActualHeight > treeBefore + 80 && shareMatch.Success && double.Parse(shareMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 0.55,
                $"tree: dragging the splitter up gives the tree more room and is remembered ({treeBefore:0} -> {section.ActualHeight:0} px, saved {(shareMatch.Success ? shareMatch.Groups[1].Value : "nothing")})");
            ShotFull(Win, "tree-dragged");
            splitter.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = System.Windows.Controls.Control.MouseDoubleClickEvent });
            await Settle(300);
            Check(Math.Abs(section.ActualHeight - treeBefore) < 3, $"tree: double-clicking the splitter resets the split ({section.ActualHeight:0} px)");
        }
    }

    // ── A drop from another program: what Orbit reports back to the drag source ──
    // A source deletes its originals when the target answers Move ("unoptimized move"). Orbit moves the files itself,
    // later, through its queue, so it must answer None for a move and Copy for a copy. This drives a real OLE drag:
    // a separate window starts DoDragDrop and a worker thread moves the real mouse onto the pane and releases it.
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    const uint MouseMove = 0x0001, MouseLeftDown = 0x0002, MouseLeftUp = 0x0004, KeyUp = 0x0002;
    const byte VkControl = 0x11;

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

    static bool OnScreen(Point p) =>
        p.X >= GetSystemMetrics(76) && p.Y >= GetSystemMetrics(77)
        && p.X < GetSystemMetrics(76) + GetSystemMetrics(78) && p.Y < GetSystemMetrics(77) + GetSystemMetrics(79);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct NativePoint { public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(NativePoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int maxCount);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);

    /// <summary>The top-level window at a screen point, when it is not this process's (null when it is ours).</summary>
    static string? ForeignWindowAt(Point screen)
    {
        IntPtr top = GetAncestor(WindowFromPoint(new NativePoint { X = (int)screen.X, Y = (int)screen.Y }), 2 /* GA_ROOT */);
        GetWindowThreadProcessId(top, out uint pid);
        if (pid == (uint)Environment.ProcessId)
            return null;
        var title = new System.Text.StringBuilder(256);
        GetWindowText(top, title, title.Capacity);
        string process;
        try { process = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { process = pid.ToString(); }
        return $"'{title}' ({process})";
    }

    static async Task<DragDropEffects> RealDragAsync(string[] files, Point targetScreen, bool holdControl)
    {
        if (!OnScreen(targetScreen))
        {
            Check(false, $"drop point {targetScreen} is on the screen (window {Win.Left:0},{Win.Top:0} {Win.ActualWidth:0}x{Win.ActualHeight:0})");
            return DragDropEffects.None;
        }

        // Another program's window over the drop point would take the drop (and may copy the files somewhere).
        // Bring Orbit's window to the front again first; if something still covers the point, say what.
        Win.Topmost = false;
        Win.Topmost = true;
        Win.Activate();
        SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(Win).Handle);
        await Settle(300);
        if (ForeignWindowAt(targetScreen) is { } cover)
        {
            Check(false, $"nothing covers the drop point {targetScreen} (covered by {cover})");
            return DragDropEffects.None;
        }

        var source = new Window
        {
            Width = 120, Height = 80, Left = 40, Top = 40, Topmost = true, ShowInTaskbar = false,
            WindowStyle = WindowStyle.ToolWindow, Title = "drag source", Content = new Border { Background = Brushes.OrangeRed },
        };
        source.Show();
        await Settle(300);
        Point start = ((FrameworkElement)source.Content).PointToScreen(new Point(60, 25));
        SetCursorPos((int)start.X, (int)start.Y);
        mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(100);
        if (holdControl) keybd_event(VkControl, 0, 0, UIntPtr.Zero);
        _ = Task.Run(async () =>
        {
            await Task.Delay(400);
            for (int i = 1; i <= 20; i++)
            {
                SetCursorPos((int)(start.X + (targetScreen.X - start.X) * i / 20), (int)(start.Y + (targetScreen.Y - start.Y) * i / 20));
                mouse_event(MouseMove, 0, 0, 0, UIntPtr.Zero);
                await Task.Delay(40);
            }
            await Task.Delay(400); // a few DragOver rounds on the target
            mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(100);
            if (holdControl) keybd_event(VkControl, 0, KeyUp, UIntPtr.Zero);
        });
        var data = new DataObject(DataFormats.FileDrop, files);
        DragDropEffects result;
        try
        {
            result = DragDrop.DoDragDrop((DependencyObject)source.Content, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        finally
        {
            if (holdControl) keybd_event(VkControl, 0, KeyUp, UIntPtr.Zero);
            source.Close();
        }
        return result;
    }

    // ── Names on disk are taken literally: a folder named "%VAR%" is that folder, and "rep." is not "rep" ──
    static async Task PathSafetyTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit_pathsafety_" + DateTime.Now.Ticks);
        string varName = "ORBIT_HARNESS_" + Guid.NewGuid().ToString("N")[..8];
        string literal = Path.Combine(root, $"%{varName}%");
        string decoy = Path.Combine(root, "decoy");
        string names = Path.Combine(root, "names");
        Directory.CreateDirectory(literal);
        Directory.CreateDirectory(decoy);
        Directory.CreateDirectory(names);
        File.WriteAllText(Path.Combine(literal, "inside.txt"), "literal");
        File.WriteAllText(Path.Combine(decoy, "precious.txt"), "decoy");
        File.WriteAllText(Path.Combine(names, "rep"), "neighbour");
        File.WriteAllText(OrbitFileManager.Utilities.PathValidator.ToExtendedPath(Path.Combine(names, "rep.")), "trailing dot");
        Environment.SetEnvironmentVariable(varName, decoy); // what "%VAR%" would wrongly turn into
        try
        {
            var tab = Vm.LeftPane.ActiveTab!;
            Vm.ActivatePane(Vm.LeftPane);
            await Vm.NavigateToPathAsync(literal);
            await WaitLoaded();
            Check(OrbitFileManager.Utilities.PathValidator.PathsEqual(tab.CurrentPath, literal) && Item(tab, "inside.txt") is not null && Item(tab, "precious.txt") is null,
                $"opening the folder named %{varName}% lists its own file (at '{tab.CurrentPath}', rows: {string.Join(", ", tab.DisplayedItems.Select(i => i.Name))})");

            var address = (TextBox?)LeftPane.FindName("PaneAddressTextBox") ?? FindDescendants<TextBox>(LeftPane).First(t => t.Name == "PaneAddressTextBox");
            async Task TypeInAddress(string text)
            {
                // As a person does: the box opens for editing, gets the focus, then Enter.
                tab.IsAddressEditing = true;
                await Settle(150);
                address.Focus();
                Keyboard.Focus(address);
                tab.AddressInputText = text;
                await Settle(100);
                Vm.StatusMessage = string.Empty;
                PressKey(address, Key.Enter);
            }

            await TypeInAddress(tab.CurrentPath); // what the box holds when editing starts
            await WaitFor(() => Vm.StatusMessage.StartsWith("Opened", StringComparison.Ordinal), 5000);
            await WaitLoaded();
            Check(Vm.StatusMessage.StartsWith("Opened", StringComparison.Ordinal)
                  && OrbitFileManager.Utilities.PathValidator.PathsEqual(tab.CurrentPath, literal) && Item(tab, "inside.txt") is not null,
                $"Enter on the unchanged address opens the literal folder again (status '{Vm.StatusMessage}', at '{tab.CurrentPath}')");

            await TypeInAddress($"%{varName}%");
            await WaitFor(() => OrbitFileManager.Utilities.PathValidator.PathsEqual(tab.CurrentPath, decoy), 5000);
            await WaitLoaded();
            Check(OrbitFileManager.Utilities.PathValidator.PathsEqual(tab.CurrentPath, decoy) && Item(tab, "precious.txt") is not null,
                $"a typed %{varName}% still expands (at '{tab.CurrentPath}')");

            await Vm.NavigateToPathAsync(literal);
            await WaitLoaded();
            tab.UpdateSelection([Item(tab, "inside.txt")!]);
            bool confirming = true;
            CollectMessages(() => Volatile.Read(ref confirming));
            await Vm.DeletePermanentlyAsync();
            Volatile.Write(ref confirming, false);
            Check(!File.Exists(Path.Combine(literal, "inside.txt")) && File.Exists(Path.Combine(decoy, "precious.txt")),
                $"deleting in the literal folder deletes only there (status '{Vm.StatusMessage}')");

            await Vm.NavigateToPathAsync(names);
            await WaitLoaded();
            var dotted = Item(tab, "rep.");
            Check(dotted is not null && Item(tab, "rep") is not null, $"'rep' and 'rep.' are both listed ({string.Join(", ", tab.DisplayedItems.Select(i => i.Name))})");
            if (dotted is not null)
            {
                tab.UpdateSelection([dotted]);
                confirming = true;
                CollectMessages(() => Volatile.Read(ref confirming));
                await Vm.DeletePermanentlyAsync();
                Volatile.Write(ref confirming, false);
                bool dottedGone = !File.Exists(OrbitFileManager.Utilities.PathValidator.ToExtendedPath(Path.Combine(names, "rep.")));
                bool neighbourKept = File.Exists(Path.Combine(names, "rep")) && File.ReadAllText(Path.Combine(names, "rep")) == "neighbour";
                Check(dottedGone && neighbourKept, $"deleting 'rep.' deletes it and keeps its neighbour 'rep' (gone {dottedGone}, neighbour kept {neighbourKept}, status '{Vm.StatusMessage}')");
            }
            ShotFull(Win, "pathsafety");
        }
        finally
        {
            Environment.SetEnvironmentVariable(varName, null);
            await Vm.NavigateToPathAsync(Path.GetTempPath());
            await WaitLoaded();
            try { Directory.Delete(OrbitFileManager.Utilities.PathValidator.ToExtendedPath(root), recursive: true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }

    static async Task DropResultTest()
    {
        string root = Path.Combine(Path.GetTempPath(), "orbit_drop_" + DateTime.Now.Ticks);
        string src = Path.Combine(root, "src"), dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(src); Directory.CreateDirectory(dst);
        string[] moveFiles = new[] { "m1.txt", "m2.txt" }.Select(n => Path.Combine(src, n)).ToArray();
        string[] copyFiles = new[] { "c1.txt", "c2.txt" }.Select(n => Path.Combine(src, n)).ToArray();
        string[] tabFiles = new[] { "t1.txt" }.Select(n => Path.Combine(src, n)).ToArray();
        foreach (string f in moveFiles.Concat(copyFiles).Concat(tabFiles)) File.WriteAllText(f, Path.GetFileName(f));
        bool wasTopmost = Win.Topmost;
        try
        {
            Win.Topmost = true; Win.Activate();
            // Earlier modes can leave the window wider than the screen (fitcolumns makes it 1420 px and the bounds are
            // saved): a drop point off the screen lands on whatever window is at the clamped cursor position. The strip
            // on the left stays free for the drag source window (40..160 px), so no drop point is under it.
            Win.WindowState = WindowState.Normal;
            Rect work = SystemParameters.WorkArea;
            Win.Left = work.Left + 180; Win.Top = work.Top;
            Win.Width = Math.Min(Win.Width, work.Width - 180); Win.Height = Math.Min(Win.Height, work.Height);
            await Settle(500);
            var tab = Vm.LeftPane.ActiveTab!;
            await tab.NavigateAsync(dst);
            Vm.ActivatePane(Vm.LeftPane);
            await WaitLoaded();
            await Settle(500);

            var lv = LeftPane.GetActiveListView();
            Point listPoint = lv.PointToScreen(new Point(lv.ActualWidth / 2, Math.Max(40, lv.ActualHeight * 0.7)));

            // 1. Same drive, no key: Orbit moves the files itself, so the source must not be told "Move".
            DragDropEffects moveResult = await RealDragAsync(moveFiles, listPoint, holdControl: false);
            Log($"move drop returned {moveResult}");
            Check((moveResult & DragDropEffects.Move) == 0, $"a move dropped on the list does not answer Move to the source (answered {moveResult})");
            bool moved = await WaitFor(() => moveFiles.All(f => !File.Exists(f)) && moveFiles.All(f => File.Exists(Path.Combine(dst, Path.GetFileName(f)))), 10000);
            Check(moved, "Orbit's own queue moved both files");

            // 2. Ctrl held: a copy answers Copy.
            DragDropEffects copyResult = await RealDragAsync(copyFiles, listPoint, holdControl: true);
            Log($"copy drop returned {copyResult}");
            Check(copyResult == DragDropEffects.Copy, $"a copy dropped on the list answers Copy (answered {copyResult})");
            bool copied = await WaitFor(() => copyFiles.All(File.Exists) && copyFiles.All(f => File.Exists(Path.Combine(dst, Path.GetFileName(f)))), 10000);
            Check(copied, "the copy left the originals and made both copies");

            // 3. Dropped on the tab pill: same rule.
            var pill = FindDescendants<Border>(LeftPane).FirstOrDefault(b => b.Name == "TabPill" && b.DataContext == tab && b.IsVisible);
            Check(pill is not null, "found the active tab's pill");
            if (pill is not null)
            {
                Point pillPoint = pill.PointToScreen(new Point(pill.ActualWidth / 2, pill.ActualHeight / 2));
                DragDropEffects pillResult = await RealDragAsync(tabFiles, pillPoint, holdControl: false);
                Log($"tab-pill move drop returned {pillResult}");
                Check((pillResult & DragDropEffects.Move) == 0, $"a move dropped on a tab pill does not answer Move (answered {pillResult})");
                bool pillMoved = await WaitFor(() => !File.Exists(tabFiles[0]) && File.Exists(Path.Combine(dst, "t1.txt")), 10000);
                Check(pillMoved, "the tab-pill drop moved the file through Orbit's queue");
            }

            // 4. Dropped on Favorites: only a favorite is added, so the answer is Link and the folder stays put.
            string favFolder = Path.Combine(root, "fav");
            Directory.CreateDirectory(favFolder);
            var dock = (FrameworkElement)Win.FindName("FavoritesDock");
            Point dockPoint = dock.PointToScreen(new Point(dock.ActualWidth / 2, Math.Min(dock.ActualHeight / 2, 30)));
            var hit = Win.InputHitTest(Win.PointFromScreen(dockPoint)) as FrameworkElement;
            Log($"favorites dock visible={dock.IsVisible} {dock.ActualWidth:0}x{dock.ActualHeight:0} at {dockPoint}; under the point: {hit?.GetType().Name} '{hit?.Name}' (dock is an ancestor: {hit is not null && hit.IsDescendantOf(dock)})");
            DragDropEffects favResult = await RealDragAsync(new[] { favFolder }, dockPoint, holdControl: false);
            Log($"favorites drop returned {favResult}");
            Check(favResult == DragDropEffects.Link, $"a drop on Favorites answers Link (answered {favResult})");
            bool pinned = await WaitFor(() => Vm.FavoriteItems.Any(f => PathValidator.PathsEqual(f.Path, favFolder)), 5000);
            Check(pinned && Directory.Exists(favFolder), "the folder became a favorite and was not moved");
            foreach (var f in Vm.FavoriteItems.Where(f => PathValidator.PathsEqual(f.Path, favFolder)).ToList())
                Vm.RemoveFavoriteCommand.Execute(f);
        }
        finally
        {
            Win.Topmost = wasTopmost;
            await Vm.NavigateToPathAsync(Path.GetTempPath());
            await WaitLoaded();
            try { Directory.Delete(root, true); } catch (Exception ex) { Log("cleanup: " + ex.Message); }
        }
    }
}
