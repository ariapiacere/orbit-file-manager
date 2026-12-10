using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrbitFileManager.Models;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Threading;

namespace OrbitFileManager.Services.FileOperations;

public enum JobStatus
{
    Queued = 0,
    Running = 1,
    Paused = 2,
    Completed = 3,
    CompletedWithErrors = 4,
    Cancelled = 5
}

public enum JobItemOutcome
{
    Done = 0,
    Skipped = 1,
    Failed = 2
}

public partial class FileOperationJob : ObservableObject
{
    private readonly ManualResetEventSlim _pauseGate = new(initialState: true);
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when the queue is done with this job: finished, failed or cancelled, half-written files removed.</summary>
    public Task Finished => _finished.Task;

    internal void MarkFinished() => _finished.TrySetResult();

    public Guid Id { get; } = Guid.NewGuid();
    public required string Title { get; init; }
    public required IReadOnlyList<string> SourcePaths { get; init; }
    public required string DestinationDirectory { get; init; }
    public required bool IsMove { get; init; }

    [ObservableProperty]
    private JobStatus _status = JobStatus.Queued;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string _currentFileName = "Waiting in queue...";

    [ObservableProperty]
    private int _processedFiles;

    [ObservableProperty]
    private int _totalFiles;

    [ObservableProperty]
    private long _completedBytes;

    [ObservableProperty]
    private long _totalBytes;

    [ObservableProperty]
    private string _speedText = string.Empty;

    [ObservableProperty]
    private string _etaText = string.Empty;

    [ObservableProperty]
    private string _summaryText = "Queued";

    public List<string> Errors { get; } = [];
    public string ErrorDetails => string.Join(Environment.NewLine, Errors);

    /// <summary>Top-level items this job wrote into <see cref="DestinationDirectory"/>, so they can be selected there.</summary>
    public List<string> CreatedPaths { get; } = [];

    private const int ToolTipItemLimit = 30;
    private readonly Dictionary<string, (JobItemOutcome Outcome, string? Target)> _outcomes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Records what happened to one source item. Called on the UI thread (or inline without one).</summary>
    public void RecordItem(string sourcePath, JobItemOutcome outcome, string? targetPath = null) =>
        RecordItems([(sourcePath, outcome, targetPath)]);

    /// <summary>Records several outcomes, then updates the hover text once (it lists every item).</summary>
    public void RecordItems(IEnumerable<(string SourcePath, JobItemOutcome Outcome, string? TargetPath)> results)
    {
        foreach (var (sourcePath, outcome, targetPath) in results)
        {
            _outcomes[sourcePath] = (outcome, targetPath);
            if (outcome == JobItemOutcome.Done && targetPath is not null)
                CreatedPaths.Add(targetPath);
        }
        OnPropertyChanged(nameof(ItemsToolTip));
    }

    /// <summary>For a move: where each item that made it ended up (source, target). Read on the UI thread.</summary>
    public IReadOnlyList<(string Source, string Target)> MovedItems =>
        IsMove
            ? _outcomes.Where(o => o.Value.Outcome == JobItemOutcome.Done && o.Value.Target is not null)
                .Select(o => (o.Key, o.Value.Target!)).ToList()
            : [];

    /// <summary>
    /// Source items this job did not deal with: they failed, or it stopped before reaching them. Skipped items count
    /// as dealt with. Read on the UI thread once <see cref="Finished"/> has completed.
    /// </summary>
    public IReadOnlyList<string> SourcesNotDone =>
        SourcePaths.Where(p => !_outcomes.TryGetValue(p, out var o) || o.Outcome == JobItemOutcome.Failed).ToList();

    /// <summary>Hover text for the queue row: where from, where to, and every item with what happened to it.</summary>
    public string ItemsToolTip
    {
        get
        {
            var sb = new System.Text.StringBuilder();
            string verb = IsMove ? "Move" : "Copy";
            var parents = SourcePaths.Select(p => Path.GetDirectoryName(p.TrimEnd(Path.DirectorySeparatorChar)) ?? string.Empty)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            bool oneFolder = parents.Count == 1;

            sb.AppendLine($"{verb} {SourcePaths.Count:N0} item{(SourcePaths.Count == 1 ? "" : "s")}");
            sb.AppendLine(oneFolder ? $"From: {parents[0]}" : "From: several folders");
            sb.AppendLine($"To: {DestinationDirectory}");
            sb.AppendLine();

            foreach (string source in SourcePaths.Take(ToolTipItemLimit))
            {
                string name = oneFolder ? Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar)) : source;
                if (!_outcomes.TryGetValue(source, out var result))
                {
                    sb.AppendLine(IsActive ? $"{name}  (waiting)" : $"{name}  (not done)");
                    continue;
                }

                string? targetName = result.Target is null ? null : Path.GetFileName(result.Target);
                sb.AppendLine(result.Outcome switch
                {
                    JobItemOutcome.Done when targetName is not null &&
                        !string.Equals(targetName, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar)), StringComparison.OrdinalIgnoreCase)
                        => $"{name}  →  {targetName}",
                    JobItemOutcome.Done => name,
                    JobItemOutcome.Skipped => $"{name}  (skipped)",
                    _ => $"{name}  (failed)"
                });
            }

            if (SourcePaths.Count > ToolTipItemLimit)
                sb.AppendLine($"…and {SourcePaths.Count - ToolTipItemLimit:N0} more");
            return sb.ToString().TrimEnd();
        }
    }

    public CancellationToken CancellationToken => _cts.Token;
    public bool IsActive => Status is JobStatus.Queued or JobStatus.Running or JobStatus.Paused;
    public bool CanPauseResume => Status is JobStatus.Running or JobStatus.Paused;
    public string PauseResumeLabel => Status == JobStatus.Paused ? "Resume" : "Pause";

    partial void OnStatusChanged(JobStatus value)
    {
        OnPropertyChanged(nameof(ItemsToolTip)); // "waiting" becomes "not done" once the job stops
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanPauseResume));
        OnPropertyChanged(nameof(PauseResumeLabel));
        OnPropertyChanged(nameof(ErrorDetails));
    }

    public void WaitIfPaused()
    {
        _pauseGate.Wait(_cts.Token);
    }

    [RelayCommand]
    public void TogglePause()
    {
        if (Status == JobStatus.Running)
        {
            _pauseGate.Reset();
            Status = JobStatus.Paused;
            SummaryText = "Paused";
        }
        else if (Status == JobStatus.Paused)
        {
            Status = JobStatus.Running;
            _pauseGate.Set();
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        _pauseGate.Set();
        _cts.Cancel();
    }
}

public sealed class FileOperationQueue : ObservableObject, IDisposable
{
    private readonly StructuredLogger _logger;
    private readonly Channel<FileOperationJob> _channel = Channel.CreateUnbounded<FileOperationJob>();
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _workerTask;
    private bool _disposed;

    public ObservableCollection<FileOperationJob> Jobs { get; } = [];

    public Func<FileConflictContext, Task<ConflictDecision>>? ConflictResolver { get; set; }
    /// <summary>Runs after every job, finished or not, with that job.</summary>
    public Func<FileOperationJob, Task>? OnJobFinishedRefresh { get; set; }

    /// <summary>
    /// Runs on the UI thread when renaming a folder was refused: the app lets go of its own handles inside it (the
    /// folder watcher of a tab showing that folder or one in it blocks the rename), then the rename is tried again.
    /// </summary>
    public Action<string>? ReleaseHandlesUnder { get; set; }

    /// <summary>Runs on the UI thread after a folder was moved by renaming it: (old path, new path).</summary>
    public Action<string, string>? FolderRenamed { get; set; }

    private int _activeJobCount;
    public int ActiveJobCount
    {
        get => _activeJobCount;
        private set => SetProperty(ref _activeJobCount, value);
    }

    public FileOperationQueue(StructuredLogger logger)
    {
        _logger = logger;
        _workerTask = Task.Run(ProcessQueueLoopAsync);
    }

    public FileOperationJob EnqueueTransfer(
        IReadOnlyList<string> sourcePaths,
        string destinationDirectory,
        bool isMove)
    {
        string destName = Path.GetFileName(destinationDirectory.TrimEnd(Path.DirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(destName))
            destName = destinationDirectory;

        var job = new FileOperationJob
        {
            Title = $"{(isMove ? "Move" : "Copy")} {sourcePaths.Count:N0} item{(sourcePaths.Count == 1 ? "" : "s")} → {destName}",
            SourcePaths = sourcePaths.ToList(),
            DestinationDirectory = PathValidator.NormalizePath(destinationDirectory),
            IsMove = isMove
        };

        DispatchUi(() =>
        {
            Jobs.Insert(0, job);
            RecalculateActiveCount();
        });

        _channel.Writer.TryWrite(job);
        return job;
    }

    public void ClearFinishedJobs()
    {
        DispatchUi(() =>
        {
            var finished = Jobs.Where(j => !j.IsActive).ToList();
            foreach (var f in finished)
                Jobs.Remove(f);
            RecalculateActiveCount();
        });
    }

    private async Task ProcessQueueLoopAsync()
    {
        try
        {
            await foreach (FileOperationJob job in _channel.Reader.ReadAllAsync(_shutdownCts.Token))
            {
                if (job.CancellationToken.IsCancellationRequested)
                {
                    UpdateJob(job, () =>
                    {
                        job.Status = JobStatus.Cancelled;
                        job.SummaryText = "Cancelled before start";
                        RecalculateActiveCount();
                    });
                    WaitForUi();
                    job.MarkFinished();
                    continue;
                }

                try
                {
                    await ExecuteJobAsync(job);
                }
                finally
                {
                    WaitForUi(); // its final status is shown before anyone waiting on Finished looks at it
                    job.MarkFinished();
                }

                if (OnJobFinishedRefresh is not null)
                {
                    try { await OnJobFinishedRefresh(job); } catch { }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ExecuteJobAsync(FileOperationJob job)
    {
        UpdateJob(job, () =>
        {
            job.Status = JobStatus.Running;
            job.CurrentFileName = "Calculating total size...";
            job.SummaryText = "Scanning items...";
            RecalculateActiveCount();
        });

        if (PathValidator.NeedsExtendedPath(job.DestinationDirectory))
        {
            UpdateJob(job, () =>
            {
                job.Errors.Add($"'{job.DestinationDirectory}' has a folder name Windows programs cannot use (a device name such as 'nul', or a name ending with a dot or a space). Rename it first.");
                job.Status = JobStatus.CompletedWithErrors;
                job.SummaryText = "Destination unavailable";
                RecalculateActiveCount();
            });
            return;
        }

        if (!Directory.Exists(job.DestinationDirectory))
        {
            UpdateJob(job, () =>
            {
                job.Errors.Add($"Destination '{job.DestinationDirectory}' does not exist.");
                job.Status = JobStatus.CompletedWithErrors;
                job.SummaryText = "Destination unavailable";
                RecalculateActiveCount();
            });
            return;
        }

        try
        {
            // A move within one drive is a rename: instant, needs no free space and keeps attributes and dates.
            // Only what cannot be renamed (other drive, name already taken) is measured and copied below.
            var outcomes = new OutcomeBatch(job);
            var progress = new LatestProgress(job);
            var samePlace = new SamePlace(job.DestinationDirectory, _logger);
            IReadOnlyList<string> toTransfer = job.SourcePaths;
            int renamed = 0;
            if (job.IsMove)
                toTransfer = MoveByRenaming(job, samePlace, outcomes, progress, out renamed);

            var (totalFiles, totalBytes) = toTransfer.Count > 0 ? MeasureWorkload(toTransfer, job.CancellationToken) : (0, 0L);
            totalFiles += renamed;
            UpdateJob(job, () =>
            {
                job.TotalFiles = Math.Max(1, totalFiles);
                job.TotalBytes = totalBytes;
                job.ProcessedFiles = renamed;
            });

            var stopwatch = Stopwatch.StartNew();
            long transferredBytes = 0;
            int processedFiles = renamed;
            ConflictResolution? stickyConflict = null;
            long lastUiReportMs = 0;

            void ReportProgress(string currentName, bool force = false)
            {
                long elapsedMs = stopwatch.ElapsedMilliseconds;
                if (!force && elapsedMs - lastUiReportMs < 80)
                    return;

                lastUiReportMs = elapsedMs;
                int files = processedFiles;
                long bytes = transferredBytes;
                double pct = totalBytes > 0
                    ? Math.Clamp((double)transferredBytes * 100.0 / totalBytes, 0, 100)
                    : Math.Clamp((double)processedFiles * 100.0 / Math.Max(1, totalFiles), 0, 100);

                double elapsedSec = Math.Max(0.1, stopwatch.Elapsed.TotalSeconds);
                double bytesPerSec = transferredBytes / elapsedSec;
                string speed = transferredBytes > 0 ? $"{FileSizeFormatter.FormatBytes((long)bytesPerSec)}/s" : string.Empty;

                string eta = string.Empty;
                if (bytesPerSec > 1024 && totalBytes > transferredBytes)
                {
                    double remSec = (totalBytes - transferredBytes) / bytesPerSec;
                    eta = remSec < 60
                        ? $"~{Math.Ceiling(remSec):0}s left"
                        : $"~{Math.Ceiling(remSec / 60):0}m left";
                }

                progress.Post(() =>
                {
                    job.CurrentFileName = currentName;
                    job.ProcessedFiles = files;
                    job.CompletedBytes = bytes;
                    job.ProgressPercent = pct;
                    job.SpeedText = speed;
                    job.EtaText = eta;
                    job.SummaryText = $"{files:N0}/{job.TotalFiles:N0} files • {FileSizeFormatter.FormatBytes(bytes)} / {FileSizeFormatter.FormatBytes(totalBytes)}";
                });
            }

            foreach (string rawSource in toTransfer)
            {
                job.CancellationToken.ThrowIfCancellationRequested();
                job.WaitIfPaused();

                string sourcePath = PathValidator.NormalizePath(rawSource);
                if (PathValidator.NeedsExtendedPath(sourcePath))
                {
                    // Copying "rep." would copy its neighbour "rep", and a move would then delete the real "rep.".
                    job.Errors.Add(UnsupportedNameError(sourcePath));
                    outcomes.Post(rawSource, JobItemOutcome.Failed);
                    continue;
                }

                bool isDir = Directory.Exists(sourcePath);
                bool isFile = !isDir && File.Exists(sourcePath);

                if (!isDir && !isFile)
                {
                    job.Errors.Add($"Source not found: '{sourcePath}'");
                    outcomes.Post(rawSource, JobItemOutcome.Failed);
                    continue;
                }

                string itemName = Path.GetFileName(sourcePath);
                if (PathValidator.NeedsExtendedPath(Path.Combine(job.DestinationDirectory, itemName)))
                {
                    // A source opened through \\?\ can have a name ("rep.", "nul") that the destination's plain path
                    // rewrites: the copy would land on "rep" (or be skipped because "rep" is there), and a move would then
                    // delete the only "rep.".
                    job.Errors.Add(UnsupportedNameError(sourcePath));
                    outcomes.Post(rawSource, JobItemOutcome.Failed);
                    continue;
                }

                string? srcParent = Path.GetDirectoryName(sourcePath);
                // Same folder by text, or the same folder under another spelling (mapped drive vs \\server, subst,
                // junction). Treating the latter as a different folder copied the item onto itself and then deleted it.
                bool sameFolder = samePlace.IsDestination(srcParent) == true;
                bool isLink = isDir && FileLinks.IsLink(new DirectoryInfo(sourcePath));

                if (sameFolder && job.IsMove)
                {
                    outcomes.Post(rawSource, JobItemOutcome.Skipped);
                    continue;
                }

                string targetPath;
                bool overwrite = false;

                if (sameFolder && !job.IsMove)
                {
                    targetPath = PathValidator.GenerateUniqueDestinationPath(job.DestinationDirectory, itemName, isDir, useCopyLabel: true);
                }
                else
                {
                    targetPath = Path.Combine(job.DestinationDirectory, itemName);

                    // A link is recreated or moved as a link, never walked, so it can go anywhere.
                    if (isDir && (PathValidator.IsSameOrSubPath(sourcePath, targetPath) ||
                                  !isLink && samePlace.ContainsDestination(sourcePath) == true))
                    {
                        job.Errors.Add($"Cannot {(job.IsMove ? "move" : "copy")} '{itemName}' into itself or its subfolder.");
                        outcomes.Post(rawSource, JobItemOutcome.Failed);
                        continue;
                    }

                    bool targetTaken = PathValidator.EntryExists(targetPath);
                    // (Not for a link source: two links to one place are still two items, and opening them follows them.)
                    if (targetTaken && !isLink && FileIdentity.SameItem(sourcePath, targetPath) == true)
                    {
                        // The name is taken by this very item (a hard link, or a link in the destination that leads to
                        // the source). There is nothing to replace: a move has nothing to do, and a copy gets its own
                        // " - Copy" name, as within one folder.
                        if (job.IsMove)
                        {
                            outcomes.Post(rawSource, JobItemOutcome.Skipped);
                            continue;
                        }

                        targetPath = PathValidator.GenerateUniqueDestinationPath(job.DestinationDirectory, itemName, isDir, useCopyLabel: true);
                        targetTaken = false;
                    }
                    else if (targetTaken && isDir && !isLink && Directory.Exists(targetPath)
                             && FileLinks.IsLink(new DirectoryInfo(targetPath))
                             && FileIdentity.TryGet(sourcePath) is { } sourceId && SamePlace.LeadsInto(targetPath, sourceId))
                    {
                        // The folder of that name is a link into the source: merging would copy the source into itself.
                        job.Errors.Add($"Cannot {(job.IsMove ? "move" : "copy")} '{itemName}' into itself or its subfolder.");
                        outcomes.Post(rawSource, JobItemOutcome.Failed);
                        continue;
                    }

                    if (targetTaken)
                    {
                        ConflictResolution res;
                        if (stickyConflict.HasValue)
                        {
                            res = stickyConflict.Value;
                        }
                        else if (ConflictResolver is not null)
                        {
                            var ctx = BuildConflict(sourcePath, targetPath, isDir);
                            var decision = await ConflictResolver(ctx);
                            if (decision.ApplyToAll && decision.Resolution != ConflictResolution.Cancel)
                                stickyConflict = decision.Resolution;
                            res = decision.Resolution;
                        }
                        else
                        {
                            res = ConflictResolution.Skip;
                        }

                        if (res == ConflictResolution.Cancel)
                            throw new OperationCanceledException();

                        if (res == ConflictResolution.Skip)
                        {
                            outcomes.Post(rawSource, JobItemOutcome.Skipped);
                            continue;
                        }

                        if (res == ConflictResolution.KeepBoth)
                            targetPath = PathValidator.GenerateUniqueDestinationPath(job.DestinationDirectory, itemName, isDir, useCopyLabel: false);
                        else if (res == ConflictResolution.Overwrite)
                            overwrite = true;
                    }
                }

                try
                {
                    if (isFile)
                    {
                        TransferFileWithProgress(
                            sourcePath,
                            targetPath,
                            job.IsMove,
                            overwrite,
                            job,
                            bytesDelta =>
                            {
                                transferredBytes += bytesDelta;
                                ReportProgress(itemName);
                            });
                        processedFiles++;
                        ReportProgress(itemName, force: true);
                    }
                    else
                    {
                        TransferDirectoryWithProgress(
                            new DirectoryInfo(sourcePath),
                            targetPath,
                            job.IsMove,
                            overwrite,
                            job,
                            (fileName, bytesDelta, filesDone) =>
                            {
                                transferredBytes += bytesDelta;
                                processedFiles += filesDone;
                                ReportProgress(fileName, force: filesDone > 0);
                            });
                    }

                    string created = targetPath;
                    outcomes.Post(rawSource, JobItemOutcome.Done, created);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.Error("Queue", $"Error transferring '{sourcePath}'.", ex);
                    job.Errors.Add($"'{itemName}': {ex.Message}");
                    outcomes.Post(rawSource, JobItemOutcome.Failed);
                }
            }

            UpdateJob(job, () =>
            {
                job.ProcessedFiles = processedFiles; // the last progress update may have been dropped
                job.CompletedBytes = transferredBytes;
                job.ProgressPercent = 100;
                job.EtaText = string.Empty;
                if (job.Errors.Count > 0)
                {
                    job.Status = JobStatus.CompletedWithErrors;
                    job.SummaryText = $"Completed with {job.Errors.Count} error(s)";
                }
                else
                {
                    job.Status = JobStatus.Completed;
                    job.SummaryText = renamed > 0 && processedFiles == renamed
                        ? $"Completed ({renamed:N0} item{(renamed == 1 ? "" : "s")} moved)" // renamed folders: no file count
                        : $"Completed ({processedFiles:N0} file{(processedFiles == 1 ? "" : "s")})";
                }
                RecalculateActiveCount();
            });
        }
        catch (OperationCanceledException)
        {
            UpdateJob(job, () =>
            {
                job.Status = JobStatus.Cancelled;
                job.EtaText = string.Empty;
                job.SummaryText = "Cancelled";
                RecalculateActiveCount();
            });
        }
        catch (Exception ex)
        {
            _logger.Error("Queue", "Unexpected queue job failure.", ex);
            UpdateJob(job, () =>
            {
                job.Errors.Add(ex.Message);
                job.Status = JobStatus.CompletedWithErrors;
                job.SummaryText = $"Failed: {ex.Message}";
                RecalculateActiveCount();
            });
        }
    }

    private static void TransferFileWithProgress(
        string sourceFile,
        string destFile,
        bool isMove,
        bool overwrite,
        FileOperationJob job,
        Action<long> onBytesCopied)
    {
        job.CancellationToken.ThrowIfCancellationRequested();
        job.WaitIfPaused();

        var srcInfo = new FileInfo(sourceFile);
        long fileLen = srcInfo.Exists ? srcInfo.Length : 0;

        string? srcRoot = Path.GetPathRoot(sourceFile);
        string? dstRoot = Path.GetPathRoot(destFile);
        bool sameVolume = !string.IsNullOrEmpty(srcRoot) &&
                          string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase);

        if (isMove && sameVolume)
        {
            FileTransferCommit.MoveFile(sourceFile, destFile, overwrite, job.CancellationToken, job.WaitIfPaused);
            onBytesCopied(fileLen);
            return;
        }

        FileCopier.CopyFile(sourceFile, destFile, overwrite, job.CancellationToken, job.WaitIfPaused, onBytesCopied);

        if (isMove)
        {
            // Never delete what was just written to: a source that is the destination under another spelling (one the
            // checks before the copy could not see, e.g. a server without file ids) is now the only copy.
            if (FileIdentity.SameItem(sourceFile, destFile) == true)
                throw new IOException($"'{destFile}' is the same file as '{sourceFile}'. Nothing was deleted.");
            FileDeleter.DeleteFile(sourceFile); // the copy is in place: a read-only source must not fail the move
        }
    }

    /// <summary>
    /// The first step of a move: renames every item that stays on its drive and whose name is free in the
    /// destination. Returns the items left to copy (other drive, name taken, or not movable into the destination).
    /// </summary>
    private List<string> MoveByRenaming(FileOperationJob job, SamePlace samePlace, OutcomeBatch outcomes, LatestProgress progress, out int renamed)
    {
        var rest = new List<string>();
        renamed = 0;
        foreach (string rawSource in job.SourcePaths)
        {
            job.CancellationToken.ThrowIfCancellationRequested();
            job.WaitIfPaused();

            string sourcePath = PathValidator.NormalizePath(rawSource);
            string itemName = Path.GetFileName(sourcePath);
            string targetPath = Path.Combine(job.DestinationDirectory, itemName);
            bool isDir = Directory.Exists(sourcePath);

            // Everything else (missing source, same folder, into itself, name taken) keeps its handling below. Only a
            // definite "same place" counts here: an unknown id (a FAT drive root has none) keeps the one-step rename,
            // and a taken name or a rename into the item itself is caught by the target check or refused by Windows.
            if (PathValidator.NeedsExtendedPath(sourcePath) ||
                PathValidator.NeedsExtendedPath(targetPath) ||
                !SameRoot(sourcePath, targetPath) ||
                (!isDir && !File.Exists(sourcePath)) ||
                string.IsNullOrEmpty(itemName) ||
                PathValidator.EntryExists(targetPath) ||
                samePlace.IsDestination(Path.GetDirectoryName(sourcePath)) == true ||
                (isDir && PathValidator.IsSameOrSubPath(sourcePath, targetPath)) ||
                (isDir && !FileLinks.IsLink(new DirectoryInfo(sourcePath)) && samePlace.ContainsDestination(sourcePath) == true))
            {
                rest.Add(rawSource);
                continue;
            }

            try
            {
                if (isDir)
                    MoveDirectoryReleasingHandles(sourcePath, targetPath);
                else
                    FileTransferCommit.MoveFile(sourcePath, targetPath, overwrite: false, job.CancellationToken, job.WaitIfPaused);
            }
            catch (IOException ex) when (IsNotSameDevice(ex))
            {
                rest.Add(rawSource); // same drive letter, different volume (a mounted folder): copy it
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Error("Queue", $"Could not move '{sourcePath}'.", ex);
                job.Errors.Add(isDir && IsInUseOrDenied(ex)
                    ? $"'{itemName}': could not be moved, nothing was changed. A file in it may be open in another program, or access was denied. ({ex.Message})"
                    : $"'{itemName}': {ex.Message}");
                outcomes.Post(rawSource, JobItemOutcome.Failed);
                continue;
            }

            renamed++;
            int done = renamed;
            outcomes.Post(rawSource, JobItemOutcome.Done, targetPath);
            progress.Post(() =>
            {
                job.CurrentFileName = itemName;
                job.ProcessedFiles = done;
            });
        }

        return rest;
    }

    /// <summary>
    /// Renames a folder. If Windows refuses because something has it open, Orbit first lets go of its own handles
    /// (<see cref="ReleaseHandlesUnder"/>) and tries a few more times; another program's open file still fails it.
    /// </summary>
    private void MoveDirectoryReleasingHandles(string source, string target)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(source, target);
                break;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && IsInUseOrDenied(ex) && attempt < 4)
            {
                if (attempt == 1 && ReleaseHandlesUnder is { } release)
                    DispatchUi(() => release(source));
                Thread.Sleep(100 * attempt);
            }
        }

        if (FolderRenamed is { } renamed)
            DispatchUi(() => renamed(source, target));
    }

    private void TransferDirectoryWithProgress(
        DirectoryInfo source,
        string destDir,
        bool isMove,
        bool overwrite,
        FileOperationJob job,
        Action<string, long, int> onProgress)
    {
        job.CancellationToken.ThrowIfCancellationRequested();
        job.WaitIfPaused();

        if (IsLinkOrStop(source))
        {
            // A junction or folder link: recreate the link, never copy what it points to. Other reparse points
            // (cloud placeholders) hold real content and are copied below like any folder.
            if (!PathValidator.EntryExists(destDir))
                RecreateFolderLink(source, destDir);
            if (isMove)
                Directory.Delete(source.FullName, recursive: false); // removes the link only
            return;
        }

        // Moving into an existing folder on the same drive: move file by file (renames), no copying.
        bool renameItems = isMove && SameRoot(source.FullName, destDir);
        FileIdentity? sourceId = FileIdentity.TryGet(source.FullName);
        TransferTree(source, destDir, renameItems, overwrite, job, onProgress, sourceId);

        if (!isMove)
            return;

        if (renameItems)
        {
            if (!DeleteEmptiedTree(source))
                throw new IOException($"Some items could not be moved and are still in '{source.FullName}'.");
        }
        else
        {
            // Never delete what was just written to: if the destination turned out to be the source itself (another
            // spelling the checks above did not catch), the "copy" is the only copy.
            if (FileIdentity.SameItem(source.FullName, destDir) == true)
                throw new IOException($"'{destDir}' is the same folder as '{source.FullName}'. Nothing was deleted.");
            FileDeleter.DeleteTree(source.FullName); // everything was copied; only now remove the source
        }

        // Tabs that were showing the folder (or a folder in it) go to its new place, as after a rename.
        if (FolderRenamed is { } renamed)
            DispatchUi(() => renamed(source.FullName, destDir));
    }

    private void TransferTree(
        DirectoryInfo source,
        string destDir,
        bool renameItems,
        bool overwrite,
        FileOperationJob job,
        Action<string, long, int> onProgress,
        FileIdentity? sourceRootId)
    {
        job.CancellationToken.ThrowIfCancellationRequested();
        job.WaitIfPaused();

        if (File.Exists(destDir))
            throw new IOException($"Cannot merge folder '{source.Name}' onto an existing file of the same name.");
        // A folder merged into keeps its own attributes and dates; one this copy creates gets the source's.
        bool createdHere = !Directory.Exists(destDir);
        Directory.CreateDirectory(destDir);

        // The destination can fold two source names into one item: letter case (a case-sensitive source, a WSL share,
        // copied into an ordinary folder) or a short 8.3 alias ("LONGFO~1" naming "longfoldername"). The second would be
        // skipped, merged or would replace the first, and a move would then delete the source. A case-sensitive
        // destination keeps both names apart, so only a fold the destination really makes stops the item.
        var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // name -> its target here
        void StopIfFolded(string sourcePath, string name, string target)
        {
            // Another spelling written here earlier: one item in the destination means the two would fold. A different
            // item (a case-sensitive destination) is fine, but the short-name test below must still run.
            if (written.TryGetValue(name, out string? first)
                && PathValidator.EntryExists(target) && FileIdentity.SameItem(target, first) != false)
            {
                throw new IOException(CaseClashError(sourcePath, movedSome: renameItems));
            }

            if (name.Contains('~') && PathValidator.EntryExists(target) && OwnName(target) is { } real
                && !string.Equals(real, name, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"'{sourcePath}' was not copied: in the destination '{name}' is a short name of '{real}', so the two would become one item. {Stopped(renameItems)} Rename it first.");
            }

            written.TryAdd(name, target);
        }

        foreach (FileInfo file in source.EnumerateFiles())
        {
            job.CancellationToken.ThrowIfCancellationRequested();
            string targetFile = Path.Combine(destDir, file.Name);
            if (PathValidator.NeedsExtendedPath(file.FullName) || PathValidator.NeedsExtendedPath(targetFile))
                throw new IOException(UnsupportedNameError(file.FullName, movedSome: renameItems));
            StopIfFolded(file.FullName, file.Name, targetFile);
            // Without Replace the destination folder is new (this job made it), so a file already there is a clash
            // (another spelling of a name, a short 8.3 alias) or another program: skipping it would lose it on a move.
            if (!overwrite && File.Exists(targetFile))
                throw new IOException($"'{file.FullName}' was not copied: '{targetFile}' appeared in the destination (another spelling of the same name, or another program). {Stopped(renameItems)}");

            TransferFileWithProgress(
                file.FullName,
                targetFile,
                isMove: renameItems,
                overwrite: overwrite,
                job,
                delta => onProgress(file.Name, delta, 0));

            onProgress(file.Name, 0, 1);
        }

        foreach (DirectoryInfo sub in source.EnumerateDirectories())
        {
            job.CancellationToken.ThrowIfCancellationRequested();
            job.WaitIfPaused();
            string targetSub = Path.Combine(destDir, sub.Name);
            if (PathValidator.NeedsExtendedPath(sub.FullName) || PathValidator.NeedsExtendedPath(targetSub))
                throw new IOException(UnsupportedNameError(sub.FullName, movedSome: renameItems));
            StopIfFolded(sub.FullName, sub.Name, targetSub);
            // Without Replace the destination folder is new, so a folder already there is another spelling or another
            // program: merging into it would put this folder's files in another folder.
            if (!overwrite && PathValidator.EntryExists(targetSub))
                throw new IOException($"'{sub.FullName}' was not copied: '{targetSub}' appeared in the destination (another spelling of the same name, or another program). {Stopped(renameItems)}");
            bool isLink = IsLinkOrStop(sub, movedSome: renameItems);

            if (renameItems && !PathValidator.EntryExists(targetSub))
            {
                // A whole subfolder that is new to the destination moves in one rename.
                var (files, bytes) = isLink ? (0, 0L) : CountTree(sub, job.CancellationToken);
                if (isLink)
                    Directory.Move(sub.FullName, targetSub);
                else
                    MoveDirectoryReleasingHandles(sub.FullName, targetSub);
                onProgress(sub.Name, bytes, files);
                continue;
            }

            if (isLink)
            {
                // Copying: recreate the link. Moving onto an existing folder: leave the link where it is.
                if (!renameItems && !PathValidator.EntryExists(targetSub))
                    RecreateFolderLink(sub, targetSub);
                continue;
            }

            // A destination subfolder that is a link back into the source would have the source copied onto itself,
            // and a move would then delete it. Stop the item instead; the source is only deleted after a full copy.
            if (sourceRootId is { } rootId && Directory.Exists(targetSub) && FileLinks.IsLink(new DirectoryInfo(targetSub))
                && SamePlace.LeadsInto(targetSub, rootId))
                throw new IOException($"'{targetSub}' is a link into the folder being {(renameItems ? "moved" : "copied")}. {Stopped(renameItems)}");
            // The same for a real folder: merging a folder into its own parent under another spelling (a subst drive)
            // reaches the source itself here when a subfolder has the parent's name.
            if (sourceRootId is { } sourceRoot && Directory.Exists(targetSub) && FileIdentity.TryGet(targetSub) is { } targetId
                && FileIdentity.Same(targetId, sourceRoot))
                throw new IOException($"'{targetSub}' is the folder being {(renameItems ? "moved" : "copied")}, under another name. {Stopped(renameItems)}");

            TransferTree(sub, targetSub, renameItems, overwrite, job, onProgress, sourceRootId);
        }

        if (createdHere)
            FileCopier.CopyFolderMetadata(source, destDir);
    }

    /// <summary>A link to the same place if Windows allows it (symbolic link), else an empty folder as before.</summary>
    private static void RecreateFolderLink(DirectoryInfo link, string targetPath)
    {
        string? linkTarget = null;
        try { linkTarget = link.LinkTarget; } catch { }

        if (!string.IsNullOrEmpty(linkTarget))
        {
            try
            {
                Directory.CreateSymbolicLink(targetPath, linkTarget);
                return;
            }
            catch
            {
                // Creating links needs Developer Mode or admin rights.
            }
        }

        Directory.CreateDirectory(targetPath);
    }

    /// <summary>Removes the folders a file-by-file move left empty. False if something is still in them.</summary>
    private static bool DeleteEmptiedTree(DirectoryInfo dir)
    {
        bool empty = true;
        foreach (DirectoryInfo sub in dir.EnumerateDirectories())
        {
            if (FileLinks.IsLink(sub) || !DeleteEmptiedTree(sub))
                empty = false;
        }

        if (!empty || dir.EnumerateFileSystemInfos().Any())
            return false;

        if ((dir.Attributes & FileAttributes.ReadOnly) != 0)
            dir.Attributes &= ~FileAttributes.ReadOnly;
        dir.Delete(recursive: false);
        return true;
    }

    /// <summary>
    /// Files and bytes under a folder, for progress: every file (hidden ones and cloud placeholders included), never
    /// through a link. A folder that cannot be opened ends the count early instead of failing the job.
    /// </summary>
    private static (int Files, long Bytes) CountTree(DirectoryInfo dir, CancellationToken ct)
    {
        int count = 0;
        long bytes = 0;
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = 0 };

        try
        {
            // Created inside the try: opening the top folder itself can fail too, and a count is only for progress.
            var lengths = new FileSystemEnumerable<long>(dir.FullName, (ref FileSystemEntry entry) => entry.Length, options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
                ShouldRecursePredicate = (ref FileSystemEntry entry) => !FileLinks.IsLink(ref entry)
            };
            foreach (long length in lengths)
            {
                ct.ThrowIfCancellationRequested();
                count++;
                bytes += length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // e.g. an online-only folder whose sync app is not running; the copy itself reports it
        }

        return (count, bytes);
    }

    private static bool SameRoot(string a, string b)
    {
        string? rootA = Path.GetPathRoot(a);
        return !string.IsNullOrEmpty(rootA) && string.Equals(rootA, Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether a folder about to be copied or moved is a link. When that cannot be told, the item stops before anything
    /// is deleted: treating it as a link would copy nothing, and the delete afterwards might see a real folder.
    /// </summary>
    private static bool IsLinkOrStop(DirectoryInfo folder, bool movedSome = false) =>
        FileLinks.TryIsLink(folder)
        ?? throw new IOException($"Cannot tell whether '{folder.FullName}' is a link or a folder (it may have been removed, or a sync app holds it). {Stopped(movedSome)}");

    /// <summary>The item's own name as stored ("longfoldername" for "LONGFO~1"), a link's own rather than its target's.</summary>
    private static string? OwnName(string path)
    {
        using var handle = NativeFile.OpenForMetadata(path, openLinkItself: true);
        return !handle.IsInvalid && NativeFile.FinalPath(handle) is { } final ? Path.GetFileName(final) : null;
    }

    private static string CaseClashError(string path, bool movedSome) =>
        $"'{path}' differs from another item in its folder only by letter case, and the destination cannot hold both. {Stopped(movedSome)} Rename one of them first.";

    private static string UnsupportedNameError(string path, bool movedSome = false) =>
        $"'{path}' has a name Windows programs cannot copy or move (a device name such as 'nul', or a name ending with a dot or a space). {Stopped(movedSome)} Rename it first; Orbit can rename and delete it.";

    // A move into an existing folder on the same drive renames item by item, so an item stopped halfway has already
    // given some of its contents to the destination: say so instead of implying the source is as it was.
    private static string Stopped(bool movedSome) => movedSome
        ? "Stopped here: what was moved before this point is already in the destination. Nothing was deleted."
        : "Nothing was deleted.";

    // ERROR_NOT_SAME_DEVICE: the rename would cross volumes.
    private static bool IsNotSameDevice(Exception ex) => (ex.HResult & 0xFFFF) == 17;

    // ERROR_ACCESS_DENIED, ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION.
    private static bool IsInUseOrDenied(Exception ex) => (ex.HResult & 0xFFFF) is 5 or 32 or 33;

    private static (int FileCount, long TotalBytes) MeasureWorkload(IReadOnlyList<string> paths, CancellationToken ct)
    {
        int count = 0;
        long bytes = 0;

        foreach (string raw in paths)
        {
            ct.ThrowIfCancellationRequested();
            string p = PathValidator.NormalizePath(raw);
            if (File.Exists(p))
            {
                count++;
                try { bytes += new FileInfo(p).Length; } catch { }
            }
            else if (Directory.Exists(p))
            {
                var di = new DirectoryInfo(p);
                if (FileLinks.IsLink(di))
                    continue; // a link is recreated, not copied

                var (files, size) = CountTree(di, ct);
                count += files;
                bytes += size;
            }
        }

        return (count, bytes);
    }

    private static FileConflictContext BuildConflict(string src, string dst, bool isDir)
    {
        long? sLen = null, dLen = null;
        DateTime sMod = DateTime.MinValue, dMod = DateTime.MinValue;
        try
        {
            if (!isDir)
            {
                var sf = new FileInfo(src); sLen = sf.Length; sMod = sf.LastWriteTime;
                if (File.Exists(dst)) { var df = new FileInfo(dst); dLen = df.Length; dMod = df.LastWriteTime; }
            }
            else
            {
                sMod = Directory.GetLastWriteTime(src);
                dMod = Directory.GetLastWriteTime(dst);
            }
        }
        catch { }

        return new FileConflictContext(src, dst, isDir, sLen, sMod, dLen, dMod);
    }

    /// <summary>
    /// The job the one-bar queue view shows: the one copying now, else the next one waiting, else the newest.
    /// <see cref="Jobs"/> is newest first, so the next to run is the last waiting one.
    /// </summary>
    public FileOperationJob? CurrentJob =>
        Jobs.FirstOrDefault(j => j.Status is JobStatus.Running or JobStatus.Paused)
        ?? Jobs.LastOrDefault(j => j.Status == JobStatus.Queued)
        ?? Jobs.FirstOrDefault();

    // Called after every insert, removal and status change (all on the UI thread).
    private void RecalculateActiveCount()
    {
        ActiveJobCount = Jobs.Count(j => j.IsActive);
        OnPropertyChanged(nameof(CurrentJob));
    }

    /// <summary>
    /// Job display updates run below input and rendering, so a long copy never makes the window wait for them,
    /// and all at this one priority, so they run in the order posted.
    /// </summary>
    private const DispatcherPriority JobUiPriority = DispatcherPriority.Background;

    /// <summary>
    /// Changes a job's display on the UI thread without waiting for it, so a busy UI thread does not hold up the
    /// copy. <see cref="WaitForUi"/> runs before a job counts as finished.
    /// </summary>
    private static void UpdateJob(FileOperationJob job, Action action)
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(action, JobUiPriority);
        else
            action();
    }

    /// <summary>Waits until the UI thread has applied every change posted so far.</summary>
    private static void WaitForUi()
    {
        if (Application.Current?.Dispatcher is { HasShutdownStarted: false } dispatcher && !dispatcher.CheckAccess())
        {
            try { dispatcher.Invoke(() => { }, JobUiPriority, CancellationToken.None, TimeSpan.FromSeconds(5)); }
            catch (Exception ex) when (ex is TaskCanceledException or InvalidOperationException) { }
        }
    }

    /// <summary>
    /// Progress for the queue row. Only the newest update waits for the UI thread; an older one not yet shown is
    /// replaced. An update that arrives after the job paused or stopped is dropped (it would overwrite "Paused").
    /// </summary>
    private sealed class LatestProgress(FileOperationJob job)
    {
        private Action? _latest;
        private int _scheduled;

        public void Post(Action apply)
        {
            Interlocked.Exchange(ref _latest, apply);
            if (Application.Current?.Dispatcher is not { } dispatcher || dispatcher.CheckAccess())
                Apply();
            else if (Interlocked.Exchange(ref _scheduled, 1) == 0)
                dispatcher.BeginInvoke(Apply, JobUiPriority);
        }

        private void Apply()
        {
            Volatile.Write(ref _scheduled, 0);
            if (Interlocked.Exchange(ref _latest, null) is { } apply && job.Status == JobStatus.Running)
                apply();
        }
    }

    /// <summary>
    /// What happened to each item, handed to the UI thread in batches: recording 2,000 items one by one rebuilt the
    /// hover text 2,000 times and kept input waiting for up to 0.75 s.
    /// </summary>
    private sealed class OutcomeBatch(FileOperationJob job)
    {
        private readonly ConcurrentQueue<(string, JobItemOutcome, string?)> _pending = new();
        private int _scheduled;

        public void Post(string sourcePath, JobItemOutcome outcome, string? targetPath = null)
        {
            _pending.Enqueue((sourcePath, outcome, targetPath));
            if (Application.Current?.Dispatcher is not { } dispatcher || dispatcher.CheckAccess())
                Record();
            else if (Interlocked.Exchange(ref _scheduled, 1) == 0)
                dispatcher.BeginInvoke(Record, JobUiPriority);
        }

        private void Record()
        {
            Volatile.Write(ref _scheduled, 0);
            var batch = new List<(string, JobItemOutcome, string?)>();
            while (_pending.TryDequeue(out var result))
                batch.Add(result);
            if (batch.Count > 0)
                job.RecordItems(batch);
        }
    }

    private static void DispatchUi(Action action)
    {
        if (Application.Current?.Dispatcher is { } dispatcher)
        {
            if (dispatcher.CheckAccess())
                action();
            else
                dispatcher.Invoke(action);
        }
        else
        {
            action();
        }
    }

    /// <summary>
    /// Cancels every job and waits up to <paramref name="timeout"/> for the running one to stop, so its
    /// half-written file is removed before the app exits. Jobs still waiting simply never start.
    /// </summary>
    public async Task CancelAllAsync(TimeSpan timeout)
    {
        var running = Jobs.Where(j => j.Status is JobStatus.Running or JobStatus.Paused).ToList();
        foreach (FileOperationJob job in Jobs.Where(j => j.IsActive).ToList())
            job.Cancel();

        try
        {
            await Task.WhenAll(running.Select(j => j.Finished)).WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            _logger.Warn("Queue", "A cancelled job did not stop in time; exiting anyway.");
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _shutdownCts.Cancel();
        _channel.Writer.TryComplete();
        foreach (var j in Jobs)
        {
            if (j.IsActive)
                j.Cancel();
        }
        _shutdownCts.Dispose();
    }
}
