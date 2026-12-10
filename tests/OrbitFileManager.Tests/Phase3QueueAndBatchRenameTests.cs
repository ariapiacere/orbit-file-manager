using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.Settings;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

public sealed class Phase3QueueAndBatchRenameTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly StructuredLogger _logger;

    public Phase3QueueAndBatchRenameTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"OrbitPhase3Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        var paths = new AppPathsService(Path.Combine(_tempRoot, "_app"));
        _logger = new StructuredLogger(paths);
    }

    [Fact]
    public async Task BatchRename_GeneratesSequentialNamesExecutesSafelyAndSupportsUndo()
    {
        string dir = Path.Combine(_tempRoot, "RenameBatch");
        Directory.CreateDirectory(dir);

        string f1 = Path.Combine(dir, "image.png");
        string f2 = Path.Combine(dir, "image_2.png");
        string f3 = Path.Combine(dir, "image_3.png");
        File.WriteAllText(f1, "one");
        File.WriteAllText(f2, "two");
        File.WriteAllText(f3, "three");

        var svc = new BatchRenameService(_logger);
        var opts = new BatchRenameOptions
        {
            BaseNameOverride = "Character",
            EnableNumbering = true,
            NumberStart = 1,
            NumberStep = 1,
            NumberDigits = 3,
            NumberSeparator = "_",
            PreserveExtension = true
        };

        var plan = svc.BuildPlan([f1, f2, f3], opts);
        Assert.True(plan.CanApply);
        Assert.Equal("Character_001.png", plan.Items[0].NewName);
        Assert.Equal("Character_002.png", plan.Items[1].NewName);
        Assert.Equal("Character_003.png", plan.Items[2].NewName);

        var (execOk, count, execErr) = await svc.ExecutePlanAsync(plan);
        Assert.True(execOk, execErr);
        Assert.Equal(3, count);
        Assert.True(File.Exists(Path.Combine(dir, "Character_001.png")));
        Assert.Equal("two", File.ReadAllText(Path.Combine(dir, "Character_002.png")));

        // Verify full Undo restores exact original filenames and contents
        Assert.True(svc.CanUndo);
        var (undoOk, restoredCount, undoErr) = await svc.UndoLastBatchAsync();
        Assert.True(undoOk, undoErr);
        Assert.Equal(3, restoredCount);
        Assert.True(File.Exists(f1));
        Assert.True(File.Exists(f2));
        Assert.True(File.Exists(f3));
        Assert.Equal("two", File.ReadAllText(f2));
    }

    [Fact]
    public async Task BatchRename_DetectsDuplicateTargetsAndSupportsCyclicSwap()
    {
        string dir = Path.Combine(_tempRoot, "SwapDir");
        Directory.CreateDirectory(dir);
        string a = Path.Combine(dir, "part_1.txt");
        string b = Path.Combine(dir, "part_2.txt");
        File.WriteAllText(a, "A");
        File.WriteAllText(b, "B");

        var svc = new BatchRenameService(_logger);

        // Colliding constant override without numbering must flag duplicate target error
        var badPlan = svc.BuildPlan([a, b], new BatchRenameOptions { BaseNameOverride = "SameName", EnableNumbering = false });
        Assert.False(badPlan.CanApply);
        Assert.Equal(2, badPlan.ErrorCount);

        // Cyclic swap: part_2 -> part_01 (or reverse order numbering: [b, a] -> part_1.txt, part_2.txt!)
        var swapPlan = svc.BuildPlan([b, a], new BatchRenameOptions
        {
            BaseNameOverride = "part",
            EnableNumbering = true,
            NumberStart = 1,
            NumberDigits = 1,
            NumberSeparator = "_"
        });

        Assert.True(swapPlan.CanApply);
        var (ok, _, err) = await svc.ExecutePlanAsync(swapPlan);
        Assert.True(ok, err);
        Assert.Equal("B", File.ReadAllText(a));
        Assert.Equal("A", File.ReadAllText(b));
    }

    /// <summary>Holds the first move whose file name is <paramref name="fileName"/> until <see cref="Release"/>.</summary>
    private sealed class MoveGate(string fileName) : IDisposable
    {
        private readonly ManualResetEventSlim _release = new(false);
        private int _held;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void BeforeMove(string source)
        {
            if (string.Equals(Path.GetFileName(source), fileName, StringComparison.OrdinalIgnoreCase) &&
                Interlocked.Exchange(ref _held, 1) == 0)
            {
                Entered.TrySetResult();
                _release.Wait(TimeSpan.FromSeconds(30));
            }
        }

        public void Release() => _release.Set();

        public void Dispose()
        {
            _release.Set();
            _release.Dispose();
        }
    }

    private static BatchRenamePlan PrefixPlan(BatchRenameService svc, string path, string prefix)
    {
        var plan = svc.BuildPlan([path], new BatchRenameOptions { Prefix = prefix });
        Assert.True(plan.CanApply);
        return plan;
    }

    [Fact]
    public async Task TwoUndosAtOnce_RunOneAfterTheOther()
    {
        string dir = Path.Combine(_tempRoot, "TwoUndos");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "a.txt"), "a");
        using var gate = new MoveGate("y_x_a.txt");
        var svc = new BatchRenameService(_logger, gate.BeforeMove);
        Assert.True((await svc.ExecutePlanAsync(PrefixPlan(svc, Path.Combine(dir, "a.txt"), "x_"))).Success);
        Assert.True((await svc.ExecutePlanAsync(PrefixPlan(svc, Path.Combine(dir, "x_a.txt"), "y_"))).Success);

        // The first undo (y_x_a -> x_a) is held before it renames anything; a second Ctrl+Z starts another undo.
        Task<BatchRenameResult> first = svc.UndoLastBatchAsync();
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task<BatchRenameResult> second = svc.UndoLastBatchAsync();
        await Task.WhenAny(second, Task.Delay(1000));
        Assert.False(second.IsCompleted, "the second undo waits for the first one (it would find x_a.txt missing)");

        gate.Release();
        var firstResult = await first;
        var secondResult = await second;
        Assert.True(firstResult.Success, firstResult.ErrorMessage);
        Assert.True(secondResult.Success, secondResult.ErrorMessage);
        Assert.Equal([(Path.Combine(dir, "y_x_a.txt"), Path.Combine(dir, "x_a.txt"))],
            firstResult.Renamed.Select(p => (p.PreviousFullPath, p.NewFullPath)).ToList());
        Assert.Equal([(Path.Combine(dir, "x_a.txt"), Path.Combine(dir, "a.txt"))],
            secondResult.Renamed.Select(p => (p.PreviousFullPath, p.NewFullPath)).ToList());
        Assert.Equal(["a.txt"], Directory.GetFiles(dir).Select(Path.GetFileName).ToList());
        Assert.False(svc.CanUndo);
    }

    [Fact]
    public async Task RenameStartedDuringAnUndo_WaitsAndReportsItsOwnPairs()
    {
        string dir = Path.Combine(_tempRoot, "RenameDuringUndo");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "a.txt"), "a");
        File.WriteAllText(Path.Combine(dir, "b.txt"), "b");
        using var gate = new MoveGate("x_a.txt");
        var svc = new BatchRenameService(_logger, gate.BeforeMove);
        Assert.True((await svc.ExecutePlanAsync(PrefixPlan(svc, Path.Combine(dir, "a.txt"), "x_"))).Success);
        var renameB = PrefixPlan(svc, Path.Combine(dir, "b.txt"), "y_");

        Task<BatchRenameResult> undo = svc.UndoLastBatchAsync();
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task<BatchRenameResult> rename = svc.ExecutePlanAsync(renameB);
        await Task.WhenAny(rename, Task.Delay(1000));
        Assert.False(rename.IsCompleted, "the rename waits for the undo that is running");

        gate.Release();
        var undone = await undo;
        var renamed = await rename;
        Assert.True(undone.Success, undone.ErrorMessage);
        Assert.True(renamed.Success, renamed.ErrorMessage);
        // Each caller gets its own pairs: tags and tabs never follow the other run's renames.
        Assert.Equal([(Path.Combine(dir, "x_a.txt"), Path.Combine(dir, "a.txt"))],
            undone.Renamed.Select(p => (p.PreviousFullPath, p.NewFullPath)).ToList());
        Assert.Equal([(Path.Combine(dir, "b.txt"), Path.Combine(dir, "y_b.txt"))],
            renamed.Renamed.Select(p => (p.PreviousFullPath, p.NewFullPath)).ToList());
        Assert.Same(renamed.Renamed, svc.PeekUndo());
        Assert.True(File.Exists(Path.Combine(dir, "a.txt")) && File.Exists(Path.Combine(dir, "y_b.txt")));
    }

    /// <summary>
    /// The contract the Batch Rename dialog relies on when it refuses to close while renaming: there is nothing to
    /// undo, and no result, until the rename is done. A dialog that closed earlier would leave the app without either.
    /// </summary>
    [Fact]
    public async Task Rename_IsOnTheUndoStackOnlyOnceItIsDone()
    {
        string dir = Path.Combine(_tempRoot, "UndoOnlyWhenDone");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "a.txt"), "a");
        File.WriteAllText(Path.Combine(dir, "b.txt"), "b");
        using var gate = new MoveGate("b.txt"); // a.txt already has its temporary name
        var svc = new BatchRenameService(_logger, gate.BeforeMove);
        var plan = svc.BuildPlan([Path.Combine(dir, "a.txt"), Path.Combine(dir, "b.txt")], new BatchRenameOptions { Prefix = "x_" });
        Assert.True(plan.CanApply);

        Task<BatchRenameResult> run = svc.ExecutePlanAsync(plan);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(File.Exists(Path.Combine(dir, "a.txt")), "the batch is under way");
        Assert.False(svc.CanUndo);
        Assert.Null(svc.PeekUndo());
        Assert.False(run.IsCompleted);

        gate.Release();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.Renamed.Count);
        Assert.True(svc.CanUndo);
        Assert.Same(result.Renamed, svc.PeekUndo());
        Assert.Equal(["x_a.txt", "x_b.txt"], Directory.GetFiles(dir).Select(Path.GetFileName).Order().ToList());
    }

    [Fact]
    public async Task FileOperationQueue_ExecutesBackgroundJobsAndResolvesConflicts()
    {
        string src = Path.Combine(_tempRoot, "QueueSrc");
        string dst = Path.Combine(_tempRoot, "QueueDst");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dst);

        string fileA = Path.Combine(src, "alpha.bin");
        byte[] payload = new byte[64 * 1024];
        Random.Shared.NextBytes(payload);
        File.WriteAllBytes(fileA, payload);

        // Pre-seed conflict in destination
        File.WriteAllText(Path.Combine(dst, "alpha.bin"), "old");

        using var queue = new FileOperationQueue(_logger)
        {
            ConflictResolver = _ => Task.FromResult(new ConflictDecision(ConflictResolution.KeepBoth, true))
        };

        var job = queue.EnqueueTransfer([fileA], dst, isMove: false);

        var sw = Stopwatch.StartNew();
        while (job.IsActive && sw.ElapsedMilliseconds < 5000)
            await Task.Delay(30);

        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal(payload.Length, job.CompletedBytes);
        Assert.True(File.Exists(Path.Combine(dst, "alpha (2).bin")));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch { }
    }
}
