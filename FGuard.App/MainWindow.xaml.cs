using System.Windows;
using System.Windows.Controls;

namespace FGuard.App;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly CancellationTokenSource refreshCancellation = new();

    public MainWindow()
    {
        InitializeComponent();
#if FGUARD_ICON
        Icon = new System.Windows.Media.Imaging.BitmapImage(
            new System.Uri("pack://application:,,,/AppIcon.ico", System.UriKind.Absolute));
#endif
        DataContext = new MainWindowViewModel();
        ApplyHighContrastColors();
        SystemParameters.StaticPropertyChanged += SystemParameters_StaticPropertyChanged;
        Loaded += MainWindow_Loaded;
        Closed += (_, _) =>
        {
            refreshCancellation.Cancel();
            SystemParameters.StaticPropertyChanged -= SystemParameters_StaticPropertyChanged;
        };
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var token = refreshCancellation.Token;
        try
        {
            await ((MainWindowViewModel)DataContext).RunRefreshLoopAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { refreshCancellation.Dispose(); }
    }

    private void SystemParameters_StaticPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            Dispatcher.Invoke(ApplyHighContrastColors);
    }

    private void ApplyHighContrastColors()
    {
        if (SystemParameters.HighContrast)
        {
            Resources["ApplicationBackgroundBrush"] = SystemColors.WindowBrush;
            Resources["TitleBarBackgroundBrush"] = SystemColors.WindowBrush;
            Resources["SurfaceBackgroundBrush"] = SystemColors.WindowBrush;
            Resources["RaisedSurfaceBrush"] = SystemColors.WindowBrush;
            Resources["AccentPrimaryBrush"] = SystemColors.HighlightBrush;
            Resources["AccentHoverBrush"] = SystemColors.HighlightBrush;
            Resources["TextPrimaryBrush"] = SystemColors.WindowTextBrush;
            Resources["TextSecondaryBrush"] = SystemColors.WindowTextBrush;
            Resources["TitleBarButtonHoverBrush"] = SystemColors.HighlightBrush;
            Resources["ProtectionUnavailableBrush"] = SystemColors.WindowTextBrush;
            Resources["ProtectionActiveBrush"] = SystemColors.HighlightBrush;
            Resources["AttentionBrush"] = SystemColors.WindowTextBrush;
            Resources["SeparatorBrush"] = SystemColors.WindowTextBrush;
            RootContent.Background = SystemColors.WindowBrush;
            MainTitleBar.Background = SystemColors.WindowBrush;
            MainTitleBar.Foreground = SystemColors.WindowTextBrush;
            MainTitleBar.ButtonsForeground = SystemColors.WindowTextBrush;
            MainTitleBar.ButtonsBackground = SystemColors.HighlightBrush;
            return;
        }

        foreach (string key in new[]
        {
            "ApplicationBackgroundBrush", "TitleBarBackgroundBrush", "SurfaceBackgroundBrush", "RaisedSurfaceBrush",
            "AccentPrimaryBrush", "AccentHoverBrush", "TextPrimaryBrush", "TextSecondaryBrush",
            "TitleBarButtonHoverBrush", "ProtectionUnavailableBrush", "ProtectionActiveBrush", "AttentionBrush", "SeparatorBrush"
        })
            Resources.Remove(key);

        RootContent.SetResourceReference(Panel.BackgroundProperty, "ApplicationBackgroundBrush");
        MainTitleBar.SetResourceReference(Control.BackgroundProperty, "TitleBarBackgroundBrush");
        MainTitleBar.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        MainTitleBar.SetResourceReference(Wpf.Ui.Controls.TitleBar.ButtonsForegroundProperty, "TextSecondaryBrush");
        MainTitleBar.SetResourceReference(Wpf.Ui.Controls.TitleBar.ButtonsBackgroundProperty, "TitleBarButtonHoverBrush");
    }
}
