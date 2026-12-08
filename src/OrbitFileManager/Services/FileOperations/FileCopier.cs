using OrbitFileManager.Utilities;
using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OrbitFileManager.Services.FileOperations;

/// <summary>
/// How Orbit copies one file, and what a copy keeps.
/// <list type="number">
/// <item>CopyFileEx writes a part file next to the target. It copies every data stream, so the "downloaded from the
/// internet" mark (Zone.Identifier) comes along, and the attributes and modified date. Within one network share
/// the server can copy without the data crossing the network.</item>
/// <item>Once the content is in, the part file gets the source's created date and is flushed to disk, both through
/// the handle CopyFileEx already has open (opening the file again cost a third of the time for small files).</item>
/// <item>It is renamed onto the target name.</item>
/// </list>
/// An interrupted copy never leaves a half-written file under the real name.
/// </summary>
public static class FileCopier
{
    /// <summary>Every part file name ends with this.</summary>
    public const string PartFileSuffix = ".orbit_part";

    /// <summary>Attributes a copy takes over (as CopyFileEx does). The rest (Compressed, Sparse…) belong to the volume.</summary>
    public const FileAttributes CopiedAttributes =
        FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive;

    /// <summary>
    /// A part file name that does not grow with the file name (44 characters), so a file whose name is near the
    /// 255-character limit still copies. No "~" in it: .NET treats a path with "~" as a possible 8.3 short name and
    /// asks the disk to expand it, which waits while a big copy is being flushed (the list froze for up to 0.6 s).
    /// </summary>
    public static string NewPartFilePath(string directory) => Path.Combine(directory, $".{Guid.NewGuid():N}{PartFileSuffix}");

    public static bool IsPartFile(string path) => path.EndsWith(PartFileSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Copies <paramref name="source"/> to <paramref name="destination"/> as described on the class.
    /// <paramref name="onBytesCopied"/> gets the bytes of the file's content as they are copied.
    /// <paramref name="waitIfPaused"/> may block, and may throw <see cref="OperationCanceledException"/>.
    /// </summary>
    public static void CopyFile(
        string source,
        string destination,
        bool overwrite,
        CancellationToken cancellationToken,
        Action? waitIfPaused = null,
        Action<long>? onBytesCopied = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string destinationDir = Path.GetDirectoryName(destination) ?? throw new IOException("Invalid destination path.");
        string part = NewPartFilePath(destinationDir);
        var sourceInfo = new FileInfo(source);

        try
        {
            CopyContent(source, part, sourceInfo.Length, sourceInfo.CreationTimeUtc, cancellationToken, waitIfPaused, onBytesCopied);
            // A read-only part file still renames; replacing a read-only target is handled there.
            FileTransferCommit.MoveFile(part, destination, overwrite, cancellationToken, waitIfPaused);
        }
        catch
        {
            DeletePartFile(part);
            throw;
        }
    }

    /// <summary>
    /// Gives a folder this copy created the source folder's attributes and dates. Call it after the folder's contents
    /// are in, since adding them changes its modified date. Best effort: the files are what matters.
    /// </summary>
    public static void CopyFolderMetadata(DirectoryInfo source, string destination)
    {
        try
        {
            FileAttributes keep = source.Attributes & CopiedAttributes & ~FileAttributes.Archive;
            if (keep != 0)
                File.SetAttributes(destination, keep);
            Directory.SetCreationTimeUtc(destination, source.CreationTimeUtc);
            Directory.SetLastWriteTimeUtc(destination, source.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private static void CopyContent(
        string source,
        string part,
        long length,
        DateTime createdUtc,
        CancellationToken cancellationToken,
        Action? waitIfPaused,
        Action<long>? onBytesCopied)
    {
        long reported = 0;
        bool flushed = false;
        Exception? failure = null;

        // Runs on this thread between chunks. Nothing may be thrown back into CopyFileEx: failures are kept and
        // rethrown once it returns.
        uint Progress(long totalSize, long transferred, long streamSize, long streamTransferred, uint streamNumber,
            uint reason, IntPtr sourceHandle, IntPtr destinationHandle, IntPtr data)
        {
            try
            {
                long done = Math.Min(transferred, length); // the content first; other streams (tiny) are not counted
                if (done > reported)
                {
                    onBytesCopied?.Invoke(done - reported);
                    reported = done;
                }

                // Stream 1 is the content. Once it is all in: created date (CopyFileEx sets a new one), then flush.
                if (streamNumber == 1 && streamTransferred == streamSize && !flushed)
                {
                    flushed = true;
                    long created = createdUtc.ToFileTimeUtc();
                    SetFileTime(destinationHandle, ref created, IntPtr.Zero, IntPtr.Zero); // some NAS refuse dates: fine
                    if (!FlushFileBuffers(destinationHandle))
                        throw Win32Failure(Marshal.GetLastPInvokeError(), Path.GetDirectoryName(part)!);
                }

                if (cancellationToken.IsCancellationRequested)
                    return ProgressCancel;
                waitIfPaused?.Invoke();
                return cancellationToken.IsCancellationRequested ? ProgressCancel : ProgressContinue;
            }
            catch (Exception ex)
            {
                failure = ex;
                return ProgressCancel;
            }
        }

        CopyProgressRoutine callback = Progress;
        int cancel = 0;
        bool copied = CopyFileEx(LongPath(source), LongPath(part), callback, IntPtr.Zero, ref cancel,
            CopyFileFailIfExists | CopyFileAllowDecryptedDestination);
        int error = Marshal.GetLastPInvokeError();
        GC.KeepAlive(callback);

        if (copied)
        {
            if (!flushed)
                SetCreatedAndFlush(part, createdUtc);
            if (length > reported)
                onBytesCopied?.Invoke(length - reported);
            return;
        }

        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
        if (error == ErrorRequestAborted || cancellationToken.IsCancellationRequested)
            throw new OperationCanceledException(cancellationToken);
        throw Win32Failure(error, source);
    }

    /// <summary>Only if CopyFileEx never reported the content as complete (not seen): the same, by opening the file.</summary>
    private static void SetCreatedAndFlush(string part, DateTime createdUtc)
    {
        FileAttributes attributes = File.GetAttributes(part);
        bool readOnly = (attributes & FileAttributes.ReadOnly) != 0;
        if (readOnly)
            File.SetAttributes(part, attributes & ~FileAttributes.ReadOnly);
        using (SafeFileHandle handle = File.OpenHandle(part, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            try { File.SetCreationTimeUtc(handle, createdUtc); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            if (!FlushFileBuffers(handle))
                throw Win32Failure(Marshal.GetLastPInvokeError(), part);
        }
        if (readOnly)
            File.SetAttributes(part, attributes);
    }

    private static void DeletePartFile(string part)
    {
        try
        {
            if (!File.Exists(part))
                return;
            File.SetAttributes(part, FileAttributes.Normal);
            File.Delete(part);
        }
        catch
        {
        }
    }

    /// <summary>
    /// CopyFileEx is not long-path aware unless the whole process is; the \\?\ form lifts the 260-character limit.
    /// Orbit's own .NET calls handle that by themselves.
    /// </summary>
    public static string LongPath(string path)
    {
        if (path.Length < 240 || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return path;
        string full = Path.GetFullPath(path);
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    private static Exception Win32Failure(int error, string path)
    {
        string message = $"{new Win32Exception(error).Message} ('{path}')";
        return error switch
        {
            2 => new FileNotFoundException(message, path),
            3 => new DirectoryNotFoundException(message),
            5 => new UnauthorizedAccessException(message),
            _ => new IOException(message, unchecked((int)0x80070000 | error))
        };
    }

    private const uint ProgressContinue = 0;
    private const uint ProgressCancel = 1;
    private const uint CopyFileFailIfExists = 0x1;
    // An encrypted file copied to a disk without encryption arrives decrypted (as Orbit's copies always did) instead of failing.
    private const uint CopyFileAllowDecryptedDestination = 0x8;
    private const int ErrorRequestAborted = 1235;

    private delegate uint CopyProgressRoutine(
        long totalFileSize, long totalBytesTransferred, long streamSize, long streamBytesTransferred,
        uint streamNumber, uint callbackReason, IntPtr sourceFile, IntPtr destinationFile, IntPtr data);

    [DllImport("kernel32.dll", EntryPoint = "CopyFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileEx(string existingFileName, string newFileName, CopyProgressRoutine progressRoutine,
        IntPtr data, ref int cancel, uint copyFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(SafeFileHandle file);

    // The handle CopyFileEx passes to its progress routine; it stays CopyFileEx's to close.
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(IntPtr file);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileTime(IntPtr file, ref long creationTime, IntPtr lastAccessTime, IntPtr lastWriteTime);
}
