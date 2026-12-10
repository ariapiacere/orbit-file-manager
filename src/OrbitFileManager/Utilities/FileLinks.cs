using Microsoft.Win32.SafeHandles;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace OrbitFileManager.Utilities;

/// <summary>
/// Tells a real link (a junction, a symbolic link, any other name-surrogate reparse point) from the other kinds of
/// reparse point.
/// </summary>
/// <remarks>
/// Windows marks many items with the ReparsePoint attribute that are not links: cloud-sync placeholders (online-only
/// files and folders), deduplicated files, app-execution aliases. Those hold real content and must be copied, searched,
/// counted and deleted like normal items. Only a link points somewhere else, so only a link is recreated instead of
/// copied, never followed by a walk, and removed without touching what it points to.
/// <para>
/// The rule is the reparse tag's name-surrogate bit, the same one .NET's own recursive delete uses. It also covers links
/// <see cref="FileSystemInfo.LinkTarget"/> does not understand (WSL symlinks and others), and a broken junction whose
/// target is gone. Reading the tag costs one call, made only for items that carry the ReparsePoint attribute. When the
/// tag cannot be read the item counts as a link: never follow what cannot be checked.
/// </para>
/// </remarks>
public static class FileLinks
{
    private const uint NameSurrogateBit = 0x20000000;

    /// <summary>True when a reparse tag marks a link (the name-surrogate bit, e.g. junction 0xA0000003, symlink 0xA000000C).</summary>
    public static bool IsNameSurrogate(uint reparseTag) => (reparseTag & NameSurrogateBit) != 0;

    /// <summary>The item's own reparse tag (links are not followed), 0 when it is not a reparse point, null when unreadable.</summary>
    public static uint? TryGetReparseTag(string path)
    {
        using SafeFileHandle handle = NativeFile.OpenForMetadata(path, openLinkItself: true);
        if (handle.IsInvalid)
            return null;
        if (!NativeFile.GetFileInformationByHandleEx(handle, NativeFile.FileAttributeTagInfoClass,
                out NativeFile.FILE_ATTRIBUTE_TAG_INFO info, (uint)Marshal.SizeOf<NativeFile.FILE_ATTRIBUTE_TAG_INFO>()))
            return null;
        return (info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0 ? info.ReparseTag : 0;
    }

    /// <summary>True for a link. No system call unless <paramref name="attributes"/> has the ReparsePoint flag.</summary>
    public static bool IsLink(string path, FileAttributes attributes) =>
        (attributes & FileAttributes.ReparsePoint) != 0
        && (TryGetReparseTag(path) is not uint tag || IsNameSurrogate(tag));

    /// <summary>True for a link. An item whose attributes cannot be read counts as a link, so nothing follows it.</summary>
    public static bool IsLink(FileSystemInfo item)
    {
        FileAttributes attributes;
        try
        {
            attributes = item.Attributes; // cached when the item came from an enumeration
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }

        if ((int)attributes == -1)
            return true; // gone or unreadable
        return IsLink(item.FullName, attributes);
    }

    /// <summary>
    /// True for a link, false for anything else, null when it cannot be told (the item is gone or its tag unreadable).
    /// For copies and moves, which must not guess: <see cref="IsLink(FileSystemInfo)"/> answers "link" when unsure,
    /// which keeps walkers out, but a move that recreated a "link" could later delete a real folder never copied.
    /// </summary>
    public static bool? TryIsLink(FileSystemInfo item)
    {
        FileAttributes attributes;
        try
        {
            attributes = item.Attributes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if ((int)attributes == -1)
            return null;
        if ((attributes & FileAttributes.ReparsePoint) == 0)
            return false;
        return TryGetReparseTag(item.FullName) is uint tag ? IsNameSurrogate(tag) : null;
    }

    /// <summary>The same test inside an enumeration. Costs nothing for entries without the ReparsePoint flag.</summary>
    public static bool IsLink(ref FileSystemEntry entry) =>
        (entry.Attributes & FileAttributes.ReparsePoint) != 0 && IsLink(entry.ToFullPath(), entry.Attributes);
}
