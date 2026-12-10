using OrbitFileManager.Controls;
using OrbitFileManager.Utilities;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>
/// The file lists are shared by every tab: a tab switch, a view switch or a reload swaps the rows inside the same
/// list. WPF reports the highlight those rows take with them as a deselection; <see cref="ListSelectionRules"/> tells
/// that apart from a user's deselect, so the tab entered keeps its own selection.
/// </summary>
public sealed class ListSelectionRulesTests
{
    private sealed class Row(string name)
    {
        public string Name { get; } = name;
        public override string ToString() => Name;
    }

    [Fact]
    public void RowsLeavingTheListAreNotAUserDeselection() => RunSta(() =>
    {
        var a = new ObservableCollection<Row>(new Row[] { new("a0"), new("a1"), new("a2") });
        var list = new ListView { SelectionMode = SelectionMode.Extended, ItemsSource = a, Width = 200, Height = 200 };
        var seen = new List<bool>();
        list.SelectionChanged += (_, e) => seen.Add(ListSelectionRules.RowsLeftTheList(e, list));
        var window = new Window
        {
            Content = list,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Left = -20000,
            Top = -20000,
            Width = 220,
            Height = 220
        };
        window.Show();
        try
        {
            List<bool> Take()
            {
                var taken = seen.ToList();
                seen.Clear();
                return taken;
            }

            // 1. The user selects a row.
            list.SelectedItems.Add(a[1]);
            Assert.Equal(new[] { false }, Take());

            // 2. Another tab's rows are swapped in: WPF reports the old row as unselected (the root of the wiped tab).
            var b = new ObservableCollection<Row>(new Row[] { new("b0"), new("b1"), new("b2") });
            list.ItemsSource = b;
            var swap = Take();
            Assert.NotEmpty(swap);
            Assert.All(swap, x => Assert.True(x));

            // 3. Ctrl+click on a selected row: a user's deselect of a row still listed.
            list.SelectedItems.Add(b[0]);
            Assert.Equal(new[] { false }, Take());
            list.SelectedItems.Remove(b[0]);
            Assert.Equal(new[] { false }, Take());

            // A click on empty space clears rows that are still listed: also the user's.
            list.SelectedItems.Add(b[1]);
            list.SelectedItems.Add(b[2]);
            Take();
            list.SelectedItems.Clear();
            var cleared = Take();
            Assert.NotEmpty(cleared);
            Assert.All(cleared, x => Assert.False(x));

            // 4. A reload replaces the rows with new instances in one Reset, raised after the new rows are in.
            var reloaded = new BulkObservableCollection<Row>();
            reloaded.ReplaceAll([new("c0"), new("c1")]);
            list.ItemsSource = reloaded;
            Take();
            list.SelectedItems.Add(reloaded[0]);
            Assert.Equal(new[] { false }, Take());
            reloaded.ReplaceAll([new("c0"), new("c1"), new("c2")]);
            var reset = Take();
            Assert.NotEmpty(reset);
            Assert.All(reset, x => Assert.True(x));

            // 5. A view switch: the list that is hidden now loses its rows.
            list.SelectedItems.Add(reloaded[2]);
            Take();
            list.ItemsSource = null;
            var hidden = Take();
            Assert.NotEmpty(hidden);
            Assert.All(hidden, x => Assert.True(x));
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>
    /// Keyboard focus that follows into the list on a tab switch must not move a remembered scroll position. Focusing a
    /// row brings it into view, and the lists create rows just outside the visible part, so "the row exists" is not "the
    /// row is on screen".
    /// </summary>
    [Fact]
    public void FocusGoesToARowOnlyWhenItIsWhollyOnScreen() => RunSta(() =>
    {
        // Thumbnails: 148 x 144 tiles; 400 px (398 inside the list's padding) shows two whole lines and part of a third.
        var tiles = Enumerable.Range(0, 300).Select(i => new Row($"t{i}")).ToList();
        var (thumbs, thumbsWindow) = ShowList(tiles, TilePanel(Orientation.Horizontal, 148, 144), new Size(600, 400),
            ScrollBarVisibility.Disabled, ScrollBarVisibility.Hidden);
        try
        {
            var panel = FindDescendant<VirtualizingWrapPanel>(thumbs)!;
            int perLine = (int)(panel.ViewportWidth / 148);
            panel.SetVerticalOffset(144 * 10);
            thumbs.UpdateLayout();
            Row top = tiles[10 * perLine];
            var topTile = Assert.IsType<ListViewItem>(thumbs.ItemContainerGenerator.ContainerFromItem(top));
            Assert.Same(topTile, ListSelectionRules.RowToFocus(thumbs, top, mayScroll: false));

            // One wheel notch further down: that line is just above the visible part, and its tiles still exist.
            panel.SetVerticalOffset(144 * 11);
            thumbs.UpdateLayout();
            Assert.Same(topTile, thumbs.ItemContainerGenerator.ContainerFromItem(top));
            Assert.Null(ListSelectionRules.RowToFocus(thumbs, top, mayScroll: false));
            Assert.Same(topTile, ListSelectionRules.RowToFocus(thumbs, top, mayScroll: true));
            // The line cut off at the bottom does not qualify; the last tile of the whole line above it does.
            Assert.NotNull(thumbs.ItemContainerGenerator.ContainerFromItem(tiles[13 * perLine]));
            Assert.Null(ListSelectionRules.RowToFocus(thumbs, tiles[13 * perLine], mayScroll: false));
            Assert.NotNull(ListSelectionRules.RowToFocus(thumbs, tiles[13 * perLine - 1], mayScroll: false));
            Assert.Null(ListSelectionRules.RowToFocus(thumbs, tiles[299], mayScroll: true)); // never created
            Assert.Null(ListSelectionRules.RowToFocus(thumbs, null, mayScroll: true));

            // Why it matters: focusing the tile brings it into view, which scrolls the list back by a line.
            topTile.BringIntoView();
            thumbs.UpdateLayout();
            Assert.Equal(144 * 10, panel.VerticalOffset, 1);
        }
        finally
        {
            thumbsWindow.Close();
        }

        // List view scrolls sideways: a column just left of the visible part is not on screen.
        var names = Enumerable.Range(0, 300).Select(i => new Row($"l{i}")).ToList();
        var (compact, compactWindow) = ShowList(names, TilePanel(Orientation.Vertical, 220, 30), new Size(700, 300),
            ScrollBarVisibility.Hidden, ScrollBarVisibility.Disabled);
        try
        {
            var panel = FindDescendant<VirtualizingWrapPanel>(compact)!;
            int perColumn = (int)(panel.ViewportHeight / 30);
            panel.SetHorizontalOffset(220 * 6);
            compact.UpdateLayout();
            Assert.NotNull(compact.ItemContainerGenerator.ContainerFromItem(names[5 * perColumn]));
            Assert.Null(ListSelectionRules.RowToFocus(compact, names[5 * perColumn], mayScroll: false));
            Assert.NotNull(ListSelectionRules.RowToFocus(compact, names[6 * perColumn], mayScroll: false));
        }
        finally
        {
            compactWindow.Close();
        }

        // Details: rows wider than the list still count as on screen (bringing a row into view never scrolls sideways),
        // but a row cut off at the bottom, or one kept just above the visible rows, does not.
        var rows = Enumerable.Range(0, 300).Select(i => new Row($"r{i}")).ToList();
        var rowStyle = new Style(typeof(ListViewItem));
        rowStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, 20.0));
        rowStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, 1500.0));
        var (details, detailsWindow) = ShowList(rows, new ItemsPanelTemplate(new FrameworkElementFactory(typeof(DetailsRowsPanel))),
            new Size(400, 300), ScrollBarVisibility.Hidden, ScrollBarVisibility.Hidden, rowStyle);
        try
        {
            var sv = FindDescendant<ScrollViewer>(details)!;
            sv.ScrollToVerticalOffset(100);
            details.UpdateLayout();
            Assert.Equal(100, sv.VerticalOffset, 1);
            Assert.NotNull(ListSelectionRules.RowToFocus(details, rows[100], mayScroll: false));
            Assert.NotNull(ListSelectionRules.RowToFocus(details, rows[113], mayScroll: false));
            Assert.NotNull(details.ItemContainerGenerator.ContainerFromItem(rows[114]));
            Assert.Null(ListSelectionRules.RowToFocus(details, rows[114], mayScroll: false));
            // The row kept above the visible ones is made in a later, lower-priority pass.
            details.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            Assert.NotNull(details.ItemContainerGenerator.ContainerFromItem(rows[99]));
            Assert.Null(ListSelectionRules.RowToFocus(details, rows[99], mayScroll: false));
            Assert.NotNull(ListSelectionRules.RowToFocus(details, rows[99], mayScroll: true));
        }
        finally
        {
            detailsWindow.Close();
        }
    });

    private static ItemsPanelTemplate TilePanel(Orientation orientation, double itemWidth, double itemHeight)
    {
        var factory = new FrameworkElementFactory(typeof(VirtualizingWrapPanel));
        factory.SetValue(VirtualizingWrapPanel.OrientationProperty, orientation);
        factory.SetValue(VirtualizingWrapPanel.ItemWidthProperty, itemWidth);
        factory.SetValue(VirtualizingWrapPanel.ItemHeightProperty, itemHeight);
        return new ItemsPanelTemplate(factory);
    }

    /// <summary>A virtualizing list in an off-screen window (the list builds its template and panel only inside one).</summary>
    private static (ListView List, Window Window) ShowList(IReadOnlyList<Row> items, ItemsPanelTemplate panel, Size size,
        ScrollBarVisibility horizontal, ScrollBarVisibility vertical, Style? rowStyle = null)
    {
        var list = new ListView
        {
            Width = size.Width,
            Height = size.Height,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            ItemsPanel = panel,
            ItemsSource = items
        };
        if (rowStyle is not null)
            list.ItemContainerStyle = rowStyle;
        ScrollViewer.SetCanContentScroll(list, true);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        // Hidden bars still scroll; they keep the visible part a known size.
        ScrollViewer.SetHorizontalScrollBarVisibility(list, horizontal);
        ScrollViewer.SetVerticalScrollBarVisibility(list, vertical);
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
        return (list, window);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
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
}
