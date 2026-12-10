using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.IO;

namespace OrbitFileManager.Services.FileOperations;

/// <summary>
/// For one copy or move job: whether a source and the destination are the same place under different spellings
/// (a mapped drive and its \\server\share path, a subst drive, a junction). Text comparison alone let a move with
/// Replace copy an item onto itself and then delete "the source", the only copy.
/// </summary>
/// <remarks>
/// Runs on the queue's worker thread only: every answer may open items on disk. The text test comes first, so
/// ordinary jobs cost one id read for the destination plus one per distinct source folder. Ids are cached, never
/// handles. When an id cannot be read (some network servers give none, a FAT drive root has none) the paths Windows
/// resolves both to are compared instead (a mapped drive becomes its \\server\share path). When that does not
/// settle it either, the answer is null and the caller keeps the text rules, as before.
/// </remarks>
internal sealed class SamePlace
{
    private readonly string _destination;
    private readonly StructuredLogger? _logger;
    private readonly Lazy<FileIdentity?> _destinationId;
    private readonly Lazy<string?> _destinationResolved;
    private readonly Dictionary<string, FileIdentity?> _folderIds = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<FileIdentity>? _destinationChain;
    private bool _warnedUnknown;

    public SamePlace(string destinationDirectory, StructuredLogger? logger)
    {
        _destination = destinationDirectory;
        _logger = logger;
        _destinationId = new Lazy<FileIdentity?>(() => FileIdentity.TryGet(destinationDirectory));
        _destinationResolved = new Lazy<string?>(() => FileIdentity.ResolvedPath(destinationDirectory));
    }

    /// <summary>True when <paramref name="folder"/> is the destination folder, however either is spelled.</summary>
    public bool? IsDestination(string? folder)
    {
        if (string.IsNullOrEmpty(folder))
            return false;
        if (PathValidator.PathsEqual(folder, _destination))
            return true;

        if (!_folderIds.TryGetValue(folder, out FileIdentity? id))
            _folderIds[folder] = id = FileIdentity.TryGet(folder);
        if (_destinationId.Value is { } destination && id is { } source)
            return FileIdentity.Same(source, destination);
        if (_destinationResolved.Value is { } resolvedDestination && FileIdentity.ResolvedPath(folder) is { } resolvedFolder
            && PathValidator.PathsEqual(resolvedFolder, resolvedDestination))
            return true;
        return Unknown(folder);
    }

    /// <summary>
    /// True when the destination is <paramref name="sourceFolder"/> itself or somewhere inside it, however either is
    /// spelled. Pass only real folders, never a link: opening a link follows it, and a link may be moved anywhere.
    /// </summary>
    public bool? ContainsDestination(string sourceFolder)
    {
        if (PathValidator.IsSameOrSubPath(sourceFolder, _destination))
            return true;
        if (FileIdentity.TryGet(sourceFolder) is not { } source)
        {
            if (_destinationResolved.Value is { } resolvedDestination && FileIdentity.ResolvedPath(sourceFolder) is { } resolvedSource
                && PathValidator.IsSameOrSubPath(resolvedSource, resolvedDestination))
                return true;
            return Unknown(sourceFolder);
        }

        _destinationChain ??= FileIdentity.Chain(_destination);
        return _destinationChain.Any(id => FileIdentity.Same(id, source));
    }

    /// <summary>True when <paramref name="folder"/> (often a link) leads into <paramref name="sourceFolder"/> or below it.</summary>
    public static bool LeadsInto(string folder, FileIdentity sourceFolder) =>
        FileIdentity.Chain(folder).Any(id => FileIdentity.Same(id, sourceFolder));

    private bool? Unknown(string path)
    {
        if (!_warnedUnknown)
        {
            _warnedUnknown = true;
            _logger?.Warn("Queue", "Could not read file ids; same-place checks fall back to comparing paths as text.",
                new { path, destination = _destination });
        }

        return null;
    }
}
