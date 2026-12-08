using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.Settings;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>Moves through the queue: within one drive they rename instead of copying.</summary>
public sealed class QueuedMoveTests : IDisposable
{
    private static readonly DateTime OldStamp = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"OrbitMoveTests_{Guid.NewGuid():N}");

    [Fact]
    public async Task SameDriveFolderMove_RenamesAndKeepsAttributesAndDates()
    {
        string src = Path.Combine(_root, "src", "scene");
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(Path.Combine(src, "deep", "deeper"));
        Directory.CreateDirectory(dst);
        string secret = Path.Combine(src, "deep", "secret.bin");
        File.WriteAllText(secret, "keep me");
        File.SetCreationTimeUtc(secret, OldStamp);
        File.SetAttributes(secret, FileAttributes.Hidden | FileAttributes.ReadOnly);
        for (int i = 0; i < 300; i++)
            File.WriteAllText(Path.Combine(src, "deep", "deeper", $"f{i}.txt"), "x");
        Directory.SetCreationTimeUtc(src, OldStamp);

        var job = await RunAsync([src], dst, move: true);

        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Empty(job.Errors);
        Assert.False(Directory.Exists(src));
        string moved = Path.Combine(dst, "scene");
        Assert.Equal([moved], job.CreatedPaths);
        Assert.Equal("Completed (1 item moved)", job.SummaryText);

        // A copy would have new creation dates and lose the attributes; a rename keeps them.
        string movedSecret = Path.Combine(moved, "deep", "secret.bin");
        Assert.Equal(FileAttributes.Hidden | FileAttributes.ReadOnly, File.GetAttributes(movedSecret) & (FileAttributes.Hidden | FileAttributes.ReadOnly));
        Assert.Equal(OldStamp, File.GetCreationTimeUtc(movedSecret));
        Assert.Equal(OldStamp, Directory.GetCreationTimeUtc(moved));
        Assert.Equal(300, Directory.GetFiles(Path.Combine(moved, "deep", "deeper")).Length);
    }

    [Fact]
    public async Task SameDriveMoveIntoAnExistingFolder_MovesFileByFileAndRemovesTheSource()
    {
        string src = Path.Combine(_root, "src", "scene");
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(Path.Combine(src, "shots", "new"));
        Directory.CreateDirectory(Path.Combine(dst, "scene", "shots"));
        File.WriteAllText(Path.Combine(src, "shots", "a.txt"), "new a");
        File.WriteAllText(Path.Combine(dst, "scene", "shots", "a.txt"), "old a");
        File.WriteAllText(Path.Combine(dst, "scene", "only-here.txt"), "keep");
        string readOnly = Path.Combine(src, "notes.txt");
        File.WriteAllText(readOnly, "notes");
        File.SetCreationTimeUtc(readOnly, OldStamp);
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        File.WriteAllText(Path.Combine(src, "shots", "new", "b.txt"), "b");
        Directory.SetCreationTimeUtc(Path.Combine(src, "shots", "new"), OldStamp);

        int prompts = 0;
        var job = await RunAsync([src], dst, move: true, _ =>
        {
            prompts++;
            return new ConflictDecision(ConflictResolution.Overwrite, true);
        });

        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Empty(job.Errors);
        Assert.Equal(1, prompts);
        Assert.False(Directory.Exists(src));
        Assert.Equal(3, job.ProcessedFiles);
        Assert.Equal("new a", File.ReadAllText(Path.Combine(dst, "scene", "shots", "a.txt")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(dst, "scene", "only-here.txt")));
        Assert.Equal(OldStamp, File.GetCreationTimeUtc(Path.Combine(dst, "scene", "notes.txt")));
        Assert.Equal(OldStamp, Directory.GetCreationTimeUtc(Path.Combine(dst, "scene", "shots", "new"))); // renamed whole
        Assert.Empty(Directory.GetFiles(dst, "*.orbit_part_*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task SameDriveMove_KeepsAJunctionInsideTheFolder()
    {
        string src = Path.Combine(_root, "src", "project");
        string dst = Path.Combine(_root, "dst");
        string linkTarget = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dst);
        Directory.CreateDirectory(linkTarget);
        File.WriteAllText(Path.Combine(linkTarget, "big.bin"), "not copied");
        MakeJunction(Path.Combine(src, "link"), linkTarget);

        var job = await RunAsync([src], dst, move: true);

        Assert.Equal(JobStatus.Completed, job.Status);
        var moved = new DirectoryInfo(Path.Combine(dst, "project", "link"));
        Assert.True((moved.Attributes & FileAttributes.ReparsePoint) != 0);
        Assert.Equal(linkTarget, moved.LinkTarget!.TrimEnd(Path.DirectorySeparatorChar), ignoreCase: true);
        Assert.Equal("not copied", File.ReadAllText(Path.Combine(linkTarget, "big.bin")));
    }

    [Fact]
    public async Task SameDriveMove_OfAFolderWithAnOpenFile_ChangesNothingAndSaysWhy()
    {
        string src = Path.Combine(_root, "src", "scene");
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dst);
        string open = Path.Combine(src, "open.txt");
        File.WriteAllText(open, "in use");

        FileOperationJob job;
        using (new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.Read)) // no delete sharing, like most editors
            job = await RunAsync([src], dst, move: true);

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Contains("open in another program", job.ErrorDetails);
        Assert.Equal("in use", File.ReadAllText(open));
        Assert.False(Directory.Exists(Path.Combine(dst, "scene")));
    }

    [Fact]
    public async Task SameDriveMove_OfAFolderOrbitIsWatching_LetsGoOfTheWatcherAndFollowsTheFolder()
    {
        string src = Path.Combine(_root, "src", "scene");
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(Path.Combine(src, "shots"));
        Directory.CreateDirectory(dst);
        Directory.SetCreationTimeUtc(src, OldStamp);

        // A tab showing the folder (or one inside it) watches it, and Windows refuses to rename a watched folder.
        var watcher = new FileSystemWatcher(Path.Combine(src, "shots")) { EnableRaisingEvents = true };
        var released = new List<string>();
        var renamed = new List<(string Old, string New)>();
        try
        {
            var job = await RunAsync([src], dst, move: true, configure: queue =>
            {
                queue.ReleaseHandlesUnder = folder => { released.Add(folder); watcher.Dispose(); };
                queue.FolderRenamed = (oldPath, newPath) => renamed.Add((oldPath, newPath));
            });

            Assert.Equal(JobStatus.Completed, job.Status);
            Assert.Equal([src], released);
            Assert.Equal([(src, Path.Combine(dst, "scene"))], renamed);
            Assert.Equal(OldStamp, Directory.GetCreationTimeUtc(Path.Combine(dst, "scene"))); // renamed, not copied
        }
        finally
        {
            watcher.Dispose();
        }
    }

    [Fact]
    public async Task MoveOfSeveralItems_RenamesTheFreeOnesAndAsksOnlyAboutTheTakenName()
    {
        string src = Path.Combine(_root, "src");
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(Path.Combine(src, "folder"));
        Directory.CreateDirectory(dst);
        File.WriteAllText(Path.Combine(src, "folder", "in.txt"), "in");
        File.WriteAllText(Path.Combine(src, "free.txt"), "free");
        File.WriteAllText(Path.Combine(src, "taken.txt"), "new");
        File.WriteAllText(Path.Combine(dst, "taken.txt"), "old");

        var asked = new List<string>();
        var job = await RunAsync(
            [Path.Combine(src, "taken.txt"), Path.Combine(src, "folder"), Path.Combine(src, "free.txt")], dst, move: true,
            c =>
            {
                asked.Add(Path.GetFileName(c.SourcePath));
                return new ConflictDecision(ConflictResolution.Skip, false);
            });

        Assert.Equal(["taken.txt"], asked);
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal("in", File.ReadAllText(Path.Combine(dst, "folder", "in.txt")));
        Assert.Equal("free", File.ReadAllText(Path.Combine(dst, "free.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(dst, "taken.txt")));
        Assert.True(File.Exists(Path.Combine(src, "taken.txt"))); // skipped: stays
        Assert.Equal(2, job.CreatedPaths.Count);

        // What made it, for tags to follow; the skipped file keeps its tag where it is.
        Assert.Equal(
            [(Path.Combine(src, "folder"), Path.Combine(dst, "folder")), (Path.Combine(src, "free.txt"), Path.Combine(dst, "free.txt"))],
            job.MovedItems.OrderBy(m => m.Source, StringComparer.OrdinalIgnoreCase).ToList());
    }

    [Fact]
    public async Task CopyJob_ReportsNothingMoved()
    {
        string src = Path.Combine(_root, "src");
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dst);
        File.WriteAllText(Path.Combine(src, "a.txt"), "a");

        var job = await RunAsync([Path.Combine(src, "a.txt")], dst, move: false);

        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Single(job.CreatedPaths);
        Assert.Empty(job.MovedItems);
    }

    [Fact]
    public async Task CancelAll_StopsTheRunningCopyAndRemovesItsHalfWrittenFile()
    {
        string src = Path.Combine(_root, "src");
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dst);
        string source = Path.Combine(src, "scene.mp4");
        string target = Path.Combine(dst, "scene.mp4");
        File.WriteAllText(source, "new video");
        File.WriteAllText(target, "old video");
        string waiting = Path.Combine(src, "waiting.txt");
        File.WriteAllText(waiting, "never starts");

        var logger = new StructuredLogger(new AppPathsService(Path.Combine(_root, "app")));
        using var queue = new FileOperationQueue(logger)
        {
            ConflictResolver = _ => Task.FromResult(new ConflictDecision(ConflictResolution.Overwrite, true))
        };

        // A reader keeps the old file from being replaced, so the copy waits with its part file in place.
        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var running = queue.EnqueueTransfer([source], dst, isMove: false);
            var queued = queue.EnqueueTransfer([waiting], dst, isMove: false);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Directory.GetFiles(dst, "*.orbit_part_*").Length == 0 && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            Assert.NotEmpty(Directory.GetFiles(dst, "*.orbit_part_*"));

            await queue.CancelAllAsync(TimeSpan.FromSeconds(5));

            Assert.True(running.Finished.IsCompleted);
            Assert.Equal(JobStatus.Cancelled, running.Status);
            Assert.Empty(Directory.GetFiles(dst, "*.orbit_part_*"));
            Assert.Equal("old video", File.ReadAllText(target));
            await queued.Finished.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobStatus.Cancelled, queued.Status);
            Assert.False(File.Exists(Path.Combine(dst, "waiting.txt")));
        }
    }

    // ─── Helpers ───────────────────────────────────────────────────────────────

    private async Task<FileOperationJob> RunAsync(
        IReadOnlyList<string> sources, string dst, bool move, Func<FileConflictContext, ConflictDecision>? resolve = null,
        Action<FileOperationQueue>? configure = null)
    {
        var logger = new StructuredLogger(new AppPathsService(Path.Combine(_root, "app")));
        using var queue = new FileOperationQueue(logger)
        {
            ConflictResolver = c => Task.FromResult(resolve?.Invoke(c) ?? new ConflictDecision(ConflictResolution.Skip, true))
        };
        configure?.Invoke(queue);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.OnJobFinishedRefresh = _ => { finished.TrySetResult(); return Task.CompletedTask; };
        var job = queue.EnqueueTransfer(sources, dst, move);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));
        return job;
    }

    private static void MakeJunction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(psi)!;
        process.WaitForExit(10_000);
        Assert.True(Directory.Exists(link), $"Could not create the junction: {process.StandardError.ReadToEnd()}");
    }

    public void Dispose()
    {
        // A recursive delete removes a junction but can still report "access denied" for it; the next try succeeds.
        for (int attempt = 0; attempt < 3 && Directory.Exists(_root); attempt++)
        {
            try
            {
                foreach (string path in Directory.EnumerateFileSystemEntries(_root, "*", new EnumerationOptions
                         { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                    File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
                Directory.Delete(_root, recursive: true);
            }
            catch
            {
            }
        }
    }
}
