using Microsoft.Extensions.Caching.Memory;

namespace Conduit.Server.Access;

/// <summary>Remembers answers for at most <see cref="Lifetime"/>, also while the source is down. Failures are not kept.</summary>
internal sealed class CachedGroupSource(
    Func<Guid, IReadOnlySet<Guid>, CancellationToken, Task<IReadOnlySet<Guid>>> source, TimeProvider time) : IGroupSource, IDisposable
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private const int MaxUsers = 10_000;

    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = MaxUsers });

    private sealed record Entry(IReadOnlySet<Guid> Asked, IReadOnlySet<Guid> Member, long AskedAt);

    public async Task<IReadOnlySet<Guid>> GetMemberGroupsAsync(Guid userId, IReadOnlySet<Guid> candidates, CancellationToken ct)
    {
        if (candidates.Count == 0)
            return candidates;
        // A new grant can bring a group that was not asked for yet.
        if (_cache.TryGetValue(userId, out Entry? entry) && time.GetElapsedTime(entry!.AskedAt) < Lifetime
            && candidates.IsSubsetOf(entry.Asked))
            return entry.Member;

        var askedAt = time.GetTimestamp();   // before the call, so a slow answer does not live longer
        var member = await source(userId, candidates, ct);
        _cache.Set(userId, new Entry(candidates, member, askedAt),
            new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = Lifetime });
        return member;
    }

    public void Dispose() => _cache.Dispose();
}
