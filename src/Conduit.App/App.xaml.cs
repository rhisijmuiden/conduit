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

        var updates = new VelopackUpdateService(settings.Current.Channel, () => UpdateToken.Read(settings.Current));

        // SSH host keys live in the open document; the store looks it up when a session connects.
        MainViewModel? vm = null;
        var hostKeys = new DocumentHostKeyStore(() => vm?.CurrentDocument, () => vm?.MarkDirty());
        ISessionFactory sessions = new SessionFactory(hostKeys);

        vm = new MainViewModel(settings, new DialogService(), sessions, updates);
        var window = new MainWindow(vm);
        MainWindow = window;
        window.Show();
    }
}
