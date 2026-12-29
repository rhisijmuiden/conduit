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
    public AccountCheckViewModel(Credential account, IReadOnlyList<AccountDestination> destinations)
    {
        var user = string.IsNullOrEmpty(account.Domain) ? account.Username : $"{account.Domain}\\{account.Username}";
        AccountText = string.IsNullOrEmpty(user) ? DisplayText.Clean(account.Name) : $"{DisplayText.Clean(account.Name)} ({DisplayText.Clean(user)})";
        SummaryText = Loc.Format("Account_CheckSummary", Loc.Plural("Count_Host", destinations.Count));
        var gateways = destinations.Where(d => d.ForGateway).Select(GatewayOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Apart from the list: one odd gateway would not stand out between hundreds of hosts.
        GatewaysText = gateways.Count == 0 ? null : Loc.Format("Account_CheckGateways", string.Join(", ", gateways));
        Rows = destinations.Select(d => new AccountDestinationRow(
            DisplayText.Clean(d.Connection.Host.Name),
            string.Join(" / ", d.Path.Select(p => DisplayText.Clean(p))),
            d.ForHost ? DisplayText.Clean($"{d.Connection.Address}:{d.Connection.Port}", 500) : null,
            d.ForGateway ? Loc.Format("Account_CheckGateway", GatewayOf(d)) : null)).ToList();
    }

    public string AccountText { get; }

    public string SummaryText { get; }

    public string? GatewaysText { get; }

    public IReadOnlyList<AccountDestinationRow> Rows { get; }

    private static string GatewayOf(AccountDestination d) => DisplayText.Clean($"{d.Connection.Gateway.Host}:{d.Connection.Gateway.Port}", 500);
}
