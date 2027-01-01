// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Neolink.Recording;
using Neolink.Web;

namespace Neolink.Notifications;

/// <summary>One phone or browser that receives alerts, owned by the account and session that registered it.</summary>
public sealed class PushDevice
{
    public required string Id { get; init; }
    public required string User { get; init; }
    public string Name { get; set; } = "";
    public required string Endpoint { get; set; }
    public required string P256dh { get; set; }
    public required string Auth { get; set; }
    /// <summary>Only these cameras alert; null = every camera the account sees.</summary>
    public List<string>? Cameras { get; set; }
    /// <summary>Only events with one of these labels alert; null = all.</summary>
    public List<string>? Kinds { get; set; }
    public bool HealthAlerts { get; init; }
    internal object HealthRegistration { get; init; } = new();
    /// <summary>The device goes when this session ends (sign-out, password change, account removed, expiry).</summary>
    public required UserStore.SessionRef Session { get; set; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? LastSentUtc { get; set; }

    public string Host => Uri.TryCreate(Endpoint, UriKind.Absolute, out var u) ? u.Host : "";
}

public sealed record PushRegistration(string? Endpoint, string? P256dh, string? Auth, string? Name,
    List<string>? Cameras, List<string>? Kinds, bool HealthAlerts = false);

/// <summary>
/// Phone alerts by standard Web Push (RFC 8030/8291/8292): any UnifiedPush distributor, an FCM
/// gateway or a browser. push.json in the state dir holds the VAPID key and the devices, their
/// push addresses and secrets encrypted with the state dir's secret key.
/// </summary>
public sealed class PushService
{
    public const int MaxPerAccount = 10;
    public const int MaxDevices = 1000;
    /// <summary>One alert per device and camera in this window; what falls in it follows as one, with a count.</summary>
    internal TimeSpan CollapseWindow { get; set; } = TimeSpan.FromSeconds(60);
    /// <summary>Longest one push request may take.</summary>
    internal TimeSpan SendTimeout { get; set; } = TimeSpan.FromSeconds(8);
    private const int TtlSeconds = 3600;
    private const int RateActions = 20;
    private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(10);
    private const int PauseAfterTimeouts = 3;
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(1);
    private static readonly TimeSpan MaxFailureGap = TimeSpan.FromHours(12);
    private const int MinFailures = 3;
    private const int PerHost = 2;
    internal const int MaxWaitingHealth = 64;
    /// <summary>Web Push asks for a contact. This is only text for the push service, used instead of
    /// this server's own web address: nothing is ever sent to this page.</summary>
    private const string Contact = "https://github.com/borexola/neolink.net";
    /// <summary>What a client is told when a test does not go through; the reason is logged only.</summary>
    public const string NotTaken = "the push service did not take the message";
    internal const string NotSaved = "Could not save phone alerts. Check that the server can write push.json.";
    internal const string DisableNotSaved = "Phone alerts are off, but the change could not be saved.";
    internal const string RemovalNotSaved = "Alerts stopped for this device, but its removal could not be saved.";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private sealed class FileModel
    {
        public bool Enabled { get; set; } = true;
        public bool AllowPrivate { get; set; }
        public string? ProtectedVapidKey { get; set; }
        /// <summary>Plain (base64 PKCS#8) only when the state dir has no usable secret key; so too below.</summary>
        public string? VapidKey { get; set; }
        public List<FileDevice> Devices { get; set; } = new();
    }

    private sealed class FileDevice
    {
        public string Id { get; set; } = "";
        public string User { get; set; } = "";
        public string Name { get; set; } = "";
        public string Host { get; set; } = "";
        public string? ProtectedEndpoint { get; set; }
        public string? ProtectedAuth { get; set; }
        public string? Endpoint { get; set; }
        public string? Auth { get; set; }
        public string P256dh { get; set; } = "";
        public List<string>? Cameras { get; set; }
        public List<string>? Kinds { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool HealthAlerts { get; set; }
        public UserStore.SessionRef? Session { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime? LastSentUtc { get; set; }
    }

    private sealed class Burst
    {
        public DateTime Last = DateTime.MinValue;
        public int Pending;
        public byte[]? Latest;
        public bool Scheduled;
    }

    private sealed class HealthCondition(string? camera)
    {
        public readonly string? Camera = camera;
        public bool Cancelled;
        public HealthIncident? Current;
    }

    private sealed class HealthIncident(byte[] warning)
    {
        public readonly byte[] Warning = warning;
        public readonly Dictionary<string, HealthDelivery> Devices = new();
    }

    private sealed class HealthDelivery(HealthCondition condition, object registration)
    {
        public readonly HealthCondition Condition = condition;
        public readonly object Registration = registration;
        public bool WarningPending;
        public DateTime? LastAccepted;
        public byte[]? Reminder;
    }

    private sealed record HealthPayload(int V, string Type, string Id, string Kind, bool Recovery,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Camera);

    private readonly record struct Message(byte[] Payload, string? Topic, HealthDelivery? Health = null, bool Recovery = false);

    /// <summary>A device's delivery: one request at a time, paused when it stops answering.</summary>
    private sealed class Flight
    {
        public bool Busy;
        /// <summary>Arrival order; detections merge per topic, health alerts never merge.</summary>
        public readonly List<Message> Waiting = new();
        public int Unanswered;
        public int Failures;
        public DateTime FirstFailure, LastFailure;
        public DateTime PausedUntil;
    }

    private readonly string _file;
    private readonly SecretProtector? _protector;
    private readonly RecordingSettings? _recording;
    private readonly PushNet _net;
    private readonly HttpClient _http;
    private readonly byte[] _topicKey;
    private readonly object _gate = new();
    private readonly bool _loadFailed;
    private bool _enabled = true, _allowPrivate;
    private bool _pendingRemoval, _pendingDisable, _saveFailed, _keySaved;
    private DateTime _retrySaveAt;
    private List<PushDevice> _devices = new();
    private readonly ECDsa _vapid = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly Dictionary<string, (string Header, DateTimeOffset Renew)> _jwts = new();
    private readonly Dictionary<string, Burst> _bursts = new();
    private readonly Dictionary<string, Flight> _flights = new();
    private readonly Dictionary<(string Kind, string? Camera), HealthCondition> _health = new();
    private readonly Dictionary<string, SemaphoreSlim> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _seen = new();
    private readonly Dictionary<string, Queue<DateTime>> _actions = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _sending = new(32);

    /// <summary>Set once the accounts exist; nothing is sent before.</summary>
    public UserStore? Users { get; set; }
    public string ServerName { get; set; } = "Neolink.NET server";
    /// <summary>The self-test waits on deliveries through this.</summary>
    internal Action<string, string?>? Delivered { get; set; }
    internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    public PushService(string stateDir, SecretProtector? protector, RecordingSettings? recording, PushNet? net = null)
    {
        _file = Path.Combine(stateDir, "push.json");
        _protector = protector;
        _recording = recording;
        _net = net ?? new PushNet();
        _http = _net.CreateClient(() => AllowPrivate);
        _topicKey = protector?.DeriveSubKey("neolink-push-topic-v1") ?? RandomNumberGenerator.GetBytes(32);
        bool save = false;
        try
        {
            var model = File.Exists(_file)
                ? JsonSerializer.Deserialize<FileModel>(File.ReadAllText(_file), JsonOpts) ?? new FileModel()
                : null;
            save = model == null;
            model ??= new FileModel();
            _enabled = model.Enabled;
            _allowPrivate = model.AllowPrivate;
            byte[]? key = null;
            bool lost = false;
            if (model.ProtectedVapidKey is { Length: > 0 } sealedKey)
            {
                if (_protector?.Unprotect(sealedKey) is { } plain) key = Convert.FromBase64String(plain);
                else
                {
                    // Left as it is until something new is saved, as notifications.json is.
                    lost = true;
                    Log.Warn("push.json: the phone alert key cannot be decrypted with this secret key " +
                             $"({SecretProtector.KeyEnvVar} or secret.key changed): phones have to turn alerts on again");
                }
            }
            else if (model.VapidKey is { Length: > 0 } plainKey) key = Convert.FromBase64String(plainKey);
            else save = true;
            if (key != null)
            {
                _vapid.ImportPkcs8PrivateKey(key, out _);
                _keySaved = true;
            }
            // Subscriptions are made for one key: with a new key the old devices are useless.
            if (!lost && key != null) _devices = model.Devices.Select(Open).OfType<PushDevice>().ToList();
            if (CanProtect && (model.VapidKey != null || model.Devices.Any(d => d.Endpoint != null))) save = !lost;
        }
        catch (Exception ex)
        {
            _loadFailed = true;
            _enabled = false;
            _devices = new();
            Log.Error($"push.json unreadable ({ex.Message}); phone alerts are off until it is repaired or removed");
        }
        if (save && !_loadFailed) TrySaveLocked();
    }

    private PushDevice? Open(FileDevice f)
    {
        var endpoint = f.ProtectedEndpoint != null ? _protector?.Unprotect(f.ProtectedEndpoint) : f.Endpoint;
        var auth = f.ProtectedAuth != null ? _protector?.Unprotect(f.ProtectedAuth) : f.Auth;
        if (endpoint == null || auth == null || f.Session == null || f.Id.Length == 0)
        {
            Log.Warn($"push.json: device {f.Id} cannot be read and is left out");
            return null;
        }
        return new PushDevice
        {
            Id = f.Id, User = f.User, Name = f.Name, Endpoint = endpoint, P256dh = f.P256dh, Auth = auth,
            Cameras = f.Cameras, Kinds = f.Kinds, HealthAlerts = f.HealthAlerts, Session = f.Session,
            CreatedUtc = f.CreatedUtc, LastSentUtc = f.LastSentUtc,
        };
    }

    // ------------------------------------------------------------------ settings

    public bool Enabled { get { lock (_gate) return _enabled && !_loadFailed; } }
    public bool AllowPrivate { get { lock (_gate) return _allowPrivate; } }
    public bool Broken => _loadFailed;

    public bool SetSettings(bool? enabled, bool? allowPrivate)
    {
        lock (_gate)
        {
            if (_loadFailed) throw new InvalidOperationException("push.json is unreadable");
            var previous = (_enabled, _allowPrivate);
            _enabled = enabled ?? _enabled;
            _allowPrivate = allowPrivate ?? _allowPrivate;
            if (TrySaveLocked())
            {
                if (!_enabled) CancelHealthLocked(null, null);
                return true;
            }
            (_enabled, _allowPrivate) = previous;
            if (enabled == false && _enabled)
            {
                _enabled = false;
                _pendingDisable = true;
                CancelHealthLocked(null, null);
            }
            return false;
        }
    }

    /// <summary>The VAPID public key (base64url, uncompressed point): the applicationServerKey clients subscribe with.</summary>
    public string PublicKey => System.Buffers.Text.Base64Url.EncodeToString(WebPush.PublicPoint(_vapid.ExportParameters(false)));

    // ------------------------------------------------------------------ devices

    public List<PushDevice> DevicesOf(string? user)
    {
        Sweep();
        lock (_gate) return _devices.Where(d => user == null || Same(d.User, user)).ToList();
    }

    public int Count { get { lock (_gate) return _devices.Count; } }

    /// <summary>Adds the device, or updates the account's device with the same endpoint. Status 200 or the error's.</summary>
    public async Task<(PushDevice? Device, int Status, string? Error)> RegisterAsync(UserStore.SessionRef session,
        PushRegistration r, CancellationToken ct)
    {
        if (_loadFailed) return (null, 503, "push.json is unreadable on the server");
        if (!Enabled) return (null, 403, "phone alerts are switched off on this server");
        if (PushNet.CheckUrl(r.Endpoint, out var uri) is { } bad) return (null, 400, bad);
        var p256dh = WebPush.FromBase64Url(r.P256dh);
        var auth = WebPush.FromBase64Url(r.Auth);
        try { if (p256dh == null) throw new ArgumentException(); WebPush.PublicParameters(p256dh); }
        catch (Exception) { return (null, 400, "p256dh must be the device's P-256 public key (65 bytes, base64url)"); }
        if (auth?.Length != 16) return (null, 400, "auth must be the device's 16-byte secret (base64url)");
        var name = string.IsNullOrWhiteSpace(r.Name) ? "Device" : r.Name.Trim();
        if (name.Length > 64 || name.Any(char.IsControl)) return (null, 400, "name must be at most 64 printable characters");
        List<string>? kinds = null;
        if (r.Kinds != null)
        {
            kinds = r.Kinds.Select(k => k?.Trim().ToLowerInvariant() ?? "").Distinct().ToList();
            if (kinds.Count == 0 || kinds.Any(k => !CameraRecordingSettings.KnownLabels.Contains(k)))
                return (null, 400, "kinds must be one or more of: " + string.Join(", ", CameraRecordingSettings.KnownLabels));
        }
        if (r.Cameras is { Count: 0 or > 100 }) return (null, 400, "cameras must name 1 to 100 cameras, or be left out for all");
        if (!TakeAction(session.User)) return (null, 429, "too many changes: try again in a few minutes");
        try { await _net.VettedAsync(uri!.Host, AllowPrivate, ct).ConfigureAwait(false); }
        catch (PushRefusedException ex) { return (null, 400, ex.Message); }

        lock (_gate)
        {
            if (!_enabled) return (null, 403, "phone alerts are switched off on this server");
            if (Users?.LiveUser(session) == null) return (null, 401, "authentication required");
            int at = _devices.FindIndex(d => Same(d.User, session.User) && d.Endpoint == uri!.AbsoluteUri);
            var previous = at < 0 ? null : _devices[at];
            if (previous == null)
            {
                if (_devices.Count(d => Same(d.User, session.User)) >= MaxPerAccount)
                    return (null, 409, $"this account already has {MaxPerAccount} devices: remove one first");
                if (_devices.Count >= MaxDevices) return (null, 409, "this server has too many devices");
            }
            var publicKey = r.P256dh!.TrimEnd('=');
            var authKey = r.Auth!.TrimEnd('=');
            var sameHealthRegistration = previous is { HealthAlerts: true } && r.HealthAlerts
                && previous.Session == session && previous.P256dh == publicKey && previous.Auth == authKey;
            var device = new PushDevice
            {
                Id = previous?.Id ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
                User = previous?.User ?? session.User,
                Endpoint = uri!.AbsoluteUri,
                P256dh = publicKey,
                Auth = authKey,
                Name = name,
                Cameras = r.Cameras?.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Kinds = kinds,
                HealthAlerts = r.HealthAlerts,
                HealthRegistration = sameHealthRegistration ? previous!.HealthRegistration : new object(),
                Session = session,
                CreatedUtc = previous?.CreatedUtc ?? DateTime.UtcNow,
                LastSentUtc = previous?.LastSentUtc,
            };
            if (previous == null) _devices.Add(device);
            else _devices[at] = device;
            if (!TrySaveLocked())
            {
                if (previous == null) _devices.RemoveAt(_devices.Count - 1);
                else _devices[at] = previous;
                return (null, 503, NotSaved);
            }
            if (previous == null) Log.Info($"Phone alerts: device {device.Id} added for '{session.User}'");
            if (_flights.TryGetValue(device.Id, out var f))
                (f.PausedUntil, f.Unanswered, f.Failures) = (default, 0, 0); // a fresh start
            return (device, 200, null);
        }
    }

    /// <summary>Removes one device; with a <paramref name="user"/>, only that account's.</summary>
    public bool Remove(string id, string? user) => Remove(id, user, out _);

    public bool Remove(string id, string? user, out bool saved)
    {
        lock (_gate)
        {
            saved = false;
            var device = _devices.FirstOrDefault(d => d.Id == id && (user == null || Same(d.User, user)));
            if (device == null) return false;
            RemoveLocked(device);
            saved = TrySaveLocked();
            return true;
        }
    }

    /// <summary>Removes the devices whose session has ended (signed out, password changed, account gone, expired).</summary>
    public void Sweep()
    {
        var users = Users;
        if (users == null || !users.Readable) return; // an unreadable account list proves nothing gone
        lock (_gate)
        {
            for (int i = _devices.Count - 1; i >= 0; i--)
            {
                var d = _devices[i];
                if (users.LiveUser(d.Session) != null) continue;
                RemoveLocked(d);
                Log.Info($"Phone alerts: device {d.Id} of '{d.User}' removed, as its session ended");
            }
            RetrySaveLocked();
        }
    }

    public void Flush()
    {
        lock (_gate)
            if (_pendingRemoval || _pendingDisable) TrySaveLocked();
    }

    private void RetrySaveLocked()
    {
        if ((_pendingRemoval || _pendingDisable) && UtcNow() >= _retrySaveAt) TrySaveLocked();
    }

    private void RemoveLocked(PushDevice d)
    {
        _devices.Remove(d);
        _flights.Remove(d.Id);
        foreach (var condition in _health.Values) condition.Current?.Devices.Remove(d.Id);
        foreach (var key in _bursts.Keys.Where(k => k.StartsWith(d.Id + "\n", StringComparison.Ordinal)).ToList()) _bursts.Remove(key);
        _pendingRemoval = true;
    }

    /// <summary>Whether the device is paused after it stopped answering.</summary>
    internal bool Paused(string id)
    {
        lock (_gate) return _flights.TryGetValue(id, out var f) && f.PausedUntil > UtcNow();
    }

    internal bool HasHealthDevices
    {
        get
        {
            if (Users is not { Enabled: true } users) return false;
            lock (_gate) return _enabled && _devices.Any(d => d.HealthAlerts && users.LiveUser(d.Session) != null);
        }
    }

    internal void ReportHealth(string kind, bool active, string? camera = null)
    {
        if (Users is not { Enabled: true } users) return;
        lock (_gate)
        {
            if (!_enabled) return;
            var key = (kind, camera);
            if (!_health.TryGetValue(key, out var condition))
            {
                if (!active) return;
                _health[key] = condition = new HealthCondition(camera);
            }

            if (!active)
            {
                if (condition.Current is not { } current) return;
                condition.Current = null;
                var recovery = EncodeHealth(kind, true, camera);
                foreach (var d in _devices)
                    if (current.Devices.TryGetValue(d.Id, out var delivery)
                        && (delivery.WarningPending || delivery.LastAccepted != null)
                        && delivery.Registration == d.HealthRegistration && CanReceiveHealth(d, users, camera))
                        QueueLocked(d, new Message(recovery, Topic: null, Health: delivery, Recovery: true));
                return;
            }

            var incident = condition.Current ??= new HealthIncident(EncodeHealth(kind, false, camera));
            var now = UtcNow();
            byte[]? reminder = null;
            foreach (var d in _devices)
            {
                if (!CanReceiveHealth(d, users, camera)) continue;
                if (!incident.Devices.TryGetValue(d.Id, out var delivery) || delivery.Registration != d.HealthRegistration)
                    incident.Devices[d.Id] = delivery = new HealthDelivery(condition, d.HealthRegistration);
                if (delivery.WarningPending || (delivery.LastAccepted is { } last && now - last < Notifier.RemindEvery))
                    continue;
                var payload = delivery.LastAccepted == null ? incident.Warning
                    : delivery.Reminder ??= reminder ??= EncodeHealth(kind, false, camera);
                delivery.WarningPending = QueueLocked(d, new Message(payload, Topic: null, Health: delivery));
            }
        }
    }

    internal void CancelHealth(string? kind = null, string? camera = null)
    {
        lock (_gate) CancelHealthLocked(kind, camera);
    }

    private void CancelHealthLocked(string? kind, string? camera)
    {
        if (camera != null)
        {
            if (_health.Remove((kind!, camera), out var condition)) condition.Cancelled = true;
            return;
        }
        foreach (var key in _health.Keys.Where(k => kind == null || k.Kind == kind).ToArray())
        {
            _health[key].Cancelled = true;
            _health.Remove(key);
        }
    }

    private static byte[] EncodeHealth(string kind, bool recovery, string? camera) =>
        JsonSerializer.SerializeToUtf8Bytes(new HealthPayload(1, "health", Guid.NewGuid().ToString("N"), kind, recovery, camera),
            JsonSerializerOptions.Web);

    private static bool CanReceiveHealth(PushDevice device, UserStore users, string? camera) =>
        device.HealthAlerts && users.LiveUser(device.Session) is { } owner && MayReceiveHealthCamera(device, owner, camera);

    private static bool MayReceiveHealthCamera(PushDevice device, UserRecord owner, string? camera) =>
        camera == null || (owner.MaySee(camera) && (device.Cameras == null
            || device.Cameras.Contains(camera, StringComparer.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------ events

    public void OnEventStarted(EventRecord rec) => Consider(rec);

    /// <summary>An event a device's kinds turned away may match once a label arrives.</summary>
    public void OnEventLabelsAdded(EventRecord rec) => Consider(rec);

    public void OnEventClosed(EventRecord rec)
    {
        lock (_gate) _seen.Remove(rec.Id);
    }

    private void Consider(EventRecord rec)
    {
        try
        {
            var users = Users;
            if (users is not { Enabled: true } || !Enabled) return;
            var labels = rec.Labels.ToList();
            // The camera's notification types, as for email and webhook.
            if (_recording?.Get(rec.Camera).NotifiesFor(labels) == false) return;
            Sweep();
            var now = DateTime.UtcNow;
            lock (_gate)
            {
                if (_seen.Count > 2000) _seen.Clear();
                if (!_seen.TryGetValue(rec.Id, out var seen)) _seen[rec.Id] = seen = new HashSet<string>();
                foreach (var d in _devices)
                {
                    if (d.Cameras != null && !d.Cameras.Contains(rec.Camera, StringComparer.OrdinalIgnoreCase)) continue;
                    if (d.Kinds != null && !labels.Any(d.Kinds.Contains)) continue;
                    // Checked at sending: a camera taken from the account stops its alerts at once.
                    if (users.LiveUser(d.Session) is not { } owner || !owner.MaySee(rec.Camera)) continue;
                    if (!seen.Add(d.Id)) continue;
                    var key = d.Id + "\n" + rec.Camera;
                    if (!_bursts.TryGetValue(key, out var b)) _bursts[key] = b = new Burst();
                    if (now - b.Last >= CollapseWindow && !b.Scheduled)
                    {
                        b.Last = now;
                        QueueLocked(d, new Message(EventPayload(rec, labels, 1), rec.Camera));
                        continue;
                    }
                    b.Pending++;
                    b.Latest = EventPayload(rec, labels, b.Pending);
                    if (b.Scheduled) continue;
                    b.Scheduled = true;
                    var wait = b.Last + CollapseWindow - now;
                    var (id, camera) = (d.Id, rec.Camera);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            if (wait > TimeSpan.Zero) await Task.Delay(wait).ConfigureAwait(false);
                            Flush(id, camera, key);
                        }
                        catch (Exception ex) { Log.Warn($"Phone alerts: a merged alert failed: {Log.Flatten(ex)}"); }
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"{rec.Camera}: phone alert skipped after an unexpected error: {Log.Flatten(ex)}");
        }
    }

    private void Flush(string id, string camera, string key)
    {
        var users = Users;
        lock (_gate)
        {
            if (!_bursts.TryGetValue(key, out var b)) return;
            b.Scheduled = false;
            var payload = b.Latest;
            b.Pending = 0;
            b.Latest = null;
            var d = _devices.FirstOrDefault(x => x.Id == id);
            if (payload == null || d == null || !_enabled || users?.LiveUser(d.Session) is not { } owner || !owner.MaySee(camera)) return;
            b.Last = DateTime.UtcNow;
            QueueLocked(d, new Message(payload, camera));
        }
    }

    /// <summary>The message: what happened, never a picture, an address or a token.</summary>
    private byte[] EventPayload(EventRecord rec, List<string> labels, int count)
    {
        var kind = CameraRecordingSettings.KnownLabels.FirstOrDefault(labels.Contains) ?? labels.FirstOrDefault() ?? "motion";
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            v = 1,
            type = "event",
            id = rec.Id,
            camera = rec.Camera,
            kind,
            labels = labels.Take(8),
            start = rec.StartUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"),
            server = Server,
            count,
        });
    }

    private string Server => (string.IsNullOrWhiteSpace(ServerName) ? "Neolink.NET server" : ServerName) is var s && s.Length > 64 ? s[..64] : s;

    /// <summary>Starts the device's delivery, or leaves the message as the next one when a request is still out.</summary>
    private bool QueueLocked(PushDevice d, Message message)
    {
        if (!_flights.TryGetValue(d.Id, out var f)) _flights[d.Id] = f = new Flight();
        if (f.PausedUntil > UtcNow()) return false;
        if (f.Busy)
        {
            if (message.Health != null)
            {
                if (f.Waiting.Count(w => w.Health != null) >= MaxWaitingHealth) return false;
                f.Waiting.Add(message);
                return true;
            }
            int at = f.Waiting.FindIndex(w => w.Topic == message.Topic);
            if (at >= 0) f.Waiting[at] = message; // it carries the count
            else f.Waiting.Add(message);
            return true;
        }
        f.Busy = true;
        _ = Task.Run(() => FlyAsync(d, f, message));
        return true;
    }

    /// <summary>Sends, then whatever arrived meanwhile; the first result is returned.</summary>
    private async Task<string?> FlyAsync(PushDevice d, Flight f, Message message, CancellationToken ct = default)
    {
        string? first = null;
        bool isFirst = true;
        while (true)
        {
            string? error;
            try { error = await DeliverAsync(d, f, message, ct).ConfigureAwait(false); }
            catch (Exception ex)
            {
                error = "unexpected error";
                lock (_gate) CompleteHealthWarning(message, now: null);
                Log.Warn($"Phone alert to device {d.Id} failed: {Log.Flatten(ex)}");
            }
            if (isFirst) (first, isFirst) = (error, false);
            lock (_gate)
            {
                if (f.Waiting.Count > 0 && f.PausedUntil <= UtcNow()
                    && _devices.FirstOrDefault(x => x.Id == d.Id) is { } current)
                {
                    d = current;
                    message = f.Waiting[0];
                    f.Waiting.RemoveAt(0);
                    ct = default;
                    continue;
                }
                foreach (var abandoned in f.Waiting) CompleteHealthWarning(abandoned, now: null);
                f.Waiting.Clear();
                f.Busy = false;
                return first;
            }
        }
    }

    private static void CompleteHealthWarning(Message message, DateTime? now)
    {
        if (message is not { Health: { } delivery, Recovery: false }) return;
        delivery.WarningPending = false;
        if (now == null) return;
        delivery.LastAccepted = now;
        delivery.Reminder = null;
    }

    // ------------------------------------------------------------------ delivery

    /// <summary>Sends a test message to one of the account's devices. The answer says only whether it went.</summary>
    public async Task<(int Status, string? Error)> TestAsync(string user, string id, CancellationToken ct)
    {
        PushDevice? d;
        Flight? f = null;
        lock (_gate)
        {
            d = _devices.FirstOrDefault(x => x.Id == id && Same(x.User, user));
            if (d != null && !_flights.TryGetValue(d.Id, out f)) _flights[d.Id] = f = new Flight();
        }
        if (d == null) return (404, "unknown device");
        if (!Enabled) return (403, "phone alerts are switched off on this server");
        bool Blocked() => f!.Busy || f.PausedUntil > UtcNow();
        lock (_gate) if (Blocked()) return (502, NotTaken); // not counted: nothing was sent
        if (!TakeAction(user)) return (429, "too many tests: try again in a few minutes");
        lock (_gate)
        {
            if (Blocked()) return (502, NotTaken);
            f!.Busy = true;
        }
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            v = 1,
            type = "test",
            server = Server,
            time = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        });
        var error = await FlyAsync(d, f, new Message(payload, "test"), ct).ConfigureAwait(false);
        return error == null ? (200, null) : (502, NotTaken);
    }

    private const string Gone = "the push service no longer knows this device: it was removed";
    private const string NoLongerActive = "this device is no longer active";

    /// <summary>One POST to the push service; null on success, else why not. Keeps the device's health.</summary>
    private async Task<string?> DeliverAsync(PushDevice d, Flight f, Message message, CancellationToken ct)
    {
        string? error;
        bool unanswered;
        // Per push host first: one host that never answers holds its own slots, not everyone's.
        var host = HostGate(d);
        await host.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _sending.WaitAsync(ct).ConfigureAwait(false);
            try { (error, unanswered) = await PostAsync(d, message, ct).ConfigureAwait(false); }
            finally { _sending.Release(); }
        }
        finally { host.Release(); }

        var now = UtcNow();
        lock (_gate)
        {
            CompleteHealthWarning(message, error == null ? now : null);
            // An old delivery result does not apply to a device that has since re-registered.
            if (_devices.Contains(d))
            {
                if (error == null)
                {
                    d.LastSentUtc = now;
                    f.Unanswered = f.Failures = 0;
                }
                else if (error == Gone)
                {
                    RemoveLocked(d);
                    RetrySaveLocked();
                    Log.Info($"Phone alerts: device {d.Id} removed, as its push service no longer knows it");
                }
                else if (error != NoLongerActive)
                {
                    if (f.Failures == 0 || now - f.LastFailure > MaxFailureGap)
                    {
                        f.FirstFailure = now;
                        f.Failures = 0;
                    }
                    f.LastFailure = now;
                    f.Failures++;
                    f.Unanswered = unanswered ? f.Unanswered + 1 : 0;
                    if (f.Unanswered >= PauseAfterTimeouts)
                    {
                        f.Unanswered = 0;
                        f.PausedUntil = now + Pause;
                        Log.Warn($"Phone alerts: device {d.Id} ({d.Host}) paused for {Pause.TotalMinutes:0} minutes, as its push service does not answer");
                    }
                    if (f.Failures >= MinFailures && now - f.FirstFailure >= GiveUpAfter)
                    {
                        RemoveLocked(d);
                        RetrySaveLocked();
                        Log.Warn($"Phone alerts: device {d.Id} removed after a day of failed alerts");
                    }
                }
            }
        }
        if (error != null && error != Gone && error != NoLongerActive)
            Log.Warn($"Phone alert to device {d.Id} ({d.Host}) failed: {error}");
        Delivered?.Invoke(d.Id, error);
        return error;
    }

    private SemaphoreSlim HostGate(PushDevice d)
    {
        var key = Uri.TryCreate(d.Endpoint, UriKind.Absolute, out var u) ? u.Authority : "";
        lock (_gate)
        {
            if (!_hosts.TryGetValue(key, out var gate))
            {
                if (_hosts.Count > 2 * MaxDevices) _hosts.Clear(); // only reachable with churn; the slots heal
                _hosts[key] = gate = new SemaphoreSlim(PerHost);
            }
            return gate;
        }
    }

    /// <summary>The error (null = taken), and whether the push service failed to answer at all.</summary>
    private async Task<(string? Error, bool Unanswered)> PostAsync(PushDevice d, Message message, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SendTimeout);
        try
        {
            if (PushNet.CheckUrl(d.Endpoint, out var uri) is { } bad) return (bad, false);
            var body = WebPush.Encrypt(message.Payload, WebPush.FromBase64Url(d.P256dh)!, WebPush.FromBase64Url(d.Auth)!);
            using var req = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new ByteArrayContent(body) };
            req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            req.Content.Headers.ContentEncoding.Add("aes128gcm");
            req.Headers.TryAddWithoutValidation("TTL", TtlSeconds.ToString());
            req.Headers.TryAddWithoutValidation("Urgency", "high");
            // Health alerts have no Topic, so the push service cannot merge them.
            if (message.Topic is { } topic) req.Headers.TryAddWithoutValidation("Topic", TopicOf(topic));
            req.Headers.TryAddWithoutValidation("Authorization", Vapid(uri!));
            Task<HttpResponseMessage> sending;
            lock (_gate)
            {
                if (!_enabled || !_devices.Contains(d) || Users?.LiveUser(d.Session) is not { } owner
                    || (message.Health is { } health && (!d.HealthAlerts || health.Condition.Cancelled
                        || health.Registration != d.HealthRegistration || (message.Recovery && health.LastAccepted == null)
                        || !MayReceiveHealthCamera(d, owner, health.Condition.Camera))))
                    return (NoLongerActive, false);
                sending = _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            }
            using var res = await sending.ConfigureAwait(false);
            int code = (int)res.StatusCode;
            if (code is >= 200 and < 300) return (null, false);
            if (code is 404 or 410) return (Gone, false);
            if (code is >= 300 and < 400) return ($"the push service answered HTTP {code} (a redirect, not followed)", false);
            return ($"the push service answered HTTP {code}", false);
        }
        catch (Exception ex) when (Unwrap<PushRefusedException>(ex) is { } refused)
        {
            return (refused.Message, false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ("the push service did not answer in time", true);
        }
        catch (HttpRequestException ex)
        {
            return ($"could not reach the push service ({ex.HttpRequestError})", true);
        }
    }

    private static T? Unwrap<T>(Exception? ex) where T : Exception
    {
        for (; ex != null; ex = ex.InnerException) if (ex is T t) return t;
        return null;
    }

    /// <summary>RFC 8030 Topic: at most 32 base64url characters, keyed so it does not name the camera.</summary>
    private string TopicOf(string text) =>
        System.Buffers.Text.Base64Url.EncodeToString(HMACSHA256.HashData(_topicKey, Encoding.UTF8.GetBytes(text)))[..22];

    private string Vapid(Uri endpoint)
    {
        var audience = WebPush.Origin(endpoint);
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (_jwts.TryGetValue(audience, out var cached) && cached.Renew > now) return cached.Header;
            var header = WebPush.VapidHeader(_vapid, audience, Contact, now.AddHours(12));
            if (_jwts.Count > 100) _jwts.Clear();
            _jwts[audience] = (header, now.AddHours(11));
            return header;
        }
    }

    // ------------------------------------------------------------------ plumbing

    private bool TakeAction(string user)
    {
        var now = DateTime.UtcNow;
        lock (_gate)
        {
            if (!_actions.TryGetValue(user, out var q)) _actions[user] = q = new Queue<DateTime>();
            while (q.Count > 0 && now - q.Peek() > RateWindow) q.Dequeue();
            if (q.Count >= RateActions) return false;
            q.Enqueue(now);
            return true;
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private bool CanProtect => _protector is { KeySource: not "ephemeral" };

    private bool TrySaveLocked()
    {
        try
        {
            SaveLocked();
            _keySaved = true;
            _pendingRemoval = _pendingDisable = _saveFailed = false;
            _retrySaveAt = default;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (!_saveFailed)
            {
                var key = _keySaved ? "" : " The phone alert key lasts only for this run unless a later save succeeds.";
                var removed = _pendingRemoval ? " Removed devices may remain on disk until a save succeeds." : "";
                Log.Warn($"Cannot write push.json ({Log.Flatten(ex)}).{key}{removed}");
            }
            _saveFailed = true;
            _retrySaveAt = UtcNow().AddMinutes(1);
            return false;
        }
    }

    private void SaveLocked()
    {
        string? Seal(string plain) => CanProtect ? _protector!.Protect(plain) : null;
        string? Plain(string plain) => CanProtect ? null : plain;
        var key = Convert.ToBase64String(_vapid.ExportPkcs8PrivateKey());
        var model = new FileModel
        {
            Enabled = _enabled,
            AllowPrivate = _allowPrivate,
            ProtectedVapidKey = Seal(key),
            VapidKey = Plain(key),
            Devices = _devices.Select(d => new FileDevice
            {
                Id = d.Id, User = d.User, Name = d.Name, Host = d.Host,
                ProtectedEndpoint = Seal(d.Endpoint), ProtectedAuth = Seal(d.Auth),
                Endpoint = Plain(d.Endpoint), Auth = Plain(d.Auth),
                P256dh = d.P256dh, Cameras = d.Cameras, Kinds = d.Kinds, HealthAlerts = d.HealthAlerts,
                Session = d.Session, CreatedUtc = d.CreatedUtc, LastSentUtc = d.LastSentUtc,
            }).ToList(),
        };
        Neolink.Config.PrivateFile.Write(_file, JsonSerializer.Serialize(model, JsonOpts));
    }
}
