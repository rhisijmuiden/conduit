using System.Windows;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.App.Views;
using Conduit.App.Views.Sessions;

namespace Conduit.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settings = new AppSettingsService();
        Loc.Instance.SetLanguage(settings.Current.Language);
        ThemeService.Apply(settings.Current.Theme);

        // TODO(JuniorPiet): swap in the Velopack update service and the real session factory here.
        var updates = new FakeUpdateService(settings.Current.Channel);
        ISessionFactory sessions = new PlaceholderSessionFactory();

        var vm = new MainViewModel(settings, new DialogService(), sessions, updates);
        var window = new MainWindow(vm);
        MainWindow = window;
        window.Show();
    }
}
