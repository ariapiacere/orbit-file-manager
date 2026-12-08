using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrbitFileManager.Models;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using System.Windows;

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
    public void RecordItem(string sourcePath, JobItemOutcome outcome, string? targetPath = null)
    {
        _outcomes[sourcePath] = (outcome, targetPath);
        if (outcome == JobItemOutcome.Done && targetPath is not null)
            CreatedPaths.Add(targetPath);
        OnPropertyChanged(nameof(ItemsToolTip));
    }

    /// <summary>For a move: where each item that made it ended up (source, target). Read on the UI thread.</summary>
    public IReadOnlyList<(string Source, string Target)> MovedItems =>
        IsMove
            ? _outcomes.Where(o => o.Value.Outcome == JobItemOutcome.Done && o.Value.Target is not null)
                .Select(o => (o.Key, o.Value.Target!)).ToList()
            : [];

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
    private const int CopyBufferSize = 131_072;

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
                    job.MarkFinished();
                    continue;
                }

                try
                {
                    await ExecuteJobAsync(job);
                }
                finally
                {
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
            IReadOnlyList<string> toTransfer = job.SourcePaths;
            int renamed = 0;
            if (job.IsMove)
                toTransfer = MoveByRenaming(job, out renamed);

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

                UpdateJob(job, () =>
                {
                    job.CurrentFileName = currentName;
                    job.ProcessedFiles = processedFiles;
                    job.CompletedBytes = transferredBytes;
                    job.ProgressPercent = pct;
                    job.SpeedText = speed;
                    job.EtaText = eta;
                    job.SummaryText = $"{processedFiles:N0}/{job.TotalFiles:N0} files • {FileSizeFormatter.FormatBytes(transferredBytes)} / {FileSizeFormatter.FormatBytes(totalBytes)}";
                });
            }

            foreach (string rawSource in toTransfer)
            {
                job.CancellationToken.ThrowIfCancellationRequested();
                job.WaitIfPaused();

                string sourcePath = PathValidator.NormalizePath(rawSource);
                bool isDir = Directory.Exists(sourcePath);
                bool isFile = !isDir && File.Exists(sourcePath);

                if (!isDir && !isFile)
                {
                    job.Errors.Add($"Source not found: '{sourcePath}'");
                    UpdateJob(job, () => job.RecordItem(rawSource, JobItemOutcome.Failed));
                    continue;
                }

                string itemName = Path.GetFileName(sourcePath);
                string? srcParent = Path.GetDirectoryName(sourcePath);
                bool sameFolder = srcParent is not null && PathValidator.PathsEqual(srcParent, job.DestinationDirectory);

                if (sameFolder && job.IsMove)
                {
                    UpdateJob(job, () => job.RecordItem(rawSource, JobItemOutcome.Skipped));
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

                    if (isDir && PathValidator.IsSameOrSubPath(sourcePath, targetPath))
                    {
                        job.Errors.Add($"Cannot {(job.IsMove ? "move" : "copy")} '{itemName}' into itself or its subfolder.");
                        UpdateJob(job, () => job.RecordItem(rawSource, JobItemOutcome.Failed));
                        continue;
                    }

                    if (PathValidator.EntryExists(targetPath))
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
                            UpdateJob(job, () => job.RecordItem(rawSource, JobItemOutcome.Skipped));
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
                    UpdateJob(job, () => job.RecordItem(rawSource, JobItemOutcome.Done, created));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.Error("Queue", $"Error transferring '{sourcePath}'.", ex);
                    job.Errors.Add($"'{itemName}': {ex.Message}");
                    UpdateJob(job, () => job.RecordItem(rawSource, JobItemOutcome.Failed));
                }
            }

            UpdateJob(job, () =>
            {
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

        string destDir = Path.GetDirectoryName(destFile) ?? throw new IOException("Invalid destination path.");
        string tempFile = Path.Combine(destDir, $".{Path.GetFileName(destFile)}.orbit_part_{Guid.NewGuid():N}");

        try
        {
            using (var srcStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.SequentialScan))
            using (var tmpStream = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize))
            {
                byte[] buffer = new byte[CopyBufferSize];
                int read;
                while ((read = srcStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    job.CancellationToken.ThrowIfCancellationRequested();
                    job.WaitIfPaused();
                    tmpStream.Write(buffer, 0, read);
                    onBytesCopied(read);
                }
                tmpStream.Flush(flushToDisk: true);
            }

            File.SetLastWriteTimeUtc(tempFile, srcInfo.LastWriteTimeUtc);

            FileTransferCommit.MoveFile(tempFile, destFile, overwrite, job.CancellationToken, job.WaitIfPaused);

            if (isMove)
                DeleteFileEvenIfReadOnly(sourceFile); // the copy is in place: a read-only source must not fail the move
        }
        catch
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            throw;
        }
    }

    /// <summary>
    /// The first step of a move: renames every item that stays on its drive and whose name is free in the
    /// destination. Returns the items left to copy (other drive, name taken, or not movable into the destination).
    /// </summary>
    private List<string> MoveByRenaming(FileOperationJob job, out int renamed)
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

            // Everything else (missing source, same folder, into itself, name taken) keeps its handling below.
            if (!SameRoot(sourcePath, targetPath) ||
                (!isDir && !File.Exists(sourcePath)) ||
                string.IsNullOrEmpty(itemName) ||
                PathValidator.PathsEqual(Path.GetDirectoryName(sourcePath), job.DestinationDirectory) ||
                (isDir && PathValidator.IsSameOrSubPath(sourcePath, targetPath)) ||
                PathValidator.EntryExists(targetPath))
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
                UpdateJob(job, () => job.RecordItem(rawSource, JobItemOutcome.Failed));
                continue;
            }

            renamed++;
            int done = renamed;
            UpdateJob(job, () =>
            {
                job.RecordItem(rawSource, JobItemOutcome.Done, targetPath);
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

        if ((source.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            // A junction or folder link: recreate the link, never copy what it points to.
            if (!PathValidator.EntryExists(destDir))
                RecreateFolderLink(source, destDir);
            if (isMove)
                Directory.Delete(source.FullName, recursive: false); // removes the link only
            return;
        }

        // Moving into an existing folder on the same drive: move file by file (renames), no copying.
        bool renameItems = isMove && SameRoot(source.FullName, destDir);
        TransferTree(source, destDir, renameItems, overwrite, job, onProgress);

        if (!isMove)
            return;

        if (renameItems)
        {
            if (!DeleteEmptiedTree(source))
                throw new IOException($"Some items could not be moved and are still in '{source.FullName}'.");
        }
        else
        {
            DeleteTreeEvenIfReadOnly(source); // everything was copied; only now remove the source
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
        Action<string, long, int> onProgress)
    {
        job.CancellationToken.ThrowIfCancellationRequested();
        job.WaitIfPaused();

        if (File.Exists(destDir))
            throw new IOException($"Cannot merge folder '{source.Name}' onto an existing file of the same name.");
        Directory.CreateDirectory(destDir);

        foreach (FileInfo file in source.EnumerateFiles())
        {
            job.CancellationToken.ThrowIfCancellationRequested();
            string targetFile = Path.Combine(destDir, file.Name);
            if (!overwrite && File.Exists(targetFile))
                continue;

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
            bool isLink = (sub.Attributes & FileAttributes.ReparsePoint) != 0;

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

            TransferTree(sub, targetSub, renameItems, overwrite, job, onProgress);
        }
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
            if ((sub.Attributes & FileAttributes.ReparsePoint) != 0 || !DeleteEmptiedTree(sub))
                empty = false;
        }

        if (!empty || dir.EnumerateFileSystemInfos().Any())
            return false;

        if ((dir.Attributes & FileAttributes.ReadOnly) != 0)
            dir.Attributes &= ~FileAttributes.ReadOnly;
        dir.Delete(recursive: false);
        return true;
    }

    /// <summary>Deletes a copied source folder. Read-only files (e.g. in .git) would otherwise stop it halfway.</summary>
    private static void DeleteTreeEvenIfReadOnly(DirectoryInfo dir)
    {
        foreach (FileInfo file in dir.EnumerateFiles())
        {
            if ((file.Attributes & FileAttributes.ReadOnly) != 0)
                file.Attributes &= ~FileAttributes.ReadOnly;
            file.Delete();
        }

        foreach (DirectoryInfo sub in dir.EnumerateDirectories())
        {
            if ((sub.Attributes & FileAttributes.ReparsePoint) != 0)
                sub.Delete(recursive: false); // the link only, never what it points to
            else
                DeleteTreeEvenIfReadOnly(sub);
        }

        if ((dir.Attributes & FileAttributes.ReadOnly) != 0)
            dir.Attributes &= ~FileAttributes.ReadOnly;
        dir.Delete(recursive: false);
    }

    private static void DeleteFileEvenIfReadOnly(string path)
    {
        FileAttributes attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }

    private static (int Files, long Bytes) CountTree(DirectoryInfo dir, CancellationToken ct)
    {
        int count = 0;
        long bytes = 0;
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (FileInfo fi in dir.EnumerateFiles("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            count++;
            try { bytes += fi.Length; } catch { }
        }
        return (count, bytes);
    }

    private static bool SameRoot(string a, string b)
    {
        string? rootA = Path.GetPathRoot(a);
        return !string.IsNullOrEmpty(rootA) && string.Equals(rootA, Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);
    }

    // ERROR_NOT_SAME_DEVICE: the rename would cross volumes.
    private static bool IsNotSameDevice(Exception ex) => (ex.HResult & 0xFFFF) == 17;

    // ERROR_ACCESS_DENIED, ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION.
    private static bool IsInUseOrDenied(Exception ex) => (ex.HResult & 0xFFFF) is 5 or 32 or 33;

    private static (int FileCount, long TotalBytes) MeasureWorkload(IReadOnlyList<string> paths, CancellationToken ct)
    {
        int count = 0;
        long bytes = 0;
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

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
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;

                foreach (FileInfo fi in di.EnumerateFiles("*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    count++;
                    try { bytes += fi.Length; } catch { }
                }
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

    private static void UpdateJob(FileOperationJob job, Action action) => DispatchUi(action);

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
