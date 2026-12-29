using System.Windows;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.App.Views;
using Conduit.App.Views.Sessions;

namespace Conduit.App;

public partial class App : Application
{
    private readonly bool _startup;

    public App() : this(true) { }

    /// <summary>startup: false is for tests; resources load but OnStartup does nothing.</summary>
    public App(bool startup) => _startup = startup;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!_startup) return;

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

        var autoLock = new AutoLockService(settings, vm.AutoLockAsync, vm.ReportAutoLockFailed);
        autoLock.Start();
        Exit += (_, _) => autoLock.Dispose();
    }
}
