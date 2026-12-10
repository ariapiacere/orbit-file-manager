using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace OrbitFileManager.Controls;

/// <summary>How a file list's selection events are read, and which row keyboard focus may land on.</summary>
public static class ListSelectionRules
{
    /// <summary>
    /// The event only reports rows that are no longer in the list: another tab's rows were swapped in, the view was
    /// switched, a reload replaced the items or a delete removed them. They took their highlight with them. That is not
    /// the user deselecting, and the tab sets its own selection for those cases. A user's deselect (Ctrl+click, a click
    /// on empty space) removes rows that are still listed.
    /// </summary>
    public static bool RowsLeftTheList(SelectionChangedEventArgs e, ItemsControl list) =>
        e.AddedItems.Count == 0 && e.RemovedItems.Count > 0 && !list.Items.Contains(e.RemovedItems[0]);

    /// <summary>
    /// The row (Details) or tile of <paramref name="item"/> to give keyboard focus, or null to focus the list itself.
    /// Focusing a row brings it into view. Unless the list may scroll to it anyway (<paramref name="mayScroll"/>), only a
    /// row wholly on screen qualifies: the tile panels keep a line just outside the visible part and the Details rows
    /// keep some above and below, and focusing one of those would move the list away from where the user left it.
    /// </summary>
    public static ListViewItem? RowToFocus(ListView list, object? item, bool mayScroll)
    {
        if (item is null || list.ItemContainerGenerator.ContainerFromItem(item) is not ListViewItem row)
            return null;
        return mayScroll || LiesWhollyInView(row) ? row : null;
    }

    /// <summary>
    /// The row lies inside the visible part of its list, measured in the panel that scrolls the list, the way that panel
    /// judges it when asked to bring the row into view. The Details rows only ever scroll up or down for that (see
    /// <see cref="DetailsRowsPanel"/>), so only their height counts.
    /// </summary>
    public static bool LiesWhollyInView(FrameworkElement row)
    {
        if (!row.IsVisible)
            return false;

        // A grouped list puts its rows inside group panels that do not scroll; the one that does has a ScrollOwner.
        DependencyObject? current = VisualTreeHelper.GetParent(row);
        while (current is not null && current is not IScrollInfo { ScrollOwner: not null })
            current = VisualTreeHelper.GetParent(current);
        if (current is not FrameworkElement panel)
            return false;

        // Well under a device pixel: layout rounding keeps a row that is cut off at least that far outside.
        const double tolerance = 0.1;
        Rect bounds = row.TransformToAncestor(panel).TransformBounds(new Rect(row.RenderSize));
        bool vertical = bounds.Top >= -tolerance && bounds.Bottom <= panel.ActualHeight + tolerance;
        return vertical && (panel is DetailsRowsPanel ||
                            (bounds.Left >= -tolerance && bounds.Right <= panel.ActualWidth + tolerance));
    }
}
