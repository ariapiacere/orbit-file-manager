using System.Windows;
using System.Windows.Threading;

namespace OrbitFileManager.Utilities;

/// <summary>
/// Hands work to the UI thread. View-model code that streams results from a worker thread takes one of these, so it
/// runs on WPF's dispatcher in the app and inline in tests.
/// </summary>
public interface IUiDispatcher
{
    /// <summary>Queues <paramref name="action"/> behind input and rendering and returns at once.</summary>
    void Post(Action action);

    /// <summary>Runs <paramref name="action"/> on the UI thread; the task completes once it has run.</summary>
    Task InvokeAsync(Action action);
}

/// <summary>
/// The app's dispatcher at Background priority: below input and rendering, so streamed updates never hold up typing
/// or scrolling. Work posted at one priority runs in the order it was posted.
/// </summary>
public sealed class WpfUiDispatcher(Dispatcher dispatcher) : IUiDispatcher
{
    public const DispatcherPriority Priority = DispatcherPriority.Background;

    public void Post(Action action) => dispatcher.BeginInvoke(action, Priority);

    public Task InvokeAsync(Action action) => dispatcher.InvokeAsync(action, Priority).Task;

    /// <summary>The running app's dispatcher, or <see cref="InlineUiDispatcher"/> when there is no app (tests).</summary>
    public static IUiDispatcher ForCurrentApp() =>
        Application.Current?.Dispatcher is { } d ? new WpfUiDispatcher(d) : new InlineUiDispatcher();
}

/// <summary>Runs work at once on the calling thread, one piece at a time: a stand-in UI thread for tests.</summary>
public sealed class InlineUiDispatcher : IUiDispatcher
{
    private readonly object _gate = new();

    public void Post(Action action)
    {
        lock (_gate)
            action();
    }

    public Task InvokeAsync(Action action)
    {
        Post(action);
        return Task.CompletedTask;
    }
}
