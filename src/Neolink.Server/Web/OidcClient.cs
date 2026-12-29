// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Neolink.Web;

/// <summary>Identity-provider sign-in settings, persisted in users.json.</summary>
public sealed class SsoSettings
{
    public bool Enabled { get; set; }
    /// <summary>The provider's issuer address; its discovery document is fetched from below it.</summary>
    public string Authority { get; set; } = "";
    public string ClientId { get; set; } = "";
    /// <summary>Empty for a public client (PKCE only).</summary>
    public string ClientSecret { get; set; } = "";
    /// <summary>In users.json only: <see cref="ClientSecret"/> encrypted with the secret key.</summary>
    public string? ProtectedClientSecret { get; set; }
    public string DisplayName { get; set; } = "";
    /// <summary>This server's public https://host/oidc/callback, exactly as registered at the provider.</summary>
    public string RedirectUrl { get; set; } = "";
    /// <summary>Send a signed-out browser straight to the provider.</summary>
    public bool Auto { get; set; }
    /// <summary>The claim compared with an account's provider login; empty = preferred_username.</summary>
    public string UsernameClaim { get; set; } = "";
    /// <summary>"post" sends the secret in the form body; anything else uses HTTP Basic.</summary>
    public string ClientAuth { get; set; } = "";

    public SsoSettings Copy() => (SsoSettings)MemberwiseClone();
}

/// <summary>One-time codes that hand a provider sign-in to the mobile app (RFC 8252): single use, 60 s, bound to the app's S256 challenge.</summary>
public sealed class SsoAppCodes
{
    /// <summary>The only address an app round trip returns to: the app's private-use scheme, never http(s).</summary>
    public const string Redirect = "net.neolink.app:/sso";
    public static readonly TimeSpan Life = TimeSpan.FromSeconds(60);
    public const int MaxPending = 64;
    /// <summary>Per account, so one account cannot fill the store; its oldest goes first.</summary>
    public const int MaxPerAccount = 4;

    private sealed record Entry(string Challenge, string User, string Token, DateTime Expires);
    private readonly Dictionary<string, Entry> _codes = new(StringComparer.Ordinal);
    /// <summary>Test seam.</summary>
    internal Func<DateTime> Clock = () => DateTime.UtcNow;

    /// <summary>A base64url SHA-256, as the app sends it.</summary>
    public static bool IsChallenge(string? s) =>
        s is { Length: 43 } && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>App-mode state is "random.challenge"; the nonce and PKCE derived from it bind it to the cookie.</summary>
    public static string StateFor(string challenge) => OidcClient.NewSecret() + "." + challenge;

    public static string? ChallengeOf(string? state) =>
        state is { Length: 87 } && state[43] == '.' && IsChallenge(state[44..]) ? state[44..] : null;

    /// <summary>A new code for this sign-in, or null when too many wait.</summary>
    public string? Issue(string challenge, string user, string token)
    {
        lock (_codes)
        {
            var now = Clock();
            foreach (var spent in _codes.Where(kv => kv.Value.Expires <= now).Select(kv => kv.Key).ToList())
                _codes.Remove(spent);
            var own = _codes.Where(kv => kv.Value.User == user).OrderBy(kv => kv.Value.Expires).Select(kv => kv.Key).ToList();
            foreach (var oldest in own.Take(own.Count - MaxPerAccount + 1))
                _codes.Remove(oldest);
            if (_codes.Count >= MaxPending) return null;
            var code = OidcClient.NewSecret();
            _codes[code] = new Entry(challenge, user, token, now + Life);
            return code;
        }
    }

    /// <summary>Spends the code, right or wrong. Token only when live and the verifier matches; User names who a live code belonged to.</summary>
    public (string? User, string? Token) Redeem(string code, string verifier)
    {
        Entry? e;
        lock (_codes)
            if (!_codes.Remove(code, out e)) return (null, null);
        if (e.Expires <= Clock()) return (null, null);
        bool valid = verifier.Length is >= 43 and <= 128
            && verifier.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~');
        var actual = OidcClient.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(valid ? verifier : "")));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(e.Challenge)) && valid
            ? (e.User, e.Token) : (e.User, null);
    }
}

/// <summary>A sign-in the provider or its answer got wrong; the message is for the server log.</summary>
public sealed class OidcException(string message) : Exception(message);

/// <summary>
/// OpenID Connect authorization-code sign-in with PKCE. The ID token's signature is checked
/// against the provider's published keys (JWKS), or the client secret for HS256.
/// </summary>
public sealed class OidcClient
{
    public const string Cookie = "neolink_oidc";
    private const string Scopes = "openid profile email";

    public sealed record Discovery(string Issuer, string AuthorizationEndpoint, string TokenEndpoint, string? UserinfoEndpoint, string JwksUri);
    private sealed record Jwk(string? Kid, string Kty, string? Alg, string? Use, string? Crv, byte[]? N, byte[]? E, byte[]? X, byte[]? Y, byte[]? Cert);
    public sealed record Identity(string Issuer, string Subject, string? Username);

    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 1024 * 1024,
    };

    private readonly object _gate = new();
    private (string Authority, Discovery Doc, DateTime At)? _cached;
    private (string Uri, List<Jwk> Keys, DateTime At)? _jwks;
    private static readonly TimeSpan JwksLife = TimeSpan.FromHours(1);
    /// <summary>An unknown key id refetches the key set, but no more often than this.</summary>
    internal TimeSpan JwksRefetchGap { get; init; } = TimeSpan.FromMinutes(1);
    private const long SkewSeconds = 60;

    /// <summary>What is wrong with these settings, or null when they can be used.</summary>
    public static string? Validate(SsoSettings s)
    {
        if (!IsSecure(s.Authority))
            return "the provider address must be an https:// URL";
        if (string.IsNullOrWhiteSpace(s.ClientId))
            return "the client ID is required";
        if (!IsSecure(s.RedirectUrl) || !new Uri(s.RedirectUrl).AbsolutePath.EndsWith("/oidc/callback", StringComparison.Ordinal)
            || new Uri(s.RedirectUrl).Query.Length > 0)
            return "the redirect URL must be this server's public address followed by /oidc/callback, over https";
        return null;
    }

    /// <summary>The page address the redirect URL belongs to: the only place the round trip can finish.</summary>
    public static string HomeOf(SsoSettings s) =>
        s.RedirectUrl[..^"oidc/callback".Length];

    /// <summary>The cookie path that covers both /oidc endpoints behind any proxy prefix.</summary>
    public static string CookiePathOf(SsoSettings s) =>
        new Uri(s.RedirectUrl).AbsolutePath[..^"/callback".Length];

    /// <summary>https, or plain http on this machine only (a test provider).</summary>
    public static bool IsSecure(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
        && (u.Scheme == Uri.UriSchemeHttps
            || (u.Scheme == Uri.UriSchemeHttp
                && (u.Host == "localhost" || (IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip)))));

    public static string NewSecret() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>The provider's endpoints, cached for an hour per authority.</summary>
    public async Task<Discovery> DiscoverAsync(SsoSettings s, CancellationToken ct)
    {
        lock (_gate)
            if (_cached is { } c && c.Authority == s.Authority && DateTime.UtcNow - c.At < TimeSpan.FromHours(1))
                return c.Doc;
        var url = s.Authority.TrimEnd('/') + "/.well-known/openid-configuration";
        using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new OidcException($"{url} answered {(int)res.StatusCode}");
        using var json = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var doc = new Discovery(
            Str(json.RootElement, "issuer") ?? "",
            Str(json.RootElement, "authorization_endpoint") ?? "",
            Str(json.RootElement, "token_endpoint") ?? "",
            Str(json.RootElement, "userinfo_endpoint"),
            Str(json.RootElement, "jwks_uri") ?? "");
        if (doc.Issuer.Contains("{tenantid}", StringComparison.OrdinalIgnoreCase))
            throw new OidcException("this is a multi-tenant Microsoft address: use your own tenant's, " +
                                    "https://login.microsoftonline.com/<tenant-id>/v2.0");
        if (doc.Issuer.Length == 0 || doc.Issuer.Contains(' '))
            throw new OidcException("the provider's discovery document has no usable issuer");
        if (!Uri.TryCreate(doc.AuthorizationEndpoint, UriKind.Absolute, out _))
            throw new OidcException("the provider's discovery document has no authorization endpoint");
        if (!IsSecure(doc.TokenEndpoint) || (doc.UserinfoEndpoint != null && !IsSecure(doc.UserinfoEndpoint)))
            throw new OidcException("the provider advertises a token or userinfo endpoint that is not https: " +
                                    "fix the provider's public URL setting");
        if (!IsSecure(doc.JwksUri))
            throw new OidcException("the provider's discovery document has no https jwks_uri to check token signatures with");
        lock (_gate) _cached = (s.Authority, doc, DateTime.UtcNow);
        return doc;
    }

    /// <summary>Where to send the browser. Nonce and PKCE verifier derive from the cookie seed and the state.</summary>
    public static string AuthorizeUrl(Discovery d, SsoSettings s, string seed, string state)
    {
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(Derive(seed, "pkce", state))));
        var query = Form(new()
        {
            ["response_type"] = "code",
            ["client_id"] = s.ClientId,
            ["redirect_uri"] = s.RedirectUrl,
            ["scope"] = Scopes,
            ["state"] = state,
            ["nonce"] = Derive(seed, "nonce", state),
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
        });
        // App mode: the person always sees the provider's login, so no page or app gets a code from a live session.
        if (SsoAppCodes.ChallengeOf(state) != null) query += "&prompt=login";
        return d.AuthorizationEndpoint + (d.AuthorizationEndpoint.Contains('?') ? '&' : '?') + query;
    }

    /// <summary>Redeems the callback's code and returns who the provider says signed in.</summary>
    public async Task<Identity> RedeemAsync(SsoSettings s, string seed, string state, string code, CancellationToken ct)
    {
        var d = await DiscoverAsync(s, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = s.RedirectUrl,
            ["code_verifier"] = Derive(seed, "pkce", state),
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, d.TokenEndpoint);
        bool basic = s.ClientSecret.Length > 0 && !s.ClientAuth.Equals("post", StringComparison.OrdinalIgnoreCase);
        if (basic)
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(
                Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(s.ClientId)}:{Uri.EscapeDataString(s.ClientSecret)}")));
        else
        {
            form["client_id"] = s.ClientId;
            if (s.ClientSecret.Length > 0) form["client_secret"] = s.ClientSecret;
        }
        req.Content = new StringContent(Form(form), Encoding.UTF8, "application/x-www-form-urlencoded");
        req.Headers.Accept.ParseAdd("application/json");

        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        JsonDocument tokens;
        try { tokens = JsonDocument.Parse(body); }
        catch (JsonException) { throw new OidcException($"the token endpoint answered {(int)res.StatusCode} without JSON"); }
        using (tokens)
        {
            if (!res.IsSuccessStatusCode)
                throw new OidcException($"the token endpoint refused the code ({(int)res.StatusCode} " +
                    $"{Str(tokens.RootElement, "error")}: {Str(tokens.RootElement, "error_description")})");
            var idToken = Str(tokens.RootElement, "id_token")?.Split('.');
            if (idToken is not { Length: 3 })
                throw new OidcException("the token endpoint returned no signed ID token");
            await VerifySignatureAsync(d, s, idToken, ct).ConfigureAwait(false);
            JsonDocument claims;
            try { claims = JsonDocument.Parse(FromBase64Url(idToken[1])); }
            catch (Exception ex) when (ex is JsonException or FormatException)
            { throw new OidcException("the ID token is not readable"); }
            using (claims)
            {
                var c = claims.RootElement;
                var subject = Str(c, "sub");
                if (Str(c, "iss") != d.Issuer)
                    throw new OidcException("the ID token names a different issuer");
                if (!AudienceIs(c, s.ClientId))
                    throw new OidcException("the ID token was issued to a different client");
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (!c.TryGetProperty("exp", out var exp) || !exp.TryGetInt64(out var expiry)
                    || now > expiry + SkewSeconds)
                    throw new OidcException("the ID token has expired");
                if (c.TryGetProperty("nbf", out var nbf) && (!nbf.TryGetDouble(out var notBefore) || now + SkewSeconds < notBefore))
                    throw new OidcException("the ID token is not valid yet");
                if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Str(c, "nonce") ?? ""),
                        Encoding.UTF8.GetBytes(Derive(seed, "nonce", state))))
                    throw new OidcException("the ID token does not belong to this browser's sign-in");
                if (subject is not { Length: > 0 and <= 255 } || subject.Any(char.IsControl))
                    throw new OidcException("the ID token has no usable subject");

                var claim = s.UsernameClaim.Length > 0 ? s.UsernameClaim : "preferred_username";
                var username = Str(c, claim);
                // Some providers keep profile claims out of the ID token and serve them here.
                if (username == null && d.UserinfoEndpoint != null && Str(tokens.RootElement, "access_token") is { } access)
                    username = await UserinfoAsync(d.UserinfoEndpoint, access, subject, claim, ct).ConfigureAwait(false);
                return new Identity(d.Issuer, subject, username);
            }
        }
    }

    /// <summary>Checks the JWS signature: RS/PS/ES against the provider's keys, HS against the client secret. Never "none".</summary>
    private async Task VerifySignatureAsync(Discovery d, SsoSettings s, string[] jws, CancellationToken ct)
    {
        string? alg, kid;
        byte[] signature;
        try
        {
            using var header = JsonDocument.Parse(FromBase64Url(jws[0]));
            alg = Str(header.RootElement, "alg");
            kid = Str(header.RootElement, "kid");
            // Critical extensions this code does not understand must not be ignored (RFC 7515 4.1.11).
            if (header.RootElement.ValueKind != JsonValueKind.Object || header.RootElement.TryGetProperty("crit", out _))
                throw new OidcException("the ID token header is not supported");
            signature = FromBase64Url(jws[2]);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        { throw new OidcException("the ID token is not readable"); }

        var input = Encoding.ASCII.GetBytes(jws[0] + "." + jws[1]);
        var hash = alg?.Length == 5 ? alg[2..] switch
        {
            "256" => HashAlgorithmName.SHA256,
            "384" => HashAlgorithmName.SHA384,
            "512" => HashAlgorithmName.SHA512,
            _ => default,
        } : default;
        var family = alg?.Length == 5 ? alg[..2] : null;
        if (hash == default || family is not ("RS" or "PS" or "ES" or "HS"))
            throw new OidcException($"the ID token is signed with an unsupported algorithm ('{LoginGuard.TrackKey(alg)}')");

        if (family == "HS")
        {
            // A shared-secret signature needs a confidential client; never a key from the JWKS.
            if (s.ClientSecret.Length == 0)
                throw new OidcException("the ID token is signed with the client secret, but none is set");
            var key = Encoding.UTF8.GetBytes(s.ClientSecret);
            var mac = hash == HashAlgorithmName.SHA256 ? HMACSHA256.HashData(key, input)
                : hash == HashAlgorithmName.SHA384 ? HMACSHA384.HashData(key, input) : HMACSHA512.HashData(key, input);
            if (!CryptographicOperations.FixedTimeEquals(mac, signature))
                throw new OidcException("the ID token's signature does not verify");
            return;
        }

        var keys = await KeysAsync(d.JwksUri, kid, ct).ConfigureAwait(false);
        var kty = family == "ES" ? "EC" : "RSA";
        var candidates = keys.Where(k => k.Kty == kty && (kid == null || k.Kid == kid)
            && (k.Alg == null || k.Alg == alg) && (k.Use == null || k.Use == "sig")).ToList();
        if (candidates.Count == 0)
            throw new OidcException($"the provider publishes no {alg} key '{LoginGuard.TrackKey(kid)}' for the ID token");
        if (!candidates.Any(k => Verifies(k, alg!, hash, input, signature)))
            throw new OidcException("the ID token's signature does not verify");
    }

    private static bool Verifies(Jwk k, string alg, HashAlgorithmName hash, byte[] input, byte[] signature)
    {
        try
        {
            if (k.Kty == "RSA")
            {
                using var rsa = RsaOf(k);
                if (rsa == null || rsa.KeySize < 2048) return false;
                var padding = alg[0] == 'P' ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;
                return rsa.VerifyData(input, signature, hash, padding);
            }
            var (curve, crv, size) = alg[2..] switch
            {
                "256" => (ECCurve.NamedCurves.nistP256, "P-256", 32),
                "384" => (ECCurve.NamedCurves.nistP384, "P-384", 48),
                _ => (ECCurve.NamedCurves.nistP521, "P-521", 66),
            };
            using var ec = EcOf(k, curve, crv, size);
            return ec != null && ec.KeySize == (size == 66 ? 521 : size * 8) && signature.Length == 2 * size
                && ec.VerifyData(input, signature, hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException) { return false; }
    }

    private static RSA? RsaOf(Jwk k)
    {
        if (k.N != null && k.E != null)
        {
            var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters { Modulus = k.N, Exponent = k.E });
            return rsa;
        }
        if (k.Cert == null) return null;
        using var cert = X509CertificateLoader.LoadCertificate(k.Cert);
        return cert.GetRSAPublicKey();
    }

    private static ECDsa? EcOf(Jwk k, ECCurve curve, string crv, int size)
    {
        if (k.X != null && k.Y != null)
        {
            if (k.Crv != crv || k.X.Length != size || k.Y.Length != size) return null;
            return ECDsa.Create(new ECParameters { Curve = curve, Q = new ECPoint { X = k.X, Y = k.Y } });
        }
        if (k.Cert == null) return null;
        using var cert = X509CertificateLoader.LoadCertificate(k.Cert);
        return cert.GetECDsaPublicKey();
    }

    /// <summary>The provider's signing keys, cached; an unknown key id refetches them (rate-limited) to follow a rotation.</summary>
    private async Task<List<Jwk>> KeysAsync(string uri, string? kid, CancellationToken ct)
    {
        lock (_gate)
            if (_jwks is { } c && c.Uri == uri)
            {
                var age = DateTime.UtcNow - c.At;
                if ((age < JwksLife && (kid == null || c.Keys.Any(k => k.Kid == kid))) || age < JwksRefetchGap)
                    return c.Keys;
            }
        using var res = await _http.GetAsync(uri, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new OidcException($"the provider's signing keys ({uri}) answered {(int)res.StatusCode}");
        var keys = new List<Jwk>();
        try
        {
            using var json = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("keys", out var list)
                && list.ValueKind == JsonValueKind.Array)
                foreach (var k in list.EnumerateArray())
                {
                    if (Str(k, "kty") is not ("RSA" or "EC") || k.TryGetProperty("d", out _)) continue;
                    byte[]? B(string name) => Str(k, name) is { } v ? FromBase64Url(v) : null;
                    byte[]? cert = k.TryGetProperty("x5c", out var x5c) && x5c.ValueKind == JsonValueKind.Array
                        && x5c.GetArrayLength() > 0 && x5c[0].ValueKind == JsonValueKind.String
                        ? Convert.FromBase64String(x5c[0].GetString()!) : null;
                    keys.Add(new Jwk(Str(k, "kid"), Str(k, "kty")!, Str(k, "alg"), Str(k, "use"), Str(k, "crv"),
                        B("n"), B("e"), B("x"), B("y"), cert));
                }
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        { throw new OidcException("the provider's signing keys are not readable"); }
        lock (_gate) _jwks = (uri, keys, DateTime.UtcNow);
        return keys;
    }

    private async Task<string?> UserinfoAsync(string endpoint, string accessToken, string subject, string claim, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) return null;
        try
        {
            using var info = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            // A userinfo answer about someone else must never name this sign-in.
            return Str(info.RootElement, "sub") == subject ? Str(info.RootElement, claim) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>aud is the client alone, or a list holding it with azp naming it.</summary>
    private static bool AudienceIs(JsonElement claims, string clientId)
    {
        if (!claims.TryGetProperty("aud", out var aud)) return false;
        if (aud.ValueKind == JsonValueKind.String) return aud.GetString() == clientId;
        if (aud.ValueKind != JsonValueKind.Array) return false;
        var all = aud.EnumerateArray().Select(a => a.ValueKind == JsonValueKind.String ? a.GetString() : null).ToList();
        return all.Contains(clientId) && (all.Count == 1 || Str(claims, "azp") == clientId);
    }

    private static string Derive(string seed, string purpose, string state) =>
        Base64Url(HMACSHA256.HashData(Encoding.ASCII.GetBytes(seed), Encoding.UTF8.GetBytes($"{purpose}:{state}")));

    private static string? Str(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static string Form(Dictionary<string, string> fields) =>
        string.Join('&', fields.Select(f => $"{Uri.EscapeDataString(f.Key)}={Uri.EscapeDataString(f.Value)}"));

    internal static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string s)
    {
        var b64 = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '='));
    }
}
