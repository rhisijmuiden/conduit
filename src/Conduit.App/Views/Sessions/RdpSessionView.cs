using System.Windows.Forms.Integration;
using Conduit.App.Localization;
using Conduit.Core.Model;
using RoyalApps.Community.Rdp.WinForms;
using RoyalApps.Community.Rdp.WinForms.Configuration;
using RoyalApps.Community.Rdp.WinForms.Configuration.Connection;
using RoyalApps.Community.Rdp.WinForms.Configuration.Display;
using RoyalApps.Community.Rdp.WinForms.Controls.Events;
using WinForms = System.Windows.Forms;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// RDP host: RoyalApps <see cref="RdpControl"/> (embedded mstsc ActiveX) in a <see cref="WindowsFormsHost"/>.
/// Credentials arrive resolved in the request; the control never prompts and nothing is persisted.
/// The control lives as long as the tab: hidden tabs keep their session.
/// </summary>
public sealed class RdpSessionView : SessionViewBase, ILeavesFullScreen
{
    private readonly RdpControl _rdp;
    private readonly WindowsFormsHost _host;

    public RdpSessionView(SessionConnectRequest request) : base(request, "Icon.Monitor")
    {
        _rdp = new RdpControl { Dock = WinForms.DockStyle.Fill };
        _rdp.OnConnected += OnConnected;
        _rdp.OnDisconnected += OnDisconnected;
        _host = new WindowsFormsHost { Child = _rdp };
        SessionContent = _host;
        Render();
    }

    protected override Task ConnectCoreAsync(SessionConnectRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _rdp.RdpConfiguration = BuildConfiguration(request);
        _rdp.Connect();
        return Task.CompletedTask;
    }

    protected override void DisconnectCore()
    {
        try
        {
            _rdp.Disconnect();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Not connected (any more); nothing to do.
        }
    }

    /// <summary>A full screen session is a window of its own, so it would stay on top of the lock screen.</summary>
    public void LeaveFullScreen()
    {
        try
        {
            if (_rdp.RdpClient is { FullScreen: true } client) client.FullScreen = false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Could not switch back: end the session rather than leave it readable while locked.
            DisconnectCore();
        }
    }

    protected override void DisposeCore()
    {
        _rdp.OnConnected -= OnConnected;
        _rdp.OnDisconnected -= OnDisconnected;
        DisconnectCore();
        _host.Child = null;
        _rdp.Dispose();
        _host.Dispose();
    }

    // The ActiveX control draws its own "connecting" screen, so it stays visible while connecting.
    protected override bool IsContentVisible(SessionState state) =>
        state is SessionState.Connecting or SessionState.Connected;

    /// <summary>Maps the resolved connection onto the control configuration. Internal for reuse in tests/tools.</summary>
    internal static RdpClientConfiguration BuildConfiguration(SessionConnectRequest request)
    {
        var conn = request.Connection;
        var opts = conn.Host.Rdp;
        var config = new RdpClientConfiguration
        {
            SessionMode = RdpSessionMode.Embedded,
            Server = conn.Address,
            Port = conn.Port,
        };

        // Credentials: resolved by the shell. Empty password = let the server / NLA fail instead of prompting here.
        // TODO(SecPiet): the password is copied into a SensitiveString and then into the ActiveX control (plain BSTR).
        if (request.Credential is { } cred)
        {
            config.Credentials.Username = cred.Username;
            config.Credentials.Domain = cred.Domain;
            if (!string.IsNullOrEmpty(cred.Password))
                config.Credentials.Password = new SensitiveString(cred.Password);
        }
        config.Credentials.NetworkLevelAuthentication = true;

        // Display.
        config.Display.FullScreen = opts.FullScreen;
        if (opts is { Width: > 0, Height: > 0 })
        {
            config.Display.DesktopWidth = opts.Width.Value;
            config.Display.DesktopHeight = opts.Height.Value;
            config.Display.ResizeBehavior = ResizeBehavior.SmartSizing;
        }
        else
        {
            // Follow the tab size; the control picks up its own size at connect.
            config.Display.ResizeBehavior = ResizeBehavior.SmartReconnect;
        }

        // Redirection.
        config.Redirection.RedirectClipboard = opts.RedirectClipboard;
        config.Redirection.RedirectDrives = opts.RedirectDrives;
        config.Redirection.RedirectPrinters = opts.RedirectPrinters;

        config.Security.ConnectToAdministerServer = opts.AdminSession;
        // Server authentication like mstsc: verify the server (Kerberos or a trusted certificate) and let the control
        // warn when that fails. The RoyalApps default is NoAuthenticationOfServer (enum value 0), which connects to
        // anyone silently, including a man in the middle that downgrades NLA and receives the logon password (SecPiet).
        config.Security.AuthenticationLevel = AuthenticationLevel.PromptIfAuthenticationFails;
        config.Connection.EnableAutoReconnect = true;

        // RD Gateway (the resolver only enables it for RDP).
        var gw = conn.Gateway;
        if (gw.Enabled && !string.IsNullOrWhiteSpace(gw.Host))
        {
            config.Gateway.GatewayUsageMethod = gw.BypassForLocal ? GatewayUsageMethod.BypassLocalAddresses : GatewayUsageMethod.Always;
            config.Gateway.GatewayProfileUsageMethod = GatewayProfileUsageMethod.Explicit;
            config.Gateway.GatewayHostname = gw.Port == 443 ? gw.Host : $"{gw.Host}:{gw.Port}";
            config.Gateway.GatewayCredsSource = GatewayCredentialSource.UsernameAndPassword;

            // UseConnectionCredentials: the resolver hands out the very same ResolvedCredential instance.
            var shared = ReferenceEquals(gw.Credentials, conn.Credentials);
            config.Gateway.GatewayCredSharing = shared;
            var gwCred = shared ? request.Credential : request.GatewayCredential;
            if (gwCred is not null)
            {
                config.Gateway.GatewayUsername = gwCred.Username;
                config.Gateway.GatewayDomain = gwCred.Domain;
                if (!string.IsNullOrEmpty(gwCred.Password))
                    config.Gateway.GatewayPassword = new SensitiveString(gwCred.Password);
            }
        }
        else
        {
            config.Gateway.GatewayUsageMethod = GatewayUsageMethod.Never;
        }

        return config;
    }

    private void OnConnected(object? sender, ConnectedEventArgs e) => SetState(SessionState.Connected);

    private void OnDisconnected(object? sender, DisconnectedEventArgs e)
    {
        if (IsDisposed) return;
        if (e.ShowError && !e.UserInitiated)
        {
            var reason = string.IsNullOrWhiteSpace(e.Description)
                ? Loc.Format("Rdp_DisconnectCode", e.DisconnectCode)
                : e.Description;
            Fail(Loc.Format("Session_ErrorReason", reason));
        }
        else
        {
            SetState(SessionState.Disconnected);
        }
    }
}
