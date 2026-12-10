using Microsoft.Win32.SafeHandles;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace OrbitFileManager.Utilities;

/// <summary>
/// Which file or folder a path really names, however it is spelled.
/// </summary>
/// <remarks>
/// A mapped drive and its \\server\share path, a subst drive, a junction or a folder symlink reach the same item under
/// different text, so comparing paths as text cannot tell "the same item" from "another item with the same name".
/// The volume serial number plus the file id can. Links are followed: a junction and its target are the same place.
/// Some file systems and network servers report no id (zero). Then the answer is "unknown" and callers decide what is
/// safe. Every call opens the item, so call it off the UI thread.
/// </remarks>
/// <param name="Full">
/// True for the 128-bit id with the 64-bit serial (FileIdInfo); false for the older 64-bit index with the 32-bit serial.
/// </param>
public readonly record struct FileIdentity(ulong VolumeSerial, ulong IdLow, ulong IdHigh, bool Full)
{
    /// <summary>
    /// Which copy of the volume the item was read on, when that can be told: the device of a local volume
    /// ("\Device\HarddiskVolume3"), or the "@GMT-…" snapshot in a network path. A sector clone, a mounted backup image
    /// or a shadow copy keeps the serial and the file ids of the volume it copies, so without this a restore from one
    /// into the live folder counted as "the same item". Null for a network share (a share reached as \\localhost\C$
    /// and as C: is one volume under two devices) and when it cannot be read.
    /// </summary>
    public string? Volume { get; init; }

    /// <summary>
    /// True when both ids name the same item. Two full ids are compared whole; when one side only has the older kind, the
    /// low 32 bits of the serial and the low 64 bits of the id are compared, which is what the older query reports.
    /// Items read on two different known volume copies (<see cref="Volume"/>) are never the same.
    /// </summary>
    public static bool Same(FileIdentity a, FileIdentity b)
    {
        if (a.Volume is { } volumeA && b.Volume is { } volumeB && !string.Equals(volumeA, volumeB, StringComparison.OrdinalIgnoreCase))
            return false;
        // A Previous Versions snapshot is never the live item it copies, however the live one is reached.
        if (IsSnapshot(a.Volume) != IsSnapshot(b.Volume))
            return false;
        return a.Full && b.Full
            ? a.VolumeSerial == b.VolumeSerial && a.IdLow == b.IdLow && a.IdHigh == b.IdHigh
            : (uint)a.VolumeSerial == (uint)b.VolumeSerial && a.IdLow == b.IdLow;
    }

    /// <summary>
    /// True when both paths name the same item, false when they name different items, and null when it cannot be told:
    /// one of them is missing or unreadable, or the file system reports no ids and the paths resolve differently.
    /// </summary>
    public static bool? SameItem(string pathA, string pathB)
    {
        if (TryGet(pathA) is { } a && TryGet(pathB) is { } b)
            return Same(a, b);
        return SameResolvedPath(pathA, pathB);
    }

    /// <summary>
    /// For items without ids: true when both paths resolve to the same path (a mapped drive and its \\server\share
    /// path, a subst drive and its folder), otherwise null. Different resolved paths prove nothing (hard links).
    /// </summary>
    public static bool? SameResolvedPath(string pathA, string pathB) =>
        ResolvedPath(pathA) is { } a && ResolvedPath(pathB) is { } b && PathValidator.PathsEqual(a, b) ? true : null;

    /// <summary>The path Windows resolves <paramref name="path"/> to (drive mappings, subst and links followed), or null.</summary>
    public static string? ResolvedPath(string path)
    {
        using SafeFileHandle handle = NativeFile.OpenForMetadata(path, openLinkItself: false);
        return handle.IsInvalid ? null : NativeFile.FinalPath(handle);
    }

    /// <summary>The identity of the item at <paramref name="path"/>, or null when it cannot be read.</summary>
    public static FileIdentity? TryGet(string path)
    {
        using SafeFileHandle handle = NativeFile.OpenForMetadata(path, openLinkItself: false);
        if (handle.IsInvalid)
            return null;
        return Read(handle) is { } id ? id with { Volume = VolumeOf(handle, path) } : null;
    }

    private static bool IsSnapshot(string? volume) => volume?.StartsWith("@GMT-", StringComparison.OrdinalIgnoreCase) == true;

    private static string? VolumeOf(SafeFileHandle handle, string path)
    {
        const string devicePrefix = @"\Device\";
        string? ntPath = NativeFile.DevicePath(handle); // "\Device\HarddiskVolume3\Users\x", "\Device\Mup\server\share\x"
        if (ntPath is null || !ntPath.StartsWith(devicePrefix, StringComparison.OrdinalIgnoreCase))
            return null;
        int end = ntPath.IndexOf('\\', devicePrefix.Length);
        string device = end < 0 ? ntPath : ntPath[..end];
        // Only disk volumes (a clone, a mounted image, a shadow copy: HarddiskVolumeShadowCopyN) count. A device that
        // could reach the same volume as a disk letter does (a share, a redirector, a third-party file system) says
        // nothing, so the ids decide: calling the same item "different" is the side that loses data.
        if (device.StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase))
            return device;
        if (!device.Equals(@"\Device\Mup", StringComparison.OrdinalIgnoreCase))
            return null;

        return SnapshotTokenOf(path, NetworkPaths.IsNetwork);
    }

    /// <summary>
    /// The Previous Versions snapshot a network path names after its share ("\\server\share\@GMT-2026.12.01-10.00.00\x",
    /// "Z:\@GMT-…\x"), or null. Only the full token counts (the SMB client reads a name that starts with it as a
    /// snapshot): a real folder named "@GMT-notes" is an ordinary folder. Only the part the server receives counts: a
    /// local folder with such a name before a link to a share is just a folder, so a path that is not a network path
    /// names nothing and the ids decide (a false "same" is the safe side).
    /// </summary>
    public static string? SnapshotTokenOf(string path, Func<string, bool> isNetwork)
    {
        if (!isNetwork(path))
            return null;
        string root = Path.GetPathRoot(path) ?? string.Empty;
        foreach (string name in path[root.Length..].Split('\\'))
        {
            Match token = SnapshotToken.Match(name);
            if (token.Success)
                return token.Value;
        }

        return null;
    }

    // ASCII digits only: \d also matches Thai or fullwidth digits, and a folder named with those is an ordinary folder.
    private static readonly Regex SnapshotToken = new(@"^@GMT-[0-9]{4}\.[0-9]{2}\.[0-9]{2}-[0-9]{2}\.[0-9]{2}\.[0-9]{2}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The ids of <paramref name="folder"/> and of every folder above it, both along the path as written and along the
    /// path Windows resolves it to (junctions and subst drives followed). A source folder whose id is in this list
    /// contains <paramref name="folder"/>, however either is spelled. Folders that cannot be read are left out.
    /// </summary>
    public static IReadOnlyList<FileIdentity> Chain(string folder)
    {
        var ids = new List<FileIdentity>();
        string? resolved = ResolvedPath(folder);
        AddAncestors(folder, ids);
        if (resolved is not null && !PathValidator.PathsEqual(resolved, folder))
            AddAncestors(resolved, ids);
        return ids;
    }

    private static void AddAncestors(string folder, List<FileIdentity> ids)
    {
        for (string? current = Path.TrimEndingDirectorySeparator(folder); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            if (TryGet(current) is { } id && !ids.Exists(known => Same(known, id)))
                ids.Add(id);
        }
    }

    private static FileIdentity? Read(SafeFileHandle handle)
    {
        // Prefer the 128-bit id (ReFS needs it); fall back to the older query where it is not supported.
        if (NativeFile.GetFileInformationByHandleEx(handle, NativeFile.FileIdInfoClass, out NativeFile.FILE_ID_INFO info,
                (uint)Marshal.SizeOf<NativeFile.FILE_ID_INFO>())
            && (info.IdLow != 0 || info.IdHigh != 0))
        {
            return new FileIdentity(info.VolumeSerialNumber, info.IdLow, info.IdHigh, Full: true);
        }

        if (NativeFile.GetFileInformationByHandle(handle, out NativeFile.BY_HANDLE_FILE_INFORMATION byHandle))
        {
            ulong index = ((ulong)byHandle.FileIndexHigh << 32) | byHandle.FileIndexLow;
            if (index != 0)
                return new FileIdentity(byHandle.VolumeSerialNumber, index, 0, Full: false);
        }

        return null; // the file system gave no id
    }
}
