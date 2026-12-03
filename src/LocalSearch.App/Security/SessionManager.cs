using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace LocalSearch.App.Security;

/// <summary>
/// One-time bootstrap tokens (handed to the app window / launcher) are exchanged for an HttpOnly,
/// SameSite=Strict session cookie. Sessions live in memory: restarting the app requires reopening it.
/// </summary>
public sealed class SessionManager
{
    public const string CookieName = "ls_session";
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _tokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sessions = new(StringComparer.Ordinal);

    public SessionManager(string? devToken)
    {
        DevToken = string.IsNullOrWhiteSpace(devToken) ? null : devToken;
    }

    /// <summary>Fixed reusable token for automated tests (only when LOCALSEARCH_DEV_TOKEN is set).</summary>
    public string? DevToken { get; }

    public string IssueBootstrapToken()
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        _tokens[token] = DateTimeOffset.UtcNow + TokenLifetime;
        foreach (var expired in _tokens.Where(p => p.Value < DateTimeOffset.UtcNow).Select(p => p.Key).ToList())
        {
            _tokens.TryRemove(expired, out _);
        }

        return token;
    }

    /// <summary>Consumes a bootstrap token and returns a new session id, or null.</summary>
    public string? Redeem(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128)
        {
            return null;
        }

        var ok = (DevToken is not null && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(token), System.Text.Encoding.UTF8.GetBytes(DevToken)))
            || (_tokens.TryRemove(token, out var expires) && expires > DateTimeOffset.UtcNow);
        if (!ok)
        {
            return null;
        }

        var session = Base64Url(RandomNumberGenerator.GetBytes(32));
        _sessions[session] = DateTimeOffset.UtcNow;
        return session;
    }

    public bool IsValid(string? session) => session is { Length: > 0 and < 128 } && _sessions.ContainsKey(session);

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
