namespace Conduit.Server.Access;

/// <summary>Group membership cannot be checked. Access is refused, never guessed.</summary>
internal sealed class GroupsUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

internal interface IGroupSource
{
    /// <summary>The groups out of <paramref name="candidates"/> that the user is in, directly or through other groups.</summary>
    /// <exception cref="GroupsUnavailableException"/>
    Task<IReadOnlySet<Guid>> GetMemberGroupsAsync(Guid userId, IReadOnlySet<Guid> candidates, CancellationToken ct);
}
