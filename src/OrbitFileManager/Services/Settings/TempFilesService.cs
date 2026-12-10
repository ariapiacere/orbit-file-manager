using OrbitFileManager.Services.Updates;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace OrbitFileManager.Services.Settings;

public readonly record struct TempUsage(long Bytes, int Files);

/// <summary>
/// Temporary files Orbit leaves behind, for Settings → Clear Temp Files. Only files Orbit itself writes, by their names:
/// <list type="bullet">
/// <item>downloaded updates (%TEMP%\OrbitFileManager-update),</item>
/// <item>Orbit's logs from earlier days (Logs\orbit-yyyyMMdd.jsonl; today's log is kept),</item>
/// <item>half-written saves in Data (*.json.tmp and .write_probe_*.tmp, older than a minute),</item>
/// <item>the native libraries older Orbit builds unpacked to %TEMP%\.net (the running build's folder is kept).</item>
/// </list>
/// Favorites, settings, tabs and every other file in Data are never touched, and neither is the Cache folder: Orbit does
/// not write there, so anything in it belongs to someone else (in portable mode it can be another program's folder).
/// Files in use are skipped.
/// </summary>
public sealed class TempFilesService
{
    private static readonly TimeSpan UnfinishedSaveAge = TimeSpan.FromMinutes(1);

    private readonly string _logsDirectory;
    private readonly string _dataDirectory;
    private readonly string _updateRoot;
    private readonly Lazy<string?> _currentExtractionDirectory;
    private readonly Func<DateTime> _now;

    public TempFilesService(AppPathsService paths)
        : this(paths.LogsDirectory, paths.DataDirectory, UpdateService.UpdateRoot, FindExtractionDirectory, () => DateTime.Now)
    {
    }

    /// <param name="currentExtractionDirectory">
    /// The folder the running exe unpacked its native libraries to (%TEMP%\.net\&lt;app&gt;\&lt;build&gt;), or null when it
    /// did not unpack any; its sibling folders are older builds.
    /// </param>
    public TempFilesService(
        string logsDirectory,
        string dataDirectory,
        string updateRoot,
        Func<string?> currentExtractionDirectory,
        Func<DateTime> now)
    {
        _logsDirectory = logsDirectory;
        _dataDirectory = dataDirectory;
        _updateRoot = updateRoot;
        _currentExtractionDirectory = new Lazy<string?>(currentExtractionDirectory);
        _now = now;
    }

    public TempUsage Measure()
    {
        long bytes = 0;
        int files = 0;
        foreach (FileInfo file in EnumerateFiles())
        {
            try
            {
                bytes += file.Length;
                files++;
            }
            catch
            {
                // gone already
            }
        }

        return new TempUsage(bytes, files);
    }

    /// <returns>What was deleted.</returns>
    public TempUsage Clear()
    {
        long bytes = 0;
        int files = 0;
        foreach (FileInfo file in EnumerateFiles().ToList())
        {
            try
            {
                long length = file.Length;
                if ((file.Attributes & FileAttributes.ReadOnly) != 0)
                    file.Attributes &= ~FileAttributes.ReadOnly;
                file.Delete();
                bytes += length;
                files++;
            }
            catch
            {
                // in use or no access: leave it
            }
        }

        RemoveEmptyFolders(_updateRoot, keepRoot: false);
        foreach (string folder in OldExtractionFolders())
            RemoveEmptyFolders(folder, keepRoot: false);

        return new TempUsage(bytes, files);
    }

    private IEnumerable<FileInfo> EnumerateFiles()
    {
        foreach (FileInfo file in AllFiles(_updateRoot))
            yield return file;

        // Only names the logger writes (orbit-yyyyMMdd.jsonl), dated before today.
        DateTime today = _now().Date;
        foreach (FileInfo file in TopFiles(_logsDirectory, "orbit-*.jsonl"))
        {
            if (IsLogFromBefore(file.Name, today))
                yield return file;
        }

        // Only Orbit's own unfinished saves (settings.json.tmp, sessions.json.tmp, ...) and write probes.
        DateTime unfinishedBefore = _now() - UnfinishedSaveAge;
        foreach (FileInfo file in TopFiles(_dataDirectory, "*.json.tmp").Concat(TopFiles(_dataDirectory, ".write_probe_*.tmp")))
        {
            if (file.LastWriteTime < unfinishedBefore)
                yield return file;
        }

        foreach (string folder in OldExtractionFolders())
        {
            foreach (FileInfo file in AllFiles(folder))
                yield return file;
        }
    }

    private static bool IsLogFromBefore(string fileName, DateTime today)
    {
        const string prefix = "orbit-", suffix = ".jsonl";
        if (fileName.Length != prefix.Length + 8 + suffix.Length)
            return false;
        string datePart = fileName.Substring(prefix.Length, 8);
        if (!DateTime.TryParseExact(datePart, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day))
            return false;
        // Up to 1.3.4 the logger dated its files in the current culture's calendar: with Thai settings that is the
        // Buddhist year (2569 for 2026), which reads as a date centuries ahead. Read such a name the way it was written.
        if (day > today.AddYears(1)
            && DateTime.TryParseExact(datePart, "yyyyMMdd", CultureInfo.CurrentCulture, DateTimeStyles.None, out DateTime local))
            day = local;
        return day < today;
    }

    private IEnumerable<string> OldExtractionFolders()
    {
        string? current = _currentExtractionDirectory.Value;
        if (string.IsNullOrEmpty(current))
            return [];

        try
        {
            string? appFolder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current));
            if (appFolder is null || !Directory.Exists(appFolder))
                return [];

            return Directory.EnumerateDirectories(appFolder)
                .Where(folder => !AppPathsService.SamePath(folder, current))
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static IEnumerable<FileInfo> AllFiles(string folder) => Files(folder, "*", SearchOption.AllDirectories);

    private static IEnumerable<FileInfo> TopFiles(string folder, string pattern) => Files(folder, pattern, SearchOption.TopDirectoryOnly);

    private static IEnumerable<FileInfo> Files(string folder, string pattern, SearchOption option)
    {
        if (!Directory.Exists(folder))
            return [];

        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = option == SearchOption.AllDirectories,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint, // never follow a link out of the temp folder
                MatchType = MatchType.Win32
            };
            return new DirectoryInfo(folder).EnumerateFiles(pattern, options).ToList();
        }
        catch
        {
            return [];
        }
    }

    private static void RemoveEmptyFolders(string root, bool keepRoot)
    {
        if (!Directory.Exists(root))
            return;

        try
        {
            var subfolders = new DirectoryInfo(root)
                .EnumerateDirectories("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .OrderByDescending(d => d.FullName.Length)
                .ToList();
            foreach (DirectoryInfo folder in subfolders)
                TryDeleteEmpty(folder.FullName);

            if (!keepRoot)
                TryDeleteEmpty(root);
        }
        catch
        {
            // best effort
        }
    }

    private static void TryDeleteEmpty(string folder)
    {
        try
        {
            if (!Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
        }
        catch
        {
            // not empty or in use
        }
    }

    /// <summary>
    /// The folder the single-file exe unpacked WPF's native libraries to, found from a loaded native library.
    /// Null for a normal (not single-file) build, whose libraries come from the .NET install.
    /// </summary>
    private static string? FindExtractionDirectory()
    {
        try
        {
            foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
            {
                if (!module.ModuleName.Equals("wpfgfx_cor3.dll", StringComparison.OrdinalIgnoreCase)
                    && !module.ModuleName.Equals("PresentationNative_cor3.dll", StringComparison.OrdinalIgnoreCase))
                    continue;

                string? folder = Path.GetDirectoryName(module.FileName);
                if (folder is not null && Directory.GetParent(folder)?.Parent?.Name.Equals(".net", StringComparison.OrdinalIgnoreCase) == true)
                    return folder;
            }
        }
        catch
        {
            // no module list: skip this part
        }

        return null;
    }
}
