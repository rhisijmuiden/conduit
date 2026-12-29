using System.Net.Http.Headers;
using System.Text.Json;

namespace Conduit.Server.Access;

/// <summary>Asks Microsoft Graph, which also looks through nested groups.</summary>
internal sealed class GraphGroupSource(HttpClient http, IGraphTokenSource tokens) : IGroupSource
{
    private const int MaxGroupsPerRequest = 20;   // limit of checkMemberGroups

    private sealed record Request(IEnumerable<Guid> GroupIds);
    private sealed record Response(List<Guid>? Value);

    public async Task<IReadOnlySet<Guid>> GetMemberGroupsAsync(Guid userId, IReadOnlySet<Guid> candidates, CancellationToken ct)
    {
        var result = new HashSet<Guid>();
        try
        {
            var token = await tokens.GetTokenAsync(ct);
            foreach (var part in candidates.Chunk(MaxGroupsPerRequest))
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"users/{userId}/checkMemberGroups")
                {
                    Content = JsonContent.Create(new Request(part)),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await http.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                    throw new GroupsUnavailableException($"Microsoft Graph answered {(int)response.StatusCode}.");
                var answer = await response.Content.ReadFromJsonAsync<Response>(ct);
                result.UnionWith(answer?.Value ?? throw new GroupsUnavailableException("Microsoft Graph gave no group list."));
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new GroupsUnavailableException("Microsoft Graph cannot be reached.", ex);
        }
        result.IntersectWith(candidates);
        return result;
    }
}
