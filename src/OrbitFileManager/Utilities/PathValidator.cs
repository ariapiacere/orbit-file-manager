using OrbitFileManager.Models;
using System.IO;

namespace OrbitFileManager.Utilities;

public static class PathValidator
{
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    public static (bool IsValid, string? ErrorMessage) ValidateEntryName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return (false, "Name cannot be empty or whitespace.");

        if (name is "." or "..")
            return (false, "'.' and '..' are reserved directory names.");

        if (name.Length > 255)
            return (false, "Name cannot exceed 255 characters.");

        if (name.EndsWith(' ') || name.EndsWith('.'))
            return (false, "Windows file and folder names cannot end with a space or period.");

        if (name.IndexOfAny(InvalidNameChars) >= 0)
            return (false, "Name contains invalid characters (\\ / : * ? \" < > |).");

        // Windows forbids reserved device names even with extensions (e.g., CON.txt, NUL.log)
        int dotIndex = name.IndexOf('.');
        string stem = dotIndex >= 0 ? name[..dotIndex] : name;
        if (ReservedDeviceNames.Contains(stem))
            return (false, $"'{stem}' is a reserved Windows device name.");

        return (true, null);
    }

    /// <summary>
    /// Expands %VARIABLES% in text a person typed as a path (the address bar, a dialog's folder box) and strips
    /// surrounding spaces and quotes. It reads nothing from disk; pass the result to <see cref="NormalizePath"/>.
    /// </summary>
    /// <remarks>
    /// Only for typed text. A name on disk may literally contain "%USERNAME%"; expanding a path that came from a listing,
    /// the clipboard, a drop or a saved file would point the operation at a different item.
    /// </remarks>
    public static string ExpandUserInput(string? typedText)
    {
        if (string.IsNullOrWhiteSpace(typedText))
            return string.Empty;

        string trimmed = typedText.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed))
            return string.Empty;

        string expanded = Environment.ExpandEnvironmentVariables(trimmed);
        if (expanded.Contains('~') && !NetworkPaths.IsNetwork(expanded))
        {
            // %TEMP% and others can hold 8.3 short names (C:\Users\ABCDEF~1\...); show the long names, as typed paths
            // always did. Only typed text pays for this disk read, and never on a share: this runs on the UI thread,
            // and an offline server would hold it until the connection fails.
            try { expanded = Path.GetFullPath(expanded); } catch { }
        }

        return expanded;
    }

    /// <summary>
    /// The folder a typed path box asks for, normalized. While the box still holds the real path it was filled with,
    /// that path is taken literally; only text the person edited gets %VARIABLES% expanded.
    /// </summary>
    /// <remarks>
    /// Most path boxes start out showing a real folder. Expanding that unchanged text would turn a folder literally
    /// named "%TEMP%" into the temp folder as soon as the person presses Enter or Save.
    /// </remarks>
    public static string ResolveTypedPath(string? typedText, string? untouchedValue)
    {
        bool untouched = !string.IsNullOrWhiteSpace(untouchedValue) &&
                         string.Equals(typedText?.Trim(), untouchedValue.Trim(), StringComparison.Ordinal);
        return untouched ? NormalizePath(untouchedValue) : NormalizePath(ExpandUserInput(typedText));
    }

    /// <summary>
    /// The canonical form of a path: full, backslashes, no trailing separator (except a root). Names are kept exactly as
    /// given: no %VARIABLES% are expanded (see <see cref="ExpandUserInput"/> for typed text), and a full path is not run
    /// through Windows' legacy rewriting, so "nul" stays a file name instead of becoming the device and "rep." keeps its
    /// dot instead of naming its neighbour "rep". Only relative or dotted input ("..", ".") is resolved.
    /// </summary>
    public static string NormalizePath(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return string.Empty;

        // Leading spaces and surrounding quotes are never part of a path; a trailing space can be (a name on disk).
        string trimmed = rawInput.TrimStart();
        if (trimmed.StartsWith('"'))
            trimmed = trimmed.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed))
            return string.Empty;

        string text = trimmed.Replace('/', Path.DirectorySeparatorChar);

        // "\\.\C:\x" is "C:\x" to Windows, which rewrites it like a plain path ("rep." opens "rep"): keep the plain form,
        // which the rules below protect.
        if (PlainFormOfDevicePath(text) is { } plainForm)
            text = plainForm;

        // Handle bare drive letter like "C:" -> "C:\"
        if (text.TrimEnd().Length == 2 && char.IsLetter(text[0]) && text[1] == ':')
            return text[..2] + Path.DirectorySeparatorChar;

        if (TryKeepLiteral(text) is { } literal)
            return literal;

        try
        {
            // Path.GetFullPath expands 8.3 names ("PROGRA~1") by asking the disk. Typed paths arrive here on the UI
            // thread, and on a share that waits for an offline server; GetFullPathNameW only works on the text.
            string full = text.Contains('~') && NetworkPaths.IsNetwork(text)
                ? NativeFile.FullPathName(text.TrimEnd()) ?? text.TrimEnd()
                : Path.GetFullPath(text.TrimEnd());
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                return root;

            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return text.TrimEnd();
        }
    }

    /// <summary>
    /// A fully qualified path with no empty, "." or ".." segment is already canonical: drop trailing separators (keeping
    /// a root) and change nothing else. Null when the path needs resolving.
    /// </summary>
    private static string? TryKeepLiteral(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            return null;

        string? root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root))
            return null;

        string withoutTrail = path.TrimEnd(Path.DirectorySeparatorChar);
        string rootWithoutTrail = root.TrimEnd(Path.DirectorySeparatorChar);
        if (withoutTrail.Length <= rootWithoutTrail.Length)
            return root;
        // A doubled separator after a UNC path's leading "\\" ("C:\\x") is collapsed by resolving, as Windows does.
        if (withoutTrail.IndexOf(@"\\", 2, StringComparison.Ordinal) >= 0)
            return null;

        foreach (string segment in withoutTrail[root.Length..].TrimStart(Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar))
        {
            // A name made only of spaces is a real name (a NAS or WSL can create one): resolving would drop it and
            // name its parent folder instead.
            if (segment.Length == 0 || segment is "." or "..")
                return null;
        }

        return withoutTrail;
    }

    /// <summary>
    /// True when Windows would rewrite this full path before opening it, so file-system calls need its \\?\ form
    /// (<see cref="ForFileSystem"/>): without it they would act on another item ("rep." on "rep") or a device ("nul").
    /// Windows itself decides (GetFullPathNameW): Windows 11 rewrites only a bare "nul" and names ending with a dot (any
    /// folder) or a space (the last name); Windows 10 also device names such as "con.h". A pure text operation.
    /// </summary>
    public static bool NeedsExtendedPath(string path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            return false;
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal) && PlainFormOfDevicePath(path) is { } plain)
            return NeedsExtendedPath(plain);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return false;
        // Any other \\.\ path (\\.\Volume{…}\x, \\.\GLOBALROOT\…) is rewritten too: asked below like a plain one.

        string? resolved = NativeFile.FullPathName(path);
        return resolved is not null
               && !string.Equals(resolved, path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar), StringComparison.Ordinal);
    }

    /// <summary>
    /// "C:\x" for "\\.\C:\x" and "\\server\share" for "\\.\UNC\server\share": the plain path that a device-form path stands
    /// for, which Windows rewrites in the same way. Null for any other path, a real device such as \\.\PhysicalDrive0
    /// included.
    /// </summary>
    public static string? PlainFormOfDevicePath(string path)
    {
        if (!path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return null;
        if (path.Length >= 7 && char.IsAsciiLetter(path[4]) && path[5] == ':' && path[6] == '\\')
            return path[4..];
        if (path.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase) && path.Length > 8)
            return @"\\" + path[8..];
        return null;
    }

    /// <summary>
    /// For messages about a folder Windows would open under another name: "'rep.' has a name Windows programs cannot
    /// open (…)", naming the folder at fault (<see cref="RewrittenName"/>), without a final period.
    /// </summary>
    public static string CannotOpenReason(string path) =>
        $"'{RewrittenName(path)}' has a name Windows programs cannot open (it ends with a dot or a space, or is a device name such as 'nul')";

    /// <summary>
    /// The name along <paramref name="path"/> that Windows would rewrite ("rep." in C:\x\rep.\sub), for messages; the
    /// last name when the rewrite is not name by name (a device such as "nul" becomes \\.\nul).
    /// </summary>
    public static string RewrittenName(string path)
    {
        string literal = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        string[] names = literal.Split(Path.DirectorySeparatorChar);
        string[]? resolved = NativeFile.FullPathName(literal)?.Split(Path.DirectorySeparatorChar);
        if (resolved is not null && resolved.Length == names.Length)
        {
            for (int i = 0; i < names.Length; i++)
            {
                if (!string.Equals(names[i], resolved[i], StringComparison.Ordinal))
                    return names[i];
            }
        }

        return Path.GetFileName(Path.TrimEndingDirectorySeparator(literal));
    }

    /// <summary>
    /// The \\?\ form of a full path. Windows then skips its legacy rewriting, so a name such as "nul", or one that ends
    /// with a dot or a space, is used exactly as it is on disk, and paths longer than 260 characters work.
    /// </summary>
    public static string ToExtendedPath(string path)
    {
        if (PlainFormOfDevicePath(path) is { } plain)
            return ToExtendedPath(plain);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return @"\\?\" + path[4..]; // the same object, without the rewriting
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + path[2..];
        if (Path.IsPathFullyQualified(path))
            return @"\\?\" + path;
        return path;
    }

    /// <summary>
    /// The path to hand to file-system calls: the <see cref="ToExtendedPath"/> form only when Windows would otherwise
    /// rewrite it (<see cref="NeedsExtendedPath"/>), else unchanged, so messages and logs keep the usual form.
    /// </summary>
    public static string ForFileSystem(string path) => NeedsExtendedPath(path) ? ToExtendedPath(path) : path;

    /// <summary>True when both lists name the same items, in any order.</summary>
    public static bool SamePathSet(IReadOnlyCollection<string> pathsA, IReadOnlyCollection<string> pathsB)
    {
        if (pathsA.Count != pathsB.Count)
            return false;

        var set = new HashSet<string>(pathsA.Select(NormalizePath), StringComparer.OrdinalIgnoreCase);
        return set.SetEquals(pathsB.Select(NormalizePath));
    }

    public static bool PathsEqual(string? pathA, string? pathB)
    {
        if (string.IsNullOrWhiteSpace(pathA) || string.IsNullOrWhiteSpace(pathB))
            return false;

        return string.Equals(NormalizePath(pathA), NormalizePath(pathB), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns true if <paramref name="candidateTarget"/> is the same directory as <paramref name="sourceDirectory"/>
    /// or lies anywhere inside <paramref name="sourceDirectory"/>.
    /// Prevents recursive self-copy / self-move loops.
    /// </summary>
    public static bool IsSameOrSubPath(string sourceDirectory, string candidateTarget)
    {
        string normalizedSource = NormalizePath(sourceDirectory);
        string normalizedTarget = NormalizePath(candidateTarget);

        if (string.IsNullOrEmpty(normalizedSource) || string.IsNullOrEmpty(normalizedTarget))
            return false;

        if (string.Equals(normalizedSource, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            return true;

        string sourceWithSep = normalizedSource.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedSource
            : normalizedSource + Path.DirectorySeparatorChar;

        return normalizedTarget.StartsWith(sourceWithSep, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Where <paramref name="path"/> is now that the folder <paramref name="oldRoot"/> was renamed or moved to
    /// <paramref name="newRoot"/>: the same place inside it. Null when the path is neither that folder nor inside it.
    /// Names are kept exactly as they are.
    /// </summary>
    public static string? MovedPath(string? path, string oldRoot, string newRoot)
    {
        if (string.IsNullOrWhiteSpace(path) || !IsSameOrSubPath(oldRoot, path))
            return null;

        string from = NormalizePath(oldRoot);
        string rest = NormalizePath(path)[from.Length..].TrimStart(Path.DirectorySeparatorChar);
        string to = NormalizePath(newRoot);
        return rest.Length == 0 ? to : Path.Join(to, rest);
    }

    /// <summary>
    /// Where <paramref name="path"/> is now that several folders were renamed or moved at once (a batch rename): the
    /// closest moved folder at or above it decides, as for tags and notes (MetadataStoreService.MovePaths).
    /// The path is moved once, so in a batch that shifts names along (01 to 02, 02 to 03) or swaps two, a place inside 01
    /// goes to 02 and not on to 03. Null when no moved folder contains it. Names are kept exactly as they are.
    /// </summary>
    public static string? MovedPath(string? path, IEnumerable<(string From, string To)> moves)
    {
        string? moved = null;
        int closest = -1;
        foreach (var (from, to) in moves)
        {
            int depth = NormalizePath(from).Length;
            if (depth > closest && MovedPath(path, from, to) is { } candidate)
            {
                moved = candidate;
                closest = depth;
            }
        }
        return moved;
    }

    public static string? GetParentDirectoryPath(string? currentPath)
    {
        string normalized = NormalizePath(currentPath);
        if (string.IsNullOrEmpty(normalized))
            return null;

        string? root = Path.GetPathRoot(normalized);
        if (!string.IsNullOrEmpty(root) &&
            string.Equals(normalized.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Text only: Directory.GetParent would run the legacy rewriting again ("C:\x\nul" has no parent there).
        return Path.GetDirectoryName(normalized);
    }

    public static IReadOnlyList<BreadcrumbSegment> BuildBreadcrumbs(string? fullPath)
    {
        string normalized = NormalizePath(fullPath);
        if (string.IsNullOrEmpty(normalized))
            return [];

        var segments = new List<BreadcrumbSegment>();
        string? root = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(root))
        {
            segments.Add(new BreadcrumbSegment { Label = normalized, FullPath = normalized, IsLast = true });
            return segments;
        }

        string rootLabel = root.StartsWith(@"\\", StringComparison.Ordinal)
            ? root.TrimEnd(Path.DirectorySeparatorChar)
            : root.TrimEnd(Path.DirectorySeparatorChar);

        string rootFullPath = root.StartsWith(@"\\", StringComparison.Ordinal)
            ? root.TrimEnd(Path.DirectorySeparatorChar)
            : (root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar);

        string remainder = normalized[root.Length..].Trim(Path.DirectorySeparatorChar);
        if (string.IsNullOrEmpty(remainder))
        {
            segments.Add(new BreadcrumbSegment
            {
                Label = rootLabel,
                FullPath = rootFullPath,
                IsLast = true
            });
            return segments;
        }

        segments.Add(new BreadcrumbSegment
        {
            Label = rootLabel,
            FullPath = rootFullPath,
            IsLast = false
        });

        string[] parts = remainder.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        string running = rootFullPath.TrimEnd(Path.DirectorySeparatorChar);
        for (int i = 0; i < parts.Length; i++)
        {
            running = running + Path.DirectorySeparatorChar + parts[i];
            segments.Add(new BreadcrumbSegment
            {
                Label = parts[i],
                FullPath = running,
                IsLast = i == parts.Length - 1
            });
        }

        return segments;
    }

    public static string GenerateUniqueDestinationPath(
        string destinationDirectory,
        string itemName,
        bool isDirectory,
        bool useCopyLabel = false)
    {
        string candidate = Path.Combine(destinationDirectory, itemName);
        if (!EntryExists(candidate))
            return candidate;

        string baseName = isDirectory ? itemName : Path.GetFileNameWithoutExtension(itemName);
        string extension = isDirectory ? string.Empty : Path.GetExtension(itemName);

        for (int counter = 1; counter < 10_000; counter++)
        {
            string suffix = useCopyLabel
                ? (counter == 1 ? " - Copy" : $" - Copy ({counter})")
                : $" ({counter + 1})";

            string nextCandidate = Path.Combine(destinationDirectory, $"{baseName}{suffix}{extension}");
            if (!EntryExists(nextCandidate))
                return nextCandidate;
        }

        return Path.Combine(destinationDirectory, $"{baseName}_{Guid.NewGuid():N}{extension}");
    }

    public static bool EntryExists(string path) => File.Exists(path) || Directory.Exists(path);
}
