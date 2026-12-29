using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Conduit.App.Localization;
using Conduit.App.Remote;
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

        DispatcherUnhandledException += OnUnhandledException;

        var settings = new AppSettingsService();
        Loc.Instance.SetLanguage(settings.Current.Language);
        ThemeService.Apply(settings.Current.Theme);

        var updates = new VelopackUpdateService(settings.Current.Channel);

        // SSH host keys live in the open document; the store looks it up when a session connects.
        MainViewModel? vm = null;
        var hostKeys = new DocumentHostKeyStore(() => vm?.CurrentDocument, () => vm?.MarkDirty());
        ISessionFactory sessions = new SessionFactory(hostKeys);

        var signIn = new MsalSignIn(() => MainWindow is { } owner ? new WindowInteropHelper(owner).Handle : 0);
        var server = new ServerServices(new ServerClient(), signIn, LinkedFiles.DefaultFolder, TimeProvider.System, new ApprovedServers(settings));

        vm = new MainViewModel(settings, new DialogService(), sessions, updates, server);
        var window = new MainWindow(vm);
        MainWindow = window;
        window.Show();

        var autoLock = new AutoLockService(settings, vm.AutoLockAsync, vm.ReportAutoLockFailed);
        autoLock.Start();
        Exit += (_, _) => autoLock.Dispose();
    }

    private bool _reportingError;

    /// <summary>
    /// Last resort: keep running, so open sessions and unsaved changes survive a bug or a damaged file. Only the type
    /// of the error is shown; its text can hold host names. An error while reporting one ends the app.
    /// </summary>
    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (e.Exception is OutOfMemoryException || _reportingError || MainWindow is not { IsLoaded: true }) return;
        e.Handled = true;
        _reportingError = true;
        try
        {
            new DialogService().Alert(Loc.Get("Error_Title"), Loc.Format("Error_Message", e.Exception.GetType().Name));
        }
        finally
        {
            _reportingError = false;
        }
    }
}
