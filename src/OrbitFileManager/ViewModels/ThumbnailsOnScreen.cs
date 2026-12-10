using System.Collections.Specialized;
using System.ComponentModel;

namespace OrbitFileManager.ViewModels;

/// <summary>
/// Thumbnails are made for the tabs on screen only: each pane's active tab, the right pane's only in dual-pane mode.
/// A tab switch, a closed or added tab and the dual-pane switch stop hidden and closed tabs' jobs and let the tabs on
/// screen finish theirs. UI thread only.
/// </summary>
public sealed class ThumbnailsOnScreen : IDisposable
{
    private readonly BrowserPaneViewModel _left;
    private readonly BrowserPaneViewModel _right;
    private readonly Func<bool> _isDualPane;

    public TabThumbnailJobs Jobs { get; }

    public ThumbnailsOnScreen(BrowserPaneViewModel left, BrowserPaneViewModel right, Func<bool> isDualPane, TabThumbnailJobs jobs)
    {
        _left = left;
        _right = right;
        _isDualPane = isDualPane;
        Jobs = jobs;
        foreach (var pane in new[] { left, right })
        {
            pane.PropertyChanged += OnPanePropertyChanged;
            pane.Tabs.CollectionChanged += OnPaneTabsChanged;
        }
    }

    /// <summary>
    /// The tabs on screen. An ActiveTab already removed from its pane does not count (closing a tab removes it first
    /// and picks the next active tab afterwards).
    /// </summary>
    public static List<BrowserTabViewModel> ShownTabs(BrowserPaneViewModel left, BrowserPaneViewModel right, bool isDualPane)
    {
        var shown = new List<BrowserTabViewModel>(2);
        if (left.ActiveTab is { } l && left.Tabs.Contains(l))
            shown.Add(l);
        if (isDualPane && right.ActiveTab is { } r && right.Tabs.Contains(r))
            shown.Add(r);
        return shown;
    }

    public List<BrowserTabViewModel> ShownTabs() => ShownTabs(_left, _right, _isDualPane());

    /// <summary>The tab's items were listed again (a load, a delete, a view change, a search's end).</summary>
    public void ItemsChanged(BrowserTabViewModel tab) => Jobs.Restart(tab, ShownTabs().Contains(tab));

    /// <summary>The tab left Thumbnails: stop now, not once the folder is read again for the new view.</summary>
    public void Stop(BrowserTabViewModel tab) => Jobs.Stop(tab);

    /// <summary>Hidden and closed tabs stop; the tabs on screen finish their thumbnails.</summary>
    public void Sync() => Jobs.Sync(ShownTabs(), _left.Tabs.Concat(_right.Tabs).ToList());

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BrowserPaneViewModel.ActiveTab))
            Sync();
    }

    private void OnPaneTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Sync();

    public void Dispose()
    {
        foreach (var pane in new[] { _left, _right })
        {
            pane.PropertyChanged -= OnPanePropertyChanged;
            pane.Tabs.CollectionChanged -= OnPaneTabsChanged;
        }
        Jobs.StopAll();
    }
}
