using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using Conduit.App.Localization;
using Conduit.App.Services;

// The test classes share one UI thread, language and theme. A test that waits lets the UI thread run other work,
// so a test of another class could start halfway and switch the language.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace Conduit.App.Tests;

/// <summary>
/// One WPF <see cref="Application"/> per process (WPF allows only one), created like Program.Main does,
/// on a dedicated STA thread. Tests run their body on that thread through <see cref="Run"/>.
/// </summary>
internal static class WpfApp
{
    private static readonly Lazy<Dispatcher> Ui = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// One test at a time. A test that waits keeps the UI thread going, and a test of another class would run in the
    /// middle of it and change the theme or language.
    /// </summary>
    private static readonly Lock Turn = new();

    public static void Run(Action body) => Run(() => { body(); return 0; });

    public static T Run<T>(Func<T> body)
    {
        T result = default!;
        ExceptionDispatchInfo? error = null;
        if (Ui.Value.CheckAccess()) return body();   // already has the turn
        lock (Turn)
            Ui.Value.Invoke(() =>
            {
                try { result = body(); }
                catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
            });
        error?.Throw();
        return result;
    }

    /// <summary>Puts the app in a known theme and language (tests share the one Application).</summary>
    public static void Use(string theme, string language)
    {
        ThemeService.Apply(theme);
        Loc.Instance.SetLanguage(language);
    }

    private static Dispatcher Start()
    {
        // Not the folder of an installed Conduit on this computer. WebView2 puts this above the folder the app asks for.
        if (Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER") is null)
            Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(Path.GetTempPath(), "conduit-tests-webview2"));
        Dispatcher? dispatcher = null;
        ExceptionDispatchInfo? error = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                // pack://application:,,,/ must point at the app, not the test host (ThemeService uses relative URIs).
                // WPF locks ResourceAssembly itself, so point the entry assembly at the app while it initialises.
                var entry = System.Reflection.Assembly.GetEntryAssembly();
                System.Reflection.Assembly.SetEntryAssembly(typeof(App).Assembly);
                var app = new App(startup: false);   // no OnStartup: no Velopack, no user settings
                app.InitializeComponent();   // loads App.xaml + Themes/Dark.xaml, Icons.xaml, Controls.xaml
                System.Reflection.Assembly.SetEntryAssembly(entry);
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                dispatcher = Dispatcher.CurrentDispatcher;
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
            ready.Set();
            if (error is null) Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "WPF test UI thread",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        error?.Throw();
        return dispatcher!;
    }
}
