using OrbitFileManager.Models;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace OrbitFileManager.Services.FileOperations;

public sealed class FileOperationService
{
    private readonly StructuredLogger _logger;
    private readonly Func<string, bool> _hasNoRecycleBin;
    private readonly Func<IReadOnlyList<string>, (int ErrorCode, bool Aborted)> _shellRecycle;

    /// <param name="hasNoRecycleBin">Which paths have no Recycle Bin (network locations, removable drives). Defaults to <see cref="NetworkPaths.HasNoRecycleBin(string?)"/>; tests pass their own.</param>
    /// <param name="shellRecycle">Moves a batch of paths to the Recycle Bin (the shell's delete with undo) and returns its result. Tests pass their own, so that no test run fills the user's Recycle Bin.</param>
    public FileOperationService(StructuredLogger logger, Func<string, bool>? hasNoRecycleBin = null,
        Func<IReadOnlyList<string>, (int ErrorCode, bool Aborted)>? shellRecycle = null)
    {
        _logger = logger;
        _hasNoRecycleBin = hasNoRecycleBin ?? (path => NetworkPaths.HasNoRecycleBin(path));
        _shellRecycle = shellRecycle ?? ShellRecycle;
    }

    public Task<(bool Success, string? CreatedPath, string? ErrorMessage)> CreateFolderAsync(
        string parentDirectory,
        string folderName)
    {
        return Task.Run<(bool, string?, string?)>(() =>
        {
            var (valid, validationError) = PathValidator.ValidateEntryName(folderName);
            if (!valid)
                return (false, null, validationError);

            string normalizedParent = PathValidator.NormalizePath(parentDirectory);
            if (UnopenableParentError(normalizedParent) is { } unopenable)
                return (false, null, unopenable);
            if (!Directory.Exists(normalizedParent))
                return (false, null, $"Parent folder '{normalizedParent}' does not exist.");

            string targetPath = Path.Combine(normalizedParent, folderName);
            if (PathValidator.EntryExists(targetPath))
                return (false, null, $"An item named '{folderName}' already exists in this folder.");

            try
            {
                Directory.CreateDirectory(targetPath);
                _logger.Info("FileOps", "Created folder.", new { targetPath });
                return (true, targetPath, null);
            }
            catch (Exception ex)
            {
                _logger.Error("FileOps", "Failed to create folder.", ex, new { targetPath });
                return (false, null, $"Could not create folder '{folderName}': {ex.Message}");
            }
        });
    }

    public Task<(bool Success, string? CreatedPath, string? ErrorMessage)> CreateTextFileAsync(
        string parentDirectory,
        string fileName)
    {
        return Task.Run<(bool, string?, string?)>(() =>
        {
            var (valid, validationError) = PathValidator.ValidateEntryName(fileName);
            if (!valid)
                return (false, null, validationError);

            string normalizedParent = PathValidator.NormalizePath(parentDirectory);
            if (UnopenableParentError(normalizedParent) is { } unopenable)
                return (false, null, unopenable);
            if (!Directory.Exists(normalizedParent))
                return (false, null, $"Parent folder '{normalizedParent}' does not exist.");

            string targetPath = Path.Combine(normalizedParent, fileName);
            if (PathValidator.EntryExists(targetPath))
                return (false, null, $"An item named '{fileName}' already exists in this folder.");

            try
            {
                using var stream = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                _logger.Info("FileOps", "Created empty file.", new { targetPath });
                return (true, targetPath, null);
            }
            catch (Exception ex)
            {
                _logger.Error("FileOps", "Failed to create file.", ex, new { targetPath });
                return (false, null, $"Could not create file '{fileName}': {ex.Message}");
            }
        });
    }

    // A folder such as 'rep.' is shown as unavailable, but Windows would create the new item in its neighbour 'rep'.
    private static string? UnopenableParentError(string parent)
    {
        if (!PathValidator.NeedsExtendedPath(parent))
            return null;
        if (!Directory.Exists(PathValidator.ToExtendedPath(parent)))
            return $"Parent folder '{parent}' does not exist.";
        return $"Nothing was created: {PathValidator.CannotOpenReason(parent)}, and Windows would put the new item in another folder. Rename it first.";
    }

    public Task<(bool Success, string? NewPath, string? ErrorMessage)> RenameAsync(
        string sourcePath,
        string newName)
    {
        return Task.Run<(bool, string?, string?)>(() =>
        {
            var (valid, validationError) = PathValidator.ValidateEntryName(newName);
            if (!valid)
                return (false, null, validationError);

            string normalizedSource = PathValidator.NormalizePath(sourcePath);
            // A name Windows would rewrite ("nul", "rep.") is renamed as it is on disk, not its neighbour "rep".
            string diskSource = PathValidator.ForFileSystem(normalizedSource);
            bool isDir = Directory.Exists(diskSource);
            bool isFile = !isDir && File.Exists(diskSource);

            if (!isDir && !isFile)
                return (false, null, "The selected item no longer exists.");

            string? parentDir = Path.GetDirectoryName(normalizedSource);
            if (string.IsNullOrEmpty(parentDir))
                return (false, null, "Root drives cannot be renamed here.");

            string currentName = Path.GetFileName(normalizedSource);
            if (string.Equals(currentName, newName, StringComparison.Ordinal))
                return (true, normalizedSource, null);

            string targetPath = Path.Combine(parentDir, newName);
            // Both sides in one form: Directory.Move refuses "\\?\C:\" to "C:\" as two volumes.
            string diskTarget = string.Equals(diskSource, normalizedSource, StringComparison.Ordinal)
                ? targetPath
                : PathValidator.ToExtendedPath(targetPath);
            bool isCaseOnlyRename = string.Equals(currentName, newName, StringComparison.OrdinalIgnoreCase);

            if (!isCaseOnlyRename && PathValidator.EntryExists(targetPath))
                return (false, null, $"An item named '{newName}' already exists in this folder.");

            try
            {
                if (isDir)
                {
                    if (isCaseOnlyRename)
                    {
                        string tempPath = Path.Combine(Path.GetDirectoryName(diskTarget)!, $".orbit_case_{Guid.NewGuid():N}");
                        Directory.Move(diskSource, tempPath);
                        Directory.Move(tempPath, diskTarget);
                    }
                    else
                    {
                        Directory.Move(diskSource, diskTarget);
                    }
                }
                else
                {
                    File.Move(diskSource, diskTarget);
                }

                _logger.Info("FileOps", "Renamed item.", new { from = normalizedSource, to = targetPath });
                return (true, targetPath, null);
            }
            catch (Exception ex)
            {
                _logger.Error("FileOps", "Failed to rename item.", ex, new { from = normalizedSource, to = targetPath });
                return (false, null, $"Could not rename '{currentName}': {ex.Message}");
            }
        });
    }

    public Task<FileOperationResult> DeleteItemsAsync(
        IReadOnlyList<string> paths,
        bool permanent,
        IProgress<string>? statusProgress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var removed = new List<string>();
            var errors = new List<string>();
            // Recycle Bin moves are collected and sent to the shell in batches after this loop.
            var toRecycle = new List<(string RawPath, string FullPath)>();
            int permanentlyDeleted = 0;
            var partlyDeleted = new List<string>();

            FileOperationResult Result(bool cancelled = false) => new()
            {
                SucceededCount = removed.Count,
                RecycledCount = removed.Count - permanentlyDeleted,
                PermanentlyDeletedCount = permanentlyDeleted,
                IsCancelled = cancelled,
                RemovedPaths = removed,
                Errors = errors,
                PartlyDeletedNames = partlyDeleted
            };

            foreach (string rawPath in paths)
            {
                if (cancellationToken.IsCancellationRequested)
                    return Result(cancelled: true);

                string fullPath = PathValidator.NormalizePath(rawPath);
                string itemName = Path.GetFileName(fullPath);
                if (string.IsNullOrEmpty(itemName))
                {
                    errors.Add($"Cannot delete root path '{fullPath}'.");
                    continue;
                }

                int removedInside = 0; // items inside a folder already gone for good, if its delete stops halfway
                try
                {
                    // A name Windows would rewrite ("nul", "name.") is used as it is on disk.
                    string diskPath = PathValidator.ForFileSystem(fullPath);
                    bool isDir = Directory.Exists(diskPath);
                    bool isFile = !isDir && File.Exists(diskPath);

                    if (!isDir && !isFile)
                        continue;

                    FileAttributes attrs = File.GetAttributes(diskPath);

                    if (isDir && FileLinks.IsLink(diskPath, attrs))
                    {
                        // Critical safety rule: deleting a junction or directory symlink must ONLY remove
                        // the link itself and never recursively delete the target folder's contents.
                        // Other reparse points (cloud placeholders) are ordinary folders and take the paths below.
                        statusProgress?.Report($"Deleting {itemName}...");
                        if ((attrs & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(diskPath, attrs & ~FileAttributes.ReadOnly);
                        Directory.Delete(diskPath, recursive: false);
                    }
                    else if (!permanent)
                    {
                        // Network locations and removable drives have no Recycle Bin: the shell would delete for good
                        // (after its own prompt) and Orbit would call it recycled. Callers ask for a permanent delete
                        // there; this makes sure no caller is misled.
                        if (_hasNoRecycleBin(fullPath))
                        {
                            errors.Add($"'{itemName}' is on a network location or a removable drive, which has no Recycle Bin. It was not deleted; use Delete Permanently (Shift+Del).");
                            continue;
                        }

                        // The shell cannot recycle a name like "nul", and for "rep." it would delete its neighbour "rep".
                        // It does not take a \\?\ path either (a tab opened by typing one): it gets the plain path when
                        // that names the same item, short enough for the shell and not rewritten.
                        string shellPath = NativeFile.FromExtendedPath(fullPath);
                        if (shellPath.StartsWith(@"\\?\", StringComparison.Ordinal) || shellPath.StartsWith(@"\\.\", StringComparison.Ordinal))
                        {
                            // \\?\Volume{…}\x, \\.\GLOBALROOT\…: the shell takes only drive and share paths (error 0x7C).
                            errors.Add($"'{itemName}' is open through a device path, which the Recycle Bin cannot take. It was not deleted; use Delete Permanently (Shift+Del).");
                            continue;
                        }

                        if (!string.Equals(diskPath, fullPath, StringComparison.Ordinal)
                            || (!string.Equals(shellPath, fullPath, StringComparison.Ordinal)
                                && (shellPath.Length >= 260 || PathValidator.NeedsExtendedPath(shellPath))))
                        {
                            errors.Add($"'{itemName}' has a name the Recycle Bin cannot take. It was not deleted; use Delete Permanently (Shift+Del).");
                            continue;
                        }

                        toRecycle.Add((rawPath, shellPath));
                        continue;
                    }
                    else
                    {
                        statusProgress?.Report($"Deleting {itemName}...");
                        if (isDir)
                            FileDeleter.DeleteTree(fullPath, cancellationToken, () => removedInside++); // hidden, system and read-only items too
                        else
                            FileDeleter.DeleteFile(fullPath);
                    }

                    removed.Add(rawPath);
                    permanentlyDeleted++;
                    _logger.Info("FileOps", "Permanently deleted item.", new { fullPath });
                }
                catch (OperationCanceledException)
                {
                    if (removedInside > 0)
                        partlyDeleted.Add(itemName); // no error names it, so the caller must
                    return Result(cancelled: true);
                }
                catch (Exception ex)
                {
                    _logger.Error("FileOps", $"Failed to delete '{fullPath}'.", ex);
                    string reason = WithoutExtendedPrefix(ex.Message);
                    if (removedInside > 0)
                    {
                        partlyDeleted.Add(itemName);
                        errors.Add($"'{itemName}' was only partly deleted ({removedInside:N0} item{(removedInside == 1 ? " inside is" : "s inside are")} gone for good): {reason}");
                    }
                    else
                    {
                        errors.Add($"'{itemName}': {reason}");
                    }
                }
            }

            bool recycleCancelled = RecycleInBatches(toRecycle, removed, errors, statusProgress, cancellationToken);
            return Result(recycleCancelled);
        }, cancellationToken);
    }

    // Each shell round-trip into the Recycle Bin costs roughly 30 ms, so recycling one item per call made
    // large selections take seconds to minutes. Batches keep that to one call per chunk while still letting
    // the user cancel between chunks and see progress.
    private const int RecycleBatchSize = 250;

    // Deletes use \\?\ paths, and .NET puts the path it was given into its messages: show the usual form.
    private static string WithoutExtendedPrefix(string message) =>
        message.Replace(@"\\?\UNC\", @"\\", StringComparison.Ordinal).Replace(@"\\?\", string.Empty, StringComparison.Ordinal);

    /// <summary>Moves items to the Recycle Bin in shell batches. Returns true when the operation was cancelled.</summary>
    private bool RecycleInBatches(
        List<(string RawPath, string FullPath)> items,
        List<string> removed,
        List<string> errors,
        IProgress<string>? statusProgress,
        CancellationToken cancellationToken)
    {
        for (int start = 0; start < items.Count; start += RecycleBatchSize)
        {
            if (cancellationToken.IsCancellationRequested)
                return true;

            var batch = items.GetRange(start, Math.Min(RecycleBatchSize, items.Count - start));
            statusProgress?.Report(items.Count == 1
                ? $"Moving {Path.GetFileName(batch[0].FullPath)} to Recycle Bin..."
                : $"Moving {start + batch.Count:N0} of {items.Count:N0} items to Recycle Bin...");

            var (errorCode, aborted) = _shellRecycle(batch.Select(i => i.FullPath).ToList());

            // The shell reports one result for the whole batch, so check what is actually gone.
            var recycledNow = new List<string>(batch.Count);
            foreach (var (rawPath, fullPath) in batch)
            {
                if (!PathValidator.EntryExists(PathValidator.ForFileSystem(fullPath)))
                {
                    removed.Add(rawPath);
                    recycledNow.Add(fullPath);
                }
                else if (!aborted)
                {
                    string code = errorCode != 0 ? $" (shell error 0x{errorCode:X})" : string.Empty;
                    errors.Add($"'{Path.GetFileName(fullPath)}': could not be moved to the Recycle Bin{code}.");
                }
            }

            if (recycledNow.Count > 0)
                _logger.Info("FileOps", "Recycled items.", new { count = recycledNow.Count, paths = recycledNow });

            if (aborted)
                return true;
        }

        return false;
    }

    private static (int ErrorCode, bool Aborted) ShellRecycle(IReadOnlyList<string> fullPaths)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            // Double-null-terminated list: the marshaller appends the final terminator.
            pFrom = string.Join('\0', fullPaths) + '\0',
            // Same quiet behaviour as before (only error dialogs), plus WANTNUKEWARNING so an item that cannot
            // go to the Recycle Bin (too large, no bin on that volume) prompts instead of being destroyed silently.
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_WANTNUKEWARNING
        };

        int hr = SHFileOperation(ref op);
        return (hr, op.fAnyOperationsAborted);
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    /// <summary>Puts files on the clipboard for Copy/Cut. False when another program kept the clipboard busy.</summary>
    public Task<bool> SetClipboardFilesAsync(IReadOnlyList<string> paths, bool isCut)
    {
        if (paths.Count == 0)
            return Task.FromResult(true);

        return ClipboardAccess.TryRunAsync(() =>
        {
            var dropList = new StringCollection();
            foreach (string p in paths)
                dropList.Add(p);

            var dataObject = new DataObject();
            dataObject.SetFileDropList(dropList);

            // Windows Shell Preferred DropEffect: 2 = DROPEFFECT_MOVE, 5 = DROPEFFECT_COPY | DROPEFFECT_LINK
            byte[] moveEffect = isCut ? [2, 0, 0, 0] : [5, 0, 0, 0];
            dataObject.SetData("Preferred DropEffect", new MemoryStream(moveEffect));

            Clipboard.SetDataObject(dataObject, copy: true);
        });
    }

    /// <summary>Files on the clipboard for Paste. <c>Busy</c> is true when another program kept the clipboard busy.</summary>
    public async Task<(IReadOnlyList<string> Paths, bool IsCut, bool Busy)> GetClipboardFilesAsync()
    {
        var (ok, value) = await ClipboardAccess.TryGetAsync(ReadClipboardFiles);
        return ok ? (value.Paths, value.IsCut, false) : ([], false, true);
    }

    private static (IReadOnlyList<string> Paths, bool IsCut) ReadClipboardFiles()
    {
        try
        {
            if (!Clipboard.ContainsFileDropList())
                return ([], false);

            StringCollection? rawList = Clipboard.GetFileDropList();
            if (rawList is null || rawList.Count == 0)
                return ([], false);

            var paths = new List<string>(rawList.Count);
            foreach (string? item in rawList)
            {
                if (!string.IsNullOrWhiteSpace(item))
                    paths.Add(item);
            }

            bool isCut = false;
            var dataObject = Clipboard.GetDataObject();
            if (dataObject?.GetDataPresent("Preferred DropEffect") == true &&
                dataObject.GetData("Preferred DropEffect") is MemoryStream stream &&
                stream.Length >= 4)
            {
                byte[] bytes = new byte[4];
                int read = stream.Read(bytes, 0, 4);
                if (read == 4)
                {
                    int effect = BitConverter.ToInt32(bytes, 0);
                    isCut = (effect & 2) == 2 && (effect & 1) == 0;
                }
            }

            return (paths, isCut);
        }
        catch (Exception ex) when (!ClipboardAccess.IsBusy(ex))
        {
            return ([], false);
        }
    }

}
