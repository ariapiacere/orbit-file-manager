using System.Collections.Concurrent;
using System.IO;

namespace OrbitFileManager.Utilities;

public enum PathKind
{
    Missing = 0,
    Directory = 1,
    File = 2,
    /// <summary>The drive or server did not answer in time.</summary>
    Unreachable = 3
}

/// <summary>
/// Existence checks that never block the UI thread. A check on an offline network share can take 20 seconds, so it
/// runs on a worker thread with a time limit; when a drive or server does not answer in time, it is treated as
/// unreachable and skipped for a short while instead of being asked again on every click.
/// </summary>
public static class PathProbe
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan RememberUnreachableFor = TimeSpan.FromSeconds(20);
    private static readonly ConcurrentDictionary<string, DateTime> UnreachableUntil = new(StringComparer.OrdinalIgnoreCase);

    public static Task<PathKind> GetKindAsync(string? path, TimeSpan? timeout = null) =>
        GetKindAsync(path, ProbeFileSystem, timeout);

    /// <param name="probe">The check to run on a worker thread (tests pass a slow one).</param>
    public static async Task<PathKind> GetKindAsync(string? path, Func<string, PathKind> probe, TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return PathKind.Missing;

        string location = LocationKey(path);
        if (UnreachableUntil.TryGetValue(location, out DateTime until))
        {
            if (until > DateTime.UtcNow)
                return PathKind.Unreachable;
            UnreachableUntil.TryRemove(location, out _);
        }

        Task<PathKind> check = Task.Run(() => probe(path));
        try
        {
            return await check.WaitAsync(timeout ?? DefaultTimeout).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            UnreachableUntil[location] = DateTime.UtcNow + RememberUnreachableFor;
            return PathKind.Unreachable;
        }
    }

    /// <summary>True only if the folder answered and exists. An unreachable share counts as false.</summary>
    public static async Task<bool> DirectoryExistsAsync(string? path, TimeSpan? timeout = null) =>
        await GetKindAsync(path, timeout).ConfigureAwait(true) == PathKind.Directory;

    /// <summary>True when a recent check on this drive or server ran out of time; asks nothing.</summary>
    public static bool IsKnownUnreachable(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        UnreachableUntil.TryGetValue(LocationKey(path), out DateTime until) && until > DateTime.UtcNow;

    /// <summary>Forget every "unreachable" mark (after F5, or when a drive arrives).</summary>
    public static void Reset() => UnreachableUntil.Clear();

    /// <summary>"\\server" for network paths, "D:" for drive paths: one unreachable folder marks its whole server or drive.</summary>
    public static string LocationKey(string path)
    {
        string trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            int end = trimmed.IndexOf('\\', 2);
            return end < 0 ? trimmed : trimmed[..end];
        }

        return trimmed.Length >= 2 && trimmed[1] == ':' ? trimmed[..2] : trimmed;
    }

    private static PathKind ProbeFileSystem(string path)
    {
        try
        {
            if (Directory.Exists(path))
                return PathKind.Directory;
            return File.Exists(path) ? PathKind.File : PathKind.Missing;
        }
        catch
        {
            return PathKind.Missing;
        }
    }
}
