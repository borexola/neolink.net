// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Neolink.Web;

/// <summary>One web-UI account. Settings holds the user's UI state as raw JSON.</summary>
public sealed class UserRecord
{
    public required string Name { get; init; }
    /// <summary>"pbkdf2-sha256${iterations}${saltB64}${hashB64}"</summary>
    public string Hash { get; set; } = "";
    public bool Admin { get; set; }
    /// <summary>UI language ("en", "fr"); null follows the server default.</summary>
    public string? Lang { get; set; }
    public string? Settings { get; set; }
    /// <summary>Additional per-page settings blobs (raw JSON), keyed by page name
    /// (e.g. "timeline"), so each page owns its state without racing the main blob.</summary>
    public Dictionary<string, string>? Pages { get; set; }
    /// <summary>The only cameras a normal user may see; null = all of them. Admins always see all.</summary>
    public List<string>? Cameras { get; set; }
    /// <summary>Random per-instance salt mixed into the session-token tag. Rotated whenever
    /// this account's OIDC link is created, re-linked or removed, so a token issued under an
    /// old identity (or one the person has since lost) stops validating. Null on legacy
    /// password records, whose tag is the hash alone exactly as before.</summary>
    public string? TokenSalt { get; set; }
    /// <summary>OIDC link: the identity provider's stable (issuer, subject) pair for this
    /// account. Null on a plain local account. Deliberately tiny — no IdP token or
    /// credential is ever stored, only which identity belongs to which account.</summary>
    public OidcIdentity? Identity { get; set; }
}

/// <summary>The identity provider side of an OIDC-linked account: the stable pair the
/// spec guarantees (the issuer's URL and its subject for THIS client).</summary>
public sealed class OidcIdentity
{
    public string Issuer { get; set; } = "";
    public string Subject { get; set; } = "";
}

/// <summary>
/// Web-UI accounts, deliberately database-free: users.json next to the config
/// file holds the accounts and a server secret. Authentication stays DISABLED
/// until the first account exists: creating it (the admin) turns it on.
///
/// Passwords are stored as PBKDF2-SHA256 (210k iterations, 16-byte random salt,
/// constant-time comparison): the file is safe to check into a password-manager
/// era world, nothing recoverable. Sessions are stateless signed tokens:
/// base64url(name|expiry|pwTag).base64url(HMAC-SHA256(secret, payload)); the
/// pwTag is derived from the current password hash, so changing a password
/// instantly invalidates that user's outstanding tokens.
/// </summary>
public sealed class UserStore
{
    private const int Iterations = 210_000;
    private const int MaxSettingsBytes = 256 * 1024;
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromDays(30);

    private readonly string _file;
    private readonly object _gate = new();
    private byte[] _secret = RandomNumberGenerator.GetBytes(32);
    private string? _defaultLanguage;
    private readonly bool _loadFailed;
    private LoginGuardSettings _security = new();
    private List<UserRecord> _users = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private sealed class FileModel
    {
        public string Secret { get; set; } = "";
        /// <summary>The UI language for anyone who has not chosen one: the sign-in
        /// and first-run screens, and accounts that never picked. Kept here rather
        /// than in config.json so changing it applies live: config edits need a
        /// restart, and a language change must not.</summary>
        public string? DefaultLanguage { get; set; }
        /// <summary>Sign-in protection (lockouts); null in files from before the
        /// feature, which reads as the defaults: off, so upgrading never changes
        /// how an existing install answers a sign-in.</summary>
        public LoginGuardSettings? Security { get; set; }
        public List<UserRecord> Users { get; set; } = new();
    }

    public UserStore(string stateDir, string? legacyDir = null)
    {
        _file = Path.Combine(stateDir, "users.json");
        try
        {
            // A relocated state_dir picks the accounts up from the old location once.
            var source = _file;
            if (!File.Exists(source) && legacyDir != null
                && File.Exists(Path.Combine(legacyDir, "users.json")))
            {
                source = Path.Combine(legacyDir, "users.json");
                Log.Info($"UI accounts: migrating {source} -> {_file}");
            }
            if (File.Exists(source))
            {
                var model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(source), JsonOpts);
                if (model != null)
                {
                    if (model.Secret.Length > 0) _secret = Convert.FromBase64String(model.Secret);
                    _defaultLanguage = model.DefaultLanguage;
                    _security = model.Security ?? new LoginGuardSettings();
                    _users = model.Users;
                    // A passwordless record written before session tokens were bound to the
                    // account instance (its token tag was a constant of its name) would
                    // otherwise replay across a delete + re-provision under the same name.
                    // Assigning a generation to those records now invalidates exactly those
                    // tokens — deliberately; every other record keeps validating as before.
                    if (_users.Any(u => u.Hash.Length == 0 && string.IsNullOrEmpty(u.TokenSalt)))
                    {
                        foreach (var u in _users.Where(x => x.Hash.Length == 0 && string.IsNullOrEmpty(x.TokenSalt)))
                            u.TokenSalt = NewTokenSalt();
                        lock (_gate) SaveLocked();
                        Log.Info("UI accounts: bound pre-existing passwordless accounts to fresh token generations");
                    }
                }
                if (source != _file)
                {
                    // A failed migration copy is not a broken account list: the
                    // accounts are loaded and usable from the old location.
                    try { lock (_gate) { SaveLocked(); } }
                    catch (Exception ex) { Log.Warn($"users.json could not be migrated to {_file}: {ex.Message}"); }
                }
            }
        }
        catch (Exception ex)
        {
            // Fail CLOSED. A half-read account list used to leave the web UI with
            // no accounts, which is indistinguishable from a fresh install and
            // therefore turns authentication OFF: a silent bypass on a server
            // that had accounts a moment ago.
            _loadFailed = true;
            _users = new List<UserRecord>();
            Log.Error($"users.json unreadable ({ex.Message}); web-UI sign-in is LOCKED until the file is " +
                      "repaired or removed: removing it starts first-run setup over");
        }
    }

    /// <summary>Authentication is enforced once any account exists, and while the
    /// account list is unreadable, when nobody may sign in at all.</summary>
    public bool Enabled
    {
        get { lock (_gate) return _users.Count > 0 || _loadFailed; }
    }

    // ------------------------------------------------------------------ passwords

    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool VerifyPassword(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" || !int.TryParse(parts[1], out var iterations))
            return false;
        byte[] salt, expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    // ------------------------------------------------------------------ accounts

    /// <summary>A hash belonging to nobody, built once. Unknown users verify
    /// against it so their attempt costs exactly one PBKDF2 pass: the same as a
    /// wrong password on a real account, which is what keeps timing uninformative.
    /// Must stay a single stored hash: hashing per attempt costs two passes.</summary>
    private static readonly string DummyHash =
        HashPassword(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

    /// <summary>Login check. Null on unknown user or wrong password (constant-time).</summary>
    public UserRecord? Verify(string name, string password)
    {
        UserRecord? user;
        lock (_gate) { user = Find(name); }
        if (user == null)
        {
            // Burn the same CPU for unknown users so timing can't enumerate names.
            VerifyPassword(password, DummyHash);
            return null;
        }
        if (user.Hash.Length == 0)
        {
            // A passwordless (identity-only) account has no hash to check — but the attempt
            // still burns one full PBKDF2 pass, exactly like a wrong password or an unknown
            // name: an instant "no" here would let timing enumerate which names are IdP-only
            // accounts of this server.
            VerifyPassword(password, DummyHash);
            return null;
        }
        return VerifyPassword(password, user.Hash) ? user : null;
    }

    /// <summary>Creates an account. The very first one becomes the admin.</summary>
    public UserRecord Add(string name, string password, bool admin, string? language = null)
    {
        ValidateName(name);
        ValidatePassword(password);
        lock (_gate)
        {
            if (Find(name) != null)
                throw new ArgumentException($"user '{name}' already exists");
            var user = new UserRecord
            {
                Name = name,
                Hash = HashPassword(password),
                Admin = admin,
                Lang = language,
            };
            _users.Add(user);
            SaveLocked();
            return user;
        }
    }

    // ------------------------------------------------------------------ OIDC identities

    /// <summary>The account linked to this identity provider pair (issuer + subject), or null.
    /// The comparison is EXACT: the issuer is a URL and both halves are identity material,
    /// so one case difference is a different person. Read-only — the OIDC callback uses it
    /// to refuse unknown identities before anything is created.</summary>
    public UserRecord? FindByIdentity(string issuer, string subject)
    {
        lock (_gate) return _users.FirstOrDefault(u => IsLinked(u, issuer, subject));
    }

    /// <summary>
    /// Resolves an identity-provider sign-in to an account: the linked one, or — only when
    /// provisioning is allowed AND either an admin already exists or THIS account becomes
    /// the admin (the configured claim matched) — a new local account for the identity.
    /// Null: an identity that must not be created (provisioning off, or no admin exists yet
    /// and no admin claim fired — the local first-run door has to stay reachable).
    /// A created account carries NO local password (Hash stays empty): it signs in through
    /// its identity only, until an admin sets a password for it. It is never admin unless
    /// <paramref name="grantAdmin"/> says so — the first OIDC user is not an administrator —
    /// and it starts with NO cameras: Cameras null means "all", and a stranger from the
    /// provider's user base must not get live view, clips and controls by default. An admin
    /// grants cameras per account in the Users tab.
    /// </summary>
    public UserRecord? LinkOidc(string issuer, string subject, string? preferredName, bool provision, bool grantAdmin)
    {
        ValidateIdentity(issuer, subject);
        lock (_gate)
        {
            var existing = _users.FirstOrDefault(u => IsLinked(u, issuer, subject));
            if (existing != null) return existing;
            if (!provision) return null;
            // The FIRST account on a fresh install always comes through the local first-run
            // door — never from the provider, even when the identity matches a configured
            // admin claim. Refusing (not downgrading) keeps that door open: creating a
            // non-admin here would close it and leave the system with no administrator at all.
            // Claim-based admin still works from the second account onward.
            if (_users.Count == 0) return null;
            var user = new UserRecord
            {
                Name = PickOidcName(preferredName, issuer, subject),
                Admin = grantAdmin,
                Cameras = new List<string>(), // default-deny: an admin grants access, not the provider
                Identity = new OidcIdentity { Issuer = issuer, Subject = subject },
                TokenSalt = NewTokenSalt(),   // its tokens are bound to THIS account instance
            };
            _users.Add(user);
            SaveLocked();
            return user;
        }
    }

    /// <summary>Attaches (or replaces) the identity on an EXISTING account: how an admin links
    /// a person who already has a local account to their IdP identity. The identity must be
    /// free — two accounts never share one identity.</summary>
    public bool SetIdentity(string name, string? issuer, string? subject)
    {
        if (issuer == null && subject == null) return UnlinkIdentity(name);
        ValidateIdentity(issuer ?? "", subject ?? "");
        lock (_gate)
        {
            var user = Find(name);
            if (user == null) return false;
            if (_users.Any(u => !ReferenceEquals(u, user) && IsLinked(u, issuer!, subject!)))
                throw new ArgumentException("that identity is already linked to another account");
            user.Identity = new OidcIdentity { Issuer = issuer!, Subject = subject! };
            // Re-linking rotates the account's token generation: sessions opened under the
            // previous identity (or none) stop validating the moment this is saved.
            user.TokenSalt = NewTokenSalt();
            SaveLocked();
            return true;
        }
    }

    /// <summary>Removes the OIDC link. Refused while the account has no local password: that
    /// identity is then the account's only door, and unlinking it would strand the person.</summary>
    public bool UnlinkIdentity(string name)
    {
        lock (_gate)
        {
            var user = Find(name);
            if (user == null || user.Identity == null) return false;
            if (user.Hash.Length == 0)
                throw new ArgumentException("set a local password for this account before unlinking its identity");
            user.Identity = null;
            // Same rotation as re-linking: tokens issued while the identity was attached no
            // longer belong to this account's state.
            user.TokenSalt = NewTokenSalt();
            SaveLocked();
            return true;
        }
    }

    private static bool IsLinked(UserRecord u, string issuer, string subject) =>
        u.Identity != null
        && string.Equals(u.Identity.Issuer, issuer, StringComparison.Ordinal)
        && string.Equals(u.Identity.Subject, subject, StringComparison.Ordinal);

    private static void ValidateIdentity(string issuer, string subject)
    {
        if (string.IsNullOrWhiteSpace(issuer))
            throw new ArgumentException("identity provider is missing its issuer");
        if (string.IsNullOrWhiteSpace(subject))
            throw new ArgumentException("identity provider is missing its subject");
        if (issuer.Length > 1024 || subject.Length > 512)
            throw new ArgumentException("identity provider fields are too long");
    }

    /// <summary>A username for a provisioned account: the IdP's preferred name, squeezed into
    /// this store's name rules; on a collision (or a useless claim) a stable fingerprint of
    /// the (issuer, subject) pair keeps the result unique AND reproducible.</summary>
    private string PickOidcName(string? preferredName, string issuer, string subject)
    {
        var fingerprint = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(issuer + "\u001f" + subject)))[..8].ToLowerInvariant();
        var baseName = SanitizeOidcName(preferredName) ?? $"user-{fingerprint}";
        // The fingerprint keeps a collision stable and reproducible; the counter makes it
        // GUARANTEED — the suffixed name itself could in principle match an account that
        // was named exactly that, and two records may never share one name.
        var candidate = baseName;
        for (var n = 0; Find(candidate) != null; n++)
            candidate = $"{baseName}-{fingerprint}{n + 1}";
        return candidate;
    }

    private static string? SanitizeOidcName(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = new string(input.Trim()
            .Where(c => char.IsAsciiLetterOrDigit(c) || (c is '_' or '-' or '.'))
            .ToArray())
            .Trim('.', '-');
        if (s.Length > 32) s = s[..32].TrimEnd('.', '_', '-');
        if (s.Length == 0) return null;
        ValidateName(s);
        return s;
    }

    // ------------------------------------------------------------------ language

    /// <summary>The language for accounts that never chose one, and for anyone not
    /// signed in. Null until someone sets it: the caller decides what that means
    /// (the config file's ui.language seeds it at startup).</summary>
    public string? DefaultLanguage
    {
        get { lock (_gate) return _defaultLanguage; }
    }

    public void SetDefaultLanguage(string? language)
    {
        lock (_gate)
        {
            if (_defaultLanguage == language) return;
            _defaultLanguage = language;
            SaveLocked();
        }
    }

    // ------------------------------------------------------------------ sign-in protection

    /// <summary>The persisted sign-in protection settings (a copy, mutate via
    /// <see cref="SetSecurity"/> so changes always hit disk).</summary>
    public LoginGuardSettings GetSecurity()
    {
        lock (_gate) return new LoginGuardSettings
        {
            Enabled = _security.Enabled,
            MaxAttempts = _security.MaxAttempts,
            LockMinutes = _security.LockMinutes,
        };
    }

    public void SetSecurity(LoginGuardSettings settings)
    {
        lock (_gate)
        {
            _security = new LoginGuardSettings
            {
                Enabled = settings.Enabled,
                MaxAttempts = Math.Clamp(settings.MaxAttempts, 3, 20),
                LockMinutes = Math.Clamp(settings.LockMinutes, 1, 24 * 60),
            };
            SaveLocked();
        }
    }

    /// <summary>The account's own language, or null to follow the server default.</summary>
    public string? GetLanguage(string name)
    {
        lock (_gate) return Find(name)?.Lang;
    }

    public bool SetLanguage(string name, string? language)
    {
        lock (_gate)
        {
            var user = Find(name);
            if (user == null) return false;
            if (user.Lang == language) return true;
            user.Lang = language;
            SaveLocked();
            return true;
        }
    }

    public bool SetPassword(string name, string password)
    {
        ValidatePassword(password);
        lock (_gate)
        {
            var user = Find(name);
            if (user == null) return false;
            user.Hash = HashPassword(password); // also invalidates the user's tokens
            SaveLocked();
            return true;
        }
    }

    /// <summary>Deletes an account. Admins may be deleted too — a claim-granted admin
    /// leaves the group or the company, and that account has to be removable from the
    /// product (the person's tokens die with the record) — but never down to zero: at
    /// least one admin account must remain, or nobody could sign in locally to manage
    /// users at all.</summary>
    public bool Delete(string name)
    {
        lock (_gate)
        {
            var user = Find(name);
            if (user == null) return false;
            if (user.Admin && _users.Count(u => u.Admin) <= 1) return false;
            _users.Remove(user);
            SaveLocked();
            return true;
        }
    }

    public List<(string Name, bool Admin, List<string>? Cameras, OidcIdentity? Identity)> List()
    {
        lock (_gate) return _users.Select(u => (u.Name, u.Admin, u.Cameras, u.Identity)).ToList();
    }

    /// <summary>The account record by name (the live record, as ValidateToken hands out),
    /// or null when it does not exist.</summary>
    public UserRecord? ByName(string name)
    {
        lock (_gate) return Find(name);
    }

    /// <summary>Limits a normal user to these cameras (null = all); their open sessions follow at once.</summary>
    public bool SetCameras(string name, List<string>? cameras)
    {
        lock (_gate)
        {
            var user = Find(name);
            if (user == null || user.Admin) return false;
            // A fresh list, never mutated after: requests read it without the lock.
            user.Cameras = cameras?.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            SaveLocked();
            return true;
        }
    }

    /// <summary>Follows a camera rename (or a deletion, with null) in every account's camera list,
    /// so a later camera of the old name is never granted by accident.</summary>
    public void RenameCamera(string from, string? to)
    {
        if (from == to) return;
        lock (_gate)
        {
            bool changed = false;
            foreach (var u in _users)
            {
                if (u.Cameras?.Any(c => string.Equals(c, from, StringComparison.OrdinalIgnoreCase)) != true) continue;
                var next = u.Cameras.Where(c => !string.Equals(c, from, StringComparison.OrdinalIgnoreCase)).ToList();
                if (to != null) next.Add(to);
                u.Cameras = next.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                changed = true;
            }
            if (changed) SaveLocked();
        }
    }

    /// <summary>The admin account (the first user ever created).</summary>
    public UserRecord? AdminUser()
    {
        lock (_gate) return _users.FirstOrDefault(u => u.Admin);
    }

    // ------------------------------------------------------------------ per-user UI settings

    public string GetSettings(string name)
    {
        lock (_gate) return Find(name)?.Settings ?? "{}";
    }

    public bool SetSettings(string name, string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxSettingsBytes)
            throw new ArgumentException("settings blob too large");
        using (JsonDocument.Parse(json)) { } // must be valid JSON
        lock (_gate)
        {
            var user = Find(name);
            if (user == null) return false;
            user.Settings = json;
            SaveLocked();
            return true;
        }
    }

    public string GetPageSettings(string name, string page)
    {
        lock (_gate)
            return Find(name)?.Pages?.GetValueOrDefault(page) ?? "{}";
    }

    public bool SetPageSettings(string name, string page, string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxSettingsBytes)
            throw new ArgumentException("settings blob too large");
        using (JsonDocument.Parse(json)) { } // must be valid JSON
        lock (_gate)
        {
            var user = Find(name);
            if (user == null) return false;
            (user.Pages ??= new Dictionary<string, string>())[page] = json;
            SaveLocked();
            return true;
        }
    }

    // ------------------------------------------------------------------ session tokens

    public string IssueToken(UserRecord user)
    {
        long expiry = DateTimeOffset.UtcNow.Add(TokenLifetime).ToUnixTimeSeconds();
        var payload = $"{user.Name}|{expiry}|{TokenTag(user)}";
        var payloadBytes = Encoding.UTF8.GetBytes(payload);
        var signature = HMACSHA256.HashData(_secret, payloadBytes);
        return $"{Base64Url(payloadBytes)}.{Base64Url(signature)}";
    }

    /// <summary>Returns the token's user when the signature, expiry and token generation all check out.</summary>
    public UserRecord? ValidateToken(string token)
    {
        var dot = token.IndexOf('.');
        if (dot <= 0) return null;
        byte[] payloadBytes, signature;
        try
        {
            payloadBytes = FromBase64Url(token[..dot]);
            signature = FromBase64Url(token[(dot + 1)..]);
        }
        catch (FormatException)
        {
            return null;
        }
        var expected = HMACSHA256.HashData(_secret, payloadBytes);
        if (!CryptographicOperations.FixedTimeEquals(expected, signature))
            return null;

        var parts = Encoding.UTF8.GetString(payloadBytes).Split('|');
        if (parts.Length != 3 || !long.TryParse(parts[1], out var expiry))
            return null;
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expiry)
            return null;

        lock (_gate)
        {
            var user = Find(parts[0]);
            return user != null && TokenTag(user) == parts[2] ? user : null;
        }
    }

    /// <summary>Short fingerprint of the password hash AND the account's token generation:
    /// rotating the password — or re-linking/removing the account's identity, which rotates
    /// the generation — instantly kills its outstanding tokens. The generation is what makes
    /// a token bound to THIS instance of the account: delete + re-provision under the same
    /// name mints fresh randomness, so a leaver's old token can not walk back in. Legacy
    /// records without a generation salt (password-only accounts written before this field
    /// existed) tag on the hash alone, exactly as before.</summary>
    private static string TokenTag(UserRecord user)
    {
        var input = string.IsNullOrEmpty(user.TokenSalt)
            ? user.Hash
            : user.Hash + "\u0000" + user.TokenSalt;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)))[..12];
    }

    private static string NewTokenSalt() => Guid.NewGuid().ToString("N");

    private static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string s)
    {
        var b64 = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '='));
    }

    // ------------------------------------------------------------------ plumbing

    public static void ValidateName(string name)
    {
        if (name.Length is < 1 or > 32 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
            throw new ArgumentException("username must be 1-32 characters: letters, digits, _ - .");
    }

    public static void ValidatePassword(string password)
    {
        if (password.Length < 8)
            throw new ArgumentException("password must be at least 8 characters");
    }

    private UserRecord? Find(string name) =>
        _users.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase));

    private void SaveLocked()
    {
        // The file still holds accounts the admin has to recover; never replace it
        // with what this process managed to read, which is nothing.
        if (_loadFailed) return;
        var model = new FileModel
        {
            Secret = Convert.ToBase64String(_secret),
            DefaultLanguage = _defaultLanguage,
            Security = _security,
            Users = _users,
        };
        var tmp = _file + ".tmp";
        // The file holds the token-signing secret and every password hash, so it is
        // made owner-only while still EMPTY: writing first and tightening after
        // leaves both readable for the window in between.
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            using var w = new StreamWriter(fs);
            w.Write(JsonSerializer.Serialize(model, JsonOpts));
        }
        File.Move(tmp, _file, overwrite: true);
    }
}
