namespace OrbitFileManager.ViewModels;

/// <summary>
/// The order of F5's reloads: the tabs on screen first, every other tab right after. UI thread only (no
/// ConfigureAwait(false): the tabs must be touched on the thread that owns them).
/// </summary>
public static class WorkspaceRefresh
{
    /// <summary>Longest the other tabs wait for the shown ones: a shown tab on an offline share must not keep them stale.</summary>
    public static readonly TimeSpan OthersAfter = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Tabs not on screen reloaded at once. Nothing waits for them, and each finished load sorts and decorates its
    /// items on the UI thread, so a burst of them would hold up the window (and a held F5 repeats it).
    /// </summary>
    public const int MaxOthersAtOnce = 3;

    /// <summary>
    /// Reloads the shown tabs at once and every other tab once those are done (or after <paramref name="othersAfter"/>),
    /// at most <see cref="MaxOthersAtOnce"/> at a time. Both lists are copied here, before anything awaits, so tabs
    /// opened, closed or moved meanwhile cannot break the walk; a tab closed meanwhile is skipped.
    /// </summary>
    /// <returns>The shown tabs' reloads, and the other tabs' reloads (which start later).</returns>
    public static (Task Shown, Task Others) Start(
        IEnumerable<BrowserTabViewModel> shown,
        IEnumerable<BrowserTabViewModel> all,
        Func<BrowserTabViewModel, Task> reload,
        TimeSpan othersAfter)
    {
        var shownList = shown.Distinct().ToList();
        var others = all.Distinct().Where(t => !shownList.Contains(t)).ToList();
        Task shownTask = Task.WhenAll(shownList.Where(t => !t.IsClosed).Select(reload).ToList());
        return (shownTask, ReloadOthersAsync(shownTask, others, reload, othersAfter));
    }

    private static async Task ReloadOthersAsync(
        Task shownTask, List<BrowserTabViewModel> others, Func<BrowserTabViewModel, Task> reload, TimeSpan after)
    {
        if (others.Count == 0)
            return;

        await Task.WhenAny(shownTask, Task.Delay(after)); // a failed shown reload releases them too

        var started = new List<Task>(others.Count);
        var running = new List<Task>(MaxOthersAtOnce);
        foreach (var tab in others)
        {
            if (running.Count >= MaxOthersAtOnce)
                running.Remove(await Task.WhenAny(running));
            if (tab.IsClosed)
                continue; // closed while F5 waited
            Task load = reload(tab);
            started.Add(load);
            running.Add(load);
        }

        await Task.WhenAll(started); // every reload ends before a failure is reported
    }
}
