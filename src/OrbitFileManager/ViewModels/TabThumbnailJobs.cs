using OrbitFileManager.Models;
using OrbitFileManager.Utilities;

namespace OrbitFileManager.ViewModels;

/// <summary>
/// One thumbnail job per tab, so one tab's load no longer cancels another tab's thumbnails. Only the tab's own new
/// listing replaces its job; the job stops when the tab leaves Thumbnails, is hidden or is closed, and a tab shown
/// again finishes what it is missing (items keep the thumbnails already made). A job that ran to its end is not run
/// again until the tab's items are listed again: retrying the files that gave no thumbnail on every tab action would
/// cost a disk (or network) round trip each. ThumbnailService's shared gate caps the work across all jobs.
/// UI thread only.
/// </summary>
public sealed class TabThumbnailJobs
{
    private readonly Func<IReadOnlyList<FileEntryItem>, CancellationToken, Task> _populate;
    private readonly Dictionary<BrowserTabViewModel, CancellationTokenSource> _jobs = [];
    private readonly HashSet<BrowserTabViewModel> _complete = [];

    public TabThumbnailJobs(Func<IReadOnlyList<FileEntryItem>, CancellationToken, Task> populate) => _populate = populate;

    public bool IsRunning(BrowserTabViewModel tab) => _jobs.ContainsKey(tab);

    /// <summary>The tabs this class still refers to (running or finished jobs).</summary>
    public int TrackedTabCount => _jobs.Keys.Concat(_complete).Distinct().Count();

    /// <summary>The tab's items were listed again: start over on them if it is shown, else stop.</summary>
    public void Restart(BrowserTabViewModel tab, bool shown)
    {
        _complete.Remove(tab);
        Stop(tab);
        if (shown && Wanted(tab))
            Start(tab);
    }

    /// <summary>The tab is on screen: finish its thumbnails unless its job is running or already ran to its end.</summary>
    public void EnsureRunning(BrowserTabViewModel tab)
    {
        if (!Wanted(tab))
        {
            Stop(tab);
            return;
        }

        if (!_jobs.ContainsKey(tab) && !_complete.Contains(tab))
            Start(tab);
    }

    public void Stop(BrowserTabViewModel tab)
    {
        if (_jobs.Remove(tab, out var cts))
            CancellationHelper.SafeCancel(cts); // the job disposes its own source
    }

    /// <summary>
    /// Tabs not in <paramref name="shown"/> stop, tabs no longer in <paramref name="open"/> are forgotten (a closing tab
    /// is removed from its pane before it is disposed), and the shown tabs finish their thumbnails.
    /// </summary>
    public void Sync(IReadOnlyCollection<BrowserTabViewModel> shown, IReadOnlyCollection<BrowserTabViewModel> open)
    {
        foreach (var tab in _jobs.Keys.Where(t => !shown.Contains(t)).ToList())
            Stop(tab);
        _complete.RemoveWhere(t => t.IsClosed || !open.Contains(t));
        foreach (var tab in shown)
            EnsureRunning(tab);
    }

    public void StopAll()
    {
        foreach (var tab in _jobs.Keys.ToList())
            Stop(tab);
        _complete.Clear();
    }

    // A running search adds rows as it goes; its end lists them again (and starts the job).
    private static bool Wanted(BrowserTabViewModel tab) =>
        !tab.IsClosed && !tab.IsSearching && tab.ViewMode == BrowserViewMode.Thumbnails;

    private void Start(BrowserTabViewModel tab)
    {
        var cts = new CancellationTokenSource();
        _jobs[tab] = cts; // before RunAsync: a job with nothing to do ends synchronously and must find itself
        _ = RunAsync(tab, Snapshot(tab), cts);
    }

    /// <summary>The rows shown first, then the items a quick filter hides: clearing the filter does not list the
    /// folder again, so they would otherwise stay icons until a reload.</summary>
    private static List<FileEntryItem> Snapshot(BrowserTabViewModel tab)
    {
        var items = tab.DisplayedItems.ToList();
        var all = tab.GetAllLoadedItems();
        if (all.Count != items.Count)
        {
            var listed = new HashSet<FileEntryItem>(items, ReferenceEqualityComparer.Instance);
            items.AddRange(all.Where(i => !listed.Contains(i)));
        }
        return items;
    }

    private async Task RunAsync(BrowserTabViewModel tab, List<FileEntryItem> snapshot, CancellationTokenSource cts)
    {
        bool ranToEnd = false;
        try
        {
            // No ConfigureAwait(false): the rest runs on the UI thread, the only one touching the dictionaries.
            await _populate(snapshot, cts.Token);
            ranToEnd = !cts.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (_jobs.TryGetValue(tab, out var current) && ReferenceEquals(current, cts))
            {
                _jobs.Remove(tab);
                if (ranToEnd)
                    _complete.Add(tab);
            }
            cts.Dispose();
        }
    }
}
