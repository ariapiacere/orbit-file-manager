using OrbitFileManager.Models;

namespace OrbitFileManager.Services.FileOperations;

/// <summary>The status line after a delete, from what happened to the items rather than from what was asked.</summary>
public static class DeleteSummary
{
    /// <summary>E.g. "Moved 3 items to the Recycle Bin, permanently deleted 1", without a final period.</summary>
    /// <param name="noun">Singular noun for the items ("item", "duplicate file").</param>
    public static string Describe(FileOperationResult result, string noun)
    {
        string Count(int n) => $"{n:N0} {noun}{(n == 1 ? "" : "s")}";

        int recycled = result.RecycledCount;
        int permanent = result.PermanentlyDeletedCount;
        if (recycled == 0 && permanent == 0)
            return result.PartlyDeletedNames.Count > 0 ? $"No {noun}s were fully deleted" : $"No {noun}s were deleted";
        if (recycled > 0 && permanent > 0)
            return $"Moved {Count(recycled)} to the Recycle Bin, permanently deleted {permanent:N0}";
        if (permanent > 0)
            return $"Permanently deleted {Count(permanent)}";
        return $"Moved {Count(recycled)} to the Recycle Bin";
    }

    /// <summary>
    /// " 'A' was partly deleted: ..." for the folders a delete left half done (some contents gone for good), with a
    /// leading space, or empty when there are none. At most three names, then a count.
    /// </summary>
    public static string PartlyDeletedNote(IReadOnlyList<string> names)
    {
        if (names.Count == 0)
            return string.Empty;
        if (names.Count == 1)
            return $" '{names[0]}' was partly deleted: some of its contents are already gone for good.";

        string listed = names.Count <= 3
            ? $"{string.Join(", ", names.Take(names.Count - 1).Select(n => $"'{n}'"))} and '{names[^1]}'"
            : $"{string.Join(", ", names.Take(3).Select(n => $"'{n}'"))} and {names.Count - 3:N0} more folder{(names.Count - 3 == 1 ? "" : "s")}";
        return $" {listed} were partly deleted: some of their contents are already gone for good.";
    }
}
