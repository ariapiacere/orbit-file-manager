using OrbitFileManager.Models;
using OrbitFileManager.Services.Search;
using OrbitFileManager.Utilities;
using System.Diagnostics;

namespace OrbitFileManager.ViewModels;

public enum SearchEnd
{
    /// <summary>Every location was searched.</summary>
    Completed,

    /// <summary>Stopped on request; what it found stays in the tab.</summary>
    Stopped,

    /// <summary>Its tab was closed or opened a folder; nothing more was shown.</summary>
    Abandoned,

    /// <summary>The query was invalid or the search failed; <see cref="SearchOutcome.Error"/> says why.</summary>
    Failed,
}

/// <param name="Found">Matches found (Completed) or shown in the tab (Stopped, Abandoned, Failed).</param>
public readonly record struct SearchOutcome(SearchEnd End, int Found, string? Error);

/// <summary>
/// One search filling one search tab. Each has its own cancellation, so a search never holds up Delete, other
/// searches or other tabs, and closing its tab (or opening a folder in it) stops it.
/// Matches reach the UI thread at most every <see cref="FlushInterval"/>, posted without waiting; each match is
/// tagged once on the worker thread and cut-marked once on the UI thread, instead of every match so far being
/// processed again after each batch.
/// </summary>
public sealed class SearchSession
{
    /// <summary>Searches <paramref name="request"/>, handing matches to <paramref name="onBatch"/> on a worker thread.</summary>
    public delegate Task<(int TotalMatched, string? ErrorMessage)> Runner(
        SearchRequest request,
        Action<IReadOnlyList<FileEntryItem>> onBatch,
        CancellationToken cancellationToken);

    public static readonly TimeSpan DefaultFlushInterval = TimeSpan.FromMilliseconds(150);

    /// <summary>Rows added per UI step. More waiting go in further steps, with input handled in between.</summary>
    public const int MaxRowsPerStep = 2000;

    private readonly Runner _run;
    private readonly IUiDispatcher _ui;
    private readonly Action<IReadOnlyList<FileEntryItem>>? _prepareOffUi;
    private readonly Action<IReadOnlyList<FileEntryItem>>? _prepareOnUi;
    private readonly long _flushIntervalTicks;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private List<FileEntryItem> _pending = [];
    private bool _flushQueued;
    private long _lastFlush; // Stopwatch timestamp; 0 until the first flush

    /// <param name="prepareOffUi">Runs on the worker thread once per new batch (tags and notes); must be thread-safe.</param>
    /// <param name="prepareOnUi">Runs on the UI thread just before new matches are shown (cut marks).</param>
    public SearchSession(
        BrowserTabViewModel tab,
        SearchRequest request,
        Runner run,
        IUiDispatcher ui,
        Action<IReadOnlyList<FileEntryItem>>? prepareOffUi = null,
        Action<IReadOnlyList<FileEntryItem>>? prepareOnUi = null,
        TimeSpan? flushInterval = null)
    {
        Tab = tab;
        Request = request;
        _run = run;
        _ui = ui;
        _prepareOffUi = prepareOffUi;
        _prepareOnUi = prepareOnUi;
        FlushInterval = flushInterval ?? DefaultFlushInterval;
        _flushIntervalTicks = (long)(FlushInterval.TotalSeconds * Stopwatch.Frequency);
    }

    public BrowserTabViewModel Tab { get; }
    public SearchRequest Request { get; }
    public TimeSpan FlushInterval { get; }

    /// <summary>Raised on the UI thread after new matches were added to <see cref="Tab"/>.</summary>
    public event Action<SearchSession>? ResultsShown;

    /// <summary>Stops the search. What it found so far is still shown, unless the tab has moved on.</summary>
    public void Stop() => CancellationHelper.SafeCancel(_cts);

    /// <summary>Runs the search into <see cref="Tab"/>. Start it on the UI thread; it never throws.</summary>
    public async Task<SearchOutcome> RunAsync()
    {
        Tab.AttachSearch(this);

        SearchOutcome outcome;
        try
        {
            var (matched, error) = await _run(Request, OnBatch, _cts.Token).ConfigureAwait(false);
            outcome = error is null
                ? new SearchOutcome(SearchEnd.Completed, matched, null)
                : new SearchOutcome(SearchEnd.Failed, 0, error);
        }
        catch (OperationCanceledException)
        {
            outcome = new SearchOutcome(SearchEnd.Stopped, 0, null);
        }
        catch (Exception ex)
        {
            outcome = new SearchOutcome(SearchEnd.Failed, 0, ex.Message);
        }

        // Show what is still waiting, then let go of the tab. The search has ended, so nothing new arrives in between.
        bool stillShowing = false;
        int shown = 0;
        try
        {
            bool more = true;
            while (more)
                await _ui.InvokeAsync(() => more = ShowWaiting(continueLater: false)).ConfigureAwait(false);

            await _ui.InvokeAsync(() =>
            {
                stillShowing = ReferenceEquals(Tab.ActiveSearch, this);
                shown = Tab.TotalItemCount;
                Tab.DetachSearch(this);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The app is shutting down.
        }
        finally
        {
            _cts.Dispose();
        }

        if (!stillShowing)
            return new SearchOutcome(SearchEnd.Abandoned, 0, null);
        return outcome.End == SearchEnd.Completed ? outcome : outcome with { Found = shown };
    }

    /// <summary>Worker thread: prepares the batch and queues a flush unless one is already waiting.</summary>
    private void OnBatch(IReadOnlyList<FileEntryItem> batch)
    {
        if (batch.Count == 0)
            return;

        _prepareOffUi?.Invoke(batch);

        long waitTicks;
        lock (_gate)
        {
            _pending.AddRange(batch);
            if (_flushQueued)
                return;
            _flushQueued = true;
            waitTicks = _lastFlush == 0 ? 0 : _flushIntervalTicks - (Stopwatch.GetTimestamp() - _lastFlush);
        }

        if (waitTicks <= 0)
            _ui.Post(Flush);
        else
            _ = Task.Delay(TimeSpan.FromSeconds((double)waitTicks / Stopwatch.Frequency))
                .ContinueWith(_ => _ui.Post(Flush), TaskScheduler.Default);
    }

    private void Flush() => ShowWaiting(continueLater: true);

    /// <summary>
    /// UI thread: shows up to <see cref="MaxRowsPerStep"/> waiting matches, unless the tab no longer shows this
    /// search. With <paramref name="continueLater"/>, the rest is posted as a further step. Returns true when more wait.
    /// </summary>
    private bool ShowWaiting(bool continueLater)
    {
        if (!ReferenceEquals(Tab.ActiveSearch, this))
        {
            lock (_gate)
            {
                _pending.Clear();
                _flushQueued = false;
            }
            return false;
        }

        List<FileEntryItem> step;
        bool more;
        lock (_gate)
        {
            more = _pending.Count > MaxRowsPerStep;
            if (more)
            {
                step = _pending.GetRange(0, MaxRowsPerStep);
                _pending.RemoveRange(0, MaxRowsPerStep);
            }
            else
            {
                step = _pending;
                _pending = [];
            }
            _flushQueued = more && continueLater;
            _lastFlush = Stopwatch.GetTimestamp();
        }

        if (step.Count > 0)
        {
            _prepareOnUi?.Invoke(step);
            Tab.AppendSearchResults(step);
            ResultsShown?.Invoke(this);
        }

        if (more && continueLater)
            _ui.Post(Flush);
        return more;
    }
}
