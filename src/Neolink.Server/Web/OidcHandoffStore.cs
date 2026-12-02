// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Neolink.Web;

/// <summary>
/// The one-shot handoff from an OIDC callback to the browser client: after the
/// identity-provider round-trip, the server holds a short-lived, single-use code
/// that the UI exchanges for a normal session token. Only the CODE (never the
/// token) briefly travels in the page URL, and it can be spent exactly once —
/// so a leaked address bar or a pasted link signs nobody in twice.
/// </summary>
public sealed class OidcHandoffStore
{
    private sealed record Entry(string Token, string User, bool Admin, long ExpiryUtcTicks);

    private readonly TimeSpan _ttl;
    private readonly ConcurrentDictionary<string, Entry> _codes = new();
    private static readonly object PruneGate = new();

    /// <summary>How long an unspent code stays valid (default 60 s: enough for the page
    /// to load and exchange it, short enough that a stale link is worthless).</summary>
    public OidcHandoffStore(TimeSpan? ttl = null) => _ttl = ttl ?? TimeSpan.FromSeconds(60);

    /// <summary>Mints the code and the session token it will redeem for.</summary>
    public string Issue(UserRecord user, UserStore store)
    {
        PruneExpired();
        var code = Base64Url(RandomNumberGenerator.GetBytes(32)); // 256 bits: not guessable in 60 s
        _codes[code] = new Entry(store.IssueToken(user), user.Name, user.Admin,
            DateTimeOffset.UtcNow.Add(_ttl).UtcTicks);
        return code;
    }

    /// <summary>Spends a code exactly once. Null when unknown, already spent or expired.</summary>
    public (string Token, string User, bool Admin)? Redeem(string? code)
    {
        if (string.IsNullOrEmpty(code) || !_codes.TryRemove(code, out var entry))
            return null;
        if (DateTimeOffset.UtcNow.UtcTicks > entry.ExpiryUtcTicks)
            return null; // already spent its life: drop it either way
        return (entry.Token, entry.User, entry.Admin);
    }

    /// <summary>Drops expired codes so a long-lived process never hoards dead handoffs.</summary>
    private void PruneExpired()
    {
        var now = DateTimeOffset.UtcNow.UtcTicks;
        lock (PruneGate)   // pruning is global work; Issue/Redeem stay race-free on the dict itself
        {
            foreach (var (code, entry) in _codes)
                if (now > entry.ExpiryUtcTicks)
                    _codes.TryRemove(code, out _);
        }
    }

    private static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
