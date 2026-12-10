using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.Productivity;
using OrbitFileManager.Services.Search;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Services.Updates;

namespace OrbitFileManager.Services;

public interface IUserDialogService
{
    string? PromptTextInput(
        string title,
        string prompt,
        string initialValue,
        int selectPrefixLength = -1,
        bool validateAsFileName = true);

    bool ConfirmAction(
        string title,
        string message,
        string confirmButtonLabel,
        bool isDanger = false,
        string? cancelButtonLabel = null);

    Task<ConflictDecision> ResolveConflictAsync(FileConflictContext context);

    void ShowError(string title, string message);

    /// <summary>Shows an informational message with an OK button.</summary>
    void ShowMessage(string title, string message);

    bool ShowSettingsDialog(AppSettings currentSettings, ShortcutService? shortcutService, AppPathsService paths);

    /// <summary>Shows the batch rename dialog. Returns what was renamed (old path to new path), or null when it was closed without renaming.</summary>
    IReadOnlyList<RenamePair>? ShowBatchRenameDialog(BatchRenameService renameService, IReadOnlyList<RenameSource> sources);

    SearchRequest? ShowAdvancedSearchDialog(FileSearchService searchService, IReadOnlyList<string> defaultLocations, bool defaultHidden);

    void ShowChecksumDialog(ChecksumService checksumService, IReadOnlyList<string> filePaths);

    /// <summary>Shows the Duplicate Finder. Returns the files it deleted or moved to the Recycle Bin (empty when none).</summary>
    IReadOnlyList<string> ShowDuplicateFinderDialog(
        DuplicateFinderService duplicateService,
        FileOperationService fileOperationService,
        string initialFolder,
        bool defaultHidden);

    string? ShowFolderSizeDialog(FolderSizeAnalyzerService analyzerService, string initialFolder);

    /// <summary>Shows the update offer. Returns true when the update was downloaded and its installer started.</summary>
    bool ShowUpdateDialog(UpdateService updateService, UpdateInfo update);
}

public interface IThemeService
{
    AppThemeMode CurrentTheme { get; }
    AppAccent CurrentAccent { get; }

    /// <summary>Switches dark/light mode and keeps the current accent.</summary>
    void ApplyTheme(AppThemeMode mode);

    void ApplyTheme(AppThemeMode mode, AppAccent accent);
}
