// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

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
    /// <summary>Read-only account: watches and plays back, changes nothing. Written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Viewer { get; set; }
    /// <summary>The viewer rules apply: never to an admin, whatever the file says.</summary>
    [JsonIgnore]
    public bool ReadOnly => Viewer && !Admin;
    /// <summary>Whether this account may see the camera (its camera limit; admins see all).</summary>
    public bool MaySee(string camera) =>
        Admin || Cameras == null || Cameras.Contains(camera, StringComparer.OrdinalIgnoreCase);
    /// <summary>The identity-provider username this account answers to; null = password sign-in only.</summary>
    public string? SsoLogin { get; set; }
    /// <summary>"issuer subject" of the provider identity that first signed in as <see cref="SsoLogin"/>.</summary>
    public string? SsoPin { get; set; }
    /// <summary>Unix seconds: sessions issued at or before it are refused (set when its sign-out list overflows).</summary>
    public long? RevokedBefore { get; set; }
}

/// <summary>
/// Web-UI accounts, deliberately database-free: users.json next to the config
/// file holds the accounts and a server secret. Authentication stays DISABLED
/// until the first account exists: creating it (the admin) turns it on.
///
/// Passwords are stored as PBKDF2-SHA256 (210k iterations, 16-byte random salt,
/// constant-time comparison): the file is safe to check into a password-manager
/// era world, nothing recoverable. Sessions are signed tokens:
/// base64url(name|expiry|pwTag|nonce).base64url(HMAC-SHA256(secret, payload)); the
/// pwTag is derived from the current password hash, so changing a password
/// instantly invalidates that user's outstanding tokens. Signed-out sessions are
/// listed in the file until they expire.
/// </summary>
public sealed class UserStore
{
    private const int Iterations = 210_000;
    private const int MaxSettingsBytes = 256 * 1024;
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromDays(30);
    /// <summary>Signed-out sessions remembered per account; past it the account's older sessions all end instead.</summary>
    private const int MaxRevokedPerUser = 256;

    private readonly string _file;
    private readonly object _gate = new();
    private byte[] _secret = RandomNumberGenerator.GetBytes(32);
    private string? _defaultLanguage;
    private readonly bool _loadFailed;
    private LoginGuardSettings _security = new();
    private SsoSettings _sso = new();
    private List<UserRecord> _users = new();
    private readonly Notifications.SecretProtector? _protector;
    /// <summary>A stored client secret this key cannot decrypt, written back untouched until the admin sets a new one.</summary>
    private string? _ssoSecretUnreadable;
    /// <summary>Signed-out session ids, kept until the session would have expired anyway.</summary>
    private Dictionary<string, RevokedSession> _revoked = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public sealed record RevokedSession(string Id, string User, long Exp);

    /// <summary>What a push device keeps of the session that registered it, so it ends with that session.</summary>
    public sealed record SessionRef(string User, string Id, string Tag, long Expiry, string Key);

    private sealed class FileModel
    {
        /// <summary>Plaintext (base64) token-signing secret: files from 1.2.7 and before, or no usable secret key.</summary>
        public string Secret { get; set; } = "";
        /// <summary>The same secret encrypted with the state dir's secret key.</summary>
        public string? ProtectedSecret { get; set; }
        /// <summary>The UI language for anyone who has not chosen one: the sign-in
        /// and first-run screens, and accounts that never picked. Kept here rather
        /// than in config.json so changing it applies live: config edits need a
        /// restart, and a language change must not.</summary>
        public string? DefaultLanguage { get; set; }
        /// <summary>Sign-in protection (lockouts); null in files from before the
        /// feature, which reads as the defaults: off, so upgrading never changes
        /// how an existing install answers a sign-in.</summary>
        public LoginGuardSettings? Security { get; set; }
        /// <summary>Identity-provider sign-in; here, not in config.json, so it applies without a restart.</summary>
        public SsoSettings? Sso { get; set; }
        public List<UserRecord> Users { get; set; } = new();
        public List<RevokedSession>? RevokedSessions { get; set; }
    }

    /// <summary>With a <paramref name="protector"/>, the token-signing and client secrets are stored encrypted.</summary>
    public UserStore(string stateDir, string? legacyDir = null, Notifications.SecretProtector? protector = null)
    {
        _file = Path.Combine(stateDir, "users.json");
        _protector = protector;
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
                bool rewrite = source != _file;
                if (model != null)
                {
                    if (model.ProtectedSecret is { Length: > 0 } sealedSecret)
                    {
                        if (_protector?.Unprotect(sealedSecret) is { } plain) _secret = Convert.FromBase64String(plain);
                        else
                        {
                            rewrite = true; // a fresh secret, kept from now on
                            Log.Warn("users.json: the session-signing secret cannot be decrypted with this secret key " +
                                     $"({Notifications.SecretProtector.KeyEnvVar} or secret.key changed): everyone signs in again");
                        }
                    }
                    else if (model.Secret.Length > 0) _secret = Convert.FromBase64String(model.Secret);
                    _defaultLanguage = model.DefaultLanguage;
                    _security = model.Security ?? new LoginGuardSettings();
                    _sso = model.Sso ?? new SsoSettings();
                    if (_sso.ProtectedClientSecret is { Length: > 0 } sealedClient)
                    {
                        if (_protector?.Unprotect(sealedClient) is { } plain) _sso.ClientSecret = plain;
                        else
                        {
                            _ssoSecretUnreadable = sealedClient;
                            Log.Warn("users.json: the identity provider client secret cannot be decrypted with this secret key: " +
                                     "enter it again under Users");
                        }
                    }
                    _sso.ProtectedClientSecret = null;
                    _users = model.Users;
                    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    _revoked = (model.RevokedSessions ?? new())
                        .Where(r => r.Exp >= now && r.Id.Length > 0).DistinctBy(r => r.Id).ToDictionary(r => r.Id);
                    // Plaintext from an older version is encrypted on first load.
                    if (CanProtect && (model.Secret.Length > 0 || (model.Sso?.ClientSecret.Length ?? 0) > 0))
                        rewrite = true;
                }
                if (rewrite)
                {
                    // A failed migration copy is not a broken account list: the
                    // accounts are loaded and usable from the old location.
                    try { lock (_gate) { SaveLocked(); } }
                    catch (Exception ex) { Log.Warn($"users.json could not be rewritten at {_file}: {ex.Message}"); }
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

    /// <summary>False while users.json could not be read: no session may be judged ended then.</summary>
    public bool Readable => !_loadFailed;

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
        return VerifyPassword(password, user.Hash) ? user : null;
    }

    /// <summary>Creates an account. The very first one becomes the admin.</summary>
    public UserRecord Add(string name, string password, bool admin, string? language = null, bool viewer = false)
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
                Viewer = viewer && !admin,
            };
            _users.Add(user);
            try { SaveLocked(); }
            catch
            {
                _users.Remove(user); // so that a retry can create it
                throw;
            }
            return user;
        }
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

    // ------------------------------------------------------------------ identity-provider sign-in

    /// <summary>The persisted provider settings (a copy; change them through <see cref="SetSso"/>).</summary>
    public SsoSettings GetSso()
    {
        lock (_gate) return _sso.Copy();
    }

    public void SetSso(SsoSettings settings)
    {
        lock (_gate)
        {
            _sso = settings.Copy();
            _sso.ProtectedClientSecret = null;
            if (_sso.ClientSecret.Length > 0) _ssoSecretUnreadable = null;
            SaveLocked();
        }
    }

    /// <summary>The account a provider identity signs into, pinned to it on first use; null when none expects it.</summary>
    public UserRecord? ResolveSso(string issuer, string subject, string? username)
    {
        var pin = $"{issuer} {subject}";
        lock (_gate)
        {
            var user = _users.FirstOrDefault(u => u.SsoPin == pin);
            if (user != null || string.IsNullOrWhiteSpace(username)) return user;
            user = _users.FirstOrDefault(u => u.SsoPin == null
                && string.Equals(u.SsoLogin, username.Trim(), StringComparison.OrdinalIgnoreCase));
            if (user == null) return null;
            user.SsoPin = pin;
            SaveLocked();
            return user;
        }
    }

    /// <summary>Sets the provider login an account answers to (null = none) and forgets its pinned identity.</summary>
    public bool SetSsoLogin(string name, string? login)
    {
        login = string.IsNullOrWhiteSpace(login) ? null : login.Trim();
        if (login != null && (login.Length > 254 || login.Any(char.IsControl)))
            throw new ArgumentException("provider login must be at most 254 printable characters");
        lock (_gate)
        {
            var user = Find(name);
            if (user == null) return false;
            if (login != null && _users.Any(u => u != user
                    && string.Equals(u.SsoLogin, login, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"provider login '{login}' already belongs to another account");
            user.SsoLogin = login;
            // Unpinning restores the password-only tag, so a cut-off keeps the sessions it ended ended.
            if (user.SsoPin != null) user.RevokedBefore = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1;
            user.SsoPin = null; // also ends sessions issued while it was pinned
            SaveLocked();
            return true;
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
            ForgetRevokedLocked(user.Name);
            SaveLocked();
            return true;
        }
    }

    /// <summary>Deletes a normal user; admins cannot be deleted (there is exactly one).</summary>
    public bool Delete(string name)
    {
        lock (_gate)
        {
            var user = Find(name);
            if (user == null || user.Admin) return false;
            _users.Remove(user);
            ForgetRevokedLocked(user.Name);
            SaveLocked();
            return true;
        }
    }

    public List<(string Name, bool Admin, List<string>? Cameras, string? SsoLogin, bool SsoLinked, bool Viewer)> List()
    {
        lock (_gate) return _users.Select(u => (u.Name, u.Admin, u.Cameras, u.SsoLogin, u.SsoPin != null, u.ReadOnly)).ToList();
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

    /// <summary>Makes a normal user read-only, or gives the full rights back; their open sessions follow at once.</summary>
    public bool SetViewer(string name, bool viewer)
    {
        lock (_gate)
        {
            var user = Find(name);
            if (user == null || user.Admin) return false;
            if (user.Viewer == viewer) return true;
            user.Viewer = viewer;
            try { SaveLocked(); }
            catch
            {
                user.Viewer = !viewer; // as the file still has it, so that a retry writes
                throw;
            }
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
        // The random last field makes every session distinct, so one can be signed out alone.
        var payload = $"{user.Name}|{expiry}|{SessionTag(user)}|{Convert.ToHexString(RandomNumberGenerator.GetBytes(8))}";
        var payloadBytes = Encoding.UTF8.GetBytes(payload);
        var signature = HMACSHA256.HashData(_secret, payloadBytes);
        return $"{Base64Url(payloadBytes)}.{Base64Url(signature)}";
    }

    /// <summary>Returns the token's user when the signature, expiry, password generation and sign-out state all check out.</summary>
    public UserRecord? ValidateToken(string token) => Check(token)?.User;

    /// <summary>Ends this session on the server; false when the token was not a live session.</summary>
    public bool RevokeToken(string token)
    {
        if (Check(token) is not { } s) return false;
        lock (_gate)
        {
            if (!ReferenceEquals(Find(s.User.Name), s.User)) return false; // deleted meanwhile
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var gone in _revoked.Values.Where(r => r.Exp < now).Select(r => r.Id).ToList())
                _revoked.Remove(gone);
            _revoked[s.Id] = new RevokedSession(s.Id, s.User.Name, s.Expiry);
            var own = _revoked.Values.Where(r => string.Equals(r.User, s.User.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (own.Count > MaxRevokedPerUser)
            {
                // Bounded: one cut-off replaces the account's list, ending its sessions issued up to the newest listed one.
                s.User.RevokedBefore = own.Max(r => r.Exp) - (long)TokenLifetime.TotalSeconds;
                foreach (var r in own) _revoked.Remove(r.Id);
            }
            SaveLocked();
        }
        return true;
    }

    /// <summary>The token's session as a push device keeps it; null when it is not a live session.</summary>
    public SessionRef? SessionOf(string token) =>
        Check(token) is { } s ? new SessionRef(s.User.Name, s.Id, SessionTag(s.User), s.Expiry, KeyTag()) : null;

    /// <summary>The account while that session stands; null once it is signed out, expired, its password or
    /// provider identity changed, the account was removed, or the signing secret changed.</summary>
    public UserRecord? LiveUser(SessionRef s)
    {
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > s.Expiry) return null;
        lock (_gate)
        {
            var user = Find(s.User);
            if (user == null || SessionTag(user) != s.Tag || _revoked.ContainsKey(s.Id)
                || s.Expiry - (long)TokenLifetime.TotalSeconds <= user.RevokedBefore || s.Key != KeyTag())
                return null;
            return user;
        }
    }

    private string KeyTag() => Convert.ToHexString(HMACSHA256.HashData(_secret, "push-session"u8.ToArray()))[..16];

    private sealed record Session(UserRecord User, string Id, long Expiry);

    private Session? Check(string token)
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

        // Three fields: a session issued by 1.2.7 or before, still honoured.
        var parts = Encoding.UTF8.GetString(payloadBytes).Split('|');
        if (parts.Length is not (3 or 4) || !long.TryParse(parts[1], out var expiry))
            return null;
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expiry)
            return null;
        var id = Convert.ToHexString(SHA256.HashData(signature))[..32];
        long issued = expiry - (long)TokenLifetime.TotalSeconds;

        lock (_gate)
        {
            var user = Find(parts[0]);
            if (user == null || SessionTag(user) != parts[2] || _revoked.ContainsKey(id)
                || issued <= user.RevokedBefore)
                return null;
            return new Session(user, id, expiry);
        }
    }

    private void ForgetRevokedLocked(string name)
    {
        foreach (var r in _revoked.Values.Where(r => string.Equals(r.User, name, StringComparison.OrdinalIgnoreCase)).ToList())
            _revoked.Remove(r.Id);
    }

    /// <summary>Short fingerprint of the password hash and pinned identity: changing either kills old tokens.</summary>
    private static string SessionTag(UserRecord user) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.Hash + user.SsoPin)))[..12];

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

    /// <summary>An in-memory key would make the stored secrets unreadable after a restart, so it is not used.</summary>
    private bool CanProtect => _protector is { KeySource: not "ephemeral" };

    private void SaveLocked()
    {
        // The file still holds accounts the admin has to recover; never replace it
        // with what this process managed to read, which is nothing.
        if (_loadFailed) return;
        var sso = _sso.Copy();
        var secret = Convert.ToBase64String(_secret);
        if (sso.ClientSecret.Length == 0) sso.ProtectedClientSecret = _ssoSecretUnreadable;
        else if (CanProtect)
        {
            sso.ProtectedClientSecret = _protector!.Protect(sso.ClientSecret);
            sso.ClientSecret = "";
        }
        var model = new FileModel
        {
            Secret = CanProtect ? "" : secret,
            ProtectedSecret = CanProtect ? _protector!.Protect(secret) : null,
            DefaultLanguage = _defaultLanguage,
            Security = _security,
            Sso = sso,
            Users = _users,
            RevokedSessions = _revoked.Count > 0 ? _revoked.Values.ToList() : null,
        };
        // The file holds the token-signing secret and every password hash.
        Neolink.Config.PrivateFile.Write(_file, JsonSerializer.Serialize(model, JsonOpts));
    }
}
