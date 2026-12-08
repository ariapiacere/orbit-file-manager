using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.Settings;
using System.IO;

namespace OrbitFileManager.Tests;

/// <summary>Runs one copy or move through the queue (Orbit's only transfer engine) and waits for it.</summary>
internal static class QueueRunner
{
    public static async Task<FileOperationJob> RunAsync(
        string appRoot,
        IReadOnlyList<string> sources,
        string destination,
        bool move,
        Func<FileConflictContext, ConflictDecision>? resolve = null,
        Action<FileOperationJob>? whileRunning = null,
        int timeoutSeconds = 30)
    {
        var logger = new StructuredLogger(new AppPathsService(Path.Combine(appRoot, "_app")));
        using var queue = new FileOperationQueue(logger)
        {
            ConflictResolver = c => Task.FromResult(resolve?.Invoke(c) ?? new ConflictDecision(ConflictResolution.Skip, true))
        };
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.OnJobFinishedRefresh = _ => { finished.TrySetResult(); return Task.CompletedTask; };
        var job = queue.EnqueueTransfer(sources, destination, move);
        whileRunning?.Invoke(job);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
        return job;
    }
}
