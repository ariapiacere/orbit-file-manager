using Microsoft.Win32.SafeHandles;
using System.IO;
using System.Runtime.InteropServices;

namespace OrbitFileManager.Utilities;

/// <summary>
/// Opens a file or folder only to read its attributes, id or final path, never its content, and the Win32 calls that
/// read them. Shared by <see cref="FileIdentity"/> and <see cref="FileLinks"/>.
/// </summary>
internal static class NativeFile
{
    private const uint FileReadAttributes = 0x80;
    private const uint FileFlagBackupSemantics = 0x02000000; // lets the same call open a folder
    private const uint FileFlagOpenReparsePoint = 0x00200000;

    public const int FileAttributeTagInfoClass = 0x09;
    public const int FileIdInfoClass = 0x12;

    /// <summary>
    /// A handle for reading metadata. Every share mode is allowed, so a file open in another program does not block it
    /// and the handle never blocks a later rename or delete. Close it at once.
    /// </summary>
    /// <param name="openLinkItself">True to open a link itself; false to follow it to the place it leads to.</param>
    public static SafeFileHandle OpenForMetadata(string path, bool openLinkItself)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new SafeFileHandle(IntPtr.Zero, ownsHandle: false);

        string target = PathValidator.ToExtendedPath(Path.TrimEndingDirectorySeparator(path));
        uint flags = FileFlagBackupSemantics | (openLinkItself ? FileFlagOpenReparsePoint : 0);
        return CreateFileW(target, FileReadAttributes, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, flags, IntPtr.Zero);
    }

    /// <summary>The path Windows resolved the handle to (junctions, symbolic links and subst drives followed), or null.</summary>
    public static string? FinalPath(SafeFileHandle handle) =>
        FinalPathName(handle, VolumeNameDos) is { } path ? FromExtendedPath(path) : null;

    /// <summary>
    /// The item's path on its device ("\Device\HarddiskVolume3\x"), or null. The path is the one it was opened by (no
    /// normalizing), which needs no extra query to a network server; only the device part is meant to be used.
    /// </summary>
    public static string? DevicePath(SafeFileHandle handle) => FinalPathName(handle, VolumeNameNt | FileNameOpened);

    private const uint VolumeNameDos = 0, VolumeNameNt = 2, FileNameOpened = 8;

    private static string? FinalPathName(SafeFileHandle handle, uint flags)
    {
        var buffer = new char[512];
        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, flags);
            if (length == 0)
                return null;
            if (length < buffer.Length)
                return new string(buffer, 0, (int)length);
            buffer = new char[length + 1];
        }

        return null;
    }

    /// <summary>
    /// What Windows makes of a full path before it opens it (GetFullPathNameW): on Windows 11 a bare "nul" becomes the
    /// device and a trailing dot (any segment) or space (last segment) is dropped; Windows 10 also turns names such as
    /// "con.h" into devices. Short (8.3) names are left as they are, unlike Path.GetFullPath. Null when it fails.
    /// </summary>
    public static string? FullPathName(string path)
    {
        var buffer = new char[path.Length + 16];
        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint length = GetFullPathNameW(path, (uint)buffer.Length, buffer, IntPtr.Zero);
            if (length == 0)
                return null;
            if (length < buffer.Length)
                return new string(buffer, 0, (int)length);
            buffer = new char[length + 1];
        }

        return null;
    }

    /// <summary>"\\?\C:\x" → "C:\x", "\\?\UNC\server\share" → "\\server\share".</summary>
    public static string FromExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + path[8..];
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length > 6 && path[5] == ':')
            return path[4..];
        return path;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FILE_ID_INFO
    {
        public ulong VolumeSerialNumber;
        public ulong IdLow;   // FILE_ID_128, first 8 bytes
        public ulong IdHigh;  // FILE_ID_128, last 8 bytes
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FILE_ATTRIBUTE_TAG_INFO
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, FileShare shareMode,
        IntPtr securityAttributes, FileMode creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int fileInformationClass,
        out FILE_ID_INFO fileInformation, uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int fileInformationClass,
        out FILE_ATTRIBUTE_TAG_INFO fileInformation, uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION fileInformation);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] filePath, uint filePathLength, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFullPathNameW(string fileName, uint bufferLength, [Out] char[] buffer, IntPtr filePart);
}
