using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>
/// Disk fixtures for link and reparse-point tests: junctions and hard links (cmd mklink, no admin rights needed), subst
/// drives, third-party reparse tags, and a cleanup that never follows a link and removes what it tagged.
/// </summary>
internal static class TestDisk
{
    /// <summary>A third-party tag without the name-surrogate bit, allowed on a non-empty folder: stands in for a cloud folder.</summary>
    public const uint NonLinkTag = 0x10001234;

    /// <summary>A third-party tag with the name-surrogate bit: an unknown kind of link (cannot be opened through).</summary>
    public const uint UnknownLinkTag = 0x20001234;

    private const uint NameSurrogateBit = 0x20000000;
    private static readonly Guid FixtureGuid = new("6f1c2b7e-4d1a-4c55-9a43-0b8d2f3e5a71");

    /// <summary>A new empty folder under %TEMP% with a unique name.</summary>
    public static string NewRoot(string prefix)
    {
        string root = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>The \\?\ form of a full local path, so names such as "nul" and "rep." are used as they are on disk.</summary>
    public static string Ext(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;

    public static void MakeJunction(string link, string target) =>
        RunCmd($"mklink /J \"{link}\" \"{target}\"", () => Directory.Exists(link), "junction");

    public static void MakeHardLink(string link, string existingFile) =>
        RunCmd($"mklink /H \"{link}\" \"{existingFile}\"", () => File.Exists(link), "hard link");

    /// <summary>A junction whose target is gone.</summary>
    public static void MakeBrokenJunction(string link, string scratchTarget)
    {
        Directory.CreateDirectory(scratchTarget);
        MakeJunction(link, scratchTarget);
        Directory.Delete(scratchTarget);
    }

    /// <summary>Puts a third-party reparse tag (with a GUID buffer and 4 data bytes) on a folder.</summary>
    public static void SetReparseTag(string folder, uint tag)
    {
        byte[] data = [1, 2, 3, 4];
        byte[] buffer = GuidBuffer(tag, data.Length);
        data.CopyTo(buffer, 24);

        using SafeFileHandle handle = OpenItself(folder, GenericWrite);
        Assert.False(handle.IsInvalid, $"Could not open '{folder}': error {Marshal.GetLastPInvokeError()}");
        bool ok = DeviceIoControl(handle, FsctlSetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
        Assert.True(ok, $"Could not set reparse tag 0x{tag:X8} on '{folder}': error {Marshal.GetLastPInvokeError()}");
    }

    /// <summary>Removes a tag set by <see cref="SetReparseTag"/>. False when that did not work.</summary>
    public static bool RemoveReparseTag(string path, uint tag)
    {
        byte[] buffer = GuidBuffer(tag, dataLength: 0);
        using SafeFileHandle handle = OpenItself(path, GenericWrite);
        return !handle.IsInvalid &&
               DeviceIoControl(handle, FsctlDeleteReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    /// <summary>The item's own reparse tag (0 when it has none), or null when it cannot be read.</summary>
    public static uint? ReadTag(string path)
    {
        using SafeFileHandle handle = OpenItself(path, FileReadAttributes);
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, FileAttributeTagInfoClass, out AttributeTagInfo info, 8))
            return null;
        return (info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0 ? info.ReparseTag : 0;
    }

    /// <summary>
    /// Maps a free drive letter to <paramref name="folder"/> with subst and returns it ("Q:"), or null when none could be
    /// mapped. Letters other test classes pick first (Z, Y, X...) come last, and a letter another test grabbed meanwhile
    /// is skipped.
    /// </summary>
    public static string? Subst(string folder)
    {
        string used = string.Concat(Environment.GetLogicalDrives().Select(d => char.ToUpperInvariant(d[0])));
        foreach (char letter in "QMKGFEDWXZ")
        {
            if (used.Contains(letter))
                continue;
            if (RunSubst($"{letter}: \"{folder}\"") == 0 && Directory.Exists($@"{letter}:\"))
                return $"{letter}:";
        }

        return null;
    }

    public static void Unsubst(string? drive)
    {
        if (!string.IsNullOrEmpty(drive))
            RunSubst($"{drive} /D");
    }

    /// <summary>
    /// Deletes a test root under %TEMP%: links are removed as links (their targets are never entered), fixture tags are
    /// taken off before their folder is emptied, read-only flags are cleared, and names like "rep." and "nul" are deleted
    /// through their \\?\ form. Never throws.
    /// </summary>
    public static void DeleteTree(string root)
    {
        if (string.IsNullOrEmpty(root) || !root.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            return;

        string ext = Ext(root);
        for (int attempt = 0; attempt < 3 && Directory.Exists(ext); attempt++)
        {
            try
            {
                Empty(ext);
                File.SetAttributes(ext, FileAttributes.Normal);
                Directory.Delete(ext);
            }
            catch
            {
                Thread.Sleep(50);
            }
        }
    }

    private static void Empty(string folder)
    {
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true, RecurseSubdirectories = false };
        foreach (string entry in Directory.EnumerateFileSystemEntries(folder, "*", options).ToList())
        {
            try
            {
                Remove(entry);
            }
            catch
            {
                // the next attempt tries again
            }
        }
    }

    private static void Remove(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        bool isDir = (attributes & FileAttributes.Directory) != 0;
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            uint? tag = ReadTag(path);
            if (tag is not uint known || (known & NameSurrogateBit) != 0)
            {
                // A link: remove only the link.
                if (isDir)
                    Directory.Delete(path);
                else
                    File.Delete(path);
                return;
            }

            RemoveReparseTag(path, known);
            attributes = File.GetAttributes(path);
        }

        if ((attributes & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        if (isDir)
        {
            Empty(path);
            Directory.Delete(path);
        }
        else
        {
            File.Delete(path);
        }
    }

    private static byte[] GuidBuffer(uint tag, int dataLength)
    {
        // REPARSE_GUID_DATA_BUFFER: tag (4), data length (2), reserved (2), GUID (16), then the data.
        byte[] buffer = new byte[24 + dataLength];
        BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), tag);
        BitConverter.TryWriteBytes(buffer.AsSpan(4, 2), (ushort)dataLength);
        FixtureGuid.TryWriteBytes(buffer.AsSpan(8, 16));
        return buffer;
    }

    private static SafeFileHandle OpenItself(string path, uint access) =>
        CreateFileW(Ext(Path.TrimEndingDirectorySeparator(path)), access, 7, IntPtr.Zero, 3,
            FileFlagOpenReparsePoint | FileFlagBackupSemantics, IntPtr.Zero);

    private static void RunCmd(string command, Func<bool> succeeded, string what)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c {command}")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(psi)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit(10_000);
        Assert.True(succeeded(), $"Could not create the {what}: {output} {error}");
    }

    private static int RunSubst(string args)
    {
        using var process = Process.Start(new ProcessStartInfo("subst.exe", args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit(10_000);
        return process.ExitCode;
    }

    private const uint GenericWrite = 0x40000000;
    private const uint FileReadAttributes = 0x80;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint FsctlDeleteReparsePoint = 0x000900AC;
    private const int FileAttributeTagInfoClass = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTagInfo
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, byte[] inBuffer, int inBufferSize,
        IntPtr outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int fileInformationClass,
        out AttributeTagInfo fileInformation, uint bufferSize);
}
