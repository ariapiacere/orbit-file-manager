using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace OrbitFileManager.Services.FileOperations;

public enum BatchCaseMode
{
    KeepOriginal = 0,
    Lowercase = 1,
    Uppercase = 2,
    TitleCase = 3,
    SentenceCase = 4
}

public sealed class BatchRenameOptions
{
    public string BaseNameOverride { get; set; } = string.Empty;
    public string Prefix { get; set; } = string.Empty;
    public string Suffix { get; set; } = string.Empty;
    public string FindText { get; set; } = string.Empty;
    public string ReplaceText { get; set; } = string.Empty;
    public bool UseRegex { get; set; }
    public bool CaseSensitiveFind { get; set; }
    public string RemoveCharacters { get; set; } = string.Empty;
    public BatchCaseMode Capitalization { get; set; } = BatchCaseMode.KeepOriginal;

    public bool EnableNumbering { get; set; }
    public int NumberStart { get; set; } = 1;
    public int NumberStep { get; set; } = 1;
    public int NumberDigits { get; set; } = 3;
    public string NumberSeparator { get; set; } = "_";

    public bool PreserveExtension { get; set; } = true;
}

public sealed class BatchRenamePreviewItem
{
    public required string OriginalFullPath { get; init; }
    public required string ParentDirectory { get; init; }
    public required bool IsDirectory { get; init; }
    public required string OriginalName { get; init; }
    public required string NewName { get; set; }
    public bool IsChanged => !string.Equals(OriginalName, NewName, StringComparison.Ordinal);
    public bool HasError { get; set; }
    public string StatusMessage { get; set; } = "Ready";

    public string TargetFullPath => Path.Combine(ParentDirectory, NewName);
}

public sealed record BatchRenamePlan(
    IReadOnlyList<BatchRenamePreviewItem> Items,
    int ChangedCount,
    int ErrorCount,
    string? GlobalValidationError)
{
    public bool CanApply => ChangedCount > 0 && ErrorCount == 0 && string.IsNullOrEmpty(GlobalValidationError);
}

public sealed record RenamePair(string PreviousFullPath, string NewFullPath, bool IsDirectory);

/// <summary>
/// How a batch rename or an undo ended. <see cref="Renamed"/> lists what that run changed, old path to new path (empty
/// when it failed): each caller gets its own list, so tags and tabs never follow another run's renames.
/// </summary>
public sealed record BatchRenameResult(bool Success, int Count, string? ErrorMessage, IReadOnlyList<RenamePair> Renamed)
{
    public static BatchRenameResult Failed(string errorMessage) => new(false, 0, errorMessage, []);

    public void Deconstruct(out bool success, out int count, out string? errorMessage) =>
        (success, count, errorMessage) = (Success, Count, ErrorMessage);
}

/// <summary>An item to rename, as listed: whether it is a folder comes from the listing, not from the disk.</summary>
public sealed record RenameSource(string FullPath, bool IsDirectory);

/// <summary>
/// The names already in each folder of a batch, read once per folder and compared case-insensitively. A rename plan
/// checks collisions against this instead of asking the disk once per item and per keystroke.
/// </summary>
public sealed class FolderNames
{
    private readonly Dictionary<string, HashSet<string>> _byFolder;

    private FolderNames(Dictionary<string, HashSet<string>> byFolder) => _byFolder = byFolder;

    /// <summary>How many folders were listed.</summary>
    public int FolderCount => _byFolder.Count;

    /// <summary>Lists each folder once. <paramref name="listNames"/> returns the names in a folder (default: the disk,
    /// hidden and system entries included). A folder that cannot be listed counts as empty.</summary>
    public static FolderNames Read(
        IEnumerable<string> folders,
        Func<string, IEnumerable<string>>? listNames = null,
        CancellationToken cancellationToken = default)
    {
        listNames ??= ListNamesOnDisk;
        var byFolder = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (byFolder.ContainsKey(folder))
                continue;

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string name in listNames(folder))
                    names.Add(name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            byFolder[folder] = names;
        }
        return new FolderNames(byFolder);
    }

    public bool Contains(string folder, string name) =>
        _byFolder.TryGetValue(folder, out var names) && names.Contains(name);

    private static IEnumerable<string> ListNamesOnDisk(string folder) =>
        new System.IO.Enumeration.FileSystemEnumerable<string>(
            folder,
            (ref System.IO.Enumeration.FileSystemEntry entry) => entry.FileName.ToString(),
            new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true, RecurseSubdirectories = false });
}

public sealed class BatchRenameService
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    private readonly StructuredLogger _logger;
    private readonly Stack<IReadOnlyList<RenamePair>> _undoStack = new();

    // Renames and undos run one after the other: an undo started while another one renames would check names that are
    // still moving, and two undos at once both took the same batch.
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    // Called with each entry's current path just before it is moved (tests hold a run here).
    private readonly Action<string>? _beforeEntryMove;

    public bool CanUndo => _undoStack.Count > 0;

    /// <summary>The renames the next undo would reverse, or null when there is nothing to undo.</summary>
    public IReadOnlyList<RenamePair>? PeekUndo()
    {
        lock (_undoStack)
            return _undoStack.Count > 0 ? _undoStack.Peek() : null;
    }

    public BatchRenameService(StructuredLogger logger, Action<string>? beforeEntryMove = null)
    {
        _logger = logger;
        _beforeEntryMove = beforeEntryMove;
    }

    /// <summary>Builds a plan for paths: checks which are folders and lists their folders once (tests and scripts).</summary>
    public BatchRenamePlan BuildPlan(IReadOnlyList<string> sourcePaths, BatchRenameOptions options)
    {
        var sources = sourcePaths
            .Select(PathValidator.NormalizePath)
            .Select(path => new RenameSource(path, Directory.Exists(path)))
            .ToList();
        return BuildPlan(sources, options, FolderNames.Read(sources.Select(s => ParentOf(s.FullPath))));
    }

    /// <summary>
    /// Builds the plan without touching the disk: folder or file comes from <paramref name="sources"/> (full paths as
    /// listed), names already taken from <paramref name="existing"/>. Cheap enough to run after every keystroke.
    /// </summary>
    public BatchRenamePlan BuildPlan(
        IReadOnlyList<RenameSource> sources,
        BatchRenameOptions options,
        FolderNames existing,
        CancellationToken cancellationToken = default)
    {
        Regex? compiledRegex = null;
        if (!string.IsNullOrEmpty(options.FindText) && options.UseRegex)
        {
            try
            {
                RegexOptions rxOpts = RegexOptions.CultureInvariant;
                if (!options.CaseSensitiveFind)
                    rxOpts |= RegexOptions.IgnoreCase;
                compiledRegex = new Regex(options.FindText, rxOpts, RegexTimeout);
            }
            catch (ArgumentException ex)
            {
                return new BatchRenamePlan([], 0, 1, $"Invalid Regular Expression: {ex.Message}");
            }
        }

        var items = new List<BatchRenamePreviewItem>(sources.Count);
        var sourceSet = new HashSet<string>(sources.Select(s => s.FullPath), StringComparer.OrdinalIgnoreCase);

        int currentNumber = options.NumberStart;
        int step = options.NumberStep == 0 ? 1 : options.NumberStep;
        int digits = Math.Clamp(options.NumberDigits, 1, 10);

        foreach (var source in sources)
        {
            if ((items.Count & 255) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            string fullPath = source.FullPath;
            bool isDir = source.IsDirectory;
            string parentDir = ParentOf(fullPath);
            string originalName = Path.GetFileName(fullPath);

            bool splitExt = options.PreserveExtension && !isDir;
            string workingStem = splitExt ? Path.GetFileNameWithoutExtension(originalName) : originalName;
            string preservedExt = splitExt ? Path.GetExtension(originalName) : string.Empty;

            string? transformError = null;

            try
            {
                if (!string.IsNullOrEmpty(options.BaseNameOverride))
                {
                    workingStem = options.BaseNameOverride;
                }
                else if (!string.IsNullOrEmpty(options.FindText))
                {
                    if (compiledRegex is not null)
                    {
                        workingStem = compiledRegex.Replace(workingStem, options.ReplaceText);
                    }
                    else
                    {
                        StringComparison cmp = options.CaseSensitiveFind
                            ? StringComparison.Ordinal
                            : StringComparison.OrdinalIgnoreCase;
                        workingStem = workingStem.Replace(options.FindText, options.ReplaceText, cmp);
                    }
                }

                if (!string.IsNullOrEmpty(options.RemoveCharacters))
                {
                    var removeSet = options.RemoveCharacters.ToHashSet();
                    var sb = new StringBuilder(workingStem.Length);
                    foreach (char c in workingStem)
                    {
                        if (!removeSet.Contains(c))
                            sb.Append(c);
                    }
                    workingStem = sb.ToString();
                }

                workingStem = ApplyCase(workingStem, options.Capitalization);
                workingStem = options.Prefix + workingStem + options.Suffix;

                if (options.EnableNumbering)
                {
                    string numStr = currentNumber.ToString($"D{digits}", CultureInfo.InvariantCulture);
                    string sep = string.IsNullOrEmpty(workingStem) ? string.Empty : options.NumberSeparator;
                    workingStem = $"{workingStem}{sep}{numStr}";
                    currentNumber += step;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                transformError = "Regex evaluation timed out.";
            }
            catch (Exception ex)
            {
                transformError = ex.Message;
            }

            string candidateName = workingStem + preservedExt;
            var previewItem = new BatchRenamePreviewItem
            {
                OriginalFullPath = fullPath,
                ParentDirectory = parentDir,
                IsDirectory = isDir,
                OriginalName = originalName,
                NewName = candidateName
            };

            if (transformError is not null)
            {
                previewItem.HasError = true;
                previewItem.StatusMessage = transformError;
            }
            else
            {
                var (valid, err) = PathValidator.ValidateEntryName(candidateName);
                if (!valid)
                {
                    previewItem.HasError = true;
                    previewItem.StatusMessage = err ?? "Invalid filename";
                }
                else if (!previewItem.IsChanged)
                {
                    previewItem.StatusMessage = "Unchanged";
                }
            }

            items.Add(previewItem);
        }

        // Duplicate targets inside the batch (case-insensitive per Windows NTFS rules). Valid names cannot end in a
        // space or period, so the plain path compares like the normalized one.
        var targetGroups = items
            .GroupBy(i => i.TargetFullPath, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);

        foreach (var dupGroup in targetGroups)
        {
            foreach (var dup in dupGroup)
            {
                dup.HasError = true;
                dup.StatusMessage = "Duplicate target filename in batch";
            }
        }

        // Collisions with names already in the folder that are not part of the batch
        foreach (var item in items)
        {
            if (item.HasError || !item.IsChanged)
                continue;

            if (!sourceSet.Contains(item.TargetFullPath) && existing.Contains(item.ParentDirectory, item.NewName))
            {
                item.HasError = true;
                item.StatusMessage = "Target name already exists in folder";
            }
        }

        int changedCount = items.Count(i => i.IsChanged);
        int errorCount = items.Count(i => i.HasError);

        return new BatchRenamePlan(items, changedCount, errorCount, null);
    }

    /// <summary>Renames the plan's changed items. Waits for a rename or undo that is still running.</summary>
    public Task<BatchRenameResult> ExecutePlanAsync(BatchRenamePlan plan) => OneAtATimeAsync(() => ExecutePlan(plan));

    private BatchRenameResult ExecutePlan(BatchRenamePlan plan)
    {
        if (!plan.CanApply)
            return BatchRenameResult.Failed("The rename plan contains unresolved validation conflicts or no changes.");

        var pairs = plan.Items
            .Where(i => i.IsChanged)
            .Select(i => new RenamePair(i.OriginalFullPath, i.TargetFullPath, i.IsDirectory))
            .ToList();

        var (error, notRestored) = MoveInTwoSteps(pairs, ".orbit_ren_");
        if (error is null)
        {
            lock (_undoStack)
            {
                _undoStack.Push(pairs);
            }
            _logger.Info("BatchRename", $"Successfully renamed {pairs.Count} items.");
            return new BatchRenameResult(true, pairs.Count, null, pairs);
        }

        _logger.Error("BatchRename", $"Batch rename failed; {notRestored.Count} item(s) could not be restored.", error);
        return BatchRenameResult.Failed($"Batch rename stopped: {error.Message} {DescribeRestore(notRestored)}");
    }

    private async Task<BatchRenameResult> OneAtATimeAsync(Func<BatchRenameResult> work)
    {
        await _oneAtATime.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(work).ConfigureAwait(false);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    /// <summary>
    /// Renames in two steps, every entry to a temporary name and then every entry to its new name, so names can swap.
    /// If any step fails, every entry gets its original name back, including the ones already renamed. Returns the
    /// error, if any, and the original paths of entries that could not be restored.
    /// </summary>
    private (Exception? Error, List<string> NotRestored) MoveInTwoSteps(IReadOnlyList<RenamePair> pairs, string tempPrefix)
    {
        var temps = new List<string?>(pairs.Count);
        int finished = 0;
        try
        {
            foreach (var pair in pairs)
            {
                string temp = Path.Combine(ParentOf(pair.PreviousFullPath), $"{tempPrefix}{Guid.NewGuid():N}");
                MoveEntry(pair.PreviousFullPath, temp, pair.IsDirectory);
                temps.Add(temp);
            }

            for (; finished < pairs.Count; finished++)
                MoveEntry(temps[finished]!, pairs[finished].NewFullPath, pairs[finished].IsDirectory);

            return (null, []);
        }
        catch (Exception ex)
        {
            var notRestored = new List<string>();

            // Renamed entries go back to their temporary name first: a new name may be another entry's original name.
            for (int i = finished - 1; i >= 0; i--)
            {
                try
                {
                    MoveEntry(pairs[i].NewFullPath, temps[i]!, pairs[i].IsDirectory);
                }
                catch
                {
                    notRestored.Add(pairs[i].PreviousFullPath);
                    temps[i] = null;
                }
            }

            for (int i = temps.Count - 1; i >= 0; i--)
            {
                if (temps[i] is not { } temp)
                    continue;
                try
                {
                    MoveEntry(temp, pairs[i].PreviousFullPath, pairs[i].IsDirectory);
                }
                catch
                {
                    notRestored.Add(pairs[i].PreviousFullPath);
                }
            }

            return (ex, notRestored);
        }
    }

    private static string? FindUndoBlocker(IReadOnlyList<RenamePair> batch)
    {
        var currentSet = new HashSet<string>(batch.Select(b => PathValidator.NormalizePath(b.NewFullPath)), StringComparer.OrdinalIgnoreCase);
        foreach (var pair in batch)
        {
            // Literal names: "rep." must not be answered by its neighbour "rep", nor a name of spaces by its parent.
            if (!PathValidator.EntryExists(PathValidator.ForFileSystem(PathValidator.NormalizePath(pair.NewFullPath))))
                return $"Cannot undo: '{Path.GetFileName(pair.NewFullPath)}' was moved or deleted externally.";

            string origNorm = PathValidator.NormalizePath(pair.PreviousFullPath);
            if (!currentSet.Contains(origNorm) && PathValidator.EntryExists(PathValidator.ForFileSystem(origNorm)))
                return $"Cannot undo: '{Path.GetFileName(pair.PreviousFullPath)}' now exists in the folder.";
        }
        return null;
    }

    private static string DescribeRestore(IReadOnlyList<string> notRestored) =>
        notRestored.Count == 0
            ? "Every item has its original name again."
            : $"{notRestored.Count} item(s) could not get their original name back: " +
              string.Join(", ", notRestored.Take(5).Select(Path.GetFileName)) + (notRestored.Count > 5 ? ", ..." : ".");

    private static string ParentOf(string fullPath) => Path.GetDirectoryName(fullPath) ?? string.Empty;

    public Task<BatchRenameResult> UndoLastBatchRenameWrapperAsync() => UndoLastBatchAsync();

    /// <summary>Gives the last batch its old names back. Waits for a rename or undo that is still running.</summary>
    public Task<BatchRenameResult> UndoLastBatchAsync() => OneAtATimeAsync(UndoLastBatch);

    private BatchRenameResult UndoLastBatch()
    {
        IReadOnlyList<RenamePair>? batch;
        lock (_undoStack)
        {
            if (_undoStack.Count == 0)
                return BatchRenameResult.Failed("No batch rename operation is available to undo.");
            batch = _undoStack.Pop();
        }

        // Validate before mutating: every renamed item must still exist, and original slots must be free.
        // Nothing has changed if this fails, so the batch stays undoable once the folder is sorted out.
        if (FindUndoBlocker(batch) is { } blocker)
        {
            lock (_undoStack)
            {
                _undoStack.Push(batch);
            }
            return BatchRenameResult.Failed(blocker);
        }

        var reverse = batch.Select(p => new RenamePair(p.NewFullPath, p.PreviousFullPath, p.IsDirectory)).ToList();
        var (error, notRestored) = MoveInTwoSteps(reverse, ".orbit_undo_");
        if (error is null)
        {
            _logger.Info("BatchRename", $"Undid batch rename of {batch.Count} items.");
            return new BatchRenameResult(true, batch.Count, null, reverse);
        }

        _logger.Error("BatchRename", $"Failed during batch rename undo; {notRestored.Count} item(s) could not be restored.", error);
        if (notRestored.Count == 0)
        {
            // Nothing changed in the end: the undo can be tried again.
            lock (_undoStack)
            {
                _undoStack.Push(batch);
            }
        }
        return BatchRenameResult.Failed($"Undo stopped: {error.Message} {DescribeRestore(notRestored)}");
    }

    private void MoveEntry(string source, string destination, bool isDirectory)
    {
        _beforeEntryMove?.Invoke(source);

        // Names Windows would rewrite ("nul", "rep.") are used as they are on disk, never their neighbour. Both sides
        // take the same form: Directory.Move refuses "\\?\C:\" to "C:\" as two volumes.
        if (PathValidator.NeedsExtendedPath(source) || PathValidator.NeedsExtendedPath(destination))
        {
            source = PathValidator.ToExtendedPath(source);
            destination = PathValidator.ToExtendedPath(destination);
        }
        if (isDirectory)
            Directory.Move(source, destination);
        else
            File.Move(source, destination);
    }

    private static string ApplyCase(string input, BatchCaseMode mode)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        return mode switch
        {
            BatchCaseMode.Lowercase => input.ToLowerInvariant(),
            BatchCaseMode.Uppercase => input.ToUpperInvariant(),
            BatchCaseMode.TitleCase => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(input.ToLowerInvariant()),
            BatchCaseMode.SentenceCase => char.ToUpperInvariant(input[0]) + (input.Length > 1 ? input[1..].ToLowerInvariant() : string.Empty),
            _ => input
        };
    }
}
