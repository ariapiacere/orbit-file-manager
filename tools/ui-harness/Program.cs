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
        else if (Mode == "perfscan")
            await PerfScan();
        else if (Mode == "tiles")
            await TilesTest();
        else if (Mode == "listkeys")
            await ListKeysTest();
        else if (Mode == "smallfixes")
            await SmallFixesTest();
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
        else if (Mode == "renamewatched")
            await RenameWatchedTest();
        else if (Mode == "tagfollow")
            await TagFollowTest();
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
        await Settle(700);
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
    static async Task<bool> AnswerNameDialog(Func<Task> open, string name)
    {
        _ = Application.Current.Dispatcher.BeginInvoke(() => { _ = open(); });
        Window? dlg = null;
        for (int i = 0; i < 40 && dlg is null; i++)
        {
            await Task.Delay(100);
            dlg = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w != Win && w.IsVisible);
        }
        if (dlg is null) return false;
        await Settle(300);
        ((TextBox)dlg.FindName("InputBox")).Text = name;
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
        }
        finally
        {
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
        }
        finally
        {
            Volatile.Write(ref collecting, false);
            await ResetPanes(root);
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
