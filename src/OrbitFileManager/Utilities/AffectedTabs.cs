namespace OrbitFileManager.Utilities;

/// <summary>
/// Which folder tabs a file operation affects, so only those reload. Reloading every open tab after each copy made
/// the destination wait behind unrelated tabs, and behind an offline share's timeout.
/// </summary>
public static class AffectedTabs
{
    /// <param name="currentPath">The folder the tab lists.</param>
    /// <param name="isLoading">The tab is loading already, e.g. following a folder that was moved by renaming it.</param>
    /// <param name="changedFolders">Folders whose listing changed: an item was added, removed or renamed in them.</param>
    /// <param name="removedTrees">Folders moved or deleted with everything in them: tabs at or inside them reload to
    /// show that, unless they are already on their way somewhere else.</param>
    public static bool ShouldReload(
        string? currentPath,
        bool isLoading,
        IEnumerable<string?> changedFolders,
        IEnumerable<string>? removedTrees = null)
    {
        if (string.IsNullOrWhiteSpace(currentPath))
            return false;

        foreach (string? folder in changedFolders)
        {
            if (PathValidator.PathsEqual(folder, currentPath))
                return true;
        }

        if (isLoading || removedTrees is null)
            return false;

        foreach (string tree in removedTrees)
        {
            if (PathValidator.IsSameOrSubPath(tree, currentPath))
                return true;
        }
        return false;
    }

    /// <summary>The folders that list these items (their parents), without repeats; drive roots have none.</summary>
    public static List<string> ParentFolders(IEnumerable<string> itemPaths)
    {
        var parents = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in itemPaths)
        {
            string? parent = PathValidator.GetParentDirectoryPath(path);
            if (!string.IsNullOrEmpty(parent) && seen.Add(PathValidator.NormalizePath(parent)))
                parents.Add(parent);
        }
        return parents;
    }
}
