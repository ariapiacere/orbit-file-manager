using OrbitFileManager.Services;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.Productivity;
using OrbitFileManager.Utilities;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;

namespace OrbitFileManager.Views.Dialogs;

public partial class DuplicateFinderDialog : Window
{
    private readonly DuplicateFinderService _duplicateService;
    private readonly FileOperationService _fileOperationService;
    private readonly bool _useDarkTitleBar;
    private readonly ObservableCollection<DuplicateFileEntry> _flatEntries = [];
    private IReadOnlyList<DuplicateFileGroup> _groups = [];
    private CancellationTokenSource? _cts;
    private string _lastScannedFolder;
    private readonly List<string> _removed = [];
    // From the Recycle click until its delete is done or not confirmed: no close, scan or tick change meanwhile.
    private bool _deleting;
    private bool _closed;

    /// <summary>The files this dialog deleted or moved to the Recycle Bin (final once ShowDialog returns).</summary>
    public IReadOnlyList<string> RemovedPaths => [.. _removed];

    public static readonly DependencyProperty MarksEditableProperty =
        DependencyProperty.Register(nameof(MarksEditable), typeof(bool), typeof(DuplicateFinderDialog), new PropertyMetadata(true));

    /// <summary>Whether the Recycle ticks can be changed (not while checked files are deleted).</summary>
    public bool MarksEditable
    {
        get => (bool)GetValue(MarksEditableProperty);
        private set => SetValue(MarksEditableProperty, value);
    }

    public DuplicateFinderDialog(
        DuplicateFinderService duplicateService,
        FileOperationService fileOperationService,
        string initialFolder,
        bool defaultHidden,
        bool useDarkTitleBar)
    {
        InitializeComponent();
        _duplicateService = duplicateService;
        _fileOperationService = fileOperationService;
        _useDarkTitleBar = useDarkTitleBar;

        TargetFolderBox.Text = initialFolder;
        _lastScannedFolder = initialFolder;
        IncludeHiddenCheck.IsChecked = defaultHidden;

        ICollectionView view = CollectionViewSource.GetDefaultView(_flatEntries);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DuplicateFileEntry.GroupHeader)));
        DuplicatesListView.ItemsSource = view;

        SourceInitialized += (_, _) => ThemeService.ApplyWindowTitleBarTheme(this, useDarkTitleBar);
        Loaded += async (_, _) => await RunScanAsync();
    }

    private async void StartScan_Click(object sender, RoutedEventArgs e)
    {
        await RunScanAsync();
    }

    private async Task RunScanAsync()
    {
        // No scan during a delete (it would clear the list the delete was asked from), and none behind a closed window.
        if (_closed || _deleting)
            return;

        // Typed text gets %VARIABLES% expanded; the folder the box was filled with (or last scanned) is taken literally.
        string folder = PathValidator.ResolveTypedPath(TargetFolderBox.Text, _lastScannedFolder);
        // ForFileSystem: "Foo." must not pass as its neighbour "Foo".
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(PathValidator.ForFileSystem(folder)))
        {
            StatusFooterText.Text = "Please enter an existing directory path to scan.";
            return;
        }

        // Windows would scan the neighbour ("rep." as "rep"), and the results would be another folder's files.
        if (PathValidator.NeedsExtendedPath(folder))
        {
            StatusFooterText.Text = $"{PathValidator.CannotOpenReason(folder)}. Rename it first.";
            return;
        }

        // Show the folder actually scanned (a typed %VARIABLE% expanded), and take it literally next time.
        _lastScannedFolder = folder;
        TargetFolderBox.Text = folder;
        var cts = CancellationHelper.Replace(ref _cts);

        StartScanButton.IsEnabled = false;
        StopScanButton.Visibility = Visibility.Visible;
        RecycleSelectedButton.IsEnabled = false;
        _flatEntries.Clear();
        _groups = [];

        bool recursive = RecursiveCheck.IsChecked == true;
        bool includeHidden = IncludeHiddenCheck.IsChecked == true;
        long minSize = IncludeEmptyCheck.IsChecked == true ? 0L : 1L;

        var progress = new Progress<string>(msg => StatusFooterText.Text = msg);

        try
        {
            DuplicateScanResult res = await _duplicateService.FindDuplicatesAsync(
                [folder],
                recursive,
                minSize,
                includeHidden,
                progress,
                cts.Token);

            _groups = res.Groups;
            foreach (var group in _groups)
            {
                foreach (var entry in group.Files)
                    _flatEntries.Add(entry);
            }

            SummaryBadgeText.Text = _groups.Count == 0
                ? "0 duplicate groups"
                : $"{_groups.Count:N0} group(s) • {FileSizeFormatter.FormatBytes(res.TotalReclaimableBytes)} reclaimable";

            StatusFooterText.Text = _groups.Count == 0
                ? $"Scanned {res.ScannedFileCount:N0} file(s) — no exact duplicates found."
                : $"Scanned {res.ScannedFileCount:N0} file(s). Found {_groups.Count:N0} duplicate group(s).";

            UpdateCheckedButtonState();
        }
        catch (OperationCanceledException)
        {
            StatusFooterText.Text = "Duplicate scan stopped.";
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Scan error: {ex.Message}";
        }
        finally
        {
            CancellationHelper.Release(ref _cts, cts);
            StartScanButton.IsEnabled = true;
            StopScanButton.Visibility = Visibility.Collapsed;
        }
    }

    private void KeepOldest_Click(object sender, RoutedEventArgs e)
    {
        foreach (var g in _groups)
        {
            var ordered = g.Files.OrderBy(f => f.ModifiedTime).ThenBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).ToList();
            for (int i = 0; i < ordered.Count; i++)
                ordered[i].IsMarkedForRemoval = i > 0;
        }
        UpdateCheckedButtonState();
    }

    private void KeepNewest_Click(object sender, RoutedEventArgs e)
    {
        foreach (var g in _groups)
        {
            var ordered = g.Files.OrderByDescending(f => f.ModifiedTime).ThenBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).ToList();
            for (int i = 0; i < ordered.Count; i++)
                ordered[i].IsMarkedForRemoval = i > 0;
        }
        UpdateCheckedButtonState();
    }

    private void UncheckAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var entry in _flatEntries)
            entry.IsMarkedForRemoval = false;
        UpdateCheckedButtonState();
    }

    private void EntryCheck_Changed(object sender, RoutedEventArgs e)
    {
        UpdateCheckedButtonState();
    }

    private void UpdateCheckedButtonState()
    {
        if (_deleting)
            return; // the button stays off and keeps saying what is being done
        var marked = _flatEntries.Where(f => f.IsMarkedForRemoval).ToList();
        RecycleSelectedButton.IsEnabled = marked.Count > 0;
        if (marked.Count > 0)
        {
            long bytes = marked.Sum(m => m.SizeBytes);
            RecycleSelectedButton.Content = $"Move {marked.Count:N0} Checked ({FileSizeFormatter.FormatBytes(bytes)}) to Recycle Bin";
        }
        else
        {
            RecycleSelectedButton.Content = "Move Checked to Recycle Bin";
        }
    }

    /// <summary>
    /// While checked files are deleted (from the click until the delete is done or not confirmed), the dialog cannot
    /// close, scan, or change its ticks, and the Recycle button says what is being done.
    /// </summary>
    private void SetDeleting(bool on, string? label = null)
    {
        _deleting = on;
        MarksEditable = !on;
        ScanControlsPanel.IsEnabled = !on;
        CloseButton.IsEnabled = !on;
        if (on)
        {
            RecycleSelectedButton.IsEnabled = false;
            RecycleSelectedButton.Content = label;
        }
        else
        {
            UpdateCheckedButtonState();
        }
    }

    private async void RecycleSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_deleting)
            return;
        var marked = _flatEntries.Where(f => f.IsMarkedForRemoval).ToList();
        if (marked.Count == 0)
            return;

        // The question and the delete use the ticks on screen now. They cannot change until this is done or not
        // confirmed, and a second click cannot ask (and delete) twice.
        var paths = marked.Select(m => m.FullPath).ToList();
        string size = FileSizeFormatter.FormatBytes(marked.Sum(m => m.SizeBytes));
        // Safety check: warn if an entire group has ALL copies checked!
        bool anyGroupWipedOut = _groups.Any(g => g.Files.All(f => f.IsMarkedForRemoval));
        SetDeleting(true, "Checking…");
        try
        {
            // Network locations and removable drives have no Recycle Bin: say so and delete permanently, as the main
            // window does, instead of letting the shell destroy the files while this says "recycled".
            bool onNetwork = await NetworkPaths.AnyWithoutRecycleBinAsync(paths);
            if (_closed)
                return; // Windows ended the session meanwhile (it closes windows without asking)

            string question = onNetwork
                ? $"PERMANENTLY delete {marked.Count:N0} checked duplicate file(s) ({size})?\n\nNote: Network locations (shared folders and mapped drives) and removable drives (USB flash drives, memory cards) have no Recycle Bin. This cannot be undone."
                : $"Move {marked.Count:N0} checked duplicate file(s) ({size}) to the Windows Recycle Bin?";
            string warning = anyGroupWipedOut
                ? $"WARNING: At least one duplicate group has EVERY copy checked (zero copies kept)!\n\n{question}"
                : question;

            var confirm = new ConfirmActionDialog(
                onNetwork ? "Delete Checked Duplicates" : "Recycle Checked Duplicates",
                warning,
                onNetwork ? "Delete Permanently" : "Move to Recycle Bin",
                isDanger: anyGroupWipedOut || onNetwork,
                useDarkTitleBar: _useDarkTitleBar)
            {
                Owner = this
            };

            if (confirm.ShowDialog() != true)
                return;

            SetDeleting(true, onNetwork ? "Deleting…" : "Moving to Recycle Bin…");
            var progress = new Progress<string>(msg =>
            {
                if (!_closed)
                    StatusFooterText.Text = msg;
            });

            var result = await _fileOperationService.DeleteItemsAsync(
                paths,
                permanent: onNetwork,
                statusProgress: progress,
                cancellationToken: CancellationToken.None);

            _removed.AddRange(result.RemovedPaths);
            if (_closed)
                return;

            if (result.SucceededCount > 0)
            {
                // The list shows files that are gone now: the rescan below lists what is left. If it cannot run (the
                // folder box holds a folder that cannot be scanned), the list stays empty rather than offering the
                // deleted files again.
                _flatEntries.Clear();
                _groups = [];
                SummaryBadgeText.Text = string.Empty;
            }

            // No await between these two lines: the window may close from here on, and that close stops the rescan.
            SetDeleting(false);
            await RunScanAsync();
            if (_closed)
                return;
            string done = DeleteSummary.Describe(result, "duplicate file");
            StatusFooterText.Text = result.HasErrors ? $"{done} ({result.Errors.Count} error(s))." : done + ".";
        }
        finally
        {
            if (_deleting)
                SetDeleting(false);
        }
    }

    private void StopScan_Click(object sender, RoutedEventArgs e)
    {
        CancellationHelper.SafeCancel(_cts);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        // Esc, Close, the close box and Alt+F4. The delete cannot be called back, and the main window must learn what
        // it removed: the dialog stays until the delete is done.
        if (_deleting)
        {
            e.Cancel = true;
            StatusFooterText.Text = "Still working on the checked files. This window can close when that is done.";
            return;
        }
        CancellationHelper.CancelAndClear(ref _cts);
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _closed = true;
        CancellationHelper.CancelAndClear(ref _cts);
    }
}
