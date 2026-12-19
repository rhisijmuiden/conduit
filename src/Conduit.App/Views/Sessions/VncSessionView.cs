using Conduit.App.Localization;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// VNC is not available yet: the planned library (RemoteViewing 1.1.0) only ships a .NET Framework 3.5 build
/// (NU1701 on net10.0-windows). The tab says so honestly instead of pretending to connect.
/// TODO(DevPiet): pick a maintained .NET VNC client (or a small RFB implementation) and host it here.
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
