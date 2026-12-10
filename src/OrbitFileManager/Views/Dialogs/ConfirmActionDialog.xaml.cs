using OrbitFileManager.Services;
using OrbitFileManager.Utilities;
using System.Windows;

namespace OrbitFileManager.Views.Dialogs;

public partial class ConfirmActionDialog : Window
{
    public ConfirmActionDialog(
        string title,
        string message,
        string confirmLabel,
        bool isDanger,
        bool useDarkTitleBar,
        bool hideCancel = false,
        string? cancelLabel = null)
    {
        InitializeComponent();
        PreviewKeyDown += KeyRouting.IgnoreHeldEnter; // Enter held on the Delete button does not confirm here
        Title = title;
        HeaderTitleText.Text = title;
        MessageBodyText.Text = message;
        ConfirmBtn.Content = confirmLabel;

        if (isDanger)
            ConfirmBtn.Style = (Style)FindResource("DangerButtonStyle");

        if (hideCancel)
            CancelBtn.Visibility = Visibility.Collapsed;
        else if (cancelLabel is not null)
            CancelBtn.Content = cancelLabel;

        SourceInitialized += (_, _) => ThemeService.ApplyWindowTitleBarTheme(this, useDarkTitleBar);
    }

    private void ConfirmBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
