using OrbitFileManager.Controls;
using OrbitFileManager.Models;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.ViewModels;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>
/// The tile views (List, Small/Large icons, Thumbnails) on <see cref="VirtualizingWrapPanel"/>, the view switch that
/// no longer re-reads the folder, and the unexpected-error text.
/// </summary>
public sealed class TileViewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"OrbitTileTests_{Guid.NewGuid():N}");

    [Fact]
    public void WrapPanelCreatesOnlyTheTilesOnScreen()
    {
        RunSta(() =>
        {
            var items = Enumerable.Range(0, 5000).Select(i => $"item {i}").ToList();
            var (list, panel) = MakeTileList(items, Orientation.Horizontal, itemWidth: 100, itemHeight: 50, new Size(520, 300));

            // 5 tiles per row (518 / 100 inside the list's 1 px padding), 1,000 rows of 50 px.
            Assert.Equal(5, (int)(panel.ViewportWidth / 100));
            Assert.Equal(50_000, panel.ExtentHeight, 1);
            Assert.InRange(CountTiles(list), 25, 50);
            AssertBoundsMatchTiles(list, panel);

            panel.SetVerticalOffset(25_000);
            list.UpdateLayout();
            Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(2500)); // row 500 starts at 25,000 px
            Assert.InRange(CountTiles(list), 25, 50);
            AssertBoundsMatchTiles(list, panel);
        });
    }

    [Fact]
    public void ScrollIntoViewReachesATileThatDoesNotExistYet()
    {
        RunSta(() =>
        {
            var items = Enumerable.Range(0, 5000).Select(i => $"item {i}").ToList();
            var (list, panel) = MakeTileList(items, Orientation.Horizontal, itemWidth: 100, itemHeight: 50, new Size(520, 300));

            list.ScrollIntoView(items[4321]);
            list.UpdateLayout();

            var tile = Assert.IsAssignableFrom<FrameworkElement>(list.ItemContainerGenerator.ContainerFromIndex(4321));
            Rect bounds = tile.TransformToAncestor(panel).TransformBounds(new Rect(tile.RenderSize));
            Assert.InRange(bounds.Top, -0.5, panel.ViewportHeight);
            Assert.InRange(bounds.Bottom, 0, panel.ViewportHeight + 0.5);
        });
    }

    [Fact]
    public void VerticalWrapFillsColumnsAndTheWheelScrollsSideways()
    {
        RunSta(() =>
        {
            var items = Enumerable.Range(0, 5000).Select(i => $"item {i}").ToList();
            // List view: fixed width, height measured from the first tile.
            var (list, panel) = MakeTileList(items, Orientation.Vertical, itemWidth: 220, itemHeight: double.NaN, new Size(700, 300), tileHeight: 30);

            // As many 30 px tiles per column as fit the viewport, then the next column of 220 px; nothing to scroll
            // vertically. (The list's template has a 1 px inner padding, so 300 px fits 9.)
            int perColumn = (int)(panel.ViewportHeight / 30);
            Assert.Equal(Math.Ceiling(5000.0 / perColumn) * 220, panel.ExtentWidth, 1);
            Assert.True(panel.ExtentHeight <= panel.ViewportHeight);
            var second = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(1);
            Assert.Equal(30 + 3, second.TransformToAncestor(panel).Transform(new Point()).Y, 1); // second slot + its margin

            panel.MouseWheelDown();
            list.UpdateLayout();
            Assert.Equal(220 * WheelLinesScale, panel.HorizontalOffset, 1);
            AssertBoundsMatchTiles(list, panel);
        });
    }

    [Fact]
    public void TheWheelStepFollowsTheWheelDelta()
    {
        RunSta(() =>
        {
            var items = Enumerable.Range(0, 5000).Select(i => $"item {i}").ToList();
            var (list, panel) = MakeTileList(items, Orientation.Vertical, itemWidth: 220, itemHeight: double.NaN, new Size(700, 300), tileHeight: 30);
            var tile = (UIElement)list.ItemContainerGenerator.ContainerFromIndex(0);

            // A touchpad sends small deltas: a quarter notch moves a quarter column, not a whole one.
            Wheel(tile, -30);
            Assert.Equal(55 * WheelLinesScale, panel.HorizontalOffset, 1);

            // A normal notch after it moves one whole column again.
            Wheel(tile, -120);
            Assert.Equal(275 * WheelLinesScale, panel.HorizontalOffset, 1);
            AssertBoundsMatchTiles(list, panel);
        });

        // The way the list's ScrollViewer sees a wheel turn: the preview event tunnels down, then it scrolls once.
        static void Wheel(UIElement target, int delta)
        {
            var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            target.RaiseEvent(preview);
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent };
            target.RaiseEvent(wheel);
            Assert.True(wheel.Handled);
            ((FrameworkElement)target).UpdateLayout();
        }
    }

    [Fact]
    public void HomeAndEndSelectLikeTheListWould()
    {
        RunSta(() =>
        {
            var items = Enumerable.Range(0, 5000).Select(i => $"item {i}").ToList();
            var (list, panel) = MakeTileList(items, Orientation.Vertical, itemWidth: 220, itemHeight: double.NaN, new Size(700, 300), tileHeight: 30);

            panel.GoToEdge(list, 4999, ModifierKeys.None);          // End
            Assert.Equal(4999, list.SelectedIndex);
            Assert.Single(list.SelectedItems);
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(4999));

            panel.GoToEdge(list, 0, ModifierKeys.Control);          // Ctrl+Home: focus only
            Assert.Single(list.SelectedItems);

            panel.GoToEdge(list, 0, ModifierKeys.Shift);            // Shift+Home: from End's item back to the start
            Assert.Equal(5000, list.SelectedItems.Count);

            list.SelectedItem = items[10];
            panel.GoToEdge(list, 10, ModifierKeys.None);            // anchor on item 10
            panel.GoToEdge(list, 4999, ModifierKeys.Shift);         // Shift+End
            Assert.Equal(4990, list.SelectedItems.Count);
            Assert.Contains(items[10], list.SelectedItems.Cast<string>());
            Assert.DoesNotContain(items[9], list.SelectedItems.Cast<string>());
        });
    }

    [Fact]
    public void MovingItemsKeepsEveryTileInItsPlace()
    {
        RunSta(() =>
        {
            var items = new ObservableCollection<string>(Enumerable.Range(0, 400).Select(i => $"item {i}"));
            var (list, panel) = MakeTileList(items, Orientation.Horizontal, itemWidth: 100, itemHeight: 50, new Size(520, 300));

            // Scroll so the tiles on screen do not start at item 0 (row 20 = item 100).
            panel.SetVerticalOffset(1000);
            list.UpdateLayout();
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(105));

            items.Move(105, 112);   // inside the tiles on screen
            list.UpdateLayout();
            AssertTilesShowTheirItems(list);
            AssertBoundsMatchTiles(list, panel);

            items.Move(103, 350);   // from the screen to far below
            list.UpdateLayout();
            AssertTilesShowTheirItems(list);
            AssertBoundsMatchTiles(list, panel);

            items.Move(5, 108);     // from far above onto the screen
            list.UpdateLayout();
            AssertTilesShowTheirItems(list);
            AssertBoundsMatchTiles(list, panel);
        });
    }

    [Fact]
    public async Task SwitchingBetweenViewsWithTheSameIconSizeDoesNotReadTheFolderAgain()
    {
        Directory.CreateDirectory(_root);
        for (int i = 0; i < 3; i++)
            File.WriteAllText(Path.Combine(_root, $"file_{i}.txt"), "x");

        var paths = new AppPathsService(Path.Combine(_root, "_app"));
        var logger = new StructuredLogger(paths);
        var settings = new SettingsService(paths, logger);
        settings.Load();
        using var tab = new BrowserTabViewModel(new FileBrowserService(new ShellIntegrationService(), logger), settings, BrowserViewMode.Details);
        Assert.True(await tab.NavigateAsync(_root));

        int loads = 0;
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BrowserTabViewModel.IsLoading) && tab.IsLoading)
                loads++;
        };

        tab.ViewMode = BrowserViewMode.List;
        tab.ViewMode = BrowserViewMode.SmallIcons;
        tab.ViewMode = BrowserViewMode.Details;
        Assert.Equal(0, loads); // all 16 px icons: the rows already have them

        tab.ViewMode = BrowserViewMode.LargeIcons; // needs 32 px icons
        Assert.Equal(1, loads);
        await WaitUntil(() => !tab.IsLoading);

        tab.ViewMode = BrowserViewMode.Thumbnails;
        Assert.Equal(1, loads);
        Assert.Equal(4, tab.DisplayedItems.Count); // 3 files + the _app folder
    }

    [Fact]
    public void UnexpectedErrorBoxAlwaysSaysWhatHappenedAndWhereTheLogIs()
    {
        string empty = App.UnexpectedErrorText(new TargetInvocationException(new InvalidOperationException("")), @"C:\Data\Logs");
        Assert.Contains("InvalidOperationException: (no further details)", empty);
        Assert.Contains(@"C:\Data\Logs", empty);

        string plain = App.UnexpectedErrorText(new IOException("The disk is full."), @"C:\Data\Logs");
        Assert.Contains("IOException: The disk is full.", plain);
    }

    // ─── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>The panel scrolls the Windows "lines per notch" setting relative to the default of 3.</summary>
    private static double WheelLinesScale => SystemParameters.WheelScrollLines > 0 ? SystemParameters.WheelScrollLines / 3.0 : 1;

    /// <summary>Every tile that exists shows the item at its index, and there is one tile per index.</summary>
    private static void AssertTilesShowTheirItems(ListView list)
    {
        int tiles = 0;
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not ListViewItem tile)
                continue;

            Assert.Equal(list.Items[i], list.ItemContainerGenerator.ItemFromContainer(tile));
            Assert.Same(list.Items[i], tile.Content);
            tiles++;
        }

        Assert.True(tiles > 0);
        Assert.Equal(tiles, CountTiles(list));
    }

    private static (ListView List, VirtualizingWrapPanel Panel) MakeTileList(
        IReadOnlyList<string> items, Orientation orientation, double itemWidth, double itemHeight, Size size, double tileHeight = double.NaN)
    {
        var panelFactory = new FrameworkElementFactory(typeof(VirtualizingWrapPanel));
        panelFactory.SetValue(VirtualizingWrapPanel.OrientationProperty, orientation);
        panelFactory.SetValue(VirtualizingWrapPanel.ItemWidthProperty, itemWidth);
        panelFactory.SetValue(VirtualizingWrapPanel.ItemHeightProperty, itemHeight);

        var tileStyle = new Style(typeof(ListViewItem));
        tileStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(3)));
        if (!double.IsNaN(tileHeight))
            tileStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, tileHeight - 6));

        var list = new ListView
        {
            Width = size.Width,
            Height = size.Height,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            ItemsPanel = new ItemsPanelTemplate(panelFactory),
            ItemContainerStyle = tileStyle,
            ItemsSource = items
        };
        ScrollViewer.SetCanContentScroll(list, true);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        bool horizontal = orientation == Orientation.Horizontal;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden);
        ScrollViewer.SetVerticalScrollBarVisibility(list, horizontal ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled);

        // The list builds its template and panel only inside a window; this one stays off screen.
        var window = new Window
        {
            Content = list,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Left = -20000,
            Top = -20000
        };
        window.Show();
        list.UpdateLayout();

        var panel = FindDescendant<VirtualizingWrapPanel>(list) ?? throw new InvalidOperationException("No tile panel.");
        return (list, panel);
    }

    /// <summary>The panel's computed bounds of every existing tile match where the tile really is.</summary>
    private static void AssertBoundsMatchTiles(ListView list, VirtualizingWrapPanel panel)
    {
        int checkedTiles = 0;
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement tile)
                continue;

            Rect actual = tile.TransformToAncestor(panel).TransformBounds(new Rect(tile.RenderSize));
            actual.Offset(panel.ScrollOffset);
            Rect computed = panel.ItemBounds(i);
            Assert.Equal(computed.X, actual.X, 1);
            Assert.Equal(computed.Y, actual.Y, 1);
            Assert.Equal(computed.Width, actual.Width, 1);
            Assert.Equal(computed.Height, actual.Height, 1);
            checkedTiles++;
        }

        Assert.True(checkedTiles > 0);
    }

    private static int CountTiles(DependencyObject root)
    {
        int count = 0;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            count += child is ListViewItem ? 1 : CountTiles(child);
        }
        return count;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;
            if (FindDescendant<T>(child) is { } nested)
                return nested;
        }
        return null;
    }

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The UI thread did not finish.");
        if (failure is not null)
            throw new Xunit.Sdk.XunitException($"On the UI thread: {failure}");
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(condition());
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }
}
