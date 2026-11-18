using System.Collections.Concurrent;

namespace StudentGigPlatform.Services;

/// <summary>
/// Server-side protection against submitting the same form twice (double-click, impatient retry,
/// two tabs replaying the same POST).
///
/// HOW: the GET that renders the form creates a random one-time token (hidden field). The POST may
/// "spend" that token exactly once; a second POST carrying the same token is refused.
///
/// WHY is the JavaScript that disables the button not enough? Client-side code can be bypassed or
/// simply fail; anything that moves credits must also be enforced on the server.
///
/// LIMIT: tokens live in this process's memory, which is correct for a single web server (this
/// project). With several servers the tokens would have to move to a shared store, e.g. a UNIQUE
/// column in the database or a distributed cache.
/// </summary>
public interface ISubmissionGuard
{
    string NewToken();

    /// <summary>True the first time a (user, token) pair is seen; false for every repeat.</summary>
    bool TryBegin(string userId, string? token);

    /// <summary>Gives the token back after a FAILED attempt, so the user can correct the form and resubmit.</summary>
    void Release(string userId, string? token);
}

public class SubmissionGuard : ISubmissionGuard
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);

    // ConcurrentDictionary.TryAdd is atomic: when two requests race with the same token, exactly one wins.
    private readonly ConcurrentDictionary<string, DateTime> _used = new();

    public string NewToken() => Guid.NewGuid().ToString("N");

    public bool TryBegin(string userId, string? token)
    {
        if (!IsWellFormed(token)) return false;

        RemoveExpired();
        return _used.TryAdd(Key(userId, token!), DateTime.UtcNow);
    }

    public void Release(string userId, string? token)
    {
        if (IsWellFormed(token)) _used.TryRemove(Key(userId, token!), out _);
    }

    /// <summary>Only tokens shaped like the ones we issue are accepted, so the dictionary cannot be filled with junk keys of any size.</summary>
    public static bool IsWellFormed(string? token) => Guid.TryParseExact(token, "N", out _);

    private static string Key(string userId, string token) => $"{userId}:{token}";

    private void RemoveExpired()
    {
        var cutoff = DateTime.UtcNow - Lifetime;
        foreach (var entry in _used)
            if (entry.Value < cutoff) _used.TryRemove(entry.Key, out _);
    }
}
