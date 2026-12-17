using System.Windows;
#if WPFUI
using System.Windows.Markup;
#endif

namespace FGuard.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
#if WPFUI
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/FGuard.App;component/Theme.xaml", UriKind.Relative)
        });
#endif
        base.OnStartup(e);
    }
}
