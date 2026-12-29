// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using B64 = System.Buffers.Text.Base64Url;

namespace Neolink.Notifications;

/// <summary>Standard Web Push: RFC 8291 message encryption (aes128gcm) and RFC 8292 VAPID.</summary>
public static class WebPush
{
    private const int RecordSize = 4096;

    /// <summary>Encrypts one message for a subscription's keys; the key pair and salt are fixed only in tests.</summary>
    public static byte[] Encrypt(byte[] plaintext, byte[] uaPublic, byte[] authSecret,
        ECParameters? senderKey = null, byte[]? salt = null)
    {
        if (plaintext.Length > RecordSize - 17) throw new ArgumentException("message too large");
        using var me = senderKey is { } k ? ECDiffieHellman.Create(k) : ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var peer = ECDiffieHellman.Create(PublicParameters(uaPublic));
        var shared = me.DeriveRawSecretAgreement(peer.PublicKey);
        var asPublic = PublicPoint(me.ExportParameters(false));
        salt ??= RandomNumberGenerator.GetBytes(16);
        var (cek, nonce) = Keys(shared, authSecret, uaPublic, asPublic, salt);

        var body = new byte[plaintext.Length + 1];
        plaintext.CopyTo(body, 0);
        body[^1] = 2; // last record delimiter, no padding
        var sealedBody = new byte[body.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(cek, 16)) gcm.Encrypt(nonce, body, sealedBody, tag);

        var output = new byte[16 + 4 + 1 + asPublic.Length + sealedBody.Length + 16];
        salt.CopyTo(output, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(16), RecordSize);
        output[20] = (byte)asPublic.Length;
        asPublic.CopyTo(output, 21);
        sealedBody.CopyTo(output, 21 + asPublic.Length);
        tag.CopyTo(output, output.Length - 16);
        return output;
    }

    /// <summary>What the receiving device does; the self-test reads its stub's messages with it.</summary>
    public static byte[] Decrypt(byte[] message, ECParameters uaPrivate, byte[] authSecret)
    {
        var salt = message[..16];
        int idLength = message[20];
        var asPublic = message[21..(21 + idLength)];
        var sealedBody = message[(21 + idLength)..^16];
        var tag = message[^16..];
        using var me = ECDiffieHellman.Create(uaPrivate);
        using var peer = ECDiffieHellman.Create(PublicParameters(asPublic));
        var shared = me.DeriveRawSecretAgreement(peer.PublicKey);
        var (cek, nonce) = Keys(shared, authSecret, PublicPoint(uaPrivate), asPublic, salt);
        var body = new byte[sealedBody.Length];
        using (var gcm = new AesGcm(cek, 16)) gcm.Decrypt(nonce, sealedBody, tag, body);
        int end = Array.LastIndexOf(body, (byte)2);
        if (end < 0 || body.AsSpan(end + 1).IndexOfAnyExcept((byte)0) >= 0) throw new CryptographicException("bad padding");
        return body[..end];
    }

    private static (byte[] Cek, byte[] Nonce) Keys(byte[] shared, byte[] auth, byte[] uaPublic, byte[] asPublic, byte[] salt)
    {
        var info = Encoding.ASCII.GetBytes("WebPush: info\0").Concat(uaPublic).Concat(asPublic).ToArray();
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, auth, info);
        var cek = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, salt, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 12, salt, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));
        return (cek, nonce);
    }

    /// <summary>An uncompressed P-256 point (65 bytes, 0x04 first) as key parameters; throws when it is not on the curve.</summary>
    public static ECParameters PublicParameters(byte[] point)
    {
        if (point.Length != 65 || point[0] != 4) throw new ArgumentException("not an uncompressed P-256 public key");
        var p = new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point[1..33], Y = point[33..] } };
        p.Validate();
        using var probe = ECDiffieHellman.Create(p); // refuses a point off the curve
        return p;
    }

    public static byte[] PublicPoint(ECParameters p) => new byte[] { 4 }.Concat(p.Q.X!).Concat(p.Q.Y!).ToArray();

    /// <summary>The RFC 8292 Authorization header value for one push service origin.</summary>
    public static string VapidHeader(ECDsa key, string audience, string subject, DateTimeOffset expires)
    {
        var head = B64.EncodeToString(Encoding.UTF8.GetBytes("""{"typ":"JWT","alg":"ES256"}"""));
        var claims = B64.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new
        {
            aud = audience,
            exp = expires.ToUnixTimeSeconds(),
            sub = subject,
        }));
        var signed = $"{head}.{claims}";
        var signature = key.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"vapid t={signed}.{B64.EncodeToString(signature)}, k={B64.EncodeToString(PublicPoint(key.ExportParameters(false)))}";
    }

    /// <summary>Base64url, padded or not; null when it is not.</summary>
    public static byte[]? FromBase64Url(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 4096) return null;
        try { return B64.DecodeFromChars(text.TrimEnd('=')); }
        catch (FormatException) { return null; }
    }

    /// <summary>"scheme://host[:port]" of an endpoint: the VAPID audience.</summary>
    public static string Origin(Uri endpoint) => endpoint.GetLeftPart(UriPartial.Authority);
}

/// <summary>Push addresses come from clients, so this decides which the server may connect to.</summary>
public sealed class PushNet
{
    /// <summary>Name lookup; replaced in the self-test.</summary>
    public Func<string, CancellationToken, Task<IPAddress[]>> Resolve { get; init; } =
        (host, ct) => IPAddress.TryParse(host, out var ip) ? Task.FromResult(new[] { ip }) : Dns.GetHostAddressesAsync(host, ct);

    /// <summary>Self-test only: addresses treated as public (its stub push service on loopback).</summary>
    internal Func<IPAddress, bool>? TestPublic { get; init; }

    /// <summary>Self-test only: accepts its stub's certificate.</summary>
    internal System.Net.Security.RemoteCertificateValidationCallback? TestCertificate { get; init; }

    /// <summary>The refusal for an endpoint address, or null when it is usable.</summary>
    public static string? CheckUrl(string? endpoint, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > 1024)
            return "endpoint must be an https address of at most 1024 characters";
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            return "endpoint must be an https address";
        if (u.UserInfo.Length > 0 || u.Host.Length == 0 || u.Fragment.Length > 0)
            return "endpoint must be a plain https address";
        uri = u;
        return null;
    }

    /// <summary>Why this address may not be pushed to, or null. Loopback, link-local and the like never; private networks only when allowed.</summary>
    public string? Refusal(IPAddress ip, bool allowPrivate)
    {
        if (TestPublic?.Invoke(ip) == true) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (Metadata.Contains(ip)) return "a cloud metadata address";
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // NAT64 (64:ff9b::/96) carries an IPv4 address: judge that one.
            if (b[0] == 0 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b[4..12].All(x => x == 0))
                return Refusal(new IPAddress(b[12..]), allowPrivate);
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6Any)) return "a loopback address";
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || b[0] == 0) return "a link-local or reserved address";
            if ((b[0] & 0xFE) == 0xFC) return allowPrivate ? null : "a private address";
            if (b[0] == 0x20 && b[1] == 0x02) return Refusal(new IPAddress(b[2..6]), allowPrivate); // 6to4
            return null;
        }
        if (b[0] == 127 || b[0] == 0) return "a loopback address";
        if ((b[0] == 169 && b[1] == 254) || b[0] >= 224) return "a link-local or reserved address";
        bool isPrivate = b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
                         || (b[0] == 100 && b[1] is >= 64 and <= 127) || (b[0] == 198 && b[1] is 18 or 19)
                         || (b[0] == 192 && b[1] == 0 && b[2] == 0);
        return isPrivate && !allowPrivate ? "a private address" : null;
    }

    /// <summary>A block list, never contacted: internal services of cloud hosts, refused even when private push
    /// servers are allowed, so nobody can use this server to reach them.</summary>
    private static readonly HashSet<IPAddress> Metadata = new[]
    {
        "100.100.100.200", // Alibaba Cloud metadata
        "168.63.129.16",   // Azure platform service
        "192.0.0.192",     // Oracle Cloud metadata
        "fd00:ec2::254",   // AWS metadata over IPv6
    }.Select(IPAddress.Parse).ToHashSet();

    /// <summary>The host's addresses, when every one of them may be pushed to; otherwise throws.</summary>
    public async Task<IPAddress[]> VettedAsync(string host, bool allowPrivate, CancellationToken ct)
    {
        IPAddress[] all;
        try { all = await Resolve(host.Trim('[', ']'), ct).ConfigureAwait(false); }
        catch (SocketException) { throw new PushRefusedException("the push server's name does not resolve"); }
        if (all.Length == 0) throw new PushRefusedException("the push server's name does not resolve");
        // Any bad answer refuses the lot: a mixed answer is how rebinding gets in.
        foreach (var ip in all)
            if (Refusal(ip, allowPrivate) is { } why)
                throw new PushRefusedException($"the push server is at {why}" +
                    (why == "a private address" ? " (an admin can allow private push servers)" : ""));
        return all;
    }

    /// <summary>A client that connects only to vetted addresses, follows no redirects and gives up quickly.</summary>
    public HttpClient CreateClient(Func<bool> allowPrivate)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            MaxResponseHeadersLength = 16,
            MaxResponseDrainSize = 4096,
            ConnectCallback = async (context, ct) =>
            {
                // Checked here, at connect time, so a name that changes after the check still lands nowhere it may not.
                var addresses = await VettedAsync(context.DnsEndPoint.Host, allowPrivate(), ct).ConfigureAwait(false);
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        if (TestCertificate != null) handler.SslOptions.RemoteCertificateValidationCallback = TestCertificate;
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
    }
}

public sealed class PushRefusedException(string message) : Exception(message);
