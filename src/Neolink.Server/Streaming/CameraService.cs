// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Threading.Channels;
using Neolink.Config;
using Neolink.Media;
using Neolink.Protocol;

namespace Neolink.Streaming;

/// <summary>A source of the live, logged-in camera session of one stream service.</summary>
public interface ILiveCameraSource
{
    string Name { get; }

    /// <summary>The current logged-in session, or null while (re)connecting.</summary>
    IBcCamera? LiveCamera { get; }

    /// <summary>Told when some OTHER path proved this is a battery camera (the
    /// capability sweep, which probes with a longer budget than the one short
    /// login-time query). Without it a slow camera that misses that query is
    /// treated as mains for the whole session: mains idle grace, no battery
    /// reading. Default: ignore, for sources that have no such state.</summary>
    void BatteryDetected() { }

    /// <summary>Told when an ability flag shows more lenses than the login reply counted. Default: ignore.</summary>
    void LensesDetected(int lenses) { }

    /// <summary>True while this source is deliberately offline so a battery camera
    /// can sleep (sleep-friendly + parked). While EVERY source of a camera says so,
    /// background pollers (camera-HTTP reads, ONVIF discovery, Wi-Fi warms) must
    /// not touch the network for it: nothing can answer, and the traffic itself
    /// keeps the camera's radio out of power-save, seen live as ping-flat runs
    /// that faked wake edges. Default: never quiet.</summary>
    bool NetworkQuiet => false;

    /// <summary>The camera's standing sleep policy (battery-powered, no always_on).
    /// Consumers use it to tailor messaging: e.g. "no HTTP API" is the normal
    /// state of a battery model, not an outage. Default: mains-like.</summary>
    bool SleepFriendly => false;

    /// <summary>True once the camera has answered a battery query. Default: mains.</summary>
    bool BatteryPowered => false;

    /// <summary>The lamp as this session's camera last pushed it (msg 291). Default: nothing seen.</summary>
    LampState? Lamp => null;
}

/// <summary>A lamp state and the tick (Environment.TickCount64) it was learned at.</summary>
public sealed record LampState(bool On, long At);

/// <summary>
/// Owns the connection to one camera stream (main/sub/extern): connects, logs in,
/// starts the video stream, demuxes media frames into the hub, and reconnects
/// with exponential backoff on failure. While streaming, the session is published
/// via <see cref="LiveCamera"/> so control commands can ride the same connection.
/// </summary>
public sealed class CameraService : ILiveCameraSource
{
    private static readonly TimeSpan MinBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan AuthRetryDelay = TimeSpan.FromSeconds(30);
    /// <summary>How recent a viewer's DESCRIBE/init attempt still counts as demand.</summary>
    private static readonly TimeSpan DemandWindow = TimeSpan.FromSeconds(20);
    /// <summary>How long a sleep-friendly stream keeps running after the last viewer
    /// leaves. Short on purpose: every second past the last viewer is a second the
    /// camera is held awake for nobody.</summary>
    private static readonly TimeSpan IdleGrace = TimeSpan.FromSeconds(30);
    /// <summary>Battery cameras get an aggressive idle linger: every awake second
    /// costs charge. Active motion counts as demand (see
    /// <see cref="MotionDemandHold"/>), so event clips still run to their natural
    /// end before this timer starts; a viewer coming back inside these 10 s reuses
    /// the warm session anyway, so a longer linger buys nothing.</summary>
    private static readonly TimeSpan BatteryIdleGrace = TimeSpan.FromSeconds(10);
    /// <summary>Battery cameras also get a much shorter DEMAND window: a mere
    /// stream-open attempt holds a mains camera for 20 s, but on a battery model
    /// the ask either turns into an attached viewer within seconds (ViewerCount
    /// takes over) or it was a stray page load that must not keep the camera up.</summary>
    private static readonly TimeSpan BatteryDemandWindow = TimeSpan.FromSeconds(5);
    /// <summary>How long after the last ACTIVE motion push the session still counts
    /// as in-demand on a sleep-friendly camera: covers the recorder's post-roll
    /// (post_seconds, default 8) so a wake-capture clip isn't cut short, without
    /// letting the recorder hold a battery camera awake around the clock.</summary>
    private static readonly TimeSpan MotionDemandHold = TimeSpan.FromSeconds(10);
    /// <summary>How long a wake-opened session that has NOT seen a detection yet is
    /// held before the idle release may act. The camera starts capturing BEFORE it
    /// classifies and phones home, its detection push to us measured up to ~25 s
    /// late, so the ~10 s idle grace routinely dropped the session one push short
    /// of confirming, and the tentative footage was discarded mid-event (live
    /// 2026-07-22). 30 s covers the measured worst case and matches the event
    /// confirmation window. A fresh router hint during the session restarts it.
    /// Scan-opened sessions release early on the first detection (MotionDemandHold
    /// takes over); hint-opened sessions record the full window: see
    /// WakeLingerActive.</summary>
    private static readonly TimeSpan WakeSessionLinger = TimeSpan.FromSeconds(30);
    /// <summary>Wake-capture ping cadence while the camera still reads awake or
    /// settling. ICMP is answered by the camera's Wi-Fi module without waking
    /// anything (its power-save sawtooth continues under sustained 1 s pings,
    /// measured), so even this is generous.</summary>
    private static readonly TimeSpan WakeScanInterval = TimeSpan.FromSeconds(3);
    /// <summary>Ping cadence once ARMED (camera asleep): the SAME as unarmed, on
    /// purpose. It was 1 s (faster wake confirmation), but live runs showed flat
    /// RTT runs appearing 6–20 s after every switch to the tighter cadence: the
    /// denser traffic itself plausibly pulling the radio out of power-save and
    /// faking the wake. A steady cadence removes that confound; once a fast
    /// answer arrives the confirm probes burst at <see cref="BurstConfirmInterval"/>,
    /// so the three-sample confirmation lands ~3–5 s after the radio goes flat:
    /// well inside even a short PIR wake, and the recording reaches back to our
    /// connect anyway.</summary>
    private static readonly TimeSpan ArmedScanInterval = TimeSpan.FromSeconds(3);
    /// <summary>Follow-up cadence while an ARMED scan is mid fast-run: one fast
    /// answer has arrived and the detector needs two more to fire. At the steady
    /// 3 s cadence the whole confirmation spans ~7–9 s, which misses short wakes:
    /// a camera that idles awake with its radio in power-save (sawtooth, reads
    /// asleep) answers a fresh PIR trigger with only a brief flat blip, a push
    /// upload, a few seconds, and a live miss (2026-07-22 06:27) showed exactly
    /// that gap. Bursting the two confirm probes at 1 s shrinks the window to
    /// ~3–5 s. This cannot recreate the sustained-1 s-cadence false wakes: a fast
    /// answer means the radio is ALREADY out of power-save, so the burst probes
    /// nothing that was sleeping, and the moment the run breaks the cadence falls
    /// back to steady.</summary>
    private static readonly TimeSpan BurstConfirmInterval = TimeSpan.FromSeconds(1);
    /// <summary>Quiet beat after parking before the scan starts: long enough for
    /// the session teardown to drain. The scan itself is non-waking, so this no
    /// longer needs to cover the camera's whole descent into sleep.</summary>
    private static readonly TimeSpan WakeSettleWindow = TimeSpan.FromSeconds(15);
    /// <summary>Ping timeout for the wake scan. The measured power-save sawtooth
    /// tops out under 1 s; anything past 2 s is a genuine miss.</summary>
    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(2);
    /// <summary>Timeout for the LEGACY transport probe (UDP discovery / TCP
    /// connect), used only when ICMP is blocked outright on the network. Generous:
    /// measured against a live Argus Solar, awake discovery answers ranged 211 ms
    /// to 1.9 s, and 4.9 s while the SoC boots from a PIR wake.</summary>
    private static readonly TimeSpan WakeProbeTimeout = TimeSpan.FromSeconds(6);
    /// <summary>Cadence of the legacy transport probe on ICMP-blocked networks:
    /// sparse, because unlike ping it CAN disturb a sleeping camera.</summary>
    private static readonly TimeSpan LegacyProbeInterval = TimeSpan.FromSeconds(60);

    private readonly CameraConfig _config;
    private readonly StreamKind _kind;
    private readonly IMediaSink _hub;
    private readonly IStreamHub? _demandHub; // same hub, viewer-demand view (null in tests)
    private readonly TimeSpan _startupDelay;

    /// <summary>AI tokens the pipeline knows how to normalize (see EventRecorder.LabelsOf).</summary>
    private static readonly HashSet<string> KnownAiTypes = new(StringComparer.Ordinal)
    {
        "people", "person", "face", "vehicle", "car", "dog_cat", "animal", "pet",
        "package", "visitor", "doorbell",
        // Reolink's "motion, no AI class" bucket (battery cams report PIR wakes as it)
        "other",
        // Crying-sound detection (indoor cams, e.g. E1 series): "cry" confirmed
        // from an E1 Pro; the other spellings are guesses at firmware variants.
        "cry", "baby_cry", "babycry",
        // Perimeter protection (line/zone crossing) token spellings seen or expected
        "crossline", "cross_line", "tripwire", "intrude", "intrusion", "region",
        "perimeter", "linger", "loiter", "loitering",
        // Object left behind / taken away (firmware rule names)
        "legacy", "loss",
    };
    private readonly HashSet<string> _reportedAiTypes = new(StringComparer.Ordinal);
    private volatile IBcCamera? _live;
    private volatile bool _batteryPowered;
    private volatile BatteryPush? _battery;
    private volatile int _wifiDbm = int.MinValue; // msg 464 NetInfo pushes; MinValue = none seen
    private volatile string? _netType;            // msg 464 <net_type>: "wifi", "ethernet", …
    private volatile int _sirenOn = -1;    // from msg 547 pushes: -1 unknown, 0 off, 1 on
    private volatile int _privacyOn = -1;  // from msg 623 pushes: -1 unknown, 0 off, 1 on
    private volatile LampState? _lamp;     // from msg 291 pushes; cleared with the session
    private volatile bool _privacyLoop;    // dark + reconnecting: log it once, then quiet the churn
    private volatile bool _parked;
    private volatile bool _suspended;      // user pressed "suspend": hold no connection at all
    private volatile CancellationTokenSource? _activeStream; // the live session's CTS, to interrupt on suspend
    private sealed record LoginWatch(string? Password, TaskCompletionSource<bool> Done);
    private LoginWatch? _loginWatch;                       // a re-login waiting to hear how its password fares
    private volatile string? _loginPassword;               // the password the latest login attempt used
    private volatile bool _relogin;                        // the session was dropped on purpose, to log in again
    private volatile CancellationTokenSource? _authWait;   // the wait after a refused login; a re-login ends it
    private bool _sleepHintLogged;
    private bool _scanLogged; // "wake-capture watching" said once
    /// <summary>The camera resets this second connection at login while a sibling streams: one client at a time.</summary>
    private bool _oneConnection;
    private int _loginResets; // consecutive ones while a sibling streams; one or two are a transient
    private static readonly TimeSpan OneConnectionRetry = TimeSpan.FromMinutes(5);
    private volatile CancellationTokenSource? _oneConnWait; // the current one-connection wait, cut short by a sibling stopping

    /// <summary>15 s doubling per further login reset, capped at 5 min: a transient
    /// clears in under a minute, a true one-client camera settles at the cap.</summary>
    internal static TimeSpan OneConnectionDelay(int loginResets)
    {
        int steps = Math.Clamp(loginResets - 3, 0, 5); // 15 s << 5 is already past the cap
        var d = TimeSpan.FromSeconds(15 << steps);
        return d < OneConnectionRetry ? d : OneConnectionRetry;
    }

    /// <summary>A sibling stream just stopped: its slot is free, so try now instead of waiting out the delay.</summary>
    public void SiblingStopped()
    {
        if (!_oneConnection) return;
        try { _oneConnWait?.Cancel(); } catch (ObjectDisposedException) { }
    }
    // Wake-capture forensics (issue #44). A "self-wake" that is really OUR probe
    // waking the camera looks identical in the log to a real motion wake, both
    // read "camera woke itself". These carry the evidence that tells them apart
    // from the probe loop into the session that follows.
    private WakeDiag? _wakeDiag;
    // Consecutive wake-scan connects that caught nothing (no detection during
    // the session): each one raises the next park's arming threshold and settle
    // (see WakeRttDetector.ArmThreshold), so misreading an idle-awake camera as
    // asleep can't become a connect loop that never lets it sleep. A real catch
    // resets. Capped so a real-but-quiet camera is never locked out for good.
    private int _fruitlessWakes;
    // Capped LOW: at cap the scan needs 32 clean samples (~96 s) + a 45 s settle,
    // so re-arming is never minutes away, a REAL event during a skeptical park
    // (missed live, 2026-07-22, cap was 4 = up to 6.4 min unarmed) costs footage
    // that skepticism is not entitled to spend.
    private const int MaxWakeSkepticism = 2; // 8→32 samples, 15→45 s settle
    // External wake hint (router syslog / wake-hint API): "the camera itself just
    // called the Reolink push service": event-grade, so a parked wake-capture
    // owner connects on it at once, armed or not (it even covers the re-arming
    // blind window right after a wake, where the ping scan is structurally deaf).
    // Ticks + detail are written from listener threads; the park loop consumes.
    private long _hintTicks;
    private readonly Action<DateTime>? _persistWakeHint;
    private volatile string? _hintDetail;
    private DateTime _lastHintFire;
    /// <summary>Floor between hint-triggered connects. Scaled up by the fruitless-
    /// wake counter (15/30/60 s), so a firewall rule that matches non-event traffic
    /// cannot chain connects that never let the camera sleep: the same guarantee
    /// the scan's adaptive skepticism gives, reached the same way: no detection,
    /// stricter next time; a real catch resets to the floor.</summary>
    private static readonly TimeSpan HintCooldown = TimeSpan.FromSeconds(15);
    /// <summary>How long after the last received hint the router is trusted to be
    /// reporting this camera's event pushes. While trusted, a ping-scan wake edge
    /// with NO hint is treated as the camera's periodic housekeeping and NOT
    /// connected to: router logs (2026-07-22) show the radio waking every 5-14 min
    /// for ~20+ s of p2p re-registration, long enough to fire the scan, with a
    /// pushx call (~4 s after radio-up) present ONLY on real events. Bounded so a
    /// silently broken pipe can never blind the scan: no hint for this long and
    /// scan-only connects resume exactly as before. Hints refresh it; housekeeping
    /// wakes (no push) do not.</summary>
    private readonly TimeSpan _hintTrustWindow;
    private double _lastProbeMs;
    private bool _wakeClipStarted; // one wake clip per session, on the first keyframe
    // "Held awake by …" reporting: when it was last said, and when the current
    // hold began, so a camera that never sleeps says so instead of going quiet.
    private DateTime _lastHoldLog;
    private DateTime _heldSince;
    private static readonly TimeSpan HoldLogEvery = TimeSpan.FromHours(1);
    // Ticks (UTC) of the last ACTIVE motion push seen this session: active
    // detection counts as demand on sleep-friendly cameras so event clips finish
    // before the idle timer starts. Written from the motion watcher task.
    private long _lastMotionActiveTicks;
    // Discovery-probe state per camera NAME (shared across its Main/Sub services,
    // so they don't both sweep). We probe often for a short window, likely to
    // catch a briefly-woken battery camera, then stop for good.
    private sealed class ProbeState { public DateTime First; public DateTime Last; public bool StopLogged; }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ProbeState> _probeState = new();
    private static readonly TimeSpan ProbeEvery = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ProbeWindow = TimeSpan.FromMinutes(15);

    // Following a camera whose IP changed: after two connects in a row that never
    // reached it, ask the LAN for its UID (no credentials) at most this often per camera.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Last, TimeSpan Interval)> _relocate = new();
    // Replaced-camera locate in flight per camera name, shared by its main and sub stream services.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<string?>>> _replacedCheck = new();
    private static readonly TimeSpan RelocateEvery = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RelocateMax = TimeSpan.FromHours(1);

    /// <summary>One look per interval per camera; stamps the attempt when due.</summary>
    internal static bool RelocateDue(string camera, DateTime now)
    {
        bool due = false;
        _relocate.AddOrUpdate(camera, _ => { due = true; return (now, RelocateEvery); },
            (_, s) => { if (now - s.Last < s.Interval) return s; due = true; return (now, s.Interval); });
        return due;
    }

    /// <summary>A miss doubles the interval (2 min → 1 h): a camera that stays down is not swept forever.</summary>
    internal static TimeSpan RelocateMissed(string camera) =>
        _relocate.AddOrUpdate(camera, _ => (DateTime.UtcNow, RelocateEvery),
            (_, s) => (s.Last, s.Interval * 2 > RelocateMax ? RelocateMax : s.Interval * 2)).Interval;

    /// <summary>The camera answered: the next failure starts over at the short interval.</summary>
    internal static void RelocateReset(string camera) => _relocate.TryRemove(camera, out _);
    private static readonly TimeSpan RelocateTimeout = TimeSpan.FromSeconds(6);
    private int _connectFailures;
    private bool _sessionReached;   // the TCP/UDP connect of the current attempt succeeded
    private bool _uidRead;          // msg 114 asked once per service
    private bool _noUidLogged;
    private volatile string? _learnedUid;

    /// <summary>The UID learned at an earlier login (camera-state.json), restored at startup.</summary>
    public string? KnownUid { get; set; }
    /// <summary>Where the camera last answered from (camera-state.json), restored at startup.</summary>
    public string? LastKnownHost { get; set; }
    /// <summary>Called with the UID the camera reports and/or the address it answered from (null = unchanged).</summary>
    public Action<string?, string?>? IdentitySeen { get; set; }
    /// <summary>Called with the new host after the camera was followed to another address.</summary>
    public Action<string>? HostChanged { get; set; }
    /// <summary>The UID this camera is known by: configured, else learned at login.</summary>
    public string? Uid => _config.Uid ?? _learnedUid ?? KnownUid;

    public CameraService(CameraConfig config, StreamKind kind, IMediaSink hub, TimeSpan startupDelay,
        TimeSpan? hintTrustWindow = null, DateTime? lastWakeHintUtc = null,
        Action<DateTime>? persistWakeHint = null)
    {
        _config = config;
        _kind = kind;
        _hub = hub;
        _demandHub = hub as IStreamHub;
        _startupDelay = startupDelay;
        _hintTrustWindow = hintTrustWindow ?? TimeSpan.FromHours(WakeHintConfig.DefaultTrustHours);
        _persistWakeHint = persistWakeHint;
        // Restore trust only, not a fresh wake event (_hintDetail remains absent).
        if (lastWakeHintUtc is { Kind: DateTimeKind.Utc } hint && hint <= DateTime.UtcNow)
            _hintTicks = hint.Ticks;
    }

    public string Name => _config.Name;
    public StreamKind Kind => _kind;
    public IBcCamera? LiveCamera => _live;
    /// <summary>Video frames are arriving on this stream's session.</summary>
    public bool ReceivingMedia { get; private set; }
    /// <summary>The sibling stream of this camera that is receiving media, by name; null when none (startup wiring).</summary>
    public Func<string?>? StreamingSibling { get; set; }
    /// <summary>Called when this stream stops receiving media (startup wiring: nudges the siblings).</summary>
    public Action? MediaStopped { get; set; }
    /// <summary>Told the camera's own service-port table once it is read (startup wiring).</summary>
    public Action<IReadOnlyList<ServicePortState>>? ServicesAudited { get; set; }

    /// <summary>Lenses the camera has, each a channel of its own; null until it has logged in.</summary>
    public int? Lenses { get; private set; }
    /// <summary>Which of that many lenses no camera entry covers (startup wiring).</summary>
    public Func<int, IReadOnlyList<int>>? MissingLenses { get; set; }

    /// <summary>Each camera's lens count, settled once per run.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _lensCounts = new();
    private static readonly TimeSpan LensProbeTimeout = TimeSpan.FromSeconds(2);
    private bool? _isNvr; // null until the first login

    /// <summary>The lens count from the login reply or, when that counts one channel, from the ability list's sub-channels.</summary>
    internal static async Task<int> ProbeLensesAsync(IBcCamera camera,
        Neolink.Bc.Xml.DeviceInfoXml info, CancellationToken ct)
    {
        if (info.Lenses > 1 || info.IsNvr) return info.Lenses;
        try
        {
            return 1 + CameraControl.SubLenses(await camera.GetSupportAsync(LensProbeTimeout, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is CameraCommandException or TimeoutException)
        {
            return 1;
        }
    }

    /// <summary>Settles the camera's lens count once per run and applies it to this session.</summary>
    private async Task LearnLensesAsync(IBcCamera camera, CancellationToken ct)
    {
        if (camera.DeviceInfo is not { } info) return;
        _isNvr = info.IsNvr;
        if (!_lensCounts.TryGetValue(_config.Name, out int lenses))
        {
            lenses = await ProbeLensesAsync(camera, info, ct).ConfigureAwait(false);
            if (_lensCounts.TryAdd(_config.Name, lenses)) AnnounceLenses(lenses, info);
            else lenses = _lensCounts[_config.Name]; // a sibling stream settled it first
        }
        info.SetLenses(lenses);
        Lenses = lenses;
    }

    /// <summary>Says which lenses have no entry, or that this entry's channel is not one the camera has.</summary>
    private void AnnounceLenses(int lenses, Neolink.Bc.Xml.DeviceInfoXml? info)
    {
        if (info is { IsNvr: false, VideoChannels: > 0 } && _config.ChannelId >= Math.Max(lenses, info.VideoChannels))
            Log.Warn($"{_config.Name}: channel_id is {_config.ChannelId}, but the camera reports only " +
                     $"{Math.Max(lenses, info.VideoChannels)} channel(s), numbered from 0, that channel may not exist");
        else if (lenses > 1 && MissingLenses?.Invoke(lenses) is { Count: > 0 } missing)
            Log.Info($"{_config.Name}: this camera has {lenses} lenses, and channel {string.Join(", ", missing)} has no " +
                     "camera entry: add it in Settings → Cameras (Add lens), or as a second entry with the same " +
                     "address and that channel_id");
    }

    /// <inheritdoc />
    public void LensesDetected(int lenses)
    {
        if (_isNvr != false || lenses < 2) return; // an NVR's channels are cameras, not lenses
        if (!_lensCounts.TryGetValue(_config.Name, out int known) || known < lenses)
        {
            _lensCounts[_config.Name] = lenses;
            AnnounceLenses(lenses, null);
        }
        if ((Lenses ?? 0) < lenses) Lenses = lenses;
        _live?.DeviceInfo?.SetLenses(lenses);
    }

    /// <summary>
    /// Exactly ONE service per camera runs the wake-capture probe loop (set during
    /// startup wiring to the recording stream's service, falling back to the
    /// primary). Sibling streams park passively: a battery camera must not be
    /// discovery-probed by two loops at once, and on a self-wake only the stream
    /// that records the event needs to connect at all.
    /// </summary>
    public bool WakeProbeOwner { get; set; } = true;

    /// <summary>True once the camera has answered a battery query (battery model).</summary>
    public bool BatteryPowered => _batteryPowered;

    /// <inheritdoc />
    public void BatteryDetected()
    {
        if (_batteryPowered) return;
        _batteryPowered = true;
        Log.Info($"{Tag}: battery-powered camera confirmed by the capability probe: " +
                 "switching to the short battery idle grace");
    }

    /// <summary>Latest battery reading (login query + msg 252 pushes), or null.</summary>
    public BatteryPush? Battery => _battery;

    /// <summary>Latest Wi-Fi RSSI in dBm (msg 464 NetInfo pushes), or null. The
    /// Baichuan-side source for the sidebar Wi-Fi chip: the only one on cameras
    /// without the Reolink HTTP API (Lumus, battery doorbells).</summary>
    public int? WifiSignal => _wifiDbm == int.MinValue ? null : _wifiDbm;

    /// <summary>The link type the camera last announced ("wifi", "ethernet", …), or
    /// null. A wired camera says so even though it reports no signal.</summary>
    public string? NetType => _netType;

    /// <summary>Last siren state the camera pushed (msg 547); null before the first push.</summary>
    public bool? SirenOn => _sirenOn < 0 ? null : _sirenOn == 1;

    public LampState? Lamp => _lamp;

    /// <summary>Last privacy-mode state the camera pushed (msg 623); null before the first push.</summary>
    public bool? PrivacyOn => _privacyOn < 0 ? null : _privacyOn == 1;

    /// <summary>True while intentionally disconnected so a battery camera can sleep.</summary>
    public bool Parked => _parked;

    /// <summary>Leave the network alone for this camera (see ILiveCameraSource).</summary>
    public bool NetworkQuiet => _parked && SleepFriendly;

    /// <summary>True while the user has SUSPENDED this stream: Neolink holds no
    /// connection, so it can't be viewed or recorded here (the camera is untouched).</summary>
    public bool Suspended => _suspended;

    /// <summary>External wake hint: something outside Neolink (a router that saw the
    /// camera contact the Reolink push service, or the wake-hint API) says the camera
    /// is up RIGHT NOW for an event. Recorded always; acted on only by a parked
    /// wake-capture probe owner, with a misfire-scaled cooldown. Costless to the
    /// camera by construction: it was already awake and transmitting.</summary>
    public void NotifyWakeHint(string source)
    {
        _hintDetail = source;
        var now = DateTime.UtcNow;
        System.Threading.Interlocked.Exchange(ref _hintTicks, now.Ticks);
        try { _persistWakeHint?.Invoke(now); }
        catch (Exception ex)
        {
            Log.Warn($"{Tag}: could not persist wake hint timestamp ({ex.Message})");
        }
    }

    /// <summary>True when the address is this camera: the configured host, or the
    /// IP discovery learned on the last connect (UID-only cameras). Routes router
    /// syslog wake hints; false until a UID-only camera's first session teaches it.</summary>
    public bool MatchesAddress(System.Net.IPAddress ip) => ip.Equals(ResolveProbeTarget());

    /// <summary>Suspends or resumes the stream at runtime. Suspending drops any live
    /// session at once; resuming lets the connect loop reconnect on the next tick.</summary>
    public void SetSuspended(bool suspended)
    {
        _suspended = suspended;
        if (suspended)
        {
            try { _activeStream?.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Drops the session and logs in again with the entry's current password:
    /// true when the camera accepts that login, false when it refuses it.</summary>
    public Task<bool> ReloginAsync()
    {
        var watch = new LoginWatch(_config.Password, new(TaskCreationOptions.RunContinuationsAsynchronously));
        Volatile.Write(ref _loginWatch, watch);
        if (_activeStream is { } session)
        {
            _relogin = true;
            try { session.Cancel(); } catch (ObjectDisposedException) { }
        }
        try { _authWait?.Cancel(); } catch (ObjectDisposedException) { }
        return watch.Done.Task;
    }

    /// <summary>Tells a waiting re-login how a login with <paramref name="password"/> ended.
    /// False when it waits for another password, the one the next attempt will use.</summary>
    private bool LoginSettled(string? password, bool accepted)
    {
        if (Volatile.Read(ref _loginWatch) is not { } watch) return true;
        if (watch.Password == password)
        {
            Interlocked.CompareExchange(ref _loginWatch, null, watch);
            watch.Done.TrySetResult(accepted);
            return true;
        }
        if (watch.Password == _config.Password) return false;
        // The entry's password changed again since that re-login was asked for: it is void.
        Interlocked.CompareExchange(ref _loginWatch, null, watch);
        watch.Done.TrySetCanceled();
        return true;
    }

    // Sleep policy: explicit always_on wins; unset = battery cameras doze,
    // everything else streams around the clock (the pre-battery behavior). A live
    // keep-alive window suspends dozing entirely (see KeepAliveActive).
    private bool AllowSleep => _demandHub != null && !(_config.AlwaysOn ?? !_batteryPowered)
                               && !KeepAliveActive && !HoldAwake && DateTime.UtcNow.Ticks >= Volatile.Read(ref _holdUntilTicks);

    private long _holdUntilTicks;

    /// <summary>Holds the camera awake for <paramref name="span"/> (SD-card browsing): a parked
    /// camera reconnects, a connected one stops dozing until the hold expires.</summary>
    public void HoldAwakeFor(TimeSpan span)
    {
        long until = (DateTime.UtcNow + span).Ticks;
        if (until > Volatile.Read(ref _holdUntilTicks)) Volatile.Write(ref _holdUntilTicks, until);
    }

    /// <summary>Held awake at runtime (emergency mode): the camera stops dozing for
    /// as long as this is set, exactly like an open keep-alive window and with the
    /// same battery cost. Cleared when emergency mode is switched off, after which
    /// the standing sleep policy applies again. Volatile: it is set from the web
    /// request / MQTT thread and read by the park loops.</summary>
    public bool HoldAwake
    {
        get => Volatile.Read(ref _holdAwake);
        set => Volatile.Write(ref _holdAwake, value);
    }

    private bool _holdAwake;

    /// <summary>Does the park still hold? Leaving it because the sleep policy
    /// changed under us (emergency mode) is as valid as leaving it for a viewer,
    /// without this the camera stays parked and unreachable however loudly the
    /// rest of the system says it is being held awake.</summary>
    private bool ParkHolds => !DemandNow && AllowSleep;

    private readonly DateTime _serviceStartUtc = DateTime.UtcNow;

    /// <summary>User chose to hold this battery camera awake: while the keep-alive
    /// window is open (keep_alive_hours after startup, capped at 24h so it can never
    /// drain forever), the camera never dozes and every event is caught live. This is
    /// the deliberate, warned battery cost: the reliable alternative to the
    /// best-effort non-waking wake-scan.</summary>
    private bool KeepAliveActive =>
        _config.KeepAliveHours > 0
        && DateTime.UtcNow - _serviceStartUtc < TimeSpan.FromHours(_config.KeepAliveHours);

    /// <summary>True when this camera is one Neolink lets doze: a battery model
    /// without always_on. The web UI marks these tiles and manages their viewing
    /// budget, since every second of video costs the camera charge. Only becomes
    /// true once the camera has actually reported a battery. Note this reflects the
    /// STANDING policy (battery + no always_on); a transient keep-alive window makes
    /// AllowSleep false without changing what the UI should badge.</summary>
    public bool SleepFriendly => _demandHub != null && !(_config.AlwaysOn ?? !_batteryPowered);

    /// <summary>
    /// Set at wiring for cameras that MAY idle without a video subscription. While
    /// no recorder wants frames (<see cref="RecorderWantsFrames"/>, live from the
    /// per-camera recording switches) and nobody watches, the session holds a
    /// control-only connection (sensors, detections and controls stay live) and
    /// subscribes video only on demand. See <see cref="MediaOnDemandPolicy"/>.
    /// </summary>
    public bool MediaOnDemand { get; set; }

    /// <summary>
    /// Whether any recorder wants this camera's frames RIGHT NOW: evaluated live
    /// so the runtime switches count: detection events on, 24/7 on, or an
    /// on-demand clip capture running. Null when no recorder is wired at all.
    /// Flipping a switch on wakes the video within a moment; flipping the last
    /// one off lets the camera go idle after the usual grace.
    /// </summary>
    public Func<bool>? RecorderWantsFrames { get; set; }

    // Wired cameras with default power settings only: an explicit always_on
    // keeps the old always-streaming behavior, and sleep-friendly battery
    // cameras have stronger medicine (the full park above).
    private bool MediaOnDemandActive =>
        _demandHub != null && MediaOnDemand && MediaOnDemandPolicy(_config.AlwaysOn, _batteryPowered);

    // Someone wants frames: a viewer (or a recent stream-open attempt), or a
    // recorder whose switch is on.
    private bool MediaWanted => DemandNow || (RecorderWantsFrames?.Invoke() ?? false);

    /// <summary>On-demand video applies iff always_on is unset (an explicit choice
    /// either way wins) and the camera isn't battery powered (those park the whole
    /// connection instead). What "idle" means is then decided live: no viewers AND
    /// no recorder switch on.</summary>
    internal static bool MediaOnDemandPolicy(bool? alwaysOn, bool batteryPowered) =>
        alwaysOn == null && !batteryPowered;

    // Demand = someone is watching, or recently tried to start watching (viewers
    // only subscribe once video is ready, so the DESCRIBE attempt is the wake call).
    // Sleep-friendly battery cameras use the short ask-window: the ask either turns
    // into an attached viewer within seconds or must not hold the camera awake.
    private bool DemandNow => _demandHub == null
        || _demandHub.ViewerCount > 0
        || DateTime.UtcNow - _demandHub.LastViewerAskUtc < (SleepFriendly ? BatteryDemandWindow : DemandWindow);

    /// <summary>Which half of <see cref="DemandNow"/> is asserting, in words: the
    /// log line that ends a park has to name what pulled the camera back up, or a
    /// battery drain caused by our own side is indistinguishable from a real wake.</summary>
    private string DemandReason()
    {
        if (_demandHub == null) return "no demand tracking (test harness)";
        if (_demandHub.ViewerCount > 0)
            return $"{_demandHub.ViewerCount} viewer(s) watching";
        var since = DateTime.UtcNow - _demandHub.LastViewerAskUtc;
        return since < DemandWindow
            ? $"a stream was opened {since.TotalSeconds:0}s ago (RTSP DESCRIBE or a web/HA tile)"
            : "recording switched on";
    }

    // An active detection within the hold window keeps a sleep-friendly session
    // alive so the event clip completes (bounded, this can never hold the camera
    // awake longer than the detection itself plus the hold).
    private bool MotionActiveRecently =>
        DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastMotionActiveTicks) < MotionDemandHold.Ticks;

    // The router has recently proven it reports this camera's event pushes
    // (see _hintTrustWindow): scan edges without a hint are then housekeeping.
    private bool HintsLive => HintsLiveAt(DateTime.UtcNow.Ticks);

    internal bool HintsLiveAt(long nowTicks) => IsHintTrusted(Interlocked.Read(ref _hintTicks), nowTicks);

    internal bool IsHintTrusted(long hintTicks, long nowTicks) =>
        hintTicks > 0 && nowTicks >= hintTicks && nowTicks - hintTicks < _hintTrustWindow.Ticks;

    // Log wording for the hint age and trust window: minutes read best up to two
    // hours, but a 72 h window as "4320 min" does not.
    internal static string Span(TimeSpan t) =>
        t.TotalHours < 2 ? $"{t.TotalMinutes:0} min" : $"{t.TotalHours:0.#} h";

    // A wake-opened session waiting for its detection (see WakeSessionLinger).
    // Anchored to the LATER of connect time and the last router hint: the camera
    // calling the push service again mid-session means another event just fired,
    // so the wait restarts. A SCAN-opened session releases early once a detection
    // arrives (MotionDemandHold carries it from there); a HINT-opened session
    // holds the FULL window regardless: the router said an event is happening
    // right now, so 30 s of footage is the whole point of having connected, and
    // a detection whose motion clears in seconds must not cut it short.
    private bool WakeLingerActive
    {
        get
        {
            var d = _wakeDiag;
            if (d == null || d.Reported || d.ConnectedAt == default) return false;
            if (d.HintSource == null && d.SawDetection) return false;
            long anchor = Math.Max(d.ConnectedAt.Ticks, Interlocked.Read(ref _hintTicks));
            return DateTime.UtcNow.Ticks - anchor < WakeSessionLinger.Ticks;
        }
    }

    /// <summary>Whether this camera's event types allow "motion": the label a
    /// hint-kept wake records as. Null = allow (no recorder configured).</summary>
    public Func<bool>? HintKeepAllowed { get; set; }

    /// <summary>
    /// When set (on the primary stream service), alarm pushes are requested on each
    /// connection and forwarded here. Assigned once during startup wiring.
    /// </summary>
    public Action<MotionPush>? MotionSink { get; set; }

    /// <summary>
    /// When set (on the primary stream service), unsolicited status pushes (Wi-Fi
    /// signal, sleep, siren, floodlight) are forwarded here. Assigned once during
    /// startup wiring.
    /// </summary>
    public Action<StatusPush>? StatusSink { get; set; }

    private string Tag => $"{_config.Name} ({_kind})";

    public async Task RunAsync(CancellationToken ct)
    {
        if (_startupDelay > TimeSpan.Zero)
        {
            Log.Info($"{Tag}: delaying startup by {_startupDelay.TotalSeconds:0.#}s");
            try
            {
                await Task.Delay(_startupDelay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        var backoff = MinBackoff;
        while (!ct.IsCancellationRequested)
        {
            // Suspended by the user (Neolink-side): hold NO connection, so the camera
            // can't be viewed or recorded here, regardless of viewer demand or power
            // source. The camera itself is untouched (its own SD/cloud recording and
            // any other client pulling it directly keep working). Resuming reconnects.
            if (_suspended)
            {
                Log.Info($"{Tag}: suspended: Neolink.NET will not view or record this camera until it is resumed");
                try
                {
                    while (_suspended && !ct.IsCancellationRequested)
                        await Task.Delay(500, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (ct.IsCancellationRequested) return;
                Log.Info($"{Tag}: resumed: reconnecting");
                backoff = MinBackoff;
                continue;
            }

            // Sleep-friendly cameras: stay disconnected while nobody watches, so
            // the camera can power down. A viewer's DESCRIBE/init attempt wakes us.
            // One-shot park bypass: the diagnostic sweep after a failed connect can
            // itself REACH the camera (its bursts are what finally woke it), the
            // camera is awake right now, and the ask that triggered the attempt only
            // expired while the attempt was busy failing. Parking here would strand
            // an awake camera until the viewer's player happens to retry.
            bool sweepProvedAwake = _sweepProvedAwake;
            _sweepProvedAwake = false;
            if (sweepProvedAwake && AllowSleep && !DemandNow)
                Log.Info($"{Tag}: the discovery sweep reached the camera (it is awake now): " +
                         "finishing the interrupted connect instead of parking");
            if (AllowSleep && !DemandNow && !sweepProvedAwake)
            {
                _parked = true;
                try
                {
                    if (_config.WakeCapture && WakeProbeOwner)
                    {
                        // Wake-capture (opt-in): watch for the camera to wake ITSELF
                        // (motion) and connect the moment it does, so its events are
                        // caught without holding it awake. The trigger is the
                        // sleep→wake EDGE, never mere reachability: right after we
                        // release the camera it is still awake (and while a sibling
                        // stream keeps streaming it stays awake), so "it answered a
                        // probe" proves nothing, and probing an awake camera resets
                        // its doze timer, the very thing that must not happen. So:
                        // a probe-free settle window first (let it doze off), then
                        // sparse probes until it is seen ASLEEP, and only a reachable
                        // answer AFTER that means "the camera woke itself".
                        //
                        // "Seen asleep" is DEBOUNCED (issue #44): a single unanswered
                        // probe proves nothing, Wi-Fi power save eats unicast for
                        // seconds at a time, and treating one lost packet as "asleep"
                        // manufactured a false asleep→awake edge on the very next
                        // answered probe, i.e. Neolink itself waking the camera and
                        // burning its battery. Only consecutive misses arm the edge.
                        if (!_scanLogged)
                        {
                            _scanLogged = true;
                            Log.Info($"{Tag}: sleep-friendly (wake-capture): letting the camera doze; " +
                                     "will connect when it wakes itself (motion) or a viewer opens the stream");
                        }
                        else
                        {
                            // Every later park too: without this the log jumps from a
                            // disconnect straight to the next connect with nothing in
                            // between, and there is no way to tell a self-wake from
                            // something on OUR side asking for the stream.
                            Log.Debug($"{Tag}: parked again: watching for a self-wake");
                        }
                        // The scan is ICMP RTT-PATTERN based (field data, Argus Solar):
                        // a sleeping camera's Wi-Fi module answers ping through a
                        // power-save sawtooth (150–950 ms climbing ramps, the radio
                        // napping between beacon windows), while an awake main
                        // processor answers dead flat at 2–15 ms. Single samples
                        // overlap, mid-sleep dips like 37/52/60 ms happen, but a
                        // RUN of fast answers only ever appears when the camera is
                        // truly up. Radios that power off entirely just stop
                        // answering, and misses arm the detector the same way.
                        int skepticism = Math.Min(_fruitlessWakes, MaxWakeSkepticism);
                        var rtt = new WakeRttDetector
                        {
                            ArmThreshold = WakeRttDetector.NonFastToArm << skepticism,
                        };
                        var nextProbe = DateTime.UtcNow + WakeSettleWindow * (1 + skepticism);
                        var diag = new WakeDiag { ParkedAt = DateTime.UtcNow, NonWakingScan = true };
                        bool sawAnyReply = false;
                        var lastLegacyProbe = DateTime.MinValue;
                        while (ParkHolds)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                            if (!AllowSleep && !DemandNow)
                            {
                                // Emergency mode (or a keep-alive window) turned the
                                // sleep policy off under us. Deliberately NOT counted
                                // as a fruitless wake: this is our own doing, and
                                // charging it to the wake scan would leave the camera
                                // harder to wake long after the emergency is over.
                                Log.Info($"{Tag}: held awake: reconnecting after " +
                                         $"{(DateTime.UtcNow - diag.ParkedAt).TotalSeconds:0}s parked");
                                break;
                            }
                            if (DemandNow)
                            {
                                // Left the park because OUR side wants the stream, not
                                // because the camera woke. Say so and say who: on a
                                // battery camera this is the difference between "an
                                // event was caught" and "something here just spent your
                                // charge", and it was previously a silent break.
                                Log.Info($"{Tag}: {DemandReason()}: reconnecting after " +
                                         $"{(DateTime.UtcNow - diag.ParkedAt).TotalSeconds:0}s parked " +
                                         "(the camera did not wake on its own)");
                                break;
                            }
                            // Event-grade external hint (router syslog / wake-hint
                            // API): the camera itself just contacted the push
                            // service, so it is up and transmitting RIGHT NOW,
                            // connect at once, armed or not. This covers the
                            // re-arming blind window after a wake, where the ping
                            // scan is structurally deaf to a second event. Only
                            // FRESH hints count (a hint held back by the cooldown
                            // must never fire late into a camera that has since
                            // dozed off, that connect would be the waker).
                            long hintTicks = System.Threading.Interlocked.Read(ref _hintTicks);
                            if (hintTicks > diag.ParkedAt.Ticks
                                && DateTime.UtcNow.Ticks - hintTicks < TimeSpan.FromSeconds(10).Ticks)
                            {
                                var cooldown = HintCooldown *
                                    (1 << Math.Min(_fruitlessWakes, MaxWakeSkepticism));
                                if (DateTime.UtcNow - _lastHintFire >= cooldown)
                                {
                                    _lastHintFire = DateTime.UtcNow;
                                    diag.EdgeAt = DateTime.UtcNow;
                                    diag.HintSource = _hintDetail ?? "external";
                                    _wakeDiag = diag;
                                    Log.Info($"{Tag}: wake hint ({diag.HintSource}): the camera is " +
                                             "calling home for an event; connecting to catch it");
                                    break;
                                }
                                Log.Debug($"{Tag}: wake hint ({_hintDetail}) suppressed: " +
                                          $"inside the {cooldown.TotalSeconds:0}s hint cooldown");
                            }
                            if (DateTime.UtcNow < nextProbe) continue;
                            // One steady cadence, armed or not: tightening on arm
                            // correlated with fake flat runs (see ArmedScanInterval).
                            nextProbe = DateTime.UtcNow + (rtt.Armed ? ArmedScanInterval : WakeScanInterval);
                            double? ms = await PingRttAsync(ct).ConfigureAwait(false);
                            if (ms != null) sawAnyReply = true;
                            diag.OnProbe(ms != null, ms ?? PingTimeout.TotalMilliseconds);
                            bool armedBefore = rtt.Armed;
                            int runBefore = rtt.FastRun;
                            bool woke = rtt.OnSample(ms);
                            Log.Debug($"{Tag}: wake scan {(ms is { } v ? $"{v:0}ms" : "no reply")} " +
                                      $"(armed={rtt.Armed})");
                            // Mid fast-run while armed: burst the confirm probes.
                            // Safe by construction: see BurstConfirmInterval.
                            if (!woke && rtt.Armed && rtt.FastRun > 0)
                                nextProbe = DateTime.UtcNow + BurstConfirmInterval;
                            // A fast run that collapsed before confirming, while
                            // armed, is the fingerprint of a SHORT wake (or of an
                            // idle-awake camera's housekeeping). It used to be
                            // debug-only, which made a missed PIR event look
                            // identical to a PIR that never fired (live miss
                            // 2026-07-22): at Info, the user's log now separates
                            // "we saw it and it was too short" from "the camera
                            // never woke at all".
                            if (armedBefore && runBefore > 0 && rtt.FastRun == 0)
                            {
                                diag.Blips++;
                                Log.Info($"{Tag}: brief fast-ping blip ({runBefore} sample(s)) ended before " +
                                         $"the {WakeRttDetector.FastToFire}-sample wake confirmation, not " +
                                         $"connecting (blip #{diag.Blips} this park; a real wake holds flat longer)");
                            }
                            if (rtt.Armed && !armedBefore)
                            {
                                diag.ArmedAt = DateTime.UtcNow;
                                Log.Info($"{Tag}: camera is asleep (ping settled into the power-save pattern): " +
                                         "armed to connect on its next self-wake");
                            }
                            if (woke)
                            {
                                // Hint-corroborated scan: while the router provably
                                // reports this camera's event pushes, a flat run with
                                // no hint is its periodic housekeeping (radio up
                                // ~20+ s every 5-14 min re-registering with the p2p
                                // host, router-log measured), connecting on it is
                                // what wakes the camera. Stay parked; a real event's
                                // push lands ~4 s after radio-up and the hint path
                                // connects then. The detector restarts so it must see
                                // the camera asleep again before the next edge.
                                if (HintsLive)
                                {
                                    diag.SuppressedEdges++;
                                    var hintAge = DateTime.UtcNow -
                                        new DateTime(System.Threading.Interlocked.Read(ref _hintTicks), DateTimeKind.Utc);
                                    Log.Info($"{Tag}: ping went flat (a scan-only build would call this a wake) " +
                                             $"but the router, which reported an event push {Span(hintAge)} " +
                                             "ago: saw no push now: treating it as the camera's housekeeping wake and " +
                                             "staying parked; a wake hint connects us the moment a real event fires " +
                                             $"(scan-only connects resume if no hint arrives for {Span(_hintTrustWindow)})");
                                    rtt = new WakeRttDetector { ArmThreshold = rtt.ArmThreshold };
                                    continue;
                                }
                                diag.EdgeAt = DateTime.UtcNow;
                                _wakeDiag = diag;
                                Log.Info($"{Tag}: camera woke itself: connecting to catch the event " +
                                         $"(ping fell from the sleep sawtooth to a flat {ms:0}ms run, " +
                                         $"{diag.SinceArmedSeconds:0}s after it read asleep)");
                                break;
                            }
                            // ICMP blocked on this network (no ping has EVER answered
                            // this park): the pattern scan is blind, so fall back to
                            // the legacy transport probe, sparse, because unlike ping
                            // it CAN disturb a sleeping camera. Its answer after an
                            // all-miss park is the old-style wake edge.
                            if (rtt.Armed && !sawAnyReply
                                && DateTime.UtcNow - lastLegacyProbe > LegacyProbeInterval)
                            {
                                lastLegacyProbe = DateTime.UtcNow;
                                if (await LegacyProbeAwakeAsync(ct).ConfigureAwait(false))
                                {
                                    diag.EdgeAt = DateTime.UtcNow;
                                    diag.NonWakingScan = false; // this edge came from a probe that can wake
                                    _wakeDiag = diag;
                                    Log.Info($"{Tag}: camera answered the transport probe after an all-silent park " +
                                             $"({(ResolveProbeTarget() == null ? "no address known yet to ping: the first connect will teach it" : "ICMP appears blocked here")}): " +
                                             "connecting to catch the event");
                                    break;
                                }
                            }
                        }
                    }
                    else if (_config.WakeCapture)
                    {
                        // Sibling stream of a wake-capture camera: the probe-owner
                        // stream (the one that records) watches for self-wakes and
                        // connects alone, a second session would double the probing
                        // and the awake time. This one connects only for a viewer.
                        Log.Info($"{Tag}: parked: the recording stream watches for self-wakes; " +
                                 "this stream connects when a viewer opens it");
                        while (ParkHolds)
                            await Task.Delay(500, ct).ConfigureAwait(false);
                        Log.Info($"{Tag}: {(DemandNow ? "viewer waiting" : "held awake")}: reconnecting");
                    }
                    else
                    {
                        Log.Info($"{Tag}: parked: letting the battery camera sleep (open the stream to reconnect)");
                        while (ParkHolds)
                            await Task.Delay(500, ct).ConfigureAwait(false);
                        Log.Info($"{Tag}: {(DemandNow ? "viewer waiting" : "held awake")}: reconnecting");
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                finally
                {
                    _parked = false;
                }
                backoff = MinBackoff;
            }

            bool gotFrames = false;
            try
            {
                bool wentIdle = await StreamOnceAsync(ct, () => gotFrames = true).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return; // cancelled cleanly
                if (wentIdle)
                {
                    backoff = MinBackoff;
                    continue; // loop parks above until someone watches again
                }
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException) when (_suspended)
            {
                // A live session interrupted by SetSuspended: the top-of-loop park
                // holds it until resumed. Not an error; no backoff, no log noise.
                continue;
            }
            catch (AuthFailedException ex)
            {
                // A re-login is waiting to try another password than this attempt used: try that one now.
                bool asked = Volatile.Read(ref _loginWatch) != null;
                if (!LoginSettled(_loginPassword, false))
                {
                    backoff = MinBackoff;
                    continue;
                }
                // Wrong credentials are permanent, but cameras also reject logins
                // transiently (rebooting, user table full), so retry at a slow pace
                // rather than giving up for good.
                if (asked)
                    Log.Debug($"{Tag}: the camera refused the password a re-login was trying");
                else
                    Log.Error($"{Tag}: authentication failed: {ex.Message}; " +
                              $"retrying in {AuthRetryDelay.TotalSeconds:0}s (check the camera credentials)");
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    _authWait = wait;
                    if (Volatile.Read(ref _loginWatch) != null) wait.Cancel(); // a re-login was asked for just now
                    try
                    {
                        await Task.Delay(AuthRetryDelay, wait.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // A re-login ended the wait.
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    finally
                    {
                        _authWait = null;
                    }
                }
                backoff = MinBackoff;
                continue;
            }
            catch (Exception ex)
            {
                // Interrupted by a user suspend (the session's error races the token):
                // not a failure, let the top-of-loop park hold it, no log, no backoff.
                if (_suspended) continue;
                // Dropped on purpose to log in again (ReloginAsync): not a failure either.
                if (_relogin)
                {
                    _relogin = false;
                    backoff = MinBackoff;
                    continue;
                }
                if (gotFrames)
                {
                    backoff = MinBackoff; // we did stream; reset the backoff
                    _sleepHintLogged = false;
                }
                // A sleeping battery camera refuses connections until IT wakes
                // (PIR motion, the Reolink app): say so once per outage.
                string hint = "";
                if (_batteryPowered && !gotFrames && !_sleepHintLogged)
                {
                    _sleepHintLogged = true;
                    hint = " (a sleeping battery camera is unreachable until it wakes itself, PIR motion or the Reolink app)";
                }
                // A login reset while a sibling stream of the same camera is receiving media:
                // the camera takes one client at a time (NVR-kit models), said once.
                bool loginReset = !gotFrames && ex is IOException
                                  && ex.Message.Contains($"waiting for message ID {Bc.BcConstants.MsgIdLogin}");
                if (loginReset && StreamingSibling?.Invoke() is { } sibling && ++_loginResets >= 3)
                {
                    if (!_oneConnection)
                        Log.Warn($"{Tag}: the camera resets this connection at login while its {sibling} stream is up: " +
                                 "it allows one client at a time. Set this camera's Stream to the one stream you need " +
                                 "(camera editor, or \"stream\": \"mainStream\" in config.json) to stop these retries; " +
                                 $"meanwhile this stream is retried with growing waits up to {OneConnectionRetry.TotalMinutes:0} min, " +
                                 "and at once when the other stream stops");
                    _oneConnection = true;
                }
                else if (!loginReset)
                {
                    _oneConnection = false; // any other failure is an ordinary outage again
                    _loginResets = 0;
                }
                // Privacy-mode churn (dark camera closing the connection) is expected
                // and already announced once as a warning: keep the per-retry line at
                // Debug so it doesn't flood the log.
                if (_privacyLoop)
                    Log.Debug($"{Tag}: privacy reconnect: {Log.Flatten(ex)}; retrying in {backoff.TotalSeconds:0}s");
                else if (_oneConnection)
                    Log.Debug($"{Tag}: {Log.Flatten(ex)}; one-connection camera, retrying in {OneConnectionDelay(_loginResets).TotalSeconds:0}s");
                else
                    Log.Error($"{Tag}: {Log.Flatten(ex)}; retrying in {backoff.TotalSeconds:0}s{hint}");

                // Opt-in diagnostics for UDP-only battery cameras (Argus family):
                // TCP will never answer on those, so while the camera stays
                // unreachable, probe the Baichuan-over-UDP discovery handshake
                // and log the exchange (UID masked, no credentials).
                if (_config.UdpProbe && !gotFrames && !ct.IsCancellationRequested)
                    _sweepProvedAwake = await MaybeUdpProbeAsync(ct).ConfigureAwait(false);

                // A connect that never reached the camera: maybe its IP changed. Not for a UDP
                // camera (found by UID anyway) nor a sleeping one (the hellos would wake it).
                if (!_sessionReached && !_config.Udp && !SleepFriendly && !ct.IsCancellationRequested
                    && ++_connectFailures >= 2
                    && await MaybeRelocateAsync(ct).ConfigureAwait(false))
                    backoff = MinBackoff;
            }
            finally
            {
                // A wake that never got as far as a live session (connect refused,
                // login failed) still owes its verdict here: StreamOnceAsync's own
                // report only runs once logged in, and a diagnostic left pending
                // would be printed against the NEXT session with nonsense timings.
                ReportWakeDiag();
            }

            try
            {
                if (_oneConnection)
                {
                    // The wait ends early when a sibling stream stops: that is the slot opening.
                    using var nudge = new CancellationTokenSource();
                    using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, nudge.Token);
                    _oneConnWait = nudge;
                    try { await Task.Delay(OneConnectionDelay(_loginResets), both.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (nudge.IsCancellationRequested && !ct.IsCancellationRequested)
                    { Log.Debug($"{Tag}: the other stream stopped; trying this one now"); }
                    finally { _oneConnWait = null; }
                }
                else
                    await Task.Delay(backoff, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            backoff = TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, backoff.Ticks * 2));
        }
    }

    /// <summary>
    /// The opt-in camera-discovery diagnostic (<see cref="CameraProbe"/>). While an
    /// unreachable camera stays down, it sweeps once every <see cref="ProbeEvery"/>
    /// for a <see cref="ProbeWindow"/> window (from the first sweep) and then stops
    /// for good: frequent enough to catch a battery camera during a brief wake,
    /// without probing forever. Shared across the camera's stream services; never
    /// lets a sweep failure disturb the retry loop.
    /// </summary>
    private async Task<bool> MaybeUdpProbeAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var st = _probeState.GetOrAdd(_config.Name, _ => new ProbeState());
        lock (st)
        {
            if (st.First == default) st.First = now;
            else if (now - st.First > ProbeWindow)
            {
                if (!st.StopLogged)
                {
                    st.StopLogged = true;
                    Log.Info($"{Tag}: [discover] discovery probing stopped: the {ProbeWindow.TotalMinutes:0}-minute " +
                             "window has elapsed; restart Neolink to probe again");
                }
                return false;
            }
            if (st.Last != default && now - st.Last < ProbeEvery) return false;
            st.Last = now;
        }
        try
        {
            return await CameraProbe.SweepAsync(Tag, _config, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Warn($"{Tag}: [discover] sweep crashed: {Log.Flatten(ex)}");
        }
        return false;
    }

    /// <summary>Asks the camera for its UID once (msg 114) and records it with the
    /// address it answered from. Background work: never fails or delays the session.</summary>
    private async Task LearnIdentityAsync(IBcCamera camera, CancellationToken ct)
    {
        string? uid = null;
        var host = camera.RemoteIp?.ToString();
        if (!_uidRead)
        {
            try
            {
                var el = await camera.GetRawAsync(Bc.BcConstants.MsgIdGetUid, "Uid",
                    timeout: TimeSpan.FromSeconds(3), ct: ct).ConfigureAwait(false);
                _uidRead = true;
                uid = el?.Element("uid")?.Value?.Trim();
                static string Mask(string u) => UdpDiscovery.MaskUid(u, u);
                if (string.IsNullOrEmpty(uid))
                {
                    if (string.IsNullOrEmpty(_config.Uid))
                        Log.Info($"{Tag}: the camera did not report its UID; set \"uid\" in its config entry " +
                                 "(Reolink app → device info) so a changed IP address can be followed");
                }
                else if (_config.Uid is { Length: > 0 } cfg && !string.Equals(cfg, uid, StringComparison.OrdinalIgnoreCase))
                {
                    // Not the camera the config describes: keep the configured identity.
                    Log.Warn($"{Tag}: the camera at {host} reports UID {Mask(uid)}, config.json says {Mask(cfg)}: " +
                             "a different camera answers at this address; check the address and uid");
                    uid = null;
                }
                else
                {
                    if (KnownUid is { Length: > 0 } known && !string.Equals(known, uid, StringComparison.OrdinalIgnoreCase))
                    {
                        // DHCP may have handed this address to another camera with the same login: look for ours first.
                        // One locate per camera, so the main and sub stream services reach the same verdict.
                        var hostBefore = _config.Host;
                        var locate = _replacedCheck.GetOrAdd(_config.Name,
                            _ => new(() => FindElsewhereAsync(known, camera.RemoteIp, CancellationToken.None)));
                        string? elsewhere;
                        try { elsewhere = await locate.Value.WaitAsync(ct).ConfigureAwait(false); }
                        finally { _replacedCheck.TryRemove(new(_config.Name, locate)); }
                        if (elsewhere != null)
                        {
                            Log.Warn($"{Tag}: the camera at {host} reports UID {Mask(uid)}, not {Mask(known)}; " +
                                     $"that camera now answers at {elsewhere}");
                            if (string.Equals(_config.Host, hostBefore, StringComparison.Ordinal)) FollowTo(elsewhere);
                            try { _activeStream?.Cancel(); } catch (ObjectDisposedException) { }
                            return;
                        }
                        Log.Warn($"{Tag}: the camera at {host} reports UID {Mask(uid)}, last time it was {Mask(known)}, " +
                                 "and no camera with that UID answers elsewhere: a replaced camera? Following the new one");
                    }
                    else if (!string.Equals(uid, _config.Uid ?? KnownUid, StringComparison.OrdinalIgnoreCase))
                        Log.Info($"{Tag}: camera UID learned ({Mask(uid)}): a changed IP address can now be followed");
                    _learnedUid = uid;
                }
            }
            catch (OperationCanceledException) { _uidRead = false; return; } // ask again next session
            catch (Exception ex) { _uidRead = true; Log.Debug($"{Tag}: UID query failed: {Log.Flatten(ex)}"); }
        }
        try { IdentitySeen?.Invoke(uid, host); }
        catch (Exception ex) { Log.Warn($"{Tag}: could not persist camera identity ({ex.Message})"); }
    }

    /// <summary>The address the camera with <paramref name="uid"/> answers from, when that is not <paramref name="here"/>.</summary>
    private async Task<string?> FindElsewhereAsync(string uid, System.Net.IPAddress? here, CancellationToken ct)
    {
        try
        {
            var found = await UdpDiscovery.LocateAsync(uid, here is null ? [] : [here], RelocateTimeout, ct, Tag)
                .ConfigureAwait(false);
            return found == null || found.Address.Equals(here) ? null : found.Address.ToString();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Log.Debug($"{Tag}: locate failed: {Log.Flatten(ex)}");
            return null;
        }
    }

    /// <summary>True when the configured host names <paramref name="ip"/> (a literal or a resolving DNS name).</summary>
    private async Task<bool> ConfiguredHostIsAsync(System.Net.IPAddress ip, CancellationToken ct)
    {
        if (System.Net.IPAddress.TryParse(_config.Host, out var literal)) return literal.Equals(ip);
        try
        {
            return (await System.Net.Dns.GetHostAddressesAsync(_config.Host, ct).ConfigureAwait(false)).Contains(ip);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    /// <summary>Finds the camera by UID and follows it in memory when it answers from another
    /// address; config.json is left for the user. True when the address changed.</summary>
    private async Task<bool> MaybeRelocateAsync(CancellationToken ct)
    {
        var uid = Uid;
        if (string.IsNullOrWhiteSpace(uid))
        {
            if (!_noUidLogged)
            {
                _noUidLogged = true;
                Log.Info($"{Tag}: cannot look for the camera at another address: its UID is not known " +
                         "(learned at the first successful login, or set \"uid\" in its config entry)");
            }
            return false;
        }
        if (!RelocateDue(_config.Name, DateTime.UtcNow)) return false;

        var known = new List<System.Net.IPAddress>();
        if (ResolveProbeTarget() is { } probe) known.Add(probe);
        if (System.Net.IPAddress.TryParse(LastKnownHost ?? "", out var last)) known.Add(last);
        Log.Info($"{Tag}: looking for the camera by its UID on the LAN (its address may have changed)");
        System.Net.IPEndPoint? found;
        try
        {
            found = await UdpDiscovery.LocateAsync(uid, known, RelocateTimeout, ct, Tag).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Log.Debug($"{Tag}: locate failed: {Log.Flatten(ex)}");
            RelocateMissed(_config.Name);
            return false;
        }
        if (found == null)
        {
            var next = RelocateMissed(_config.Name);
            Log.Info($"{Tag}: no camera with this UID answered on the LAN; next look in {next.TotalMinutes:0} min");
            return false;
        }
        var address = found.Address.ToString();
        if (await ConfiguredHostIsAsync(found.Address, ct).ConfigureAwait(false))
        {
            RelocateMissed(_config.Name);
            Log.Info($"{Tag}: the camera answers discovery at its configured address {address}, " +
                     "so the failure is not an address change");
            return false;
        }
        FollowTo(address);
        return true;
    }

    /// <summary>Points this camera at its new address in memory; config.json is left for the user.</summary>
    private void FollowTo(string address)
    {
        var was = _config.Host;
        _config.Host = address;
        _connectFailures = 0;
        RelocateReset(_config.Name);
        Log.Warn($"{Tag}: the camera moved: it answers at {address}, config.json says {was}. Following it; " +
                 "click \"Use new address\" in the camera editor (or edit config.json) to make it permanent");
        try { HostChanged?.Invoke(address); }
        catch (Exception ex) { Log.Warn($"{Tag}: could not move the camera's HTTP/ONVIF endpoints ({ex.Message})"); }
        try { IdentitySeen?.Invoke(null, address); }
        catch (Exception ex) { Log.Warn($"{Tag}: could not persist camera address ({ex.Message})"); }
    }

    // The diagnostic sweep reached the camera after a failed connect: one-shot
    // permission to retry immediately instead of parking (consumed at the top of
    // the retry loop).
    private bool _sweepProvedAwake;

    // Where the camera was last seen (from a prior connect): the ICMP scan target
    // for a UID-only camera that has no configured host address.
    private System.Net.IPAddress? _lastCameraIp;
    private bool _probeNoTargetLogged;

    /// <summary>
    /// Non-waking liveness sample for wake-capture: one ICMP ping, returning the
    /// round-trip in milliseconds, or null when it went unanswered. A ping never
    /// reaches the camera's main processor, the Wi-Fi module's stack answers it,
    /// so unlike a connect-probe it cannot wake or even disturb a sleeping camera
    /// (its power-save sawtooth continues under sustained 1 s pings, measured).
    /// The RTT is the signal, not the mere answer: see <see cref="WakeRttDetector"/>.
    /// </summary>
    private async Task<double?> PingRttAsync(CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var target = ResolveProbeTarget();
        if (target == null)
        {
            // UID-only camera we have never connected to yet: no address to scan
            // without a session-establishing (and therefore waking) broadcast. Skip:
            // a viewer opening the stream, or keep-alive, establishes the address.
            if (!_probeNoTargetLogged)
            {
                _probeNoTargetLogged = true;
                Log.Debug($"{Tag}: wake-scan idle, no address known yet (open the stream once, or set keep_alive_hours)");
            }
            _lastProbeMs = 0;
            return null;
        }
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            var reply = await ping.SendPingAsync(target, PingTimeout).ConfigureAwait(false);
            return reply.Status == System.Net.NetworkInformation.IPStatus.Success
                ? Math.Max(1, reply.RoundtripTime)
                : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // real shutdown: let the caller unwind
        }
        catch
        {
            return null; // unreachable / ICMP blocked: a miss, the detector's problem
        }
        finally
        {
            _lastProbeMs = sw.Elapsed.TotalMilliseconds;
        }
    }

    /// <summary>
    /// The LEGACY transport probe, UDP discovery hello or a bare TCP connect, used
    /// only on networks where ICMP is blocked outright (the RTT scan then never sees
    /// a single reply). It can disturb a sleeping camera, which is exactly why the
    /// ping scan replaced it as the primary; here it runs sparse and last-resort.
    /// The TCP arm doubles as the crisp check for models that accept TCP: a sleeping
    /// camera can't complete a connect that an awake one accepts instantly.
    /// </summary>
    private async Task<bool> LegacyProbeAwakeAsync(CancellationToken ct)
    {
        try
        {
            if (_config.Udp)
                return await UdpDiscovery.IsReachableAsync(_config.Host, _config.Uid!, WakeProbeTimeout, ct,
                    logTag: Tag).ConfigureAwait(false);

            using var tcp = new System.Net.Sockets.TcpClient(System.Net.Sockets.AddressFamily.InterNetwork);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(WakeProbeTimeout);
            await tcp.ConnectAsync(_config.Host, _config.Port, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // real shutdown: let the caller unwind
        }
        catch
        {
            return false; // asleep / unreachable: the expected common case
        }
    }

    /// <summary>The address the ICMP scan pings: the configured host if any, else the
    /// IP discovery found on the last connection (UID-only cameras).</summary>
    private System.Net.IPAddress? ResolveProbeTarget()
    {
        if (!string.IsNullOrWhiteSpace(_config.Host)
            && System.Net.IPAddress.TryParse(_config.Host, out var literal))
            return literal;
        return _lastCameraIp;
    }

    /// <summary>
    /// One connected session. Returns true when the stream was stopped on purpose
    /// to let an idle battery camera sleep; false when cancelled.
    /// </summary>
    private async Task<bool> StreamOnceAsync(CancellationToken ct, Action onFrame)
    {
        // While the camera is dark (privacy mode) some models (E1 Pro) keep closing
        // and reopening the connection. Announce that once as a warning, then route
        // the per-reconnect chatter to Debug so it doesn't flood the log. `Note`
        // logs at Info normally, Debug while the privacy loop is active.
        void Note(string m) { if (_privacyLoop) Log.Debug(m); else Log.Info(m); }
        bool StallTolerable()
        {
            if (_privacyOn != 1) return false;
            if (!_privacyLoop)
            {
                _privacyLoop = true;
                Log.Warn($"{Tag}: in privacy mode, no video until it is turned off. The camera may keep " +
                         "closing and reopening the connection while dark; that is expected, control still " +
                         "works (e.g. turning privacy off), and reconnect logging is quieted until video resumes.");
            }
            return true;
        }

        // UDP transport (opt-in) for battery-only cameras that never
        // listen on TCP; everything after connect is identical to the TCP path.
        _sessionReached = false;
        Note(_config.Udp
            ? $"{Tag}: connecting over UDP to " +
              $"{(string.IsNullOrWhiteSpace(_config.Host) ? "the UID via broadcast discovery" : _config.Host)} (uid set)"
            : $"{Tag}: connecting to {_config.Host}:{_config.Port}");
        await using IBcCamera camera = _config.Udp
            ? await BcCamera.ConnectUdpAsync(_config.Host, _config.Uid!, _config.ChannelId, ct, tag: Tag).ConfigureAwait(false)
            : await BcCamera.ConnectAsync(_config.Host, _config.Port, _config.ChannelId, ct, tag: Tag).ConfigureAwait(false);

        // Remember where discovery found it, so the non-waking liveness scan (ICMP)
        // has an address for a UID-only camera that has no configured host.
        if (camera.RemoteIp is { } ip) _lastCameraIp = ip;
        _sessionReached = true;

        Note($"{Tag}: logging in as '{_config.Username}'");
        string? password = _loginPassword = _config.Password;
        await camera.LoginAsync(_config.Username, password, ct,
            BcLoginMode.From(_config.MaxEncryption, _config.LegacyLogin)).ConfigureAwait(false);
        if (!LoginSettled(password, true))
        {
            _relogin = true; // logged in with a password that was replaced meanwhile: this session is out of date
            throw new OperationCanceledException("logging in again with the camera's new password");
        }
        _relogin = false;
        var res = camera.DeviceInfo;
        Note($"{Tag}: logged in{(res != null && res.Width > 0 ? $", camera reports {res.Width}x{res.Height}" : "")}");
        _connectFailures = 0;
        RelocateReset(_config.Name);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _activeStream = linked; // let SetSuspended interrupt this session at once
        if (_suspended) linked.Cancel(); // a suspend that raced the assignment above
        // A re-login asked for while this login was finishing found no session to drop: answer it here.
        if (!LoginSettled(password, true))
        {
            _relogin = true;
            linked.Cancel();
        }

        // A wake-capture cycle handed us its evidence: this session is the rest of
        // the experiment (see WakeDiag). Timed from the point we are logged in.
        if (_wakeDiag is { Reported: false } wdConnect) wdConnect.ConnectedAt = DateTime.UtcNow;
        // Alarm subscription before the battery probe: the probe can burn 3s, and
        // a detection pushed in that window would be dropped unsubscribed.
        // A second-lens entry has to know whose detections it takes before it subscribes to them.
        if (_config.ChannelId > 0) await LearnLensesAsync(camera, ct).ConfigureAwait(false);
        Task? motionTask = MotionSink is { } sink
            ? Task.Run(() => WatchMotionGuardedAsync(camera, sink, linked.Token), CancellationToken.None)
            : null;

        try
        {
            // Before the session is handed to the controls: the lens check asks the ability list they ask too.
            await Task.WhenAll(ProbeBatteryAsync(camera, ct),
                _config.ChannelId > 0 ? Task.CompletedTask : LearnLensesAsync(camera, ct)).ConfigureAwait(false);
        }
        catch
        {
            // The motion watch is already running: a probe that dies unexpectedly
            // must not strand it on a disposed token/camera.
            linked.Cancel();
            if (motionTask != null) { try { await motionTask.ConfigureAwait(false); } catch { } }
            throw;
        }

        // Controls and sinks are live from HERE: they ride the control channel and
        // need no video subscription. That's what makes the on-demand hold below
        // free: sensors, detections and the settings panel all keep working.
        _live = camera;
        // Off the critical path: the UID query must not delay the first frame.
        _ = Task.Run(() => LearnIdentityAsync(camera, linked.Token), CancellationToken.None);
        // One "held awake by …" line per session (then hourly if it never lets go),
        // so flickering demand can't turn the diagnostic into a flood.
        _lastHoldLog = default;
        _heldSince = default;
        _wakeClipStarted = false;
        if (!_servicesAudited)
            _ = Task.Run(() => AuditServicePortsAsync(camera, linked.Token), CancellationToken.None);
        _ = Task.Run(() => CameraClock.MaybeSyncAsync(Name, camera, linked.Token), CancellationToken.None);
        Task? videoTask = null;
        // The status watch always runs: battery pushes keep the sidebar reading
        // fresh even without MQTT; other pushes go to the external sink if any.
        var externalStatusSink = StatusSink;
        Action<StatusPush> statusSink = push =>
        {
            switch (push)
            {
                case BatteryPush b:
                    _battery = b;
                    // A battery push PROVES this is a battery camera: latch it.
                    // The login-time probe (ProbeBatteryAsync) has a 3s budget and
                    // stays silent when it misses, which on a slow/loaded camera
                    // (Argus Solar over UDP) left _batteryPowered false for the whole
                    // session: the camera then got the mains idle grace instead of
                    // the short battery one and was held awake far longer than
                    // intended, with no battery reading anywhere. The pushes arrive
                    // regularly, so latching here heals that within seconds.
                    if (!_batteryPowered)
                    {
                        _batteryPowered = true;
                        Log.Info($"{Tag}: battery-powered camera detected from its own status push " +
                                 $"(battery at {b.Percent}%{(b.Charging ? ", charging" : "")}): " +
                                 "switching to the short battery idle grace");
                    }
                    break;
                case WifiSignalPush w:
                    if (w.SignalDbm is { } dbm) _wifiDbm = dbm;
                    if (!string.IsNullOrEmpty(w.NetType)) _netType = w.NetType;
                    break;
                case SirenStatusPush s: _sirenOn = s.On ? 1 : 0; break;
                case FloodlightStatusPush f when ReferenceEquals(_live, camera): _lamp = new LampState(f.On, Environment.TickCount64); break;
                case SleepStatusPush sl:
                    _privacyOn = sl.Sleeping ? 1 : 0;
                    // The camera's own account of whether it was sleeping when we
                    // arrived: the strongest single discriminator in WakeDiag.
                    if (_wakeDiag is { Reported: false, SleepStatusOnArrival: null } wdSleep)
                    {
                        wdSleep.SleepStatusOnArrival = sl.Sleeping;
                        wdSleep.SleepStatusMs = (DateTime.UtcNow - wdSleep.ConnectedAt).TotalMilliseconds;
                    }
                    break;
            }
            externalStatusSink?.Invoke(push);
        };
        Task statusTask = Task.Run(() => WatchStatusGuardedAsync(camera, statusSink, linked.Token), CancellationToken.None);
        // UDP battery firmware wants to see a LIVING CLIENT, not just transport
        // acks: the official client asks something at the BC layer every 5 s, and
        // an idle session gets recycled after ~1-2 min even with every msg-234
        // keepalive answered (field logs: D2C_DISC at 45-105 s). Ping like the
        // reference client does; the request itself is the activity signal, so a
        // firmware that never answers pings is tolerated. On-demand sessions ping
        // too: a control-only hold would otherwise send nothing for hours, and the
        // ping doubles as its keep-alive/activity signal.
        Task? pingTask = _config.Udp || MediaOnDemandActive
            ? Task.Run(() => PingLoopAsync(camera, linked.Token), CancellationToken.None)
            : null;
        DateTime? idleSince = null;
        try
        {
            // On-demand hold: nothing records this camera and nobody is watching,
            // stay connected WITHOUT subscribing video until a viewer shows up. The
            // camera sends only occasional status pushes, so both ends idle at ~zero
            // cost. A viewer's DESCRIBE/init is the wake signal (same one the battery
            // park uses), but this session is already logged in, so video starts
            // sub-second instead of after a full reconnect.
            if (MediaOnDemandActive && !MediaWanted)
            {
                Log.Info($"{Tag}: idle, nothing recording and nobody watching; holding a control-only " +
                         "connection (sensors and controls stay live, video starts when someone watches)");
                while (!MediaWanted)
                {
                    // No video stream here to notice a dead connection: watch for it directly (issue #62).
                    await Task.WhenAny(Task.Delay(250, linked.Token), camera.Closed, pingTask ?? camera.Closed)
                        .ConfigureAwait(false);
                    linked.Token.ThrowIfCancellationRequested();
                    if (camera.Closed.IsCompleted)
                        throw new IOException($"connection lost while idle ({camera.Closed.Result})");
                    if (pingTask is { IsCompleted: true })
                        throw new IOException("the camera stopped answering pings while idle");
                }
                Log.Info($"{Tag}: {(DemandNow ? "viewer asked" : "recording switched on")}: starting the video stream");
            }

            var binary = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = true,
            });
            // Privacy mode (E1 Pro etc.) makes the camera go dark: no video is expected,
            // and losing the connection over it would make the camera, and the privacy
            // switch itself, Unavailable in Home Assistant. Hold the connection instead.
            videoTask = Task.Run(() => camera.StartVideoAsync(_kind, binary.Writer,
                StallTolerable, linked.Token), CancellationToken.None);
            var reader = new MediaFrameReader(binary.Reader, Tag);
            long frames = 0;

            while (!ct.IsCancellationRequested)
            {
                MediaFrame frame;
                try
                {
                    frame = await reader.ReadFrameAsync(linked.Token).ConfigureAwait(false);
                }
                catch (EndOfStreamException)
                {
                    // Binary channel completed -> the video task holds the underlying error
                    await videoTask!.ConfigureAwait(false);
                    throw new IOException("video stream ended");
                }

                if (_privacyLoop)
                {
                    _privacyLoop = false;
                    Log.Info($"{Tag}: privacy mode off: video resumed");
                }
                if (++frames == 1)
                {
                    Log.Info($"{Tag}: receiving media");
                    ReceivingMedia = true;
                    _oneConnection = false;
                    _loginResets = 0;
                    // Media flowing = definitely not private. Heals a stale flag
                    // when the wake happened while we were reconnecting (the
                    // "off" push can be missed across a connection swap).
                    if (_privacyOn == 1) _privacyOn = 0;
                    if (_wakeDiag is { Reported: false, FirstFrameMs: null } wdFrame)
                        wdFrame.FirstFrameMs = (DateTime.UtcNow - wdFrame.ConnectedAt).TotalMilliseconds;
                }
                onFrame();

                switch (frame)
                {
                    case MediaInfo info:
                        _hub.PublishInfo(info);
                        break;
                    case VideoFrame video:
                        _hub.PublishVideo(video);
                        // Wake clip: starts on the first KEYFRAME, after it is in the
                        // hub, starting on the session's first frame raced the hub's
                        // readiness (the MediaInfo/init hadn't been published yet) and
                        // the recorder logged "stream not ready; event stored without
                        // a clip": a wake event with no footage, which is the exact
                        // failure this exists to prevent.
                        if (video.Keyframe && !_wakeClipStarted && _wakeDiag is { Reported: false })
                        {
                            _wakeClipStarted = true;
                            StartWakeClip();
                        }
                        break;
                    case AacFrame aac:
                        _hub.PublishAac(aac);
                        break;
                    case AdpcmFrame adpcm:
                        _hub.PublishAdpcm(adpcm);
                        break;
                }

                // Sleep-friendly: once the last viewer has been gone a while,
                // disconnect on purpose so the camera can power down. Recorders
                // don't count: holding a battery camera awake to record 24/7
                // needs an explicit always_on. ACTIVE motion does count (bounded
                // by MotionDemandHold): during a wake-capture catch the clip must
                // reach its post-roll before the idle timer starts. Battery
                // cameras get the short grace: the old 60s linger multiplied
                // every event's awake time several-fold (issue #44).
                if (AllowSleep)
                {
                    if (DemandNow || MotionActiveRecently || WakeLingerActive)
                    {
                        idleSince = null;
                        // WHY a sleep-friendly camera is still awake is the one thing
                        // the log never said: it announces the disconnect, but a
                        // camera that never disconnects produced no line at all, so a
                        // battery draining for hours looked identical to a healthy
                        // idle one. Name the holder, once per hold and then hourly.
                        if (DateTime.UtcNow - _lastHoldLog > HoldLogEvery)
                        {
                            bool first = _lastHoldLog == default;
                            _lastHoldLog = DateTime.UtcNow;
                            string held = MotionActiveRecently
                                ? $"active motion {(DateTime.UtcNow - new DateTime(Interlocked.Read(ref _lastMotionActiveTicks), DateTimeKind.Utc)).TotalSeconds:0}s ago"
                                : WakeLingerActive
                                    ? "the wake's detection window (the camera classifies and pushes late; " +
                                      $"waiting up to {WakeSessionLinger.TotalSeconds:0}s)"
                                    : DemandReason();
                            Log.Info($"{Tag}: held awake by {held}: this battery camera cannot sleep " +
                                     $"while that holds{(first ? "" : $" (still held after {(DateTime.UtcNow - _heldSince).TotalMinutes:0} min)")}");
                        }
                        if (_heldSince == default) _heldSince = DateTime.UtcNow;
                    }
                    else
                    {
                        _heldSince = default; // hold released: the next one counts from its own start
                        var grace = _batteryPowered ? BatteryIdleGrace : IdleGrace;
                        idleSince ??= DateTime.UtcNow;
                        if (DateTime.UtcNow - idleSince > grace)
                        {
                            Log.Info($"{Tag}: no viewers for {grace.TotalSeconds:0}s, " +
                                     "disconnecting so the battery camera can sleep");
                            return true;
                        }
                    }
                }
                // On-demand video (nothing recording right now): once the last
                // consumer has been gone a while, drop the whole session and let
                // the reconnect settle into the control-only hold above. A
                // reconnect, not just cancelling the subscription, because the
                // camera keeps pushing video until told otherwise, and a fresh
                // login is the one way every firmware provably stops.
                else if (MediaOnDemandActive)
                {
                    if (MediaWanted)
                    {
                        idleSince = null;
                    }
                    else
                    {
                        idleSince ??= DateTime.UtcNow;
                        if (DateTime.UtcNow - idleSince > IdleGrace)
                        {
                            Log.Info($"{Tag}: nothing consumed the video for {IdleGrace.TotalSeconds:0}s, " +
                                     "dropping the video stream (staying connected for sensors and controls)");
                            return true;
                        }
                    }
                }
            }
            return false;
        }
        finally
        {
            _live = null;
            _lamp = null; // a lamp seen on a gone session says nothing about now
            bool wasReceiving = ReceivingMedia;
            ReceivingMedia = false;
            if (wasReceiving) MediaStopped?.Invoke();
            _activeStream = null;
            _hub.SourceStopped(); // stale GOP must not prime viewers while we're down
            ReportWakeDiag();
            linked.Cancel();
            if (videoTask != null)
            {
                try { await videoTask.ConfigureAwait(false); } catch { }
            }
            if (motionTask != null)
            {
                try { await motionTask.ConfigureAwait(false); } catch { }
            }
            try { await statusTask.ConfigureAwait(false); } catch { }
            if (pingTask != null)
            {
                try { await pingTask.ConfigureAwait(false); } catch { }
            }
        }
    }

    /// <summary>
    /// Starts an event clip for a self-wake without waiting for a detection push
    /// (which never arrives when the subject left frame before we connected). The
    /// synthetic push is External: wake-capture is the user's explicit opt-in, so
    /// it bypasses the event-type filter the way the HA record switch does, only
    /// the master events switch can veto it. If no REAL detection follows within
    /// <see cref="WakeClipWindow"/>, a matching all-clear ends the clip through the
    /// recorder's normal post-roll; a real one takes over the event's lifecycle,
    /// but only while its own all-clear can still arrive (live session). If the
    /// session dies first, the closer re-arms and ends the event once motion has
    /// been quiet for a full window, so it can't idle open to MaxClipSeconds and
    /// swallow the wakes that follow.
    /// </summary>
    private void StartWakeClip()
    {
        if (MotionSink is not { } sink || !_config.WakeCapture) return;
        var started = DateTime.UtcNow.Ticks;
        Interlocked.Exchange(ref _lastMotionActiveTicks, started); // hold the session while the clip runs
        bool hintBacked = _wakeDiag is { HintSource: not null };
        if (hintBacked && HintKeepAllowed?.Invoke() == false)
        {
            // Event types are the single authority: with Motion unticked the hint
            // cannot keep the footage, so the wake falls back to the tentative path.
            hintBacked = false;
            Log.Info($"{Tag}: wake hint received but Motion is unticked in this camera's event " +
                     "types: recording tentatively instead (tick Motion to keep hint wakes as events)");
        }
        if (hintBacked && _wakeDiag is { } wd) wd.HintKept = true;
        sink(new MotionPush(hintBacked ? "hint" : "wake", WakeLabel, External: true));
        Log.Debug($"{Tag}: self-wake recording window open ({WakeClipWindow.TotalSeconds:0}s), " +
                  (hintBacked
                      ? "hint-backed: the recorder keeps this footage as a motion event (Motion is ticked)"
                      : "the recorder keeps the footage only if a detection this camera's event types allow arrives"));
        // The closing timer deliberately ignores the session token: it is the ONLY
        // closer an unconfirmed tentative event has, and a session that dies before
        // the window elapses used to cancel it, the tentative then lingered open
        // with no end until the NEXT session's activity finally flushed it (live
        // 2026-07-22: discards reported 57 s and 191 s for ~20 s sessions). The
        // recorder outlives sessions, so the late all-clear is always safe. A real
        // detection defers the closer only while the session lives (the camera's
        // own all-clear governs then); a session that dies with the detection
        // still active would otherwise leave the event open to MaxClipSeconds,
        // swallowing every wake in between (live 2026-08-25: a 240 s zombie ate
        // two hint wakes). A stray late all-clear is harmless: outside an event
        // the recorder drops it, inside one it only arms the normal post-roll.
        _ = Task.Run(async () =>
        {
            await Task.Delay(WakeClipWindow).ConfigureAwait(false);
            var giveUp = DateTime.UtcNow + TimeSpan.FromMinutes(10); // viewer-held bound
            while (DateTime.UtcNow < giveUp)
            {
                long last = Interlocked.Read(ref _lastMotionActiveTicks);
                if (last <= started) break; // no real detection superseded: close now
                if (_live == null && DateTime.UtcNow.Ticks - last >= MotionDemandHold.Ticks)
                    break; // session gone, no push can arrive, so close after the hold
                await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            sink(new MotionPush("none", Array.Empty<string>(), External: true));
        }, CancellationToken.None);
    }

    private static readonly string[] WakeLabel = { "wake" };
    /// <summary>How long the tentative self-wake recording stays open waiting for a
    /// detection push to confirm it. Thirty seconds because the pushes are LATE:
    /// measured 25 s after the PIR on a genuine catch, a shorter window ends the
    /// tentative clip before the push lands, and the confirmed event then starts a
    /// second, beheaded clip missing the wake footage this feature exists to keep.</summary>
    internal static readonly TimeSpan WakeClipWindow = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Closes out one wake-capture cycle: prints the evidence gathered by the probe
    /// loop and the session it triggered, plus a plain verdict on whether the camera
    /// really woke itself or we woke it. Info level and one line per wake: this is
    /// the data an affected user is asked to paste into issue #44, so it must not
    /// need a debug build to appear. No-op for sessions that no wake started.
    /// </summary>
    private void ReportWakeDiag()
    {
        if (_wakeDiag is not { Reported: false } d) return;
        d.Reported = true;
        _wakeDiag = null;
        // How the edge came about, in words: the ping-scan wording assumes an
        // armed detector, which a hint edge doesn't need.
        string edge = d.HintSource != null
            ? $"wake hint from {d.HintSource}" +
              (d.ArmedAt == default ? " (before the scan had armed)" : $" {d.SinceArmedSeconds:0}s after reading asleep")
            : $"woke {d.SinceArmedSeconds:0}s / {d.ProbesSinceArmed} probe(s) after reading asleep";
        if (d.ConnectedAt == default)
        {
            // The wake fired but the session never got as far as logging in.
            Log.Info($"{Tag}: [wake-diag] the wake did not lead to a session (connect or login failed). " +
                     $"Evidence: {edge} ({d.ProbesTotal} probes this park, slowest answer " +
                     $"{d.SlowestAnsweredMs:0}ms of a {WakeProbeTimeout.TotalMilliseconds:0}ms timeout)" +
                     (d.HintSource != null
                         ? ": the router saw the camera calling home but it refused our connection."
                         : ": a probe answered but the camera then refused the connection, which points " +
                           "at the probe having briefly roused it."));
            _fruitlessWakes++; // caught nothing: the next park is stricter too
            return;
        }
        string sleepSaid = d.SleepStatusOnArrival switch
        {
            true => $"the camera said ASLEEP {d.SleepStatusMs:0}ms after connect (it was sleeping when we knocked)",
            false => $"the camera said AWAKE {d.SleepStatusMs:0}ms after connect (it was already up)",
            _ => "the camera never sent a sleepStatus push",
        };
        // The happy case is one short line; the evidence only matters when something is off.
        if (d.SawDetection)
            Log.Info($"{Tag}: self-wake caught{(d.HintSource != null ? " (router wake hint)" : "")}: a detection followed");
        else
            Log.Info($"{Tag}: [wake-diag] {d.Verdict(WakeProbeTimeout.TotalMilliseconds)}.");
        Log.Debug($"{Tag}: [wake-diag] evidence: {edge} " +
                 $"({d.ProbesTotal} probes this park, slowest answer {d.SlowestAnsweredMs:0}ms of a " +
                 $"{WakeProbeTimeout.TotalMilliseconds:0}ms timeout); " +
                 $"{d.UnansweredSummary(WakeProbeTimeout.TotalMilliseconds)}; {sleepSaid}; " +
                 $"first frame {(d.FirstFrameMs is { } ff ? $"{ff:0}ms after connect" : "never arrived")}; " +
                 $"{(d.Blips > 0 ? $"{d.Blips} fast blip(s) ignored earlier this park; " : "")}" +
                 $"{(d.SuppressedEdges > 0 ? $"{d.SuppressedEdges} scan edge(s) treated as housekeeping (hints live); " : "")}" +
                 $"detection during the session: {(d.SawDetection ? "YES" : "none")}; " +
                 $"camera all-clears: {(d.AllClears.Count == 0 ? "none" : string.Join(", ", d.AllClears.Select(s => $"+{s:0.0}s")))}.");

        // Adaptive skepticism (live loop, 2026-07-21): connects on a wake edge
        // that yield NO detection, especially with the camera reporting it was
        // already up, mean the scan is misreading an idle-awake camera's radio
        // power-save as sleep, and every such connect re-wakes it: left alone,
        // a self-sustaining loop that never lets the camera doze. Each fruitless
        // cycle makes the next park's arming stricter and its settle longer;
        // one real catch resets to full sensitivity.
        if (d.SawDetection)
        {
            if (_fruitlessWakes > 0)
                Log.Info($"{Tag}: real catch: wake-scan skepticism reset");
            _fruitlessWakes = 0;
        }
        else if (!d.HintKept) // a kept hint wake is a catch: escalating would throttle the next hint
        {
            _fruitlessWakes++;
            int shift = Math.Min(_fruitlessWakes, MaxWakeSkepticism);
            Log.Info($"{Tag}: that self-wake connect caught nothing ({_fruitlessWakes} in a row" +
                     $"{(d.SleepStatusOnArrival == false ? "; the camera was already up" : "")}): " +
                     $"being more skeptical: the next park needs " +
                     $"{WakeRttDetector.NonFastToArm << shift} uninterrupted sleep-pattern samples " +
                     $"and settles {(WakeSettleWindow * (1 + shift)).TotalSeconds:0}s before scanning, " +
                     "so the camera actually gets to fall asleep");
        }
    }

    private const int MaxMissedPings = 3;

    /// <summary>Session-activity ping (msg 93 every 5 s, like the official client). A firmware that never
    /// answers is tolerated; over TCP, one that answered and then misses three in a row ends the loop (issue #62).</summary>
    private async Task PingLoopAsync(IBcCamera camera, CancellationToken ct)
    {
        bool quiet = false, answered = false;
        int missed = 0;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            try
            {
                await camera.PingAsync(ct).ConfigureAwait(false);
                answered = true;
                missed = 0;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (answered && !_config.Udp && ++missed >= MaxMissedPings)
                {
                    Log.Debug($"{Tag}: {missed} pings unanswered in a row ({ex.Message}): giving up on pings");
                    return;
                }
                if (!quiet)
                {
                    quiet = true;
                    Log.Debug($"{Tag}: ping (msg 93) unanswered ({ex.Message}): continuing to ping for session activity");
                }
            }
        }
    }

    /// <summary>
    /// One battery query at session start: only battery models answer, so this
    /// doubles as power-source detection for the sleep default and seeds the
    /// sidebar reading (msg 252 pushes keep it fresh afterwards).
    /// </summary>
    private async Task ProbeBatteryAsync(IBcCamera camera, CancellationToken ct)
    {
        try
        {
            var info = await camera.GetBatteryInfoAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            if (info != null && BcCamera.ParseBatteryInfo(info) is { } b)
            {
                bool first = !_batteryPowered;
                _batteryPowered = true;
                _battery = b;
                var reading = $"battery at {b.Percent}%{(b.Charging ? ", charging" : "")}";
                if (first)
                    Log.Info($"{Tag}: battery-powered camera detected ({reading}); " +
                             (AllowSleep
                                 ? "it will sleep while nobody watches (set \"always_on\": true to keep it awake)"
                                 : "always_on keeps it awake around the clock"));
                else
                    Log.Debug($"{Tag}: {reading}");
            }
        }
        catch (Exception ex) when (ex is CameraCommandException or TimeoutException)
        {
            // Usually genuine: a mains camera rejects the query. But a battery
            // camera that is merely slow lands here too, and the consequences are
            // invisible (mains idle grace, no battery reading), so say which
            // happened. A real battery camera heals on its first msg-252 push.
            Log.Debug($"{Tag}: battery query unanswered within 3s ({ex.GetType().Name}): " +
                      "treating as mains unless the camera pushes a battery reading");
        }
    }

    /// <summary>Ran the service-port audit for this camera (once per process; a
    /// failed query retries on the next session).</summary>
    private bool _servicesAudited;

    /// <summary>
    /// One-shot audit: ask the camera ITSELF (msg 37) which services are enabled
    /// and warn when a disabled one limits what Neolink can do for it, the live
    /// truth from the camera, never a config assumption. Detached, so catching a
    /// wake-capture event is never delayed by a diagnostic.
    /// </summary>
    private async Task AuditServicePortsAsync(IBcCamera camera, CancellationToken ct)
    {
        try
        {
            var els = await camera.GetServicePortsAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (els == null) return; // firmware without msg 37: retry next session
            var ports = CameraControl.MapServicePorts(els);
            if (ports.Count == 0) return;
            _servicesAudited = true;
            Log.Info($"{Tag}: camera services (live): " + string.Join(" · ", ports.Select(s =>
                $"{s.Service} {s.Port?.ToString() ?? "?"}{(s.Enabled == false ? " OFF" : "")}")));
            ServicesAudited?.Invoke(ports);
            // Missing block or no enable flag = not provably off, never warn on those.
            bool Off(string svc) => ports.FirstOrDefault(s => s.Service == svc)?.Enabled == false;
            bool httpUsable = !Off("http") || !Off("https");
            if (Off("http") && Off("https"))
                Log.Warn($"{Tag}: HTTP and HTTPS are DISABLED on the camera: picture settings, " +
                         "scaled snapshots (small AI frames) and firmware checks cannot work, and " +
                         "dual-lens models answer the fallback snap with multi-megabyte panoramas. " +
                         "The PORTS tab in this camera's settings can enable HTTP.");
            else if (string.IsNullOrWhiteSpace(_config.HttpAddress))
                Log.Info($"{Tag}: the camera has HTTP(S) enabled but no http_address is configured " +
                         "for it in Neolink: add one in the camera's settings to unlock picture " +
                         "settings and small snapshots");
            if (Off("onvif") && !httpUsable)
                Log.Info($"{Tag}: ONVIF is also disabled: the ONVIF imaging fallback for " +
                         "HTTP-less models is unavailable");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug($"{Tag}: service-port audit failed: {Log.Flatten(ex)}");
        }
    }

    /// <summary>
    /// Alarm-push listener riding the same connection as the video stream. Failures
    /// stay local: a camera without motion push must not disturb streaming.
    /// </summary>
    private async Task WatchMotionGuardedAsync(IBcCamera camera, Action<MotionPush> sink, CancellationToken ct)
    {
        // A video doorbell's button press arrives as a "visitor" AI push: worth
        // its own log line even when event recording and MQTT are switched off.
        void LoggedSink(MotionPush push)
        {
            if (push.Active)
            {
                Interlocked.Exchange(ref _lastMotionActiveTicks, DateTime.UtcNow.Ticks);
                // A detection during a wake-capture session is the proof that the
                // wake was real: the whole point of the feature (see WakeDiag).
                if (_wakeDiag is { Reported: false } wd) wd.SawDetection = true;
            }
            else if (_wakeDiag is { Reported: false } wdc && wdc.ConnectedAt != default
                     && wdc.AllClears.Count < 8)
            {
                wdc.AllClears.Add((DateTime.UtcNow - wdc.ConnectedAt).TotalSeconds);
            }
            if (push.Active && (push.AiTypes.Contains("visitor") || push.AiTypes.Contains("doorbell")))
                Log.Info($"{Tag}: doorbell pressed");
            // AI tokens we don't recognize still become events (raw label), but
            // say so once: firmware vocabularies vary, and the token is exactly
            // what's needed to extend the mapping (doorbells especially).
            foreach (var t in push.AiTypes)
                if (!KnownAiTypes.Contains(t) && _reportedAiTypes.Add(t))
                    Log.Info($"{Tag}: camera pushed unrecognized AI type '{t}' (kept as an event label): " +
                             "if this fired when the doorbell was pressed, please report the label");
            sink(push);
        }

        try
        {
            await camera.WatchMotionAsync(LoggedSink, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is CameraCommandException or TimeoutException)
        {
            Log.Warn($"{Tag}: camera declined motion pushes ({ex.Message}); no events this session");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Connection died; the video loop notices and reconnects everything.
            Log.Debug($"{Tag}: motion watch ended: {ex.Message}");
        }
    }

    /// <summary>
    /// Status-push listener riding the same connection as the video stream. These
    /// are purely informational, so any failure stays local to this task.
    /// </summary>
    private async Task WatchStatusGuardedAsync(IBcCamera camera, Action<StatusPush> sink, CancellationToken ct)
    {
        try
        {
            await camera.WatchStatusAsync(sink, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Connection died; the video loop notices and reconnects everything.
            Log.Debug($"{Tag}: status watch ended: {ex.Message}");
        }
    }
}

/// <summary>
/// Evidence for ONE wake-capture cycle, carried from the probe loop into the
/// session it triggered, so the log can say WHY the camera was awake instead of
/// asserting "it woke itself" (issue #44).
///
/// Three explanations produce the same "camera woke itself" line today:
///   1. a real self-wake: the camera's PIR fired and it came up on its own;
///   2. OUR probe woke it: the wake probe is a C2D_C connect request, not a
///      passive ping, so on firmware whose low-power chip forwards it to the
///      main SoC we are the ones turning the camera on, every probe interval,
///      forever (and flattening the battery doing it);
///   3. it was never asleep: probes timed out on a camera that answers
///      slowly, manufacturing a false asleep→awake edge.
///
/// The discriminators, all recorded here: how quickly the "wake" followed our
/// arming probe (case 2 lands within one probe interval, every time), how close
/// answered probes run to the timeout (case 3), what the camera's own
/// sleepStatus says on arrival (asleep→awake means we caught it waking), and
/// how long the first frame took (a cold radio start is slower than a camera
/// that was already up).
/// </summary>
internal sealed class WakeDiag
{
    public DateTime ParkedAt;
    public DateTime ArmedAt;
    public DateTime EdgeAt;
    public DateTime ConnectedAt;
    public int ProbesSinceArmed;
    public int ProbesTotal;
    public double SlowestAnsweredMs;
    // Unanswered probes carry as much signal as answered ones, and it is the
    // discriminator the answered-only view is missing: a probe that burned the WHOLE
    // timeout was probably a slow answer we gave up waiting for (light sleep, the
    // low-power chip fielding it), while one that failed FAST is genuine silence,
    // nobody home, i.e. really asleep. Same number, opposite conclusions.
    public int UnansweredCount;
    public double FastestUnansweredMs = double.MaxValue;
    public double SlowestUnansweredMs;
    public double? FirstFrameMs;
    public bool? SleepStatusOnArrival;   // camera's own msg 623: true = it said asleep
    public double? SleepStatusMs;
    public bool SawDetection;
    public bool Reported;
    /// <summary>Scan wake edges NOT connected to because the router's hints were
    /// live and no hint accompanied them: the camera's housekeeping wakes. Carried
    /// into the diag of whatever session eventually starts this park.</summary>
    public int SuppressedEdges;
    /// <summary>Fast runs that collapsed before the wake confirmation while armed.
    /// Many blips in one park suggest wakes shorter than the scan can confirm (or
    /// an idle-awake camera's housekeeping); zero blips before a reported miss
    /// means the camera's own PIR never fired.</summary>
    public int Blips;
    /// <summary>True while the edge came from the ICMP RTT scan, which cannot wake
    /// or disturb the camera: the "our probe woke it" verdict is then impossible
    /// by construction. Cleared if the legacy transport probe produced the edge.</summary>
    public bool NonWakingScan;
    /// <summary>Set when an external wake hint (router syslog / the wake-hint API)
    /// produced the edge instead of the ping scan: who reported it, in words.
    /// Hints are event-grade, the router saw the camera itself calling the push
    /// service, so they may fire before the scan is even armed.</summary>
    public string? HintSource;
    /// <summary>A hint-opened wake kept as an event: a catch, not a misfire.</summary>
    public bool HintKept;
    /// <summary>Seconds after connect of each camera all-clear push (first 8):
    /// the evidence for a truncated wake window.</summary>
    public readonly List<double> AllClears = new();

    public double SinceArmedSeconds =>
        ArmedAt == default ? -1 : (EdgeAt - ArmedAt).TotalSeconds;

    public void OnProbe(bool answered, double ms)
    {
        ProbesTotal++;
        if (ArmedAt != default) ProbesSinceArmed++;
        if (answered)
        {
            if (ms > SlowestAnsweredMs) SlowestAnsweredMs = ms;
        }
        else
        {
            UnansweredCount++;
            if (ms < FastestUnansweredMs) FastestUnansweredMs = ms;
            if (ms > SlowestUnansweredMs) SlowestUnansweredMs = ms;
        }
    }

    /// <summary>How the unanswered probes failed, in words: the evidence for whether
    /// "asleep" was real. Within 15% of the timeout means we abandoned a slow answer;
    /// failing well short of it means the camera genuinely said nothing.</summary>
    public string UnansweredSummary(double probeTimeoutMs)
    {
        if (UnansweredCount == 0) return "no unanswered probes";
        string verdict = FastestUnansweredMs >= probeTimeoutMs * 0.85
            ? "all burned the full timeout, so these look like slow answers, not silence"
            : SlowestUnansweredMs < probeTimeoutMs * 0.85
                ? "all failed well short of the timeout, so this looks like genuine silence"
                : "mixed: some burned the timeout, some failed fast";
        return $"{UnansweredCount} unanswered ({FastestUnansweredMs:0}-{SlowestUnansweredMs:0}ms " +
               $"of a {probeTimeoutMs:0}ms timeout), {verdict}";
    }

    /// <summary>The one-line verdict, written when the woken session ends.</summary>
    public string Verdict(double probeTimeoutMs)
    {
        // A detection during the session outranks every heuristic below: it is the
        // event wake-capture exists to catch, and a REAL wake's edge probe is
        // NATURALLY slow (the SoC answers while still booting, 4.9 s measured on
        // a genuine catch), so the latency check must never get to veto this.
        if (SawDetection)
            return HintSource != null
                ? "REAL self-wake (router wake hint): the camera phoned home, the hint fired, and a " +
                  "detection followed"
                : "REAL self-wake: a detection followed, which is exactly what wake-capture is for";
        if (HintSource != null && HintKept)
            return "HINT KEPT, no detection push followed, but the wake footage is kept as a motion " +
                   "event (Motion is ticked; some models never re-deliver a detection to a session " +
                   "opened after they classified)";
        // A hint with no detection: rule too broad, or a model that never pushes
        // to a late session. SawDetection is pre-filter, so the event-type
        // selection cannot cause this.
        if (HintSource != null)
            return "HINT MISFIRE: the router reported the camera calling home, but no detection followed. " +
                   "If this repeats, tighten the firewall rule to the push host only (TCP 443), or tick " +
                   "Motion to keep hint wakes as events";
        // Our own probe woke it: the answer came on the FIRST probe after arming,
        // i.e. the camera was asleep until we knocked. A real motion wake has no
        // reason to land inside that one interval. IMPOSSIBLE for the ICMP RTT
        // scan (pings don't reach the main processor), only the legacy transport
        // probe, on ICMP-blocked networks, can still earn this verdict.
        if (!NonWakingScan && ProbesSinceArmed <= 1 && SleepStatusOnArrival != false)
            return "LIKELY OUR PROBE woke the camera (it answered the first probe after reading asleep, " +
                   "and no detection followed): wake-capture is costing battery instead of saving it";
        // Answers were crowding the timeout, so the "asleep" reading is suspect.
        // RTT-scan parks judge by pattern, not timeout, so this only means
        // something for the legacy transport probe.
        if (!NonWakingScan && SlowestAnsweredMs > probeTimeoutMs * 0.6)
            return $"SUSPECT FALSE ASLEEP: answered probes ran to {SlowestAnsweredMs:0}ms against a " +
                   $"{probeTimeoutMs:0}ms timeout, so the unanswered ones may be slow answers, not sleep";
        return "INCONCLUSIVE: the wake did not follow our probe immediately, but no detection arrived either";
    }
}

/// <summary>
/// The wake-capture sleep→wake edge, read from PING ROUND-TRIP PATTERNS.
/// Field data (Argus Solar, 1 s pings): a sleeping camera's Wi-Fi module answers
/// through a power-save sawtooth, RTTs climbing 150→950 ms as the radio naps
/// between beacon windows, while an awake main processor answers dead flat at
/// 2–15 ms. Single samples overlap (mid-sleep dips of 37/52/60 ms occur, and an
/// awake camera can hiccup high), so no single ping means anything; the PATTERN
/// does: it arms after a sustained run of non-fast samples (sleep), and fires
/// only on <see cref="FastToFire"/> CONSECUTIVE fast answers, a run that in the
/// captures only ever appears when the camera is truly up. Misses count as
/// non-fast, so radios that power off entirely arm the same way, and their
/// first fast answers after silence fire the same edge.
/// </summary>
internal sealed class WakeRttDetector
{
    /// <summary>An answer at or above LAN-flat speed. Awake answers measure
    /// 2–15 ms; 50 leaves jitter margin without admitting the sawtooth.</summary>
    public const double FastMs = 50;
    /// <summary>Non-fast samples in a row before the camera counts as asleep:
    /// ~24 s of sustained power-save pattern at the 3 s scan cadence. A single
    /// fast dip resets it, which only delays arming; sleep lasts minutes.</summary>
    public const int NonFastToArm = 8;
    /// <summary>Consecutive fast answers that mean "the main processor is up".
    /// Three: isolated dips never chain, real wakes hold flat for many samples.</summary>
    public const int FastToFire = 3;

    private int _nonFast;
    private int _fastRun;

    /// <summary>Arming threshold for THIS park. Defaults to NonFastToArm; the
    /// probe loop raises it after fruitless self-wake connects (adaptive
    /// skepticism, live loop 2026-07-21): an IDLE-AWAKE camera's radio power-save
    /// also pings as a sawtooth, so right after a session the scan can read
    /// "asleep" on a camera that never dozed, connect on its next housekeeping
    /// flat, and re-wake it: a loop that never lets it sleep. Requiring a much
    /// longer uninterrupted pattern breaks the loop: a truly sleeping camera
    /// passes anyway (sleep lasts hours), an idle-awake one keeps interrupting
    /// the count with flats and never arms, so it finally gets to doze off.</summary>
    public int ArmThreshold { get; init; } = NonFastToArm;

    /// <summary>True once the sleep pattern has been established: a fast run
    /// after this is a wake edge.</summary>
    public bool Armed { get; private set; }

    /// <summary>Length of the fast run in progress (0 when the last sample was
    /// non-fast). The probe loop reads this to burst the confirm probes while a
    /// run is live and to notice runs that collapsed before confirming.</summary>
    public int FastRun => _fastRun;

    /// <summary>Feed one scan sample (RTT in ms, or null for a miss). Returns
    /// true exactly when the wake edge is detected.</summary>
    public bool OnSample(double? rttMs)
    {
        bool fast = rttMs is { } ms && ms < FastMs;
        if (!fast)
        {
            _fastRun = 0;
            if (++_nonFast >= ArmThreshold) Armed = true;
            return false;
        }
        _nonFast = 0;
        return ++_fastRun >= FastToFire && Armed;
    }
}
