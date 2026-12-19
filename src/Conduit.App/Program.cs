using Velopack;

namespace Conduit.App;

/// <summary>Explicit entry point so Velopack can handle its install/update hooks before WPF starts.</summary>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        // Must run first: during install/update/uninstall Velopack runs the app with hook arguments and exits here.
        VelopackApp.Build().Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
