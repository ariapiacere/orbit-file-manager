using OrbitFileManager.Services;
using OrbitFileManager.Services.FileOperations;
using System.Windows;
using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OrbitFileManager.Views.Dialogs;

public partial class BatchRenameDialog : Window
{
    /// <summary>How long typing has to pause before the preview is rebuilt.</summary>
    private static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(150);

    private readonly BatchRenameService _renameService;
    private readonly IReadOnlyList<RenameSource> _sources;
    private readonly DispatcherTimer _previewTimer;
    private Task<FolderNames>? _folderNames;
    private CancellationTokenSource? _previewCts;
    private BatchRenamePlan? _currentPlan;
    private bool _applying;

    public int RenamedCount { get; private set; }

    public BatchRenameDialog(
        BatchRenameService renameService,
        IReadOnlyList<RenameSource> sources,
        bool useDarkTitleBar)
    {
        InitializeComponent();
        _renameService = renameService;
        _sources = sources;
        _previewTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = PreviewDelay };
        _previewTimer.Tick += (_, _) =>
        {
            _previewTimer.Stop();
            _ = RebuildPreviewAsync();
        };

        SourceInitialized += (_, _) => ThemeService.ApplyWindowTitleBarTheme(this, useDarkTitleBar);
        Loaded += (_, _) =>
        {
            _folderNames = ReadFolderNamesAsync();
            _ = RebuildPreviewAsync();
        };
        Closed += (_, _) =>
        {
            _previewTimer.Stop();
            _previewCts?.Cancel();
        };
    }

    private void RuleChanged(object sender, TextChangedEventArgs e) => SchedulePreview();

    private void RuleToggleChanged(object sender, RoutedEventArgs e) => SchedulePreview();

    private void CaseCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => SchedulePreview();

    /// <summary>Rebuilds the preview once the rules stop changing for a moment.</summary>
    private void SchedulePreview()
    {
        if (!IsLoaded)
            return;
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    /// <summary>Lists the folders of the batch once, off the UI thread.</summary>
    private Task<FolderNames> ReadFolderNamesAsync() =>
        Task.Run(() => FolderNames.Read(_sources.Select(s => Path.GetDirectoryName(s.FullPath) ?? string.Empty)));

    private BatchRenameOptions ReadOptions()
    {
        int.TryParse(NumStartBox.Text, out int start);
        if (!int.TryParse(NumStepBox.Text, out int step) || step == 0) step = 1;
        if (!int.TryParse(NumDigitsBox.Text, out int digits)) digits = 3;

        return new BatchRenameOptions
        {
            BaseNameOverride = BaseNameBox.Text,
            Prefix = PrefixBox.Text,
            Suffix = SuffixBox.Text,
            FindText = FindBox.Text,
            ReplaceText = ReplaceBox.Text,
            UseRegex = UseRegexCheck.IsChecked == true,
            CaseSensitiveFind = CaseSensitiveCheck.IsChecked == true,
            RemoveCharacters = RemoveCharsBox.Text,
            Capitalization = (BatchCaseMode)Math.Clamp(CaseCombo.SelectedIndex, 0, 4),
            EnableNumbering = NumberingCheck.IsChecked == true,
            NumberStart = start,
            NumberStep = step,
            NumberDigits = Math.Clamp(digits, 1, 10),
            NumberSeparator = NumSepBox.Text,
            PreserveExtension = PreserveExtCheck.IsChecked == true
        };
    }

    /// <summary>Builds the plan for the current rules in the background and shows it, unless newer rules came in.</summary>
    private async Task RebuildPreviewAsync()
    {
        if (_folderNames is null || _applying)
            return;

        _previewCts?.Cancel();
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        var options = ReadOptions();

        BatchRenamePlan plan;
        try
        {
            var names = await _folderNames;
            plan = await Task.Run(() => _renameService.BuildPlan(_sources, options, names, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cts.IsCancellationRequested || _applying)
            return;
        ShowPlan(plan);
    }

    private void ShowPlan(BatchRenamePlan plan)
    {
        _currentPlan = plan;
        PreviewListView.ItemsSource = plan.Items;

        if (!string.IsNullOrEmpty(plan.GlobalValidationError))
        {
            ErrorBannerText.Text = plan.GlobalValidationError;
            PlanSummaryText.Text = "Invalid pattern";
        }
        else if (plan.ErrorCount > 0)
        {
            ErrorBannerText.Text = $"{plan.ErrorCount} conflict(s) or invalid filename(s) detected.";
            PlanSummaryText.Text = $"{plan.ChangedCount} changed • {plan.ErrorCount} errors";
        }
        else
        {
            ErrorBannerText.Text = string.Empty;
            PlanSummaryText.Text = $"{plan.ChangedCount} of {_sources.Count} item(s) will be renamed";
        }

        ApplyBtn.IsEnabled = plan.CanApply;
    }

    private async void ApplyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_applying || _currentPlan is null || !_currentPlan.CanApply)
            return;

        // The shown plan may be a keystroke behind and the folders may have changed since the dialog opened:
        // read them again and plan the current rules before touching anything.
        _applying = true;
        _previewTimer.Stop();
        _previewCts?.Cancel();
        ApplyBtn.IsEnabled = false;
        try
        {
            var options = ReadOptions();
            _folderNames = ReadFolderNamesAsync();
            var names = await _folderNames;
            var plan = await Task.Run(() => _renameService.BuildPlan(_sources, options, names));
            if (!plan.CanApply)
            {
                ShowPlan(plan);
                return;
            }

            var (ok, count, err) = await _renameService.ExecutePlanAsync(plan);
            if (!ok)
            {
                ErrorBannerText.Text = err ?? "Batch rename failed.";
                ApplyBtn.IsEnabled = true;
                return;
            }

            RenamedCount = count;
            DialogResult = true;
        }
        finally
        {
            _applying = false;
        }
    }
}
