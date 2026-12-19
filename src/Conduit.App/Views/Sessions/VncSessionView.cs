using Conduit.App.Localization;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// VNC is not available yet: the planned library (RemoteViewing 1.1.0) only ships a .NET Framework 3.5 build
/// (NU1701 on net10.0-windows). The tab says so honestly instead of pretending to connect.
/// <para>NuGet check (DevPiet, Dec 2026): no maintained MIT/Apache VNC client for net6+ with a WPF/WinForms view.
/// MarcusW.VncClient (MIT, netcoreapp3.1) is a 2021 alpha with only an Avalonia renderer; VncSharpCore is GPL-2.0;
/// VncDotnet is EUPL-1.2 (2019). Options: MarcusW.VncClient + an own WPF render target, an own small RFB client,
/// or an external viewer embedded with RoyalApps.Community.ExternalApps.WinForms (MIT, net10.0-windows).</para>
/// TODO(ProjectPiet): choose one of the options above.
/// </summary>
public sealed class VncSessionView(SessionConnectRequest request) : SessionViewBase(request, "Icon.Monitor")
{
    protected override bool CanReconnect => false;

    protected override Task ConnectCoreAsync(SessionConnectRequest request, CancellationToken ct)
    {
        Fail(Loc.Get("Vnc_NotAvailable"));
        return Task.CompletedTask;
    }

    protected override void DisconnectCore()
    {
    }

    protected override void DisposeCore()
    {
    }

    protected override bool IsContentVisible(SessionState state) => false;
}
