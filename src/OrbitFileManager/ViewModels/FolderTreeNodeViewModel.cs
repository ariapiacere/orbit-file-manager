using CommunityToolkit.Mvvm.ComponentModel;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Utilities;
using System.Diagnostics;
using System.Windows.Media;

namespace OrbitFileManager.ViewModels;

/// <summary>
/// What every node of one folder tree shares: where folders are read from, the folder icon, the UI thread, and a
/// token that stops the nodes' background work once the tree is rebuilt (F5, hidden-files switch).
/// </summary>
public sealed class FolderTreeContext(
    IFolderTreeSource source,
    IUiDispatcher ui,
    ImageSource? folderIcon = null,
    Action<string, string>? reportError = null)
{
    private readonly CancellationTokenSource _cts = new();

    public IFolderTreeSource Source { get; } = source;
    public IUiDispatcher Ui { get; } = ui;
    public ImageSource? FolderIcon { get; } = folderIcon;

    /// <summary>Told (on the UI thread) about a folder that could not be listed: its path and why.</summary>
    public Action<string, string>? ReportError { get; } = reportError;

    public CancellationToken Token => _cts.Token;

    /// <summary>The tree was replaced: its nodes stop listing and checking folders.</summary>
    public void Cancel()
    {
        try { _cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}

/// <summary>
/// One folder in the sidebar tree. Its subfolders are read when it is first expanded, off the UI thread; the UI thread
/// only receives the finished list (one change notice, however many folders).
/// </summary>
public partial class FolderTreeNodeViewModel : ObservableObject
{
    /// <summary>
    /// How long listing a folder may spend finding out which of its subfolders have subfolders (and so get an expand
    /// arrow) before the list is shown. Folders not checked by then show an arrow; the check carries on in the
    /// background and removes the arrows that are not needed.
    /// </summary>
    public static readonly TimeSpan ArrowCheckBudget = TimeSpan.FromMilliseconds(150);

    /// <summary>Arrows found unneeded are removed in batches of at most this many, at most this often.</summary>
    private const int ArrowBatchSize = 256;
    private static readonly TimeSpan ArrowBatchInterval = TimeSpan.FromMilliseconds(100);

    private readonly FolderTreeContext? _context;
    private readonly bool _isPlaceholder;
    private bool _loaded;
    private bool _loading;

    public string Name { get; }
    public string FullPath { get; }
    public ImageSource? Icon { get; }
    public bool IsDriveRoot { get; }

    public BulkObservableCollection<FolderTreeNodeViewModel> Children { get; } = new();

    /// <summary>The subfolders have been listed (or the folder is known to have none).</summary>
    public bool ChildrenLoaded => _loaded;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>The "Loading..." row that gives an unlisted folder its expand arrow.</summary>
    private FolderTreeNodeViewModel()
    {
        _isPlaceholder = true;
        _loaded = true;
        Name = "Loading...";
        FullPath = string.Empty;
    }

    public FolderTreeNodeViewModel(
        string name,
        string fullPath,
        ImageSource? icon,
        bool isDriveRoot,
        bool mayHaveChildren,
        FolderTreeContext context)
    {
        Name = name;
        FullPath = fullPath;
        Icon = icon;
        IsDriveRoot = isDriveRoot;
        _context = context;

        if (mayHaveChildren)
            Children.Add(new FolderTreeNodeViewModel());
        else
            _loaded = true;
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
            _ = LoadChildrenAsync();
    }

    /// <summary>
    /// Lists the subfolders (once). Call on the UI thread. The task completes when the list is shown and every arrow
    /// is settled. A folder that cannot be read folds back up, keeps its arrow, and is tried again on the next expand.
    /// </summary>
    public Task LoadChildrenAsync()
    {
        if (_loaded || _loading || _isPlaceholder || _context is null || _context.Token.IsCancellationRequested)
            return Task.CompletedTask;

        _loading = true;
        return LoadCoreAsync(_context);
    }

    private async Task LoadCoreAsync(FolderTreeContext ctx)
    {
        Listing result;
        try
        {
            result = await Task.Run(() => ListChildren(ctx, FullPath), ctx.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The tree was replaced while this folder was being read: nobody shows this node any more.
            await ctx.Ui.InvokeAsync(() => _loading = false).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            result = Listing.Failed(ex.Message);
        }

        await ctx.Ui.InvokeAsync(() =>
        {
            _loading = false;
            if (ctx.Token.IsCancellationRequested)
                return;

            if (!result.Success)
            {
                // Keep the "Loading..." row (and so the arrow): an offline share or a drive that is not ready yet
                // usually comes back, and the next expand lists it again. Folded up, the row is not shown meanwhile.
                IsExpanded = false;
                ctx.ReportError?.Invoke(FullPath, result.Error ?? "It could not be read.");
                return;
            }

            _loaded = true;
            Children.ReplaceAll(result.Nodes);
        }).ConfigureAwait(false);

        if (result.Success && result.Unchecked.Count > 0)
            await RemoveUnneededArrowsAsync(ctx, result.Unchecked).ConfigureAwait(false);
    }

    /// <summary>Worker thread: reads the folder and builds its nodes; checks arrows until the budget runs out.</summary>
    private static Listing ListChildren(FolderTreeContext ctx, string path)
    {
        SubfolderListing listing = ctx.Source.ListSubfolders(path, ctx.Token);
        if (!listing.Success)
            return Listing.Failed(listing.ErrorMessage);

        bool checkArrows = !ctx.Source.IsNetworkPath(path);
        var nodes = new List<FolderTreeNodeViewModel>(listing.Folders.Count);
        var notChecked = new List<FolderTreeNodeViewModel>();
        var clock = Stopwatch.StartNew();

        foreach (SubfolderEntry folder in listing.Folders)
        {
            if ((nodes.Count & 255) == 0)
                ctx.Token.ThrowIfCancellationRequested();

            bool checkNow = checkArrows && clock.Elapsed < ArrowCheckBudget;
            bool mayHaveChildren = !checkNow || ctx.Source.HasSubfolders(folder.FullPath);
            var node = new FolderTreeNodeViewModel(folder.Name, folder.FullPath, ctx.FolderIcon, isDriveRoot: false, mayHaveChildren, ctx);
            nodes.Add(node);
            if (checkArrows && !checkNow)
                notChecked.Add(node);
        }

        return new Listing(true, nodes, notChecked, null);
    }

    /// <summary>Worker thread: finishes the arrow check for the folders shown before it was done.</summary>
    private static async Task RemoveUnneededArrowsAsync(FolderTreeContext ctx, List<FolderTreeNodeViewModel> nodes)
    {
        var leaves = new List<FolderTreeNodeViewModel>();
        var clock = Stopwatch.StartNew();

        foreach (FolderTreeNodeViewModel node in nodes)
        {
            if (ctx.Token.IsCancellationRequested)
                return;

            if (!ctx.Source.HasSubfolders(node.FullPath))
                leaves.Add(node);

            if (leaves.Count >= ArrowBatchSize || (leaves.Count > 0 && clock.Elapsed >= ArrowBatchInterval))
            {
                var batch = leaves;
                leaves = [];
                await ctx.Ui.InvokeAsync(() => MarkLeaves(ctx, batch)).ConfigureAwait(false);
                clock.Restart();
            }
        }

        if (leaves.Count > 0)
            await ctx.Ui.InvokeAsync(() => MarkLeaves(ctx, leaves)).ConfigureAwait(false);
    }

    private static void MarkLeaves(FolderTreeContext ctx, List<FolderTreeNodeViewModel> leaves)
    {
        if (ctx.Token.IsCancellationRequested)
            return;

        foreach (FolderTreeNodeViewModel leaf in leaves)
        {
            // Expanded meanwhile: its own listing decides.
            if (leaf._loaded || leaf._loading)
                continue;
            leaf._loaded = true;
            leaf.Children.Clear();
        }
    }

    private sealed record Listing(
        bool Success,
        List<FolderTreeNodeViewModel> Nodes,
        List<FolderTreeNodeViewModel> Unchecked,
        string? Error)
    {
        public static Listing Failed(string? error) => new(false, [], [], error);
    }
}
