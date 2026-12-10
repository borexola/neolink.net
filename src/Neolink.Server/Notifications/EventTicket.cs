// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Neolink.Notifications;

/// <summary>Signs the link to one event's saved animated preview, so a notification can open it without a session.
/// A ticket is "{expiry, unix seconds}.{base64url HMAC-SHA256 over the expiry and the event id}".</summary>
public sealed class EventTicket
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    private readonly byte[] _key;

    public EventTicket(byte[] key) => _key = key;

    public string Mint(string eventId, DateTime nowUtc)
    {
        long expiry = Unix(nowUtc + Lifetime);
        return $"{expiry.ToString(CultureInfo.InvariantCulture)}.{Sign(eventId, expiry)}";
    }

    /// <summary>Seconds the ticket still opens this event for; 0 when it is forged, expired or for another event.</summary>
    public int SecondsLeft(string eventId, string? ticket, DateTime nowUtc)
    {
        if (ticket is not { Length: > 0 and <= 100 }) return 0;
        int dot = ticket.IndexOf('.');
        if (dot <= 0 || !long.TryParse(ticket.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out var expiry))
            return 0;
        var expected = Encoding.ASCII.GetBytes(Sign(eventId, expiry));
        var given = Encoding.ASCII.GetBytes(ticket[(dot + 1)..]);
        if (!CryptographicOperations.FixedTimeEquals(expected, given)) return 0;
        return (int)Math.Clamp(expiry - Unix(nowUtc), 0, (long)Lifetime.TotalSeconds);
    }

    private string Sign(string eventId, long expiry) =>
        Base64Url.EncodeToString(HMACSHA256.HashData(_key,
            Encoding.UTF8.GetBytes($"{expiry.ToString(CultureInfo.InvariantCulture)}|{eventId}")));

    private static long Unix(DateTime utc) => (long)Math.Floor((utc - DateTime.UnixEpoch).TotalSeconds);
}
