using System.Windows;
using System.Diagnostics;
#if WPFUI
using System.Windows.Markup;
#endif

namespace FGuard.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
#if WPFUI
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/FGuard.App;component/Theme.xaml", UriKind.Relative)
        });
#endif
        base.OnStartup(e);
        try
        {
            var splash = new SplashWindow();
            splash.Show();
            var update = await splash.InitializeAsync();
            var main = new MainWindow();
            MainWindow = main;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            main.Show();
            splash.Close();
            if (update.ReleasePage is not null && MessageBox.Show(main,
                update.Status + "\nAbrir a página da versão no GitHub?", "FGuard",
                MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            {
                try { Process.Start(new ProcessStartInfo(update.ReleasePage.AbsoluteUri) { UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show(main, ex.Message, "FGuard"); }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("Falha ao inicializar o FGuard: " + ex.Message, "FGuard");
            Shutdown(1);
        }
    }
}
