using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.Settings;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

public sealed class FileOperationServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly FileOperationService _service;

    public FileOperationServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"OrbitFileOpsTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);

        var paths = new AppPathsService(Path.Combine(_tempRoot, "_app"));
        var logger = new StructuredLogger(paths);
        _service = new FileOperationService(logger);
    }

    [Fact]
    public async Task CreateAndCaseOnlyRename_WorksForFilesAndDirectories()
    {
        var (okDir, dirPath, _) = await _service.CreateFolderAsync(_tempRoot, "render_output");
        Assert.True(okDir);
        Assert.NotNull(dirPath);

        // Case-only rename on Windows NTFS
        var (okCaseRename, newDirPath, err) = await _service.RenameAsync(dirPath!, "Render_Output");
        Assert.True(okCaseRename, err);
        Assert.Equal("Render_Output", new DirectoryInfo(newDirPath!).Name);

        // Duplicate creation should fail safely
        var (dupOk, _, dupErr) = await _service.CreateFolderAsync(_tempRoot, "Render_Output");
        Assert.False(dupOk);
        Assert.NotNull(dupErr);
    }

    [Fact]
    public async Task Transfer_PreventsSelfSubfolderCopy()
    {
        string parent = Path.Combine(_tempRoot, "Project");
        string child = Path.Combine(parent, "Subfolder");
        Directory.CreateDirectory(child);
        File.WriteAllText(Path.Combine(parent, "readme.md"), "hello");

        var job = await QueueRunner.RunAsync(_tempRoot, [parent], child, move: false);

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Empty(job.CreatedPaths);
        Assert.Contains("into itself", Assert.Single(job.Errors), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Transfer_ConflictKeepBothAndOverwriteAndSkip_BehaveSafely()
    {
        string srcDir = Path.Combine(_tempRoot, "Src");
        string dstDir = Path.Combine(_tempRoot, "Dst");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        string srcFile = Path.Combine(srcDir, "data.json");
        string dstFile = Path.Combine(dstDir, "data.json");
        File.WriteAllText(srcFile, "NEW_CONTENT");
        File.WriteAllText(dstFile, "ORIGINAL_CONTENT");

        // 1. Skip preserves original destination
        var skip = await QueueRunner.RunAsync(_tempRoot, [srcFile], dstDir, move: false,
            _ => new ConflictDecision(ConflictResolution.Skip, false));

        Assert.Empty(skip.CreatedPaths);
        Assert.Contains("(skipped)", skip.ItemsToolTip);
        Assert.Equal("ORIGINAL_CONTENT", File.ReadAllText(dstFile));

        // 2. KeepBoth creates data (2).json while preserving original
        var keepBoth = await QueueRunner.RunAsync(_tempRoot, [srcFile], dstDir, move: false,
            _ => new ConflictDecision(ConflictResolution.KeepBoth, false));

        Assert.Equal([Path.Combine(dstDir, "data (2).json")], keepBoth.CreatedPaths);
        Assert.Equal("ORIGINAL_CONTENT", File.ReadAllText(dstFile));
        Assert.Equal("NEW_CONTENT", File.ReadAllText(Path.Combine(dstDir, "data (2).json")));

        // 3. Overwrite safely replaces destination
        var overwrite = await QueueRunner.RunAsync(_tempRoot, [srcFile], dstDir, move: false,
            _ => new ConflictDecision(ConflictResolution.Overwrite, false));

        Assert.Equal([dstFile], overwrite.CreatedPaths);
        Assert.Equal("NEW_CONTENT", File.ReadAllText(dstFile));
    }

    [Fact]
    public async Task Transfer_CancelledBeforeStart_LeavesNothingBehind()
    {
        string srcDir = Path.Combine(_tempRoot, "CancelSrc");
        string dstDir = Path.Combine(_tempRoot, "CancelDst");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        string srcFile = Path.Combine(srcDir, "payload.bin");
        File.WriteAllBytes(srcFile, new byte[256 * 1024]);

        // The first job waits at its conflict prompt, so the second is still waiting in the queue when it is cancelled.
        string blocker = Path.Combine(srcDir, "blocker.txt");
        File.WriteAllText(blocker, "new");
        File.WriteAllText(Path.Combine(dstDir, "blocker.txt"), "old");
        var prompt = new TaskCompletionSource<ConflictDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var queue = new FileOperationQueue(new StructuredLogger(new AppPathsService(Path.Combine(_tempRoot, "_app"))))
        {
            ConflictResolver = _ => { asked.TrySetResult(); return prompt.Task; }
        };
        var first = queue.EnqueueTransfer([blocker], dstDir, isMove: false);
        var second = queue.EnqueueTransfer([srcFile], dstDir, isMove: false);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        second.Cancel();
        prompt.SetResult(new ConflictDecision(ConflictResolution.Skip, false));
        await second.Finished.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(JobStatus.Completed, first.Status);
        Assert.Equal(JobStatus.Cancelled, second.Status);
        Assert.Equal("Cancelled before start", second.SummaryText);
        Assert.Equal(["blocker.txt"], Directory.GetFiles(dstDir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task DeleteItems_PermanentDelete_HandlesReadOnlyFiles()
    {
        string roFile = Path.Combine(_tempRoot, "readonly.txt");
        File.WriteAllText(roFile, "protected");
        File.SetAttributes(roFile, FileAttributes.ReadOnly);

        var result = await _service.DeleteItemsAsync([roFile], permanent: true);

        Assert.True(result.IsFullSuccess);
        Assert.Equal(1, result.SucceededCount);
        Assert.Equal([roFile], result.RemovedPaths);
        Assert.False(File.Exists(roFile));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                foreach (string f in Directory.EnumerateFiles(_tempRoot, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch { }
    }
}
