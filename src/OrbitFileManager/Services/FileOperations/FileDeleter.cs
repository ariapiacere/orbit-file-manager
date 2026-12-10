using OrbitFileManager.Utilities;
using System.IO;

namespace OrbitFileManager.Services.FileOperations;

/// <summary>
/// Permanent deletes that do not stop halfway: hidden, system and read-only items are removed too (a git repository's
/// objects are read-only, and its .git folder is hidden), and a link is removed on its own, never what it points to.
/// </summary>
/// <remarks>
/// Paths are used in their \\?\ form, so a name Windows would otherwise rewrite ("nul", "name.") and paths longer
/// than 260 characters are deleted as they are on disk.
/// </remarks>
public static class FileDeleter
{
    /// <summary>
    /// Deletes a folder and everything in it. A link inside it (junction, symbolic link) is removed as the link only;
    /// a folder that is itself a link is removed the same way.
    /// </summary>
    /// <param name="itemRemoved">Called after each file or folder inside is removed, so a caller can tell a folder
    /// that was partly deleted before an error from one that was not touched.</param>
    /// <exception cref="OperationCanceledException">Cancelled; what was deleted so far stays deleted.</exception>
    public static void DeleteTree(string folderPath, CancellationToken cancellationToken = default, Action? itemRemoved = null)
    {
        var root = new DirectoryInfo(PathValidator.ToExtendedPath(folderPath));
        cancellationToken.ThrowIfCancellationRequested();
        if (FileLinks.IsLink(root))
        {
            DeleteFolderItself(root);
            return;
        }

        DeleteContents(root, cancellationToken, itemRemoved);
        DeleteFolderItself(root);
    }

    /// <summary>Deletes one file, clearing its read-only flag first.</summary>
    public static void DeleteFile(string filePath)
    {
        string path = PathValidator.ToExtendedPath(filePath);
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }

    private static void DeleteContents(DirectoryInfo folder, CancellationToken cancellationToken, Action? itemRemoved)
    {
        // The parameterless overloads skip nothing (hidden and system items included) and stop at errors.
        foreach (FileInfo file in folder.EnumerateFiles())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((file.Attributes & FileAttributes.ReadOnly) != 0)
                file.Attributes &= ~FileAttributes.ReadOnly;
            file.Delete();
            itemRemoved?.Invoke();
        }

        foreach (DirectoryInfo sub in folder.EnumerateDirectories())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!FileLinks.IsLink(sub))
                DeleteContents(sub, cancellationToken, itemRemoved);
            DeleteFolderItself(sub); // a link: the link only, never what it points to
            itemRemoved?.Invoke();
        }
    }

    private static void DeleteFolderItself(DirectoryInfo folder)
    {
        if ((folder.Attributes & FileAttributes.ReadOnly) != 0)
            folder.Attributes &= ~FileAttributes.ReadOnly;
        folder.Delete(recursive: false);
    }
}
