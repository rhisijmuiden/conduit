using System.Windows;
using Conduit.Core.Model;
using Conduit.Core.Resolution;

namespace Conduit.App.Views.Sessions;

public enum SessionState { Idle, Connecting, Connected, Disconnected, Failed }

/// <summary>
/// Everything a session host needs to connect. Credentials are already resolved and, when the
/// resolver asked for it (MustPrompt), filled in by the user; for VNC they can still be empty. They are never persisted
/// by the host.
/// </summary>
public sealed record SessionConnectRequest(
    ResolvedConnection Connection,
    Credential? Credential,
    Credential? GatewayCredential)
{
    /// <summary>
    /// For hosts that ask for the credential themselves (VNC: only the server knows if it wants one): stores the answer
    /// in the empty vault slot the connection points at. Null when there is no such slot. Call on the UI thread.
    /// </summary>
    public Action<Credential>? SaveCredential { get; init; }
}

/// <summary>
/// A session host shown in a tab (RDP, SSH or VNC). Tabs can mix protocols because they only see this interface.
/// <para>Threading: members are called on the UI thread; raise <see cref="StateChanged"/> on the UI thread.</para>
/// <para>Lifetime: the shell keeps <see cref="View"/> in the visual tree while the tab is open (hidden when the
/// tab is inactive), so ActiveX / HwndHost based hosts are not re-created on tab switch. Dispose is called once
/// after the tab is closed.</para>
/// </summary>
public interface ISessionView : IDisposable
{
    string Title { get; }

    Protocol Protocol { get; }

    SessionState State { get; }

    /// <summary>Human readable reason for <see cref="SessionState.Failed"/> (already localized), else null.</summary>
    string? LastError { get; }

    /// <summary>The element placed in the tab's content area.</summary>
    FrameworkElement View { get; }

    event EventHandler? StateChanged;

    Task ConnectAsync(SessionConnectRequest request, CancellationToken ct = default);

    void Disconnect();
}

/// <summary>Optional: a session that can draw outside its tab, and must stop doing so when the shell locks.</summary>
public interface ILeavesFullScreen
{
    void LeaveFullScreen();
}

/// <summary>Creates the right host per protocol. The shell only talks to this seam.</summary>
public interface ISessionFactory
{
    ISessionView Create(SessionConnectRequest request);
}
