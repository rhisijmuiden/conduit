using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Conduit.Server.Admin;

/// <summary>Who has the settings page open. In memory: a new process starts without sessions.</summary>
internal sealed class AdminSessions(TimeProvider clock)
{
    /// <summary>The browser only accepts this prefix over HTTPS, for this host and the whole site.</summary>
    public const string Cookie = "__Host-conduit-admin";
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _sessions = new();   // hash of the token -> end

    public string Start()
    {
        foreach (var (key, end) in _sessions)
            if (end <= clock.GetUtcNow()) _sessions.TryRemove(key, out _);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _sessions[Hash(token)] = clock.GetUtcNow() + Lifetime;
        return token;
    }

    public bool IsValid(string? token) =>
        !string.IsNullOrEmpty(token) && _sessions.TryGetValue(Hash(token), out var end) && end > clock.GetUtcNow();

    public void End(string? token)
    {
        if (!string.IsNullOrEmpty(token)) _sessions.TryRemove(Hash(token), out _);
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>Set when changed settings need a new start of the web server, inside the same process.</summary>
internal sealed class RestartSignal
{
    private volatile bool _requested;
    public void Request() => _requested = true;

    public bool Take()
    {
        var requested = _requested;
        _requested = false;
        return requested;
    }
}
