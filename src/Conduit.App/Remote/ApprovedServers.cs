using Conduit.App.Services;

namespace Conduit.App.Remote;

/// <summary>
/// Addresses the user signed in to on this PC. Kept in the app settings and not in the connection file: a file made by
/// someone else could otherwise send a sign-in token to any address as soon as it is opened.
/// </summary>
public sealed class ApprovedServers(AppSettingsService settings)
{
    public bool Contains(Uri address) => settings.Current.ApprovedServers.Contains(address.AbsoluteUri, StringComparer.Ordinal);

    public void Add(Uri address)
    {
        if (Contains(address)) return;
        settings.Current.ApprovedServers.Add(address.AbsoluteUri);
        settings.Save();
    }
}
