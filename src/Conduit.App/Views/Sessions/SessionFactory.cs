using Conduit.App.Services;
using Conduit.Core.Model;

namespace Conduit.App.Views.Sessions;

/// <summary>Creates the host per protocol: RDP (RoyalApps ActiveX), SSH (SSH.NET + xterm.js), VNC (Conduit.Core + noVNC).</summary>
public sealed class SessionFactory(IHostKeyStore hostKeys) : ISessionFactory
{
    public ISessionView Create(SessionConnectRequest request) => request.Connection.Host.Protocol switch
    {
        Protocol.Rdp => new RdpSessionView(request),
        Protocol.Ssh => new SshSessionView(request, hostKeys),
        Protocol.Vnc => new VncSessionView(request, hostKeys),
        _ => throw new NotSupportedException(request.Connection.Host.Protocol.ToString()),
    };
}
