// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Neolink.Web;

/// <summary>
/// The one-shot handoff from an OIDC callback to the browser client: after the
/// identity-provider round-trip, the server holds a short-lived code that the UI
/// exchanges for a normal session token. Only the CODE (never a token) briefly
/// travels in the page URL, and it can be spent exactly once — so a pasted link
/// signs nobody in twice. The code is additionally bound to a one-time CHALLENGE
/// that the caller sets as an HttpOnly cookie on the very response that hands out
/// the code: possession of the code alone (a logged address bar, a shared link)
/// cannot redeem it, because only the browser that received both halves has both.
/// The code names the VALIDATED (issuer, subject) identity — not a pre-issued
/// session token: account lookup/creation happens exactly once, at redeem time,
/// after the challenge proves the request comes from the browser that owns the
/// sign-in, so a sign-in that never completes leaves no account behind.
/// </summary>
public sealed class OidcHandoffStore
{
    private sealed record Entry(string Issuer, string Subject, string? PreferredName, bool AdminClaimed,
        string Challenge, long ExpiryUtcTicks);

    private readonly TimeSpan _ttl;
    private readonly ConcurrentDictionary<string, Entry> _codes = new();
    private static readonly object PruneGate = new();

    /// <summary>How long an unspent code stays valid (default 60 s: enough for the page
    /// to load and exchange it, short enough that a stale link is worthless).</summary>
    public OidcHandoffStore(TimeSpan? ttl = null) => _ttl = ttl ?? TimeSpan.FromSeconds(60);

    /// <summary>The validity window, so the cookie bound to a code lives exactly as long
    /// as the code itself.</summary>
    public TimeSpan Ttl => _ttl;

    /// <summary>Mints the code and the one-time challenge bound to it, remembering which
    /// validated identity (and claimed admin) it stands for. Both halves are 256 bits of
    /// CSPRNG output.</summary>
    public (string Code, string Challenge) Issue(string issuer, string subject, string? preferredName, bool adminClaimed)
    {
        PruneExpired();
        var code = Base64Url(RandomNumberGenerator.GetBytes(32));   // not guessable in 60 s
        var challenge = Base64Url(RandomNumberGenerator.GetBytes(32)); // a logged URL alone can't be redeemed
        _codes[code] = new Entry(issuer, subject, preferredName, adminClaimed,
            challenge, DateTimeOffset.UtcNow.Add(_ttl).UtcTicks);
        return (code, challenge);
    }

    /// <summary>Spends a code exactly once — and only together with its challenge. Returns
    /// the identity it stood for; null when unknown, already spent or expired. A code
    /// presented WITHOUT the right challenge is left standing and not consumed: a copy
    /// stolen from logs can neither redeem the sign-in nor burn it for the browser that
    /// owns the cookie.</summary>
    public (string Issuer, string Subject, string? PreferredName, bool AdminClaimed)? Redeem(string? code, string? challenge)
    {
        if (string.IsNullOrEmpty(code) || !_codes.TryGetValue(code, out var entry))
            return null;
        if (DateTimeOffset.UtcNow.UtcTicks > entry.ExpiryUtcTicks)
        {
            _codes.TryRemove(code, out _); // already spent its life: drop it either way
            return null;
        }
        var given = Encoding.UTF8.GetBytes(challenge ?? "");
        var expected = Encoding.UTF8.GetBytes(entry.Challenge);
        if (!CryptographicOperations.FixedTimeEquals(given, expected))
            return null; // wrong browser (or no cookie): refuse, but do not spend the code
        _codes.TryRemove(code, out _);
        return (entry.Issuer, entry.Subject, entry.PreferredName, entry.AdminClaimed);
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
