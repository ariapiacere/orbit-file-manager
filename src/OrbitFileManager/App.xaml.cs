using Microsoft.Extensions.DependencyInjection;
using OrbitFileManager.Services;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Preview;
using OrbitFileManager.Services.Productivity;
using OrbitFileManager.Services.Search;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Services.Thumbnails;
using OrbitFileManager.Services.Updates;
using OrbitFileManager.ViewModels;
using System.Windows;

namespace OrbitFileManager;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;
    private bool _showingErrorDialog;

    /// <summary>
    /// The text of the unexpected-error box. Some exceptions carry an empty message, which used to leave the box
    /// saying only "An unexpected error occurred:"; the type name and the log folder are always there now.
    /// </summary>
    public static string UnexpectedErrorText(Exception exception, string logsFolder)
    {
        Exception shown = exception;
        while (shown is System.Reflection.TargetInvocationException or AggregateException && shown.InnerException is not null)
            shown = shown.InnerException;

        string message = string.IsNullOrWhiteSpace(shown.Message) ? "(no further details)" : shown.Message.Trim();
        return "Orbit ran into an unexpected error. It is still running.\n\n" +
               $"{shown.GetType().Name}: {message}\n\n" +
               $"The full details are in the log folder:\n{logsFolder}";
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();

        var logger = _serviceProvider.GetRequiredService<StructuredLogger>();
        if (_serviceProvider.GetRequiredService<AppPathsService>().Migration is { ChangedAnything: true } migration)
        {
            logger.Info("Storage", "Brought the data of an older portable copy into this data folder.",
                new { from = migration.SourceDirectory, copied = migration.CopiedFiles, favoritesAdded = migration.FavoritesAdded });
        }

        string logsFolder = _serviceProvider.GetRequiredService<AppPathsService>().LogsDirectory;
        DispatcherUnhandledException += (_, args) =>
        {
            logger.Error("App", "Unhandled UI exception.", args.Exception);
            args.Handled = true;

            // The message box pumps messages, so an error that repeats (in a layout or timer pass) would open one
            // box on top of another. While one is up, further errors only go to the log.
            if (_showingErrorDialog)
                return;

            _showingErrorDialog = true;
            try
            {
                MessageBox.Show(
                    UnexpectedErrorText(args.Exception, logsFolder),
                    "Orbit File Manager",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _showingErrorDialog = false;
            }
        };

        // Errors outside the UI thread show no dialog, but they must not vanish without a trace either.
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            logger.Error("App", "Unobserved background task exception.", args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                logger.Error("App", "Unhandled exception; the app is closing.", ex);
        };

        var settingsService = _serviceProvider.GetRequiredService<SettingsService>();
        settingsService.Load();

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;
        mainWindow.Show();

        // After an update from the old folder install, remove the files it left behind (background, best effort).
        _ = _serviceProvider.GetRequiredService<InstallLayoutService>().CleanUpAsync();
    }

    /// <summary>
    /// Windows is signing out, restarting or shutting down. WPF skips Window.Closing then, so save the tabs here; the
    /// autosave already keeps them current, this catches the last second.
    /// </summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        try
        {
            (MainWindow as MainWindow)?.SaveWindowAndSession();
        }
        catch (Exception ex)
        {
            _serviceProvider?.GetService<StructuredLogger>()?.Error("App", "Could not save the session while Windows was ending it.", ex);
        }

        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(_ => new AppPathsService());
        services.AddSingleton<StructuredLogger>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<ShortcutService>();
        services.AddSingleton<FavoritesService>();
        services.AddSingleton<SessionService>();
        services.AddSingleton<MetadataStoreService>();
        services.AddSingleton<ShellIntegrationService>();
        services.AddSingleton<FileBrowserService>();
        services.AddSingleton<FileOperationService>();
        services.AddSingleton<FileOperationQueue>();
        services.AddSingleton<BatchRenameService>();
        services.AddSingleton<FileSearchService>();
        services.AddSingleton<ThumbnailService>();
        services.AddSingleton<PreviewService>();
        services.AddSingleton<ChecksumService>();
        services.AddSingleton<DuplicateFinderService>();
        services.AddSingleton<FolderSizeAnalyzerService>();
        services.AddSingleton<UpdateService>();
        services.AddSingleton<InstallLayoutService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IUserDialogService, WpfUserDialogService>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
    }
}
