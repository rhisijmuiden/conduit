using Conduit.Core.Model;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// Returns placeholder hosts until the real ones exist.
/// </summary>
public sealed class PlaceholderSessionFactory : ISessionFactory
{
    public ISessionView Create(SessionConnectRequest request) => request.Connection.Host.Protocol switch
    {
        // TODO(JuniorPiet): real RDP host (RoyalApps.Community.Rdp.WinForms in a WindowsFormsHost, RD Gateway + gateway credentials).
        Protocol.Rdp => new PlaceholderSessionView(request),
        // TODO(JuniorPiet): real SSH host (SSH.NET + terminal control, brushes TerminalBrush / TerminalTextBrush, MonoFont).
        Protocol.Ssh => new PlaceholderSessionView(request),
        // TODO(JuniorPiet): real VNC host.
        Protocol.Vnc => new PlaceholderSessionView(request),
        _ => throw new NotSupportedException(request.Connection.Host.Protocol.ToString()),
    };
}
