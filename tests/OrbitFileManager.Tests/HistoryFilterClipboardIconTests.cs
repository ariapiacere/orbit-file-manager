using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using OrbitFileManager.ViewModels;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>
/// Back/Forward that fails keeps its place, the quick filter clears when another folder opens, a cut stays on the
/// clipboard until its move is done, and the icon cache drops only what was used least recently.
/// </summary>
public sealed class HistoryFilterClipboardIconTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "OrbitHistoryFixes_" + Guid.NewGuid().ToString("N"));
    private readonly FileBrowserService _browser;
    private readonly SettingsService _settings;

    public HistoryFilterClipboardIconTests()
    {
        Directory.CreateDirectory(_root);
        var paths = new AppPathsService(Path.Combine(_root, "_app"));
        var logger = new StructuredLogger(paths);
        _settings = new SettingsService(paths, logger);
        _settings.Load();
        _browser = new FileBrowserService(new ShellIntegrationService(), logger);
    }

    private string Folder(string name)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private BrowserTabViewModel NewTab() => new(_browser, _settings, BrowserViewMode.Details);

    // ─── Back / Forward ─────────────────────────────────────────────────────
    // The tab is used on the UI thread only; these run the same way (see UiThreadContext).


    [Fact]
    public void BackToAFolderThatCannotOpenKeepsTheHistory() => UiThreadContext.Run(async () =>
    {
        string a = Folder("A"), b = Folder("B"), c = Folder("C");
        using var tab = NewTab();
        Assert.True(await tab.NavigateAsync(a));
        Assert.True(await tab.NavigateAsync(b));
        Assert.True(await tab.NavigateAsync(c));

        Directory.Delete(b);
        await tab.GoBackAsync();

        // Still on C with the error shown; B is still the way back, and nothing was added to Forward.
        Assert.Equal(c, tab.CurrentPath);
        Assert.NotNull(tab.ErrorMessage);
        Assert.True(tab.CanGoBack);
        Assert.False(tab.CanGoForward);

        Directory.CreateDirectory(b);
        await tab.GoBackAsync();
        Assert.Equal(b, tab.CurrentPath);
        await tab.GoBackAsync();
        Assert.Equal(a, tab.CurrentPath);
        Assert.False(tab.CanGoBack);

        await tab.GoForwardAsync();
        Assert.Equal(b, tab.CurrentPath);
        await tab.GoForwardAsync();
        Assert.Equal(c, tab.CurrentPath);
        Assert.False(tab.CanGoForward);
    });

    [Fact]
    public void ForwardToAFolderThatCannotOpenKeepsTheHistory() => UiThreadContext.Run(async () =>
    {
        string a = Folder("A"), b = Folder("B");
        using var tab = NewTab();
        Assert.True(await tab.NavigateAsync(a));
        Assert.True(await tab.NavigateAsync(b));
        await tab.GoBackAsync();
        Assert.Equal(a, tab.CurrentPath);

        Directory.Delete(b);
        await tab.GoForwardAsync();
        Assert.Equal(a, tab.CurrentPath);
        Assert.True(tab.CanGoForward);
        Assert.False(tab.CanGoBack);

        Directory.CreateDirectory(b);
        await tab.GoForwardAsync();
        Assert.Equal(b, tab.CurrentPath);
        Assert.True(tab.CanGoBack);
        Assert.False(tab.CanGoForward);
    });

    [Fact]
    public void TwoQuickBackPressesGoBackTwoFolders() => UiThreadContext.Run(async () =>
    {
        string a = Folder("A"), b = Folder("B"), c = Folder("C");
        using var tab = NewTab();
        Assert.True(await tab.NavigateAsync(a));
        Assert.True(await tab.NavigateAsync(b));
        Assert.True(await tab.NavigateAsync(c));

        // The second press comes while B is still loading (it replaces that load).
        Task first = tab.GoBackAsync();
        Task second = tab.GoBackAsync();
        await Task.WhenAll(first, second);

        Assert.Equal(a, tab.CurrentPath);
        Assert.False(tab.CanGoBack);
        await tab.GoForwardAsync();
        Assert.Equal(b, tab.CurrentPath);
        await tab.GoForwardAsync();
        Assert.Equal(c, tab.CurrentPath);
        Assert.False(tab.CanGoForward);
    });

    [Fact]
    public void OpeningAnotherFolderWhileBackLoadsKeepsTheWholeHistory() => UiThreadContext.Run(async () =>
    {
        string a = Folder("A"), b = Folder("B"), c = Folder("C"), d = Folder("D");
        using var tab = NewTab();
        Assert.True(await tab.NavigateAsync(a));
        Assert.True(await tab.NavigateAsync(b));
        Assert.True(await tab.NavigateAsync(c));

        Task back = tab.GoBackAsync(); // never finishes loading B: D is opened from C instead
        Task open = tab.NavigateAsync(d);
        await Task.WhenAll(back, open);

        Assert.Equal(d, tab.CurrentPath);
        Assert.False(tab.CanGoForward);
        await tab.GoBackAsync();
        Assert.Equal(c, tab.CurrentPath);
        await tab.GoBackAsync();
        Assert.Equal(b, tab.CurrentPath);
        await tab.GoBackAsync();
        Assert.Equal(a, tab.CurrentPath);
    });

    [Fact]
    public void SessionSavedWhileBackLoadsHoldsTheHistoryOfTheFolderOnScreen() => UiThreadContext.Run(async () =>
    {
        string a = Folder("A"), b = Folder("B"), c = Folder("C");
        using var tab = NewTab();
        Assert.True(await tab.NavigateAsync(a));
        Assert.True(await tab.NavigateAsync(b));
        Assert.True(await tab.NavigateAsync(c));

        Directory.Delete(b);
        Task back = tab.GoBackAsync();
        var state = tab.ToSessionState();
        await back;

        Assert.Equal(c, state.Path);
        Assert.Equal(new[] { a, b }, state.BackHistory);
        Assert.Null(state.ForwardHistory);
    });

    // ─── Quick filter ───────────────────────────────────────────────────────

    [Fact]
    public void QuickFilterClearsWhenAnotherFolderOpensButNotOnRefresh() => UiThreadContext.Run(async () =>
    {
        string a = Folder("A"), b = Folder("B");
        File.WriteAllText(Path.Combine(a, "shot_1.png"), "1");
        File.WriteAllText(Path.Combine(a, "shot_2.png"), "2");
        File.WriteAllText(Path.Combine(a, "notes.txt"), "n");
        File.WriteAllText(Path.Combine(b, "readme.md"), "r");
        File.WriteAllText(Path.Combine(b, "plan.txt"), "p");

        using var tab = NewTab();
        Assert.True(await tab.NavigateAsync(a));
        tab.QuickFilterText = "shot";
        Assert.Equal(2, tab.DisplayedItemCount);

        await tab.RefreshAsync();
        Assert.Equal("shot", tab.QuickFilterText);
        Assert.Equal(2, tab.DisplayedItemCount);

        // "shot" matches nothing in B: kept, the folder would look empty.
        Assert.True(await tab.NavigateAsync(b));
        Assert.Equal(string.Empty, tab.QuickFilterText);
        Assert.Equal(2, tab.DisplayedItemCount);

        tab.QuickFilterText = "plan";
        await tab.GoBackAsync();
        Assert.Equal(string.Empty, tab.QuickFilterText);
        Assert.Equal(3, tab.DisplayedItemCount);
    });

    // ─── Cut and paste ──────────────────────────────────────────────────────

    [Fact]
    public void JobListsTheItemsItDidNotDealWith()
    {
        string[] sources = [@"C:\src\moved.txt", @"C:\src\skipped.txt", @"C:\src\failed.txt", @"C:\src\not reached.txt"];
        var job = new FileOperationJob
        {
            Title = "Move",
            SourcePaths = sources,
            DestinationDirectory = @"D:\dest",
            IsMove = true
        };
        job.RecordItem(sources[0], JobItemOutcome.Done, @"D:\dest\moved.txt");
        job.RecordItem(sources[1], JobItemOutcome.Skipped);
        job.RecordItem(sources[2], JobItemOutcome.Failed);

        Assert.Equal(new[] { sources[2], sources[3] }, job.SourcesNotDone);
    }

    [Fact]
    public void SamePathSetIgnoresOrderCaseAndTrailingSeparators()
    {
        Assert.True(PathValidator.SamePathSet([@"C:\a\one.txt", @"C:\a\Two"], [@"c:\A\two\", @"C:\a\ONE.txt"]));
        Assert.False(PathValidator.SamePathSet([@"C:\a\one.txt"], [@"C:\a\one.txt", @"C:\a\two"]));
        Assert.False(PathValidator.SamePathSet([@"C:\a\one.txt", @"C:\a\two"], [@"C:\a\one.txt", @"C:\a\three"]));
        Assert.True(PathValidator.SamePathSet([], []));
    }

    // ─── Icon cache ─────────────────────────────────────────────────────────

    [Fact]
    public void LruCacheDropsTheEntryUsedLeastRecently()
    {
        var cache = new LruCache<string, int>(3, StringComparer.OrdinalIgnoreCase);
        cache.Set("a", 1);
        cache.Set("b", 2);
        cache.Set("c", 3);
        Assert.True(cache.TryGetValue("A", out _)); // "a" is now the most recent

        cache.Set("d", 4); // full: "b" goes
        Assert.Equal(3, cache.Count);
        Assert.False(cache.TryGetValue("b", out _));
        Assert.True(cache.TryGetValue("a", out int a));
        Assert.Equal(1, a);

        cache.Set("c", 30); // replacing does not grow it
        Assert.Equal(3, cache.Count);
        Assert.True(cache.TryGetValue("c", out int c));
        Assert.Equal(30, c);
    }

    [Fact]
    public async Task LruCacheStaysConsistentUnderConcurrentUse()
    {
        var cache = new LruCache<int, int>(64);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (int i = 0; i < 20_000; i++)
            {
                int key = (i * 7 + t) % 200;
                if (!cache.TryGetValue(key, out int value))
                    cache.Set(key, key);
                else
                    Assert.Equal(key, value);
            }
        })));

        Assert.Equal(64, cache.Count);
    }

    [Fact]
    public void ManyProgramIconsNoLongerEmptyTheIconsOfFileTypes()
    {
        string programs = Folder("Programs");
        var shell = new ShellIntegrationService(fileIconCacheCapacity: 4);

        var text = shell.GetEntryMetadata(Path.Combine(_root, "notes.txt"), ".txt", isDirectory: false);
        var folder = shell.GetEntryMetadata(_root, string.Empty, isDirectory: true);
        Assert.NotNull(text.Icon);

        // Each program has its own icon: ten of them overflow the program cache many times over.
        for (int i = 0; i < 10; i++)
        {
            string exe = Path.Combine(programs, $"tool{i}.exe");
            File.WriteAllBytes(exe, [0x4D, 0x5A]);
            shell.GetEntryMetadata(exe, ".exe", isDirectory: false);
        }

        // The same icon objects come back, so they were kept rather than looked up again.
        Assert.Same(text.Icon, shell.GetEntryMetadata(Path.Combine(_root, "other.txt"), ".txt", isDirectory: false).Icon);
        Assert.Same(folder.Icon, shell.GetEntryMetadata(programs, string.Empty, isDirectory: true).Icon);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best effort cleanup in temp.
        }
    }
}
