using OrbitFileManager.Models;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.IO;
using System.IO.Enumeration;

namespace OrbitFileManager.Services.FileSystem;

/// <param name="FolderStampUtc">
/// The folder's own last-write time, read just before its entries were listed. It changes whenever an entry is
/// added, removed or renamed, so comparing it later tells whether the listing is out of date.
/// </param>
public sealed record DirectoryLoadResult(
    bool Success,
    string NormalizedPath,
    IReadOnlyList<FileEntryItem> Items,
    string? ErrorMessage,
    DateTime? FolderStampUtc = null);

public sealed class FileBrowserService
{
    private readonly ShellIntegrationService _shell;
    private readonly StructuredLogger _logger;

    public FileBrowserService(ShellIntegrationService shell, StructuredLogger logger)
    {
        _shell = shell;
        _logger = logger;
    }

    public IReadOnlyList<DriveEntryItem> GetConnectedDrives()
    {
        var drives = new List<DriveEntryItem>();

        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            try
            {
                bool ready = drive.IsReady;
                string root = drive.RootDirectory.FullName;
                NetworkPaths.Remember(root, drive.DriveType); // already read here, off the UI thread
                string letter = root.TrimEnd(Path.DirectorySeparatorChar);
                string volumeLabel = ready ? SafeGetVolumeLabel(drive) : string.Empty;
                string defaultLabel = drive.DriveType switch
                {
                    DriveType.Removable => "Removable Drive",
                    DriveType.Network => "Network Drive",
                    DriveType.CDRom => "Optical Drive",
                    _ => "Local Disk"
                };

                string title = string.IsNullOrWhiteSpace(volumeLabel)
                    ? $"{defaultLabel} ({letter})"
                    : $"{volumeLabel} ({letter})";

                long total = ready ? drive.TotalSize : 0;
                long free = ready ? drive.AvailableFreeSpace : 0;
                string summary = ready
                    ? $"{FileSizeFormatter.FormatBytes(free)} free of {FileSizeFormatter.FormatBytes(total)}"
                    : "Drive not ready";

                drives.Add(new DriveEntryItem
                {
                    Name = letter,
                    RootPath = root,
                    DisplayLabel = title,
                    DriveType = drive.DriveType,
                    DriveFormat = ready ? SafeGetDriveFormat(drive) : string.Empty,
                    IsReady = ready,
                    TotalBytes = total,
                    FreeBytes = free,
                    CapacitySummary = summary,
                    Icon = _shell.GetDriveIcon(root)
                });
            }
            catch (Exception ex)
            {
                _logger.Warn("FileBrowser", $"Skipped drive enumeration error for {drive.Name}.", ex);
            }
        }

        return drives;
    }

    public Task<DirectoryLoadResult> LoadDirectoryAsync(
        string rawPath,
        bool includeHidden,
        bool includeSystem,
        bool largeIcons,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            string normalized = PathValidator.NormalizePath(rawPath);
            if (string.IsNullOrWhiteSpace(normalized))
                return new DirectoryLoadResult(false, string.Empty, [], "Folder path cannot be empty.");
            // Windows would list another folder under this name ("rep." lists "rep"), so the tab would show one folder's
            // items under another's path and act on them there.
            if (PathValidator.NeedsExtendedPath(normalized))
            {
                // A typed path with a stray dot ("C:\Projects\Foo.") names nothing: say so, not "rename it".
                if (!Directory.Exists(PathValidator.ToExtendedPath(normalized)))
                    return new DirectoryLoadResult(false, normalized, [], $"The folder '{normalized}' does not exist or is disconnected.");
                return new DirectoryLoadResult(false, normalized, [],
                    $"The folder {PathValidator.CannotOpenReason(normalized)}. Rename it first: select it in its parent folder and press F2.");
            }

            var dirInfo = new DirectoryInfo(normalized);
            if (!dirInfo.Exists)
                return new DirectoryLoadResult(false, normalized, [], $"The folder '{normalized}' does not exist or is disconnected.");

            DateTime stampRead = SafeReadDate(() => dirInfo.LastWriteTimeUtc);
            DateTime? folderStamp = stampRead == DateTime.MinValue ? null : stampRead;

            try
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    ReturnSpecialDirectories = false,
                    RecurseSubdirectories = false,
                    AttributesToSkip = BuildSkippedAttributes(includeHidden, includeSystem)
                };

                var entries = new List<FileEntryItem>(256);

                foreach (FileSystemInfo fsi in dirInfo.EnumerateFileSystemInfos("*", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    FileAttributes attrs = fsi.Attributes;
                    bool isDir = (attrs & FileAttributes.Directory) != 0;
                    bool isHidden = (attrs & FileAttributes.Hidden) != 0;
                    bool isSystem = (attrs & FileAttributes.System) != 0;
                    bool isReadOnly = (attrs & FileAttributes.ReadOnly) != 0;
                    // Only junctions and symbolic links are links; cloud placeholders and app aliases are not.
                    bool isSymlink = FileLinks.IsLink(fsi.FullName, attrs);

                    if (!includeHidden && isHidden)
                        continue;
                    if (!includeSystem && isSystem)
                        continue;

                    string ext = isDir ? string.Empty : fsi.Extension;
                    long? bytes = null;
                    if (!isDir && fsi is FileInfo fi)
                    {
                        try { bytes = fi.Length; } catch { bytes = 0; }
                    }

                    var (icon, typeDesc) = _shell.GetEntryMetadata(fsi.FullName, ext, isDir, largeIcons);

                    DateTime created = SafeReadDate(() => fsi.CreationTime);
                    DateTime modified = SafeReadDate(() => fsi.LastWriteTime);

                    entries.Add(new FileEntryItem
                    {
                        Name = fsi.Name,
                        FullPath = fsi.FullName,
                        Extension = ext,
                        IsDirectory = isDir,
                        IsHidden = isHidden,
                        IsSystem = isSystem,
                        IsReadOnly = isReadOnly,
                        IsSymbolicLink = isSymlink,
                        LinkTarget = isSymlink ? SafeGetLinkTarget(fsi) : null,
                        SizeBytes = bytes,
                        FormattedSize = bytes.HasValue ? FileSizeFormatter.FormatBytes(bytes.Value) : string.Empty,
                        TypeDescription = isSymlink ? $"{typeDesc} (Link)" : typeDesc,
                        CreatedTime = created,
                        ModifiedTime = modified,
                        AttributesSummary = FileSizeFormatter.FormatAttributes(attrs, isSymlink),
                        Icon = icon
                    });
                }

                return new DirectoryLoadResult(true, normalized, entries, null, folderStamp);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.Warn("FileBrowser", $"Access denied reading directory: {normalized}", ex);
                return new DirectoryLoadResult(false, normalized, [], $"Access denied to '{normalized}'.");
            }
            catch (IOException ex)
            {
                _logger.Warn("FileBrowser", $"I/O error reading directory: {normalized}", ex);
                return new DirectoryLoadResult(false, normalized, [], $"Unable to read '{normalized}': {ex.Message}");
            }
            catch (Exception ex)
            {
                _logger.Error("FileBrowser", $"Unexpected error reading directory: {normalized}", ex);
                return new DirectoryLoadResult(false, normalized, [], $"Unexpected error opening '{normalized}': {ex.Message}");
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Lists the subfolders of <paramref name="directoryPath"/>, sorted by name, for the folder tree. Unlike a plain
    /// enumeration it reports a folder that cannot be read (gone, offline, access denied) as a failure instead of as
    /// empty, so the tree can try again later. Call it off the UI thread: an offline share answers after ~20 s.
    /// </summary>
    public SubfolderListing ListSubfolders(string directoryPath, bool includeHidden, bool includeSystem, CancellationToken cancellationToken)
    {
        // Windows would list another folder under this name ("rep." lists "rep"); see LoadDirectoryAsync.
        if (PathValidator.NeedsExtendedPath(directoryPath))
            return SubfolderListing.Listed([]);

        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = false,
                ReturnSpecialDirectories = false,
                RecurseSubdirectories = false,
                AttributesToSkip = BuildSkippedAttributes(includeHidden, includeSystem)
            };

            var folders = new FileSystemEnumerable<SubfolderEntry>(
                directoryPath,
                (ref FileSystemEntry entry) => new SubfolderEntry(entry.FileName.ToString(), entry.ToFullPath()),
                options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => entry.IsDirectory
            };

            var list = new List<SubfolderEntry>();
            foreach (SubfolderEntry folder in folders)
            {
                if ((list.Count & 255) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                list.Add(folder);
            }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return SubfolderListing.Listed(list);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DirectoryNotFoundException)
        {
            return SubfolderListing.Failed("The folder does not exist or is disconnected.");
        }
        catch (UnauthorizedAccessException)
        {
            return SubfolderListing.Failed("Access denied.");
        }
        catch (IOException ex)
        {
            return SubfolderListing.Failed(ex.Message);
        }
        catch (Exception ex)
        {
            _logger.Warn("FileBrowser", $"Could not list the subfolders of {directoryPath}", ex);
            return SubfolderListing.Failed(ex.Message);
        }
    }

    /// <summary>True when the folder has at least one subfolder that would be listed. A folder that cannot be read has none.</summary>
    public bool HasAccessibleSubdirectories(string directoryPath, bool includeHidden, bool includeSystem)
    {
        if (PathValidator.NeedsExtendedPath(directoryPath))
            return false;

        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                RecurseSubdirectories = false,
                AttributesToSkip = BuildSkippedAttributes(includeHidden, includeSystem)
            };

            var folders = new FileSystemEnumerable<bool>(directoryPath, (ref FileSystemEntry _) => true, options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => entry.IsDirectory
            };
            return folders.Any();
        }
        catch
        {
            return false;
        }
    }

    private static FileAttributes BuildSkippedAttributes(bool includeHidden, bool includeSystem)
    {
        FileAttributes skip = 0;
        if (!includeHidden)
            skip |= FileAttributes.Hidden;
        if (!includeSystem)
            skip |= FileAttributes.System;
        return skip;
    }

    private static string SafeGetVolumeLabel(DriveInfo drive)
    {
        try { return drive.VolumeLabel; } catch { return string.Empty; }
    }

    private static string SafeGetDriveFormat(DriveInfo drive)
    {
        try { return drive.DriveFormat; } catch { return string.Empty; }
    }

    private static DateTime SafeReadDate(Func<DateTime> getter)
    {
        try { return getter(); } catch { return DateTime.MinValue; }
    }

    private static string? SafeGetLinkTarget(FileSystemInfo fsi)
    {
        try { return fsi.LinkTarget; } catch { return null; }
    }
}
