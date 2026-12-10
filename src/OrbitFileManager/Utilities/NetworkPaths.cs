using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;

namespace OrbitFileManager.Utilities;

/// <summary>
/// The one rule for "is this on the network": a \\server\share path, or a drive letter mapped to one. Network locations
/// have no Recycle Bin, get a polling folder watcher, and are not asked for folder-tree arrows up front. Removable
/// drives (USB flash drives, memory cards) have no Recycle Bin either: see <see cref="HasNoRecycleBin(string?)"/>.
/// </summary>
/// <remarks>
/// A drive letter's type comes from the local drive table (GetDriveType), which does not contact the server, and is
/// remembered per letter. Only definite answers are remembered, so a letter mapped later is picked up; <see cref="Reset"/>
/// forgets them all when drives change or on F5, because a letter can be remapped from a share to a USB disk.
/// </remarks>
public static class NetworkPaths
{
    private static readonly ConcurrentDictionary<string, DriveType> KnownDriveTypes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True for a UNC path or a path on a mapped network drive.</summary>
    public static bool IsNetwork(string? path) => KindOf(path, DriveTypeOf, remember: true) == DriveType.Network;

    /// <summary>The same rule with the drive-type lookup passed in (tests); nothing is remembered.</summary>
    public static bool IsNetwork(string? path, Func<string, DriveType> driveTypeOf) => KindOf(path, driveTypeOf, remember: false) == DriveType.Network;

    /// <summary>
    /// True where Windows keeps no Recycle Bin: network locations and removable drives (USB flash drives, memory cards).
    /// There the shell deletes for good (after its own prompt), so a delete must ask and be counted as a permanent one.
    /// A user's known folder moved there (Documents, Pictures, Desktop… set to a share or an SD card) keeps its Recycle
    /// Bin, as in Explorer.
    /// </summary>
    public static bool HasNoRecycleBin(string? path) =>
        KindOf(path, DriveTypeOf, remember: true) is DriveType.Network or DriveType.Removable
        && !IsInKnownFolder(path!, MovedKnownFolders.Value);

    /// <summary>The same rule with the drive-type lookup and the known folders passed in (tests); nothing is remembered.</summary>
    public static bool HasNoRecycleBin(string? path, Func<string, DriveType> driveTypeOf, IReadOnlyList<string>? knownFolders = null) =>
        KindOf(path, driveTypeOf, remember: false) is DriveType.Network or DriveType.Removable
        && !IsInKnownFolder(path!, knownFolders ?? []);

    private static Lazy<IReadOnlyList<string>> MovedKnownFolders = new(ReadMovedKnownFolders);

    private static bool IsInKnownFolder(string path, IReadOnlyList<string> knownFolders)
    {
        if (knownFolders.Count == 0)
            return false;
        string plain = NativeFile.FromExtendedPath(path.Trim());
        return knownFolders.Any(folder => PathValidator.IsSameOrSubPath(folder, plain));
    }

    // The folders a user can move to another drive (FOLDERID_*); only those now on a share or a non-fixed drive matter.
    private static readonly Guid[] RedirectableKnownFolders =
    [
        new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), // Desktop
        new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), // Documents
        new("33E28130-4E1E-4676-835A-98395C3BC3BB"), // Pictures
        new("4BD8D571-6D19-48D3-BE97-422220080E43"), // Music
        new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), // Videos
        new("374DE290-123F-4565-9164-39C4925E467B"), // Downloads
        new("1777F761-68AD-4D8A-87BD-30B759FA33DD"), // Favorites
        new("56784854-C6CB-462B-8169-88E350ACB882"), // Contacts
        new("BFB9D5E0-C6A9-404C-B2B2-AE6DB6AF4968"), // Links
        new("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4"), // Saved Games
        new("7D1D3A04-DEBB-4115-95CF-2F29DA2920DA"), // Searches
    ];

    private static IReadOnlyList<string> ReadMovedKnownFolders()
    {
        var moved = new List<string>();
        foreach (Guid id in RedirectableKnownFolders)
        {
            if (KnownFolderPath(id) is { } folder
                && KindOf(folder, DriveTypeOf, remember: false) is DriveType.Network or DriveType.Removable)
            {
                moved.Add(folder);
            }
        }

        return moved;
    }

    private static string? KnownFolderPath(Guid id)
    {
        try
        {
            // KF_FLAG_DONT_VERIFY: the path is only compared as text. Without it Windows checks the folder exists, which
            // waits for an offline server when Documents is redirected to one (and this can run on the UI thread).
            if (SHGetKnownFolderPath(id, KnownFolderDontVerify, IntPtr.Zero, out IntPtr buffer) != 0)
                return null;
            try { return Marshal.PtrToStringUni(buffer); }
            finally { Marshal.FreeCoTaskMem(buffer); }
        }
        catch
        {
            return null;
        }
    }

    private const uint KnownFolderDontVerify = 0x4000;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    /// <summary>
    /// True when any of the paths is where Windows keeps no Recycle Bin (<see cref="HasNoRecycleBin(string?)"/>). Runs
    /// off the calling thread with a time limit; if the answer does not come in time it is true, the safe side for a
    /// delete (it then asks as for a permanent delete).
    /// </summary>
    public static Task<bool> AnyWithoutRecycleBinAsync(IEnumerable<string> paths, TimeSpan? timeout = null) =>
        AnyWithoutRecycleBinAsync(paths, HasNoRecycleBin, timeout);

    /// <summary>The same check with the per-path rule passed in (tests).</summary>
    public static async Task<bool> AnyWithoutRecycleBinAsync(IEnumerable<string> paths, Func<string, bool> hasNoRecycleBin, TimeSpan? timeout = null)
    {
        // Every path is asked, a share's too: a known folder keeps its Recycle Bin, so two paths on one drive or one
        // server can differ. Each answer is text work once the drive types are known.
        var distinct = paths.Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (distinct.All(p => KnownDriveTypes.ContainsKey(PathProbe.LocationKey(p))))
            return distinct.Any(hasNoRecycleBin);

        try
        {
            return await Task.Run(() => distinct.Any(hasNoRecycleBin)).WaitAsync(timeout ?? PathProbe.DefaultTimeout).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            return true;
        }
    }

    /// <summary>Remembers a drive's type that is already known (the drive list reads it anyway).</summary>
    public static void Remember(string root, DriveType type)
    {
        if (type is not (DriveType.Unknown or DriveType.NoRootDirectory) && PathProbe.LocationKey(root) is { Length: 2 } key)
            KnownDriveTypes[key] = type;
    }

    /// <summary>Forgets every remembered drive type, and where the user's known folders are.</summary>
    public static void Reset()
    {
        KnownDriveTypes.Clear();
        MovedKnownFolders = new(ReadMovedKnownFolders);
    }

    /// <summary>Network for a UNC path, the drive's type for a drive-letter path, Unknown otherwise.</summary>
    private static DriveType KindOf(string? path, Func<string, DriveType> driveTypeOf, bool remember)
    {
        if (string.IsNullOrWhiteSpace(path))
            return DriveType.Unknown;

        string trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase))
            return DriveType.Network;
        if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal) || trimmed.StartsWith(@"\\.\", StringComparison.Ordinal))
            trimmed = trimmed[4..]; // "C:\x"; a device such as \\.\PhysicalDrive0 is Unknown below
        else if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            return DriveType.Network;

        if (trimmed.Length < 2 || trimmed[1] != ':' || !char.IsAsciiLetter(trimmed[0]))
            return DriveType.Unknown;

        string key = trimmed[..2];
        if (remember && KnownDriveTypes.TryGetValue(key, out DriveType known))
            return known;

        DriveType type;
        try
        {
            type = driveTypeOf(key + Path.DirectorySeparatorChar);
        }
        catch
        {
            return DriveType.Unknown;
        }

        if (remember && type is not (DriveType.Unknown or DriveType.NoRootDirectory))
            KnownDriveTypes[key] = type;
        return type;
    }

    private static DriveType DriveTypeOf(string root) => new DriveInfo(root).DriveType;
}
