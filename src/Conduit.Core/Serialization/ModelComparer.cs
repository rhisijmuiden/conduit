using Conduit.Core.Model;

namespace Conduit.Core.Serialization;

/// <summary>
/// Structural equality of a node's own settings, as "would the JSON be the same" without serializing.
/// Folder children (Folders / Hosts) are not compared. Like the JSON (nulls omitted), a null value differs from an
/// empty / default one.
/// <para>Keep in sync with the model: <c>ModelComparerTests</c> changes every public property through reflection and
/// fails when a change is not seen.</para>
/// </summary>
internal static class ModelComparer
{
    public static bool SameOwnContent(HostEntry a, HostEntry b) =>
        a.Id == b.Id
        && a.Name == b.Name
        && a.Address == b.Address
        && a.Port == b.Port
        && a.Protocol == b.Protocol
        && Same(a.Credentials, b.Credentials)
        && Same(a.Gateway, b.Gateway)
        && Same(a.Rdp, b.Rdp)
        && Same(a.Ssh, b.Ssh)
        && Same(a.Vnc, b.Vnc)
        && a.Notes == b.Notes;

    public static bool SameOwnContent(Folder a, Folder b) =>
        a.Id == b.Id
        && a.Name == b.Name
        && Same(a.Credentials, b.Credentials)
        && Same(a.Gateway, b.Gateway)
        && a.Notes == b.Notes;

    /// <summary>Both null, or both set and equal.</summary>
    private static bool Both<T>(T? a, T? b, Func<T, T, bool> same) where T : class =>
        a is null ? b is null : b is not null && same(a, b);

    private static bool Same(CredentialRef? a, CredentialRef? b) => Both(a, b, static (a, b) =>
        a.Mode == b.Mode
        && a.VaultId == b.VaultId
        && Both(a.Inline, b.Inline, Same));

    private static bool Same(Credential a, Credential b) =>
        a.Id == b.Id
        && a.Name == b.Name
        && a.Kind == b.Kind
        && a.Username == b.Username
        && a.Domain == b.Domain
        && a.Password == b.Password
        && a.PrivateKeyPem == b.PrivateKeyPem
        && a.Passphrase == b.Passphrase;

    private static bool Same(GatewaySettings? a, GatewaySettings? b) => Both(a, b, static (a, b) =>
        a.Mode == b.Mode
        && a.Host == b.Host
        && a.Port == b.Port
        && Same(a.Credentials, b.Credentials)
        && a.UseConnectionCredentials == b.UseConnectionCredentials
        && a.BypassForLocal == b.BypassForLocal);

    private static bool Same(RdpOptions? a, RdpOptions? b) => Both(a, b, static (a, b) =>
        a.Width == b.Width
        && a.Height == b.Height
        && a.FullScreen == b.FullScreen
        && a.RedirectClipboard == b.RedirectClipboard
        && a.RedirectDrives == b.RedirectDrives
        && a.RedirectPrinters == b.RedirectPrinters
        && a.AdminSession == b.AdminSession);

    private static bool Same(SshOptions? a, SshOptions? b) => Both(a, b, static (a, b) =>
        a.TerminalFont == b.TerminalFont
        && a.FontSize == b.FontSize
        && a.AgentForwarding == b.AgentForwarding);

    private static bool Same(VncOptions? a, VncOptions? b) => Both(a, b, static (a, b) =>
        a.ViewOnly == b.ViewOnly
        && a.ScaleToFit == b.ScaleToFit
        && a.ShareClipboard == b.ShareClipboard);
}
