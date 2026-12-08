using OrbitFileManager.Services.Settings;
using System.Collections.Concurrent;
using System.IO;

namespace OrbitFileManager.Services.FileSystem;

public sealed record SubfolderEntry(string Name, string FullPath);

/// <summary>A folder's subfolders, or why they could not be read.</summary>
public sealed record SubfolderListing(bool Success, IReadOnlyList<SubfolderEntry> Folders, string? ErrorMessage)
{
    public static SubfolderListing Listed(IReadOnlyList<SubfolderEntry> folders) => new(true, folders, null);

    public static SubfolderListing Failed(string message) => new(false, [], message);
}

/// <summary>Where the folder tree reads folders from. Every member runs on a worker thread.</summary>
public interface IFolderTreeSource
{
    /// <summary>The subfolders of <paramref name="path"/>, sorted by name.</summary>
    SubfolderListing ListSubfolders(string path, CancellationToken cancellationToken);

    /// <summary>True when the folder has a subfolder of its own (it gets an expand arrow).</summary>
    bool HasSubfolders(string path);

    /// <summary>
    /// True for network folders. There every "has subfolders?" check is a round trip to the server, so all folders
    /// get an arrow and an empty one loses it when it is expanded.
    /// </summary>
    bool IsNetworkPath(string path);
}

/// <summary>The real disk, with the user's hidden/system file settings read at the time of each call.</summary>
public sealed class FileSystemFolderTreeSource(FileBrowserService browser, SettingsService settings) : IFolderTreeSource
{
    private readonly ConcurrentDictionary<string, bool> _networkDrives = new(StringComparer.OrdinalIgnoreCase);

    public SubfolderListing ListSubfolders(string path, CancellationToken cancellationToken) =>
        browser.ListSubfolders(path, settings.Current.ShowHiddenFiles, settings.Current.ShowSystemFiles, cancellationToken);

    public bool HasSubfolders(string path) =>
        browser.HasAccessibleSubdirectories(path, settings.Current.ShowHiddenFiles, settings.Current.ShowSystemFiles);

    public bool IsNetworkPath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return true;

        string? root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root))
            return false;

        // GetDriveType answers from the local drive table; it does not contact the server.
        return _networkDrives.GetOrAdd(root, r =>
        {
            try { return new DriveInfo(r).DriveType == DriveType.Network; }
            catch { return false; }
        });
    }
}
