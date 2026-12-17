using System.Windows;
using FGuard.App.Services;

namespace FGuard.App;

public partial class SplashWindow : Window
{
    private readonly TaskCompletionSource animationDone = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SplashWindow()
    {
        InitializeComponent();
#if FGUARD_ICON
        Logo.Source = new System.Windows.Media.Imaging.BitmapImage(
            new Uri("pack://application:,,,/AppIcon.ico", UriKind.Absolute));
        Logo.Visibility = Visibility.Visible;
        Icon = Logo.Source;
#endif
    }

    public async Task<UpdateResult> InitializeAsync()
    {
        var update = new GitHubUpdateChecker().CheckAsync(CancellationToken.None);
        string video = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Startup.mp4");
        if (System.IO.File.Exists(video))
        {
            Animation.MediaEnded += (_, _) => animationDone.TrySetResult();
            Animation.MediaFailed += (_, _) =>
            {
                Animation.Visibility = Visibility.Collapsed;
                Fallback.Visibility = Visibility.Visible;
                animationDone.TrySetResult();
            };
            Animation.Source = new Uri(video, UriKind.Absolute);
            Animation.Visibility = Visibility.Visible;
            Fallback.Visibility = Visibility.Collapsed;
            Animation.Play();
            try { await animationDone.Task.WaitAsync(TimeSpan.FromMinutes(2)); }
            catch (TimeoutException) { Animation.Stop(); }
        }
        else
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        var result = await update;
        Status.Text = result.Status;
        return result;
    }

    protected override void OnClosed(EventArgs e)
    {
        Animation.Stop();
        base.OnClosed(e);
    }
}
