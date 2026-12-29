using System.Net;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.Core.Model;
using Conduit.Core.Resolution;

namespace Conduit.App.ViewModels;

/// <summary>One host that gets the account. All texts come from the server, so they are cleaned for display.</summary>
public sealed record AccountDestinationRow(string Name, string Path, string? Address, string? Gateway);

/// <summary>Before a filled-in account is used for the first time: every address the server sends it to.</summary>
public sealed class AccountCheckViewModel
{
    private const int MaxGateways = 10;   // the rest is in the list

    public AccountCheckViewModel(Credential account, IReadOnlyList<AccountDestination> destinations)
    {
        var user = string.IsNullOrEmpty(account.Domain) ? account.Username : $"{account.Domain}\\{account.Username}";
        AccountText = string.IsNullOrEmpty(user) ? DisplayText.Clean(account.Name) : $"{DisplayText.Clean(account.Name)} ({DisplayText.Clean(user)})";
        SummaryText = Loc.Format("Account_CheckSummary", Loc.Plural("Count_Host", destinations.Count));
        var gateways = destinations.Where(d => d.ForGateway).GroupBy(GatewayOf, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Count()).Select(g => g.Key).ToList();
        // Apart from the list: one odd gateway would not stand out between hundreds of hosts.
        GatewaysText = gateways.Count == 0 ? null : Loc.Format("Account_CheckGateways", string.Join(", ", gateways.Take(MaxGateways))
            + (gateways.Count > MaxGateways ? $" (+{gateways.Count - MaxGateways})" : string.Empty));
        // An address in a network that few others are in comes first, so it does not drown in a long list.
        var networks = destinations.GroupBy(d => NetworkOf(d.Connection.Address)).ToDictionary(g => g.Key, g => g.Count());
        Rows = destinations.OrderBy(d => networks[NetworkOf(d.Connection.Address)]).Select(d => new AccountDestinationRow(
            DisplayText.Clean(d.Connection.Host.Name),
            string.Join(" / ", d.Path.Select(p => DisplayText.Clean(p))),
            d.ForHost ? DisplayText.Clean(HostAddress.Display(d.Connection.Address, d.Connection.Port), 500) : null,
            d.ForGateway ? Loc.Format("Account_CheckGateway", GatewayOf(d)) : null)).ToList();
    }

    public string AccountText { get; }

    public string SummaryText { get; }

    public string? GatewaysText { get; }

    public IReadOnlyList<AccountDestinationRow> Rows { get; }

    private static string GatewayOf(AccountDestination d) => DisplayText.Clean(HostAddress.Display(d.Connection.Gateway.Host, d.Connection.Gateway.Port), 500);

    /// <summary>Rough: hosts of one domain or network belong together.</summary>
    private static string NetworkOf(string? address)
    {
        var parts = (address ?? string.Empty).Trim().ToLowerInvariant().Split('.');
        return parts.Length == 1 ? string.Empty
            : IPAddress.TryParse(address, out _) ? string.Join('.', parts[..2])
            : string.Join('.', parts[^2..]);
    }
}
