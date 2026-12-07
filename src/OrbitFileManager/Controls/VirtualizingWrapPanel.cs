using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace OrbitFileManager.Controls;

/// <summary>
/// Items panel of the tile views (List, Small icons, Large icons, Thumbnails): a wrap panel that only creates the
/// tiles that are on screen (plus one line before and after).
/// </summary>
/// <remarks>
/// A plain WrapPanel builds every tile of the folder. A 5,000-file folder took 5–10 s to show in an icon view, and
/// switching views built them twice. Every tile of a view has the same size (<see cref="ItemWidth"/> ×
/// <see cref="ItemHeight"/>; a missing one is measured from the first tile), so the position of any item follows
/// from its index and nothing off screen needs to exist.
/// <para>
/// <see cref="Orientation"/> works like WrapPanel's: Horizontal fills rows left to right and scrolls down;
/// Vertical fills columns top to bottom and scrolls sideways (the List view), where the mouse wheel then also
/// scrolls sideways.
/// </para>
/// <para>
/// Home/End are handled here. The list's own handling scrolls up or down and then picks a tile that exists, which
/// in the sideways List view was a tile next to the screen (item 1955 instead of 0), and even with the last tile
/// created it stopped a few items short. Like the list: Home/End select the first/last item, Shift extends the
/// selection from the anchor, Ctrl only moves the focus.
/// </para>
/// </remarks>
public sealed class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty ItemWidthProperty = DependencyProperty.Register(
        nameof(ItemWidth), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemHeightProperty = DependencyProperty.Register(
        nameof(ItemHeight), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty OrientationProperty = StackPanel.OrientationProperty.AddOwner(
        typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(Orientation.Horizontal, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Width of every tile slot, margins included. NaN: measured from the first tile.</summary>
    public double ItemWidth
    {
        get => (double)GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    /// <summary>Height of every tile slot, margins included. NaN: measured from the first tile.</summary>
    public double ItemHeight
    {
        get => (double)GetValue(ItemHeightProperty);
        set => SetValue(ItemHeightProperty, value);
    }

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    private Size _extent;
    private Size _viewport;
    private Point _offset;
    private Size _slot = new(1, 1);
    private Size? _measuredSlot;
    private int _perLine = 1;

    private bool IsHorizontal => Orientation == Orientation.Horizontal;

    // The list this panel lays out; its PreviewMouseWheel / PreviewKeyDown are watched (see HookOwner).
    private ItemsControl? _owner;
    // How far the wheel turned in the event being handled, in notches (a touchpad sends small fractions).
    private double _wheelNotches = 1;

    /// <summary>How far the tiles are scrolled; panel coordinates plus this are positions in the whole layout.</summary>
    public Vector ScrollOffset => new(_offset.X, _offset.Y);

    /// <summary>
    /// The bounds item <paramref name="index"/> has (or would have) as a tile, in the whole layout: panel coordinates
    /// with nothing scrolled. Margins of the tile are left out, as they are for a tile that exists.
    /// </summary>
    public Rect ItemBounds(int index)
    {
        Rect slot = SlotInLayout(index);
        Thickness margin = InternalChildren.Count > 0 && InternalChildren[0] is FrameworkElement first ? first.Margin : default;
        double width = Math.Max(0, slot.Width - margin.Left - margin.Right);
        double height = Math.Max(0, slot.Height - margin.Top - margin.Bottom);
        return new Rect(slot.X + margin.Left, slot.Y + margin.Top, width, height);
    }

    private Rect SlotInLayout(int index)
    {
        int line = index / _perLine;
        int inLine = index % _perLine;
        return IsHorizontal
            ? new Rect(inLine * _slot.Width, line * _slot.Height, _slot.Width, _slot.Height)
            : new Rect(line * _slot.Width, inLine * _slot.Height, _slot.Width, _slot.Height);
    }

    // ─── Layout ─────────────────────────────────────────────────────────────────

    protected override Size MeasureOverride(Size availableSize)
    {
        ItemsControl? owner = ItemsControl.GetItemsOwner(this);
        int count = owner?.Items.Count ?? 0;
        HookOwner(owner);

        // Touching InternalChildren first makes sure the generator is hooked up.
        UIElementCollection children = InternalChildren;
        IItemContainerGenerator generator = ItemContainerGenerator;
        if (generator is null)
            return default;

        _slot = ResolveSlot(count, generator);

        bool horizontal = IsHorizontal;
        double across = horizontal ? availableSize.Width : availableSize.Height;
        double slotAcross = horizontal ? _slot.Width : _slot.Height;
        double slotAlong = horizontal ? _slot.Height : _slot.Width;
        _perLine = double.IsInfinity(across) ? Math.Max(1, count) : Math.Max(1, (int)Math.Floor(across / slotAcross));
        int lines = count == 0 ? 0 : (count + _perLine - 1) / _perLine;

        Size extent = horizontal
            ? new Size(Math.Min(count, _perLine) * _slot.Width, lines * _slot.Height)
            : new Size(lines * _slot.Width, Math.Min(count, _perLine) * _slot.Height);
        Size viewport = new(
            double.IsInfinity(availableSize.Width) ? extent.Width : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? extent.Height : availableSize.Height);
        UpdateScrollInfo(extent, viewport);

        int first = 0, last = -1;
        if (count > 0)
        {
            double along = horizontal ? _offset.Y : _offset.X;
            double visibleAlong = horizontal ? _viewport.Height : _viewport.Width;
            // One extra line before and after, so arrow keys find the next tile before it scrolls in.
            int firstLine = Math.Max(0, (int)Math.Floor(along / slotAlong) - 1);
            int lastLine = Math.Min(lines - 1, (int)Math.Ceiling((along + visibleAlong) / slotAlong));
            first = Math.Min(count - 1, firstLine * _perLine);
            last = Math.Min(count - 1, (lastLine + 1) * _perLine - 1);
        }

        if (last >= first)
        {
            GeneratorPosition start = generator.GeneratorPositionFromIndex(first);
            int childIndex = start.Offset == 0 ? start.Index : start.Index + 1;
            using (generator.StartAt(start, GeneratorDirection.Forward, allowStartAtRealizedItem: true))
            {
                for (int index = first; index <= last; index++, childIndex++)
                {
                    if (generator.GenerateNext(out bool isNew) is not UIElement child)
                        break;

                    if (isNew)
                    {
                        if (childIndex >= children.Count)
                            AddInternalChild(child);
                        else
                            InsertInternalChild(childIndex, child);
                        generator.PrepareItemContainer(child);
                    }

                    child.Measure(_slot);
                }
            }
        }

        RemoveTilesOutside(first, last, generator);

        return new Size(
            double.IsInfinity(availableSize.Width) ? extent.Width : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? extent.Height : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        IItemContainerGenerator? generator = ItemContainerGenerator;
        if (generator is null)
            return finalSize;

        UIElementCollection children = InternalChildren;
        for (int i = 0; i < children.Count; i++)
        {
            int index = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index < 0)
                continue;

            Rect slot = SlotInLayout(index);
            slot.Offset(-_offset.X, -_offset.Y);
            children[i].Arrange(slot);
        }

        return finalSize;
    }

    /// <summary>Slot size: the set ItemWidth/ItemHeight, or what the first tile measures for a missing one.</summary>
    private Size ResolveSlot(int count, IItemContainerGenerator generator)
    {
        double width = ItemWidth, height = ItemHeight;
        if (!double.IsNaN(width) && !double.IsNaN(height))
            return new Size(Math.Max(1, width), Math.Max(1, height));

        if (_measuredSlot is not { } measured)
        {
            measured = new Size(double.IsNaN(width) ? 100 : width, double.IsNaN(height) ? 30 : height);
            if (count > 0)
            {
                GeneratorPosition position = generator.GeneratorPositionFromIndex(0);
                int childIndex = position.Offset == 0 ? position.Index : position.Index + 1;
                using (generator.StartAt(position, GeneratorDirection.Forward, allowStartAtRealizedItem: true))
                {
                    if (generator.GenerateNext(out bool isNew) is UIElement probe)
                    {
                        if (isNew)
                        {
                            if (childIndex >= InternalChildren.Count)
                                AddInternalChild(probe);
                            else
                                InsertInternalChild(childIndex, probe);
                            generator.PrepareItemContainer(probe);
                        }

                        probe.Measure(new Size(
                            double.IsNaN(width) ? double.PositiveInfinity : width,
                            double.IsNaN(height) ? double.PositiveInfinity : height));
                        measured = new Size(
                            double.IsNaN(width) ? probe.DesiredSize.Width : width,
                            double.IsNaN(height) ? probe.DesiredSize.Height : height);
                        _measuredSlot = measured;
                    }
                }
            }
        }

        return new Size(Math.Max(1, measured.Width), Math.Max(1, measured.Height));
    }

    /// <summary>Drops the tiles outside <paramref name="first"/>..<paramref name="last"/>, except one that has focus.</summary>
    private void RemoveTilesOutside(int first, int last, IItemContainerGenerator generator)
    {
        UIElementCollection children = InternalChildren;
        for (int i = children.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            int index = generator.IndexFromGeneratorPosition(position);
            if (index >= first && index <= last)
                continue;

            // The focused tile stays (off screen), or keyboard focus would fall out of the list when it scrolls away.
            if (index >= 0 && children[i].IsKeyboardFocusWithin)
                continue;

            generator.Remove(position, 1);
            RemoveInternalChildRange(i, 1);
        }
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
                RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Move:
                // The tile is still where the item was before the move.
                RemoveInternalChildRange(args.OldPosition.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Reset:
                _measuredSlot = null; // the tiles are new; measure one again (font or template may have changed)
                break;
        }

        base.OnItemsChanged(sender, args);
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int index)
    {
        ItemsControl? owner = ItemsControl.GetItemsOwner(this);
        if (owner is null || index < 0 || index >= owner.Items.Count)
            return;

        Rect slot = SlotInLayout(index);
        SetHorizontalOffset(ScrollToShow(_offset.X, _viewport.Width, slot.Left, slot.Right));
        SetVerticalOffset(ScrollToShow(_offset.Y, _viewport.Height, slot.Top, slot.Bottom));

        // Create the tile now: the list focuses or selects it right after this returns.
        UpdateLayout();
    }

    // ─── IScrollInfo ────────────────────────────────────────────────────────────

    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    private const double ArrowStep = 16;

    // A wheel notch moves about a row (at most 3 small rows, at least 120 px); in the List view it moves a column.
    // ScrollViewer calls MouseWheelUp/Down once per wheel event whatever its size, so the step is scaled by the
    // event's own delta (a touchpad sends many small ones) and by Windows' "lines per notch" (3 by default).
    private double WheelStepDown => Math.Min(_slot.Height * 3, Math.Max(_slot.Height, 120)) * TakeWheelScale();
    private double WheelStepSideways => _slot.Width * TakeWheelScale();

    private double TakeWheelScale()
    {
        double notches = _wheelNotches;
        _wheelNotches = 1; // a direct call (scrollbar code, tests) moves one notch
        int lines = SystemParameters.WheelScrollLines;
        double perNotch = lines > 0 ? lines / 3.0 : 1; // -1 = "one screen at a time": keep one notch
        return notches * perNotch;
    }

    private void HookOwner(ItemsControl? owner)
    {
        if (ReferenceEquals(owner, _owner))
            return;

        if (_owner is not null)
        {
            _owner.PreviewMouseWheel -= OnOwnerPreviewMouseWheel;
            _owner.PreviewKeyDown -= OnOwnerPreviewKeyDown;
        }

        _owner = owner;
        if (owner is not null)
        {
            owner.PreviewMouseWheel += OnOwnerPreviewMouseWheel;
            owner.PreviewKeyDown += OnOwnerPreviewKeyDown;
        }
    }

    private void OnOwnerPreviewMouseWheel(object sender, MouseWheelEventArgs e) =>
        _wheelNotches = Math.Clamp(Math.Abs(e.Delta) / (double)Mouse.MouseWheelDeltaForOneLine, 0.05, 10);

    private static readonly System.Reflection.PropertyInfo? AnchorItemProperty =
        typeof(ListBox).GetProperty("AnchorItem", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    private static readonly System.Reflection.MethodInfo? SetSelectedItemsMethod = typeof(ListBox).GetMethod(
        "SetSelectedItems", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
        [typeof(System.Collections.IEnumerable)]);

    // ListBox.AnchorItem returns an internal ItemInfo wrapper (item + container + index), but its setter
    // takes the plain item and wraps it itself; the setter throws unless the item's tile exists.
    private static object? GetAnchorItem(ListBox list)
    {
        object? info = AnchorItemProperty?.GetValue(list);
        if (info is null || info.GetType().DeclaringType != typeof(ItemsControl))
            return info;

        return info.GetType()
            .GetProperty("Item", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                                 System.Reflection.BindingFlags.NonPublic)
            ?.GetValue(info);
    }

    private static void SetAnchorItem(ListBox list, object item, int index)
    {
        if (AnchorItemProperty is not null && list.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem)
            AnchorItemProperty.SetValue(list, item);
    }

    private void OnOwnerPreviewKeyDown(object sender, KeyEventArgs e)
    {
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (e.Key is not (Key.Home or Key.End) || (modifiers & ModifierKeys.Alt) != 0 ||
            sender is not ListBox list || list.Items.Count == 0)
        {
            return;
        }

        // Only keys meant for the list itself (not a text box inside it).
        if (e.OriginalSource is not (ListBoxItem or ListBox))
            return;

        e.Handled = true;
        GoToEdge(list, e.Key == Key.Home ? 0 : list.Items.Count - 1, modifiers);
    }

    /// <summary>Home/End: show item <paramref name="index"/>, focus it and select like the list would.</summary>
    public void GoToEdge(ListBox list, int index, ModifierKeys modifiers)
    {
        BringIndexIntoView(index);
        object item = list.Items[index];
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;

        if (shift && list.SelectionMode != SelectionMode.Single)
        {
            // Extend from the anchor (the item the selection started from) to this end.
            object? anchor = GetAnchorItem(list);
            int from = anchor is null ? -1 : list.Items.IndexOf(anchor);
            if (from < 0 && list.SelectedItem is { } selected)
                from = list.Items.IndexOf(selected);
            if (from < 0)
            {
                from = index;
                SetAnchorItem(list, item, index);
            }

            var range = new List<object>(Math.Abs(from - index) + 1);
            for (int i = Math.Min(from, index); i <= Math.Max(from, index); i++)
                range.Add(list.Items[i]);

            if (SetSelectedItemsMethod is not null)
            {
                SetSelectedItemsMethod.Invoke(list, [range]);
            }
            else
            {
                list.SelectedItems.Clear();
                foreach (object o in range)
                    list.SelectedItems.Add(o);
            }
        }
        else if (!ctrl)
        {
            list.SelectedItem = item; // just this one
            if (list.SelectedItems.Count > 1)
            {
                list.SelectedItems.Clear();
                list.SelectedItems.Add(item);
            }
            SetAnchorItem(list, item, index);
        }

        (list.ItemContainerGenerator.ContainerFromIndex(index) as UIElement)?.Focus();
    }

    public void LineUp() => SetVerticalOffset(_offset.Y - ArrowStep);
    public void LineDown() => SetVerticalOffset(_offset.Y + ArrowStep);
    public void LineLeft() => SetHorizontalOffset(_offset.X - ArrowStep);
    public void LineRight() => SetHorizontalOffset(_offset.X + ArrowStep);
    public void PageUp() => SetVerticalOffset(_offset.Y - _viewport.Height);
    public void PageDown() => SetVerticalOffset(_offset.Y + _viewport.Height);
    public void PageLeft() => SetHorizontalOffset(_offset.X - _viewport.Width);
    public void PageRight() => SetHorizontalOffset(_offset.X + _viewport.Width);

    public void MouseWheelUp()
    {
        if (IsHorizontal)
            SetVerticalOffset(_offset.Y - WheelStepDown);
        else
            SetHorizontalOffset(_offset.X - WheelStepSideways);
    }

    public void MouseWheelDown()
    {
        if (IsHorizontal)
            SetVerticalOffset(_offset.Y + WheelStepDown);
        else
            SetHorizontalOffset(_offset.X + WheelStepSideways);
    }

    public void MouseWheelLeft() => SetHorizontalOffset(_offset.X - WheelStepSideways);
    public void MouseWheelRight() => SetHorizontalOffset(_offset.X + WheelStepSideways);

    public void SetHorizontalOffset(double offset)
    {
        double clamped = Clamp(offset, _extent.Width - _viewport.Width);
        if (Math.Abs(clamped - _offset.X) < 0.01)
            return;

        _offset.X = clamped;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public void SetVerticalOffset(double offset)
    {
        double clamped = Clamp(offset, _extent.Height - _viewport.Height);
        if (Math.Abs(clamped - _offset.Y) < 0.01)
            return;

        _offset.Y = clamped;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (rectangle.IsEmpty || visual is null || ReferenceEquals(visual, this) || !IsAncestorOf(visual))
            return Rect.Empty;

        Rect inPanel;
        try
        {
            inPanel = visual.TransformToAncestor(this).TransformBounds(rectangle);
        }
        catch (InvalidOperationException)
        {
            return Rect.Empty;
        }

        // Panel coordinates are already scrolled; the whole layout is panel + offset.
        double left = inPanel.Left + _offset.X, top = inPanel.Top + _offset.Y;
        SetHorizontalOffset(ScrollToShow(_offset.X, _viewport.Width, left, left + inPanel.Width));
        SetVerticalOffset(ScrollToShow(_offset.Y, _viewport.Height, top, top + inPanel.Height));

        return new Rect(left - _offset.X, top - _offset.Y, inPanel.Width, inPanel.Height);
    }

    /// <summary>The smallest scroll that shows start..end within a viewport of <paramref name="size"/>.</summary>
    private static double ScrollToShow(double offset, double size, double start, double end)
    {
        if (start < offset || end - start > size)
            return start;
        if (end > offset + size)
            return end - size;
        return offset;
    }

    private static double Clamp(double offset, double max) => Math.Max(0, Math.Min(offset, Math.Max(0, max)));

    private void UpdateScrollInfo(Size extent, Size viewport)
    {
        bool changed = extent != _extent || viewport != _viewport;
        _extent = extent;
        _viewport = viewport;

        // Keep the offset inside the new layout (a smaller folder, a wider window).
        var clamped = new Point(Clamp(_offset.X, extent.Width - viewport.Width), Clamp(_offset.Y, extent.Height - viewport.Height));
        if (clamped != _offset)
        {
            _offset = clamped;
            changed = true;
        }

        if (changed)
            ScrollOwner?.InvalidateScrollInfo();
    }
}
