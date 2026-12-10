using OrbitFileManager.Models;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Search;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using OrbitFileManager.ViewModels;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>Item 5: each search tab has its own session; results are batched and each match is prepared once.</summary>
public sealed class SearchSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "OrbitSearchSessionTests_" + Guid.NewGuid().ToString("N"));
    private readonly List<BrowserTabViewModel> _tabs = [];

    public SearchSessionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var tab in _tabs)
            tab.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private BrowserTabViewModel NewSearchTab()
    {
        var paths = new AppPathsService(Path.Combine(_root, "_app"));
        var logger = new StructuredLogger(paths);
        var settings = new SettingsService(paths, logger);
        settings.Load();
        var browser = new FileBrowserService(new ShellIntegrationService(), logger);
        var tab = new BrowserTabViewModel(browser, settings, BrowserViewMode.Details);
        tab.InitializeAsSearchTab("*", _root);
        _tabs.Add(tab);
        return tab;
    }

    private SearchRequest Request() => new() { QueryText = "*", RootLocations = [_root] };

    private static List<FileEntryItem> Batch(int start, int count) =>
        Enumerable.Range(start, count).Select(i => new FileEntryItem
        {
            Name = $"take_{i:D5}.exr",
            FullPath = $@"C:\search\take_{i:D5}.exr",
            TypeDescription = "EXR File",
            AttributesSummary = string.Empty,
            FormattedSize = "0 B",
        }).ToList();

    /// <summary>Hands over batches of 50 every <paramref name="pause"/> until cancelled.</summary>
    private static SearchSession.Runner Endless(TimeSpan pause, Action<CancellationToken>? onStart = null) =>
        (_, onBatch, ct) => Task.Run<(int, string?)>(async () =>
        {
            onStart?.Invoke(ct);
            for (int i = 0; ; i += 50)
            {
                ct.ThrowIfCancellationRequested();
                onBatch(Batch(i, 50));
                await Task.Delay(pause, ct);
            }
        }, ct);

    [Fact]
    public async Task LargeSearch_ShowsEveryMatchOnce_AndPreparesEachMatchOnce()
    {
        var tab = NewSearchTab();
        int preparedOffUi = 0, preparedOnUi = 0, flushes = 0;
        SearchSession.Runner run = (_, onBatch, ct) => Task.Run<(int, string?)>(() =>
        {
            for (int i = 0; i < 20_000; i += 50)
                onBatch(Batch(i, 50));
            return (20_000, null);
        }, ct);

        var session = new SearchSession(tab, Request(), run, new InlineUiDispatcher(),
            prepareOffUi: b => Interlocked.Add(ref preparedOffUi, b.Count),
            prepareOnUi: b => preparedOnUi += b.Count);
        session.ResultsShown += _ => flushes++;

        var outcome = await session.RunAsync();

        Assert.Equal(new SearchOutcome(SearchEnd.Completed, 20_000, null), outcome);
        Assert.Equal(20_000, tab.TotalItemCount);
        Assert.Equal(20_000, tab.DisplayedItems.Count);
        Assert.Equal(20_000, tab.DisplayedItems.Select(i => i.FullPath).Distinct().Count());
        // Each match is tagged and cut-marked once (before: every match so far, again after every batch of 50).
        Assert.Equal(20_000, preparedOffUi);
        Assert.Equal(20_000, preparedOnUi);
        // 400 batches reach the list in a handful of flushes.
        Assert.InRange(flushes, 1, 40);
        Assert.False(tab.IsSearching);
        Assert.Null(tab.ActiveSearch);
    }

    [Trait("Category", "Timing")] // wall-clock budget: skipped on shared CI machines
    [Fact]
    public async Task ClosingTheTab_StopsTheSearchAtOnce_AndShowsNothingMore()
    {
        var tab = NewSearchTab();
        CancellationToken token = default;
        var session = new SearchSession(tab, Request(), Endless(TimeSpan.FromMilliseconds(5), ct => token = ct), new InlineUiDispatcher());

        Task<SearchOutcome> run = session.RunAsync();
        Assert.True(tab.IsSearching);
        await WaitUntil(() => tab.TotalItemCount > 0);

        var sw = Stopwatch.StartNew();
        tab.Dispose();
        Assert.True(token.IsCancellationRequested, "closing the tab cancels the search");
        var outcome = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(sw.ElapsedMilliseconds < 100, $"the search ended {sw.ElapsedMilliseconds} ms after the tab closed");

        Assert.Equal(SearchEnd.Abandoned, outcome.End);
        int shown = tab.TotalItemCount;
        await Task.Delay(300); // a flush that was already on its way must not add anything
        Assert.Equal(shown, tab.TotalItemCount);
    }

    [Fact]
    public async Task StopSearch_KeepsEverythingFound_IncludingMatchesNotShownYet()
    {
        var tab = NewSearchTab();
        var handedOver = new TaskCompletionSource();
        SearchSession.Runner run = (_, onBatch, ct) => Task.Run<(int, string?)>(async () =>
        {
            for (int i = 0; i < 500; i += 50)
                onBatch(Batch(i, 50));
            handedOver.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return (0, null);
        }, ct);

        // A long interval: after the first flush, everything else is still waiting when Stop is pressed.
        var session = new SearchSession(tab, Request(), run, new InlineUiDispatcher(), flushInterval: TimeSpan.FromSeconds(30));
        Task<SearchOutcome> running = session.RunAsync();
        await handedOver.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(tab.TotalItemCount < 500);
        Assert.True(tab.StopSearchCommand.CanExecute(null));

        tab.StopSearchCommand.Execute(null);
        var outcome = await running.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new SearchOutcome(SearchEnd.Stopped, 500, null), outcome);
        Assert.Equal(500, tab.TotalItemCount);
        Assert.Equal(500, tab.DisplayedItems.Count);
        Assert.True(tab.IsSearchTab);
        Assert.False(tab.IsSearching);
        Assert.False(tab.StopSearchCommand.CanExecute(null));
    }

    [Fact]
    public async Task OpeningAFolderInTheSearchTab_StopsTheSearch_AndListsOnlyTheFolder()
    {
        File.WriteAllText(Path.Combine(_root, "a.txt"), "a");
        File.WriteAllText(Path.Combine(_root, "b.txt"), "b");
        var tab = NewSearchTab();
        var session = new SearchSession(tab, Request(), Endless(TimeSpan.FromMilliseconds(5)), new InlineUiDispatcher(),
            flushInterval: TimeSpan.FromMilliseconds(20));

        Task<SearchOutcome> run = session.RunAsync();
        await WaitUntil(() => tab.TotalItemCount > 0);

        Assert.True(await tab.NavigateAsync(_root));
        var outcome = await run.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(200);

        Assert.Equal(SearchEnd.Abandoned, outcome.End);
        Assert.False(tab.IsSearchTab);
        Assert.False(tab.IsSearching);
        // Only the folder's own items (the test's _app data folder, a.txt, b.txt), no search matches.
        Assert.DoesNotContain(tab.GetAllLoadedItems(), i => i.Name.StartsWith("take_", StringComparison.Ordinal));
        Assert.Contains(tab.GetAllLoadedItems(), i => i.Name == "a.txt");
    }

    [Fact]
    public async Task TwoSearchTabs_RunAndStopIndependently()
    {
        var first = NewSearchTab();
        var second = NewSearchTab();
        var one = new SearchSession(first, Request(), Endless(TimeSpan.FromMilliseconds(5)), new InlineUiDispatcher());
        var two = new SearchSession(second, Request(), Endless(TimeSpan.FromMilliseconds(5)), new InlineUiDispatcher());

        Task<SearchOutcome> runOne = one.RunAsync();
        Task<SearchOutcome> runTwo = two.RunAsync();
        await WaitUntil(() => first.TotalItemCount > 0 && second.TotalItemCount > 0);

        first.StopSearchCommand.Execute(null);
        Assert.Equal(SearchEnd.Stopped, (await runOne.WaitAsync(TimeSpan.FromSeconds(5))).End);

        int before = second.TotalItemCount;
        await WaitUntil(() => second.TotalItemCount > before);
        Assert.True(second.IsSearching, "stopping one search leaves the other running");

        second.StopSearchCommand.Execute(null);
        Assert.Equal(SearchEnd.Stopped, (await runTwo.WaitAsync(TimeSpan.FromSeconds(5))).End);
    }

    [Fact]
    public async Task AnInvalidQueryOrAFailingSearch_EndsAsFailed()
    {
        SearchSession.Runner invalid = (_, _, _) => Task.FromResult<(int, string?)>((0, "Unbalanced parenthesis."));
        SearchSession.Runner throws = (_, _, _) => Task.Run<(int, string?)>(new Func<(int, string?)>(() => throw new InvalidOperationException("Regular expression timed out.")));

        var a = await new SearchSession(NewSearchTab(), Request(), invalid, new InlineUiDispatcher()).RunAsync();
        var b = await new SearchSession(NewSearchTab(), Request(), throws, new InlineUiDispatcher()).RunAsync();

        Assert.Equal(new SearchOutcome(SearchEnd.Failed, 0, "Unbalanced parenthesis."), a);
        Assert.Equal(new SearchOutcome(SearchEnd.Failed, 0, "Regular expression timed out."), b);
    }

    [Fact]
    public async Task RealSearch_FindsEveryFileInTheTree()
    {
        for (int f = 0; f < 4; f++)
        {
            string dir = Path.Combine(_root, "tree", $"seq{f}");
            Directory.CreateDirectory(dir);
            for (int i = 0; i < 120; i++)
                File.WriteAllText(Path.Combine(dir, $"take_{f}_{i:D3}.exr"), string.Empty);
        }

        var paths = new AppPathsService(Path.Combine(_root, "_app"));
        var service = new FileSearchService(paths, new ShellIntegrationService(), new StructuredLogger(paths));
        var tab = NewSearchTab();
        var request = new SearchRequest { QueryText = "*.exr", RootLocations = [Path.Combine(_root, "tree")] };

        var outcome = await new SearchSession(tab, request, service.ExecuteSearchAsync, new InlineUiDispatcher()).RunAsync();

        Assert.Equal(new SearchOutcome(SearchEnd.Completed, 480, null), outcome);
        Assert.Equal(480, tab.TotalItemCount);
    }

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException("condition not met");
            await Task.Delay(5);
        }
    }
}
