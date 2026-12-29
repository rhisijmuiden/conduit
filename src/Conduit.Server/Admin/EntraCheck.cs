using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Conduit.Server.Access;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Conduit.Server.Admin;

/// <summary>Something in the entered settings does not work. <paramref name="code"/> is translated by the page.</summary>
internal sealed class EntraCheckException(string code, string? detail = null) : Exception(detail ?? code)
{
    public string Code { get; } = code;
    public string? Detail { get; } = detail;
}

/// <param name="Description">Helps to tell groups with the same name apart; names are not unique in Entra ID.</param>
internal sealed record EntraGroup(Guid Id, string Name, string? Description);

/// <summary>Tries settings on Microsoft before they are saved.</summary>
internal sealed partial class EntraCheck(HttpClient http, Func<ServerConfig, IGraphTokenSource> tokens)
{
    /// <summary>Application permissions the server needs, see <c>docs/SERVER.md</c>.</summary>
    private static readonly string[] Permissions = ["GroupMember.Read.All", "User.ReadBasic.All"];

    private sealed record Discovery(string? Issuer);
    private const string GroupFields = "$select=id,displayName,description,securityEnabled,groupTypes";

    private sealed record GraphGroup(Guid Id, string? DisplayName, string? Description, bool? SecurityEnabled, List<string>? GroupTypes)
    {
        /// <summary>
        /// Every user can make a Microsoft 365 group by default, with any name, and let others join. Such a group must not
        /// become the administrators.
        /// </summary>
        public bool IsSecurityGroup => SecurityEnabled == true && GroupTypes?.Contains("Unified", StringComparer.OrdinalIgnoreCase) != true;

        public EntraGroup ToGroup() => new(Id, DisplayName ?? "", Description);
    }
    private sealed record GraphGroups(List<GraphGroup>? Value);

    /// <summary>A tenant id, or the id behind a domain name such as contoso.onmicrosoft.com.</summary>
    public async Task<Guid> FindTenantAsync(string text, CancellationToken ct)
    {
        text = text.Trim();
        if (Guid.TryParse(text, out var id) && id != Guid.Empty) return id;
        if (text.Length > 253 || !DomainName().IsMatch(text)) throw new EntraCheckException("tenant_invalid");
        try
        {
            using var response = await http.GetAsync($"https://login.microsoftonline.com/{text}/v2.0/.well-known/openid-configuration", ct);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound) throw new EntraCheckException("tenant_unknown");
            response.EnsureSuccessStatusCode();
            var issuer = (await response.Content.ReadFromJsonAsync<Discovery>(ct))?.Issuer;
            return Uri.TryCreate(issuer, UriKind.Absolute, out var uri) && uri.Segments is [_, var tenant, ..]
                && Guid.TryParse(tenant.TrimEnd('/'), out id)
                ? id
                : throw new EntraCheckException("tenant_unknown");
        }
        catch (Exception ex) when (IsNetwork(ex, ct))
        {
            throw new EntraCheckException("microsoft_unreachable");
        }
    }

    /// <summary>Security groups whose name starts with the text, or the one with that id.</summary>
    public async Task<IReadOnlyList<EntraGroup>> FindGroupsAsync(ServerConfig config, string text, CancellationToken ct)
    {
        var token = await SignInAsync(config, ct);
        if (Guid.TryParse(text, out var id))
            return await GroupAsync(token, id, ct) is { IsSecurityGroup: true } one ? [one.ToGroup()] : [];
        var filter = Uri.EscapeDataString($"securityEnabled eq true and startswith(displayName,'{text.Replace("'", "''")}')");
        var found = await GetAsync<GraphGroups>(token, $"groups?$filter={filter}&{GroupFields}&$top=50", ct);
        return [.. (found?.Value ?? []).Where(g => g.IsSecurityGroup).Select(g => g.ToGroup()).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Signs in as the server and looks up the administrator group. Returns that group, or null when none is set.</summary>
    public async Task<EntraGroup?> TestAsync(ServerConfig config, CancellationToken ct)
    {
        var token = await SignInAsync(config, ct);
        if (config.AdminGroupId is not { } id) return null;
        var group = await GroupAsync(token, id, ct) ?? throw new EntraCheckException("group_unknown");
        return group.IsSecurityGroup ? group.ToGroup() : throw new EntraCheckException("group_not_security");
    }

    private Task<GraphGroup?> GroupAsync(string token, Guid id, CancellationToken ct) =>
        GetAsync<GraphGroup>(token, $"groups/{id}?{GroupFields}", ct);

    private async Task<string> SignInAsync(ServerConfig config, CancellationToken ct)
    {
        string token;
        try
        {
            token = await tokens(config).GetTokenAsync(ct);
        }
        catch (GroupsUnavailableException ex)
        {
            throw new EntraCheckException("sign_in_failed", ex.Message);
        }
        // Only to give a clear message; Graph itself decides.
        var granted = new JsonWebToken(token).Claims.Where(c => c.Type == "roles").Select(c => c.Value).ToHashSet();
        var missing = Permissions.Where(p => !granted.Contains(p)).ToList();
        return missing.Count == 0 ? token : throw new EntraCheckException("permission_missing", string.Join(", ", missing));
    }

    /// <returns>Null when it does not exist.</returns>
    private async Task<T?> GetAsync<T>(string token, string path, CancellationToken ct) where T : class
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://graph.microsoft.com/v1.0/" + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (!response.IsSuccessStatusCode) throw new EntraCheckException("graph_refused", $"{(int)response.StatusCode}");
            return await response.Content.ReadFromJsonAsync<T>(ct);
        }
        catch (Exception ex) when (IsNetwork(ex, ct))
        {
            throw new EntraCheckException("microsoft_unreachable");
        }
    }

    private static bool IsNetwork(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    [GeneratedRegex(@"\A[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DomainName();
}
