// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Reflection;
using Neolink;
using Neolink.Config;
using Neolink.Mqtt;
using Neolink.Protocol;
using Neolink.Recording;
using Neolink.Rtsp;
using Neolink.Streaming;
using Neolink.Web;

// Single source of truth: <Version> in Neolink.Server.csproj. Release builds
// override it with the git tag (docker.yml passes -p:Version), so the reported
// version increments with every release without touching code. The build may
// append "+<commit>" to the informational version, not for human eyes.
string Version = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
    .InformationalVersion.Split('+')[0] ?? "0.0.0";

var argList = args.ToList();
string? command = null;
string? configPath = null;
string? logPath = null;
bool serviceMode = false;
bool demoMode = false;

for (int i = 0; i < argList.Count; i++)
{
    var a = argList[i];
    switch (a)
    {
        case "--help" or "-h":
            PrintHelp();
            return 0;
        case "--version" or "-V":
            Console.WriteLine($"neolink.net {Version}");
            return 0;
        case "--verbose" or "-v":
            Log.Level = Neolink.LogLevel.Debug;
            break;
        case "--config" or "-c":
            if (i + 1 >= argList.Count) return Fail("--config requires a path");
            configPath = argList[++i];
            break;
        case var s when s.StartsWith("--config="):
            configPath = s["--config=".Length..];
            break;
        case "--log":
            if (i + 1 >= argList.Count) return Fail("--log requires a path");
            logPath = argList[++i];
            break;
        case var s when s.StartsWith("--log="):
            logPath = s["--log=".Length..];
            break;
        case "--service":
            serviceMode = true;
            break;
        case "--demo":
            demoMode = true;
            break;
        case "rtsp" or "selftest" or "probe":
            command = a;
            break;
        default:
            return Fail($"Unknown argument: {a}");
    }
}

command ??= "rtsp";

// The file sink attaches before anything can go wrong, because its whole reason
// to exist is runs where nothing else records what went wrong: a Windows service
// has no console, and stdout in general only lives as long as its terminal.
if (logPath != null && !Log.AttachFile(logPath, out var logError))
    return Fail($"--log '{logPath}' is unusable: {logError}");

// A Windows service must check in with the Service Control Manager promptly
// after launch, so this runs before the config is even read. From a console the
// dispatcher reports "no SCM here" and the flag downgrades to a no-op: the same
// installed command line works at a prompt for testing.
bool runningAsService = false;
if (serviceMode && command == "rtsp")
{
    if (!OperatingSystem.IsWindows())
        return Fail("--service is the Windows service entry point and does nothing on this OS");
    runningAsService = WindowsService.TryStart();
}

if (command == "selftest")
    return SelfTest.Run(configPath) ? 0 : 1;

// Demo mode builds its whole world, synthetic footage, seeded history, a
// throwaway config, under one temp root, wiped at the next demo start. The
// scratch config file exists only so the admin editor has something to edit.
Neolink.Demo.DemoRig? demoRig = null;
if (demoMode && command == "rtsp")
{
    if (Neolink.Media.Ffmpeg.ExePath == null)
        return Fail("--demo draws its synthetic cameras with ffmpeg: install ffmpeg on PATH (or set NEOLINK_FFMPEG)");
    Log.Info("Demo mode: generating synthetic cameras (a few seconds of ffmpeg)...");
    try
    {
        demoRig = Neolink.Demo.DemoRig.Prepare();
    }
    catch (Exception ex)
    {
        return Fail($"demo setup failed: {ex.Message}");
    }
    configPath = demoRig.ConfigPath;
    Log.Info($"Demo mode: nothing is saved, everything lives under {demoRig.Root} and is wiped at the next start");
}

if (configPath == null)
{
    // Convenience: look for config.json in the working directory, then next to the executable
    var candidates = new[]
    {
        "config.json", "config.toml",
        Path.Combine(AppContext.BaseDirectory, "config.json"),
        Path.Combine(AppContext.BaseDirectory, "config.toml"),
    };
    configPath = candidates.FirstOrDefault(File.Exists);
    if (configPath == null)
        return Fail("Missing --config <path-to-config.json> (no config.json found in the current directory or next to the executable)");
    Log.Info($"Using config file: {Path.GetFullPath(configPath)}");
}

// First run with an explicit --config path that doesn't exist yet (the Docker /
// Unraid / add-on case): write a commented starter config so the container boots
// straight to the web UI instead of crash-looping on a missing file. The user
// edits it to add cameras and restarts. Only reached with an explicit --config
// path: the working-directory search above returns only files that exist.
if (!File.Exists(configPath))
{
    try
    {
        var full = Path.GetFullPath(configPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        // A service install has no volume to map later: give it a working
        // recording setup out of the box, next to the config, changeable in the
        // web UI's admin settings. Container starters keep the commented hint:
        // there the path only means something once a volume backs it.
        var recDefault = runningAsService
            ? Path.Combine(Path.GetDirectoryName(full)!, "recordings")
            : null;
        File.WriteAllText(full, StarterConfig(recDefault));
        Log.Info($"No config file found: wrote a starter config to {full}. " +
                 "Edit it to add your cameras (see the comments inside), then restart.");
    }
    catch (Exception ex)
    {
        return Fail($"No config at '{configPath}', and a starter could not be created there: {ex.Message}");
    }
}

NeolinkConfig config;
if (demoRig != null)
{
    config = demoRig.Config;   // built in code; the file on disk is a scratch pad
}
else
{
    try
    {
        config = NeolinkConfig.Load(configPath);
    }
    catch (Exception ex)
    {
        return Fail($"Failed to load config '{configPath}': {ex.Message}");
    }
}

// On-demand camera-discovery diagnostic: run the sweep once, now, for every
// Baichuan camera, then exit. This is the way to probe a battery camera:
// wake it (motion or the Reolink app), run this immediately, and the report
// lands while it is awake, instead of waiting for the background sweep's next
// 15-minute window to happen to coincide with a wake. Add --verbose for the
// full ability-table dump.
if (command == "probe")
{
    var targets = config.Cameras.Where(c => !c.IsGenericRtsp).ToList();
    if (targets.Count == 0)
        return Fail("No Baichuan cameras in the config to probe (generic RTSP cameras are skipped)");
    using var probeCts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; probeCts.Cancel(); };
    foreach (var cam in targets)
    {
        try { await CameraProbe.SweepAsync($"{cam.Name} (probe)", cam, probeCts.Token); }
        catch (OperationCanceledException) { break; }
        catch (Exception ex) { Log.Warn($"{cam.Name} (probe): [discover] sweep failed: {Log.Flatten(ex)}"); }
    }
    return 0;
}

// Capture log lines from here on for the web UI's admin log stream: created
// before anything interesting happens so startup lines are in the backlog.
var logBuffer = new Neolink.Web.LogBuffer();
Log.Tap = logBuffer.Publish;

Log.Info($"Neolink.NET {Version} starting");
var tzOffset = DateTimeOffset.Now.Offset;
Log.Info($"Local time: {DateTime.Now:yyyy-MM-dd HH:mm:ss} " +
         $"({TimeZoneInfo.Local.Id}, UTC{(tzOffset < TimeSpan.Zero ? "-" : "+")}{tzOffset:hh\\:mm}), " +
         "set the TZ env var to change it");

// Server-side UI state (accounts, runtime settings) lives in state_dir: the
// config directory unless relocated (e.g. because the config mount is read-only).
var configDir = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
var stateDir = config.Ui.StateDir ?? configDir;
try
{
    Directory.CreateDirectory(stateDir);
}
catch (Exception ex)
{
    return Fail($"ui.state_dir '{stateDir}' is unusable: {ex.Message}");
}
if (stateDir != configDir)
    Log.Info($"UI state directory: {stateDir}");

var timelineScrubSettings = new TimelineScrubSettings(stateDir, configPath, config);

using var shutdown = new CancellationTokenSource();
// The SCM's stop button and Ctrl+C are the same request; route them to the
// same place. (A stop that raced the startup is latched and lands here too.)
if (runningAsService)
    WindowsService.OnStop = () =>
    {
        Log.Info("Service stop requested: shutting down...");
        try { shutdown.Cancel(); } catch (ObjectDisposedException) { }
    };
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    if (!shutdown.IsCancellationRequested)
    {
        Log.Info("Shutting down...");
        try { shutdown.Cancel(); } catch (ObjectDisposedException) { }
    }
};
// docker stop / systemd: the web host swallows SIGTERM and stops only itself, so take it here too.
using var sigterm = OperatingSystem.IsWindows() ? null
    : System.Runtime.InteropServices.PosixSignalRegistration.Create(
        System.Runtime.InteropServices.PosixSignal.SIGTERM, ctx =>
        {
            ctx.Cancel = true;
            if (shutdown.IsCancellationRequested) return;
            Log.Info("Shutting down...");
            try { shutdown.Cancel(); } catch (ObjectDisposedException) { }
        });
// ProcessExit also fires on exits WE initiated (Ctrl+C, the UI's restart
// button), by then Main has finished and the `using` has disposed the CTS,
// so Cancel would throw ObjectDisposedException into the exit handler.
AppDomain.CurrentDomain.ProcessExit += (_, _) =>
{
    try { shutdown.Cancel(); } catch (ObjectDisposedException) { }
};

// The demo world has a lifespan: continuous recording accrues gigabytes per
// hour, and a hosted demo accumulates visitors' fiddling. A clean exit every
// six hours bounds both: the supervisor (docker --restart, systemd) starts a
// fresh world; the wipe-on-start does the cleaning. A console run just ends.
if (demoRig != null)
{
    Log.Info("Demo mode: the world resets every 6 hours (clean exit, run under " +
             "a restart policy such as docker --restart when hosting this)");
    var demoShutdown = shutdown;
    _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(TimeSpan.FromHours(6), demoShutdown.Token);
            Log.Info("Demo reset: six hours are up, exiting so the supervisor can start a fresh world");
            demoShutdown.Cancel();
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    });
}

var users = config.Users.ToDictionary(u => u.Name, u => u.Pass);
if (users.Count > 0)
    Log.Warn("RTSP is unencrypted: usernames and passwords are exchanged in plaintext.");

var viewers = new ViewerRegistry();
var server = new RtspServer(users) { Viewers = viewers };
var tasks = new List<Task>();
var webCameras = new List<WebCameraInfo>();
var cameraLogins = new CameraLogins(Path.GetFullPath(configPath));
// Router wake hints (wake_hints.syslog_port) route to each camera's wake-probe
// owner by source IP; populated as the cameras are built below.
var wakeHintTargets = new List<CameraService>();
// Cameras whose PTZ is offered on the shared ONVIF port (ptz_share); the port starts after the loop.
var sharedPtzCameras = new List<Neolink.Onvif.OnvifPtzCamera>();

// MQTT / Home Assistant bridge is created after the cameras are built (below) so
// it can reference their controls; declared here so motion wiring can reach it.
HomeAssistantMqtt? mqtt = null;

// Recording (detection events + continuous), when a storage path is configured.
EventStore? eventStore = null;
ScrubTrackStore? scrubStore = null;
RecordingSettings? recordingSettings = null;
StorageLocations? storage = null;
if (config.Recording is { } recCfg)
{
    try
    {
        storage = new StorageLocations(recCfg);
        eventStore = new EventStore(storage.MainRoot,
            storage.HasClipsTier ? storage.ClipsRoot : null, storage.ArchiveRoot);
        scrubStore = new ScrubTrackStore(eventStore);
        eventStore.Load();
        var backfillStore = eventStore;
        _ = Task.Run(() => backfillStore.BackfillClipLengthsAsync(shutdown.Token));
        // Segment lengths outlive a restart, so the timeline does not re-read every header.
        eventStore.UseSegmentLengthIndex(Path.Combine(stateDir, "segment-lengths"));
        _ = Task.Run(() => backfillStore.RunSegmentLengthIndexAsync(shutdown.Token));
        // Runtime switches live in the state dir; older locations (config dir,
        // recordings root) are checked once for migration.
        recordingSettings = new RecordingSettings(stateDir, configDir, eventStore.Root);
        Log.Info($"Recording to {eventStore.Root} " +
                 $"(default retention, events: {(recCfg.RetentionDays > 0 ? $"{recCfg.RetentionDays} days" : "forever")}, " +
                 $"continuous: {(recCfg.EffectiveContinuousRetentionDays > 0 ? $"{recCfg.EffectiveContinuousRetentionDays} days" : "forever")}; " +
                 "per-camera overrides apply)");
        if (storage.HasClipsTier)
            Log.Info($"Recording: event clips go to the fast tier at {storage.ClipsRoot}");
        if (storage.ArchiveRoot is { } archRoot)
            Log.Info($"Recording: archive tier at {archRoot}, cameras opt in from the web UI");
        // Catch the common Docker footgun where separate tier paths silently land
        // on the same (root) filesystem because their bind mounts never attached.
        foreach (var warn in storage.SharedVolumeWarnings())
            Log.Warn($"Storage: {warn}");
        // Per-camera lifecycle: the cleanup pass sees storage-directory names, so map
        // them back to camera names to look up each camera's settings. Archiving is
        // a per-camera opt-in and needs the archive tier to exist.
        var store = eventStore;
        var settings = recordingSettings;
        bool hasArchive = storage.HasArchiveTier;
        var camerasByDir = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in config.Cameras)
            camerasByDir.TryAdd(EventStore.SafeName(c.Name), c.Name);
        EventStore.CameraStoragePolicy PolicyFor(string dirName)
        {
            var name = camerasByDir.TryGetValue(dirName, out var n) ? n : dirName;
            var s = settings.Get(name);
            return new EventStore.CameraStoragePolicy(
                s.EventRetentionDays ?? recCfg.RetentionDays,
                s.ContinuousRetentionDays ?? recCfg.EffectiveContinuousRetentionDays,
                ArchiveEvents: hasArchive && s.ArchiveEvents,
                ArchiveContinuous: hasArchive && s.ArchiveContinuous,
                ArchiveDeleteDays: s.ArchiveRetentionDays ?? 0);
        }
        tasks.Add(Task.Run(() => store.RunRetentionAsync(PolicyFor, shutdown.Token)));
        if (recCfg.DiskLimitPercent is { } pct && storage.DiskLimitPercent == null)
            Log.Warn(recCfg.DeleteOldestWhenFull
                ? $"Recording: disk_limit_percent {pct} is ignored: use a whole number from 50 to 99"
                : $"Recording: disk_limit_percent {pct} is ignored: it only works with delete_oldest_when_full on");
        if (recCfg.DeleteOldestWhenFull)
        {
            StorageLocations locations = storage;
            Log.Info("Recording: when a disk runs low, the oldest footage makes room (recording.delete_oldest_when_full)");
            if (storage.DiskLimitPercent is { } limit)
                Log.Info($"Recording: the oldest footage makes room once the recordings volume is {limit}% used (recording.disk_limit_percent)");
            tasks.Add(Task.Run(() => store.RunDiskPressureAsync(locations, PolicyFor, shutdown.Token)));
        }
    }
    catch (Exception ex)
    {
        Log.Error($"Recording disabled: cannot use storage path '{recCfg.Path}': {ex.Message}");
        eventStore = null;
        scrubStore = null;
        storage = null;
    }
}

// Free-space trend per storage location (persisted in the state dir): feeds the
// monitor's "~N days until full at the current rate" forecast.
StorageForecast? storageForecast = null;
if (storage != null)
{
    storageForecast = new StorageForecast(storage, stateDir);
    tasks.Add(Task.Run(() => storageForecast.RunAsync(shutdown.Token)));
}

// Email notifications for critical alerts (opt-in, configured in the web UI).
// Fully isolated: the notifier and its alert monitor run on their own tasks and
// swallow every failure, so a mis-set or unreachable mail server can never affect
// recording, streaming or MQTT. The SMTP password is encrypted at rest.
var secretProtector = new Neolink.Notifications.SecretProtector(stateDir);
var notificationStore = new Neolink.Notifications.NotificationStore(stateDir, secretProtector);
var notifier = new Neolink.Notifications.Notifier(notificationStore, Environment.MachineName);
// Detection-event emails: one emailer for all cameras (its per-camera opt-in
// and cooldown live in settings); wired to each recorder as it is built below.
Neolink.Notifications.EventEmailer? eventEmailer = null;
// Phone alerts (Web Push); sends nothing until the accounts are known below.
var pushService = new Neolink.Notifications.PushService(stateDir, secretProtector, recordingSettings)
{
    ServerName = Environment.MachineName,
};
Neolink.Recording.SdFill? sdFill = null;
// Emergency mode (beta): a server-wide overlay that forces notifications on and
// latches sirens/lights. Camera actions are bound after the camera list exists.
var emergencyStore = new Neolink.Notifications.EmergencyStore(stateDir);
var emergency = new Neolink.Notifications.EmergencyMode(emergencyStore,
    () => webCameras.Select(c => new Neolink.Notifications.EmergencyCamera(c.Name, c.Control)
    {
        Suspended = c.Suspended,
        SetSuspended = c.SetSuspended,
        PrivacyOn = c.PrivacyOn,
        SetHoldAwake = c.SetHoldAwake,
    }).ToList());
// Live object boxes (preview): the detector itself runs in the browser, so the
// server only stores the switch and keeps the files the page loads.
var detectStore = new Neolink.Detect.DetectStore(stateDir);
var cameraClockStore = new Neolink.Streaming.CameraClockStore(stateDir);
Neolink.Streaming.CameraClock.Store = cameraClockStore;
var detectAssets = new Neolink.Detect.DetectAssets(stateDir);
// Housekeeping, on the hour like the recordings' own: a feature switched off
// should not go on holding 35 MB of state dir. Not done the moment it is switched
// off: turning it off and straight back on is a normal thing to do, and that
// would cost the download twice.
tasks.Add(Task.Run(async () =>
{
    while (!shutdown.IsCancellationRequested)
    {
        try { await Task.Delay(TimeSpan.FromHours(1), shutdown.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        try { detectAssets.Tidy(detectStore.Snapshot()); }
        catch (Exception ex) { Log.Warn($"Live object boxes: tidy pass failed: {Log.Flatten(ex)}"); }
    }
}));
var recordingHealth = new Neolink.Recording.RecordingHealth();
tasks.Add(Task.Run(() => notifier.RunAsync(shutdown.Token)));

// AI event descriptions (opt-in, configured in the web UI): completed detection
// events send a 1 fps low-res frame burst to an OpenAI-style LLM (LM Studio and
// friends) and store its answer on the event. Isolated exactly like the notifier:
// a bounded queue and one worker task, so a slow or dead model can never
// affect recording, streaming or MQTT. The API key is encrypted at rest.
var aiStore = new Neolink.Ai.AiStore(stateDir, secretProtector);
Neolink.Ai.AiDescriber? aiDescriber = null;
if (eventStore != null && recordingSettings != null)
{
    var recSettingsForAi = recordingSettings;
    aiDescriber = new Neolink.Ai.AiDescriber(aiStore, eventStore,
        cam => recSettingsForAi.Get(cam).AiDescribe,
        cam => recSettingsForAi.Get(cam).AiContext);
    var describer = aiDescriber;
    tasks.Add(Task.Run(() => describer.RunAsync(shutdown.Token)));
    // Say up front which frame pipeline this install has: "why no ffmpeg in
    // my logs" should be answerable from the startup banner, not archaeology.
    Log.Info(Neolink.Ai.AiPreroll.FfmpegPath is { } ffPath
        ? $"AI describe: ffmpeg at {ffPath}, stream frame sampling, pre-trigger frames and downscaling active"
        : "AI describe: no ffmpeg found, frames come from camera snapshots only " +
          "(install ffmpeg or set NEOLINK_FFMPEG to add stream sampling, pre-trigger frames and downscaling)");
}
else if (Neolink.Media.Ffmpeg.ExePath == null)
{
    // Same banner for installs without AI: event emails sample their snapshots
    // with ffmpeg too, and "I asked for 3 snapshots and got 1" must not require
    // reading the source to explain.
    Log.Info("No ffmpeg found: features that sample video frames fall back to single " +
             "snapshots (event emails attach the thumbnail only). Install ffmpeg or set " +
             "NEOLINK_FFMPEG; the Docker image ships one.");
}

// Footage encryption (opt-in via recording.encrypt): new clips, segments
// and thumbnails are written as chunked AES-256-GCM. The vault gets the key
// whenever recording exists AT ALL, even with the switch off, so footage
// recorded while it WAS on stays playable after toggling back. Reads sniff the
// format, so plaintext and encrypted footage live side by side forever.
if (config.Recording != null)
{
    FootageVault.Configure(secretProtector.DeriveSubKey("neolink-footage-master-v1"),
        encryptNew: config.Recording.Encrypt);
    if (config.Recording.Encrypt)
    {
        Log.Info("Recording: footage encryption is ON, new footage is written " +
                 "AES-256-GCM; earlier plaintext footage keeps playing. Back up the key " +
                 $"({Neolink.Notifications.SecretProtector.KeyEnvVar} or the state dir's " +
                 $"{Neolink.Notifications.SecretProtector.KeyFileName}), without it the footage is gone. " +
                 $"Key in use: {secretProtector.KeySource}, fingerprint {secretProtector.Fingerprint}.");
        // Encrypting footage with a key that lives ON the footage disk protects
        // nothing against that disk being stolen: say so where it will be seen.
        if (secretProtector is { KeySource: "file", KeyFile: { } keyFile }
            && storage != null && storage.SharesVolumeWith(keyFile, out var keyTier))
            Log.Warn($"Footage encryption: the key file ({keyFile}) sits on the SAME disk as the " +
                     $"{keyTier} storage: a stolen disk would carry its own key. Move ui.state_dir " +
                     $"to a different disk, or provide the key via " +
                     $"{Neolink.Notifications.SecretProtector.KeyEnvVar} so it never touches disk.");
        if (secretProtector.KeySource == "ephemeral")
            Log.Warn("Footage encryption: the key is EPHEMERAL (unwritable state dir), footage " +
                     "encrypted this run becomes UNREADABLE after a restart. Fix the state dir now.");
    }
}

// Motion pushes fan out to the recorder and/or the MQTT bridge; wired after both
// exist (the bridge needs the camera list, built below).
var motionTargets = new List<(IReadOnlyList<CameraService> Services, string Name, Action<MotionPush>? RecorderSink)>();
// The same, for non-Reolink cameras whose detections arrive over ONVIF's event
// service. Wired in the same place and for the same reason: the MQTT bridge does
// not exist until the camera list is built.
var onvifEventTargets = new List<(OnvifEventService Events, string Name, Action<MotionPush>? RecorderSink)>();

// Per-camera runtime state that survives restarts (today: the SUSPEND flag,
// Neolink holds no connection to the camera, so it can't be viewed or recorded).
// Shared by the web API / MQTT bridge (which toggle it) and applied at startup.
var cameraState = new Neolink.Web.CameraStateStore(stateDir);
Neolink.Web.SdListings.Configure(stateDir);

foreach (var cam in config.Cameras)
{
    var permitted = config.PermittedUsersFor(cam);

    // Each RTSP client picks its audio codec on the URL: ?audio=opus asks for
    // the transcoded track, ?audio=original for the camera's own, the NVR can
    // record the camera's AAC while the WebRTC gateway pulls Opus from the same
    // hub. A bare URL serves the camera's audio_transcode default. Unsupported
    // formats (and Opus without a usable ffmpeg) are refused at DESCRIBE with a
    // log line saying why.
    bool ffmpegPresent = Neolink.Media.Ffmpeg.ExePath != null;
    bool defaultOpus = cam.AudioTranscode == "opus" && ffmpegPresent;
    if (cam.AudioTranscode == "opus" && !ffmpegPresent)
        Log.Warn($"{cam.Name}: audio_transcode \"opus\" needs ffmpeg: none was found, serving original " +
                 "audio (install ffmpeg on PATH or point NEOLINK_FFMPEG at one)");
    RtspMount Mount(string path, IStreamHub hub)
    {
        var m = new RtspMount { Path = path, Hub = hub, PermittedUsers = permitted, Opus = defaultOpus };
        server.AddMount(m);
        return m;
    }

    var webStreams = new List<WebStreamInfo>();
    ICameraControl control;
    CameraService? primaryService = null;
    var camServices = new List<CameraService>();
    var pullServices = new List<RtspCameraService>();
    // Detections from a non-Reolink camera, over ONVIF's event service. Null for a
    // Baichuan camera, whose alarms ride the connection it already holds.
    OnvifEventService? onvifEvents = null;
    var demoServices = new List<Neolink.Demo.DemoCameraService>();

    if (cam.Demo)
    {
        // Demo camera: the same hub, mounts and recorders as a real one, only
        // the source differs (a pump looping generated footage instead of a
        // camera connection). No Baichuan control surface; snapshots come from
        // the synthetic frames so events still get thumbnails.
        var source = demoRig!.Sources[cam.Name];
        var hub = new StreamHub($"{cam.Name} mainStream");
        Mount($"/{cam.Name}/mainStream", hub);
        Mount($"/{cam.Name}", hub);
        webStreams.Add(new WebStreamInfo("mainStream", $"/{cam.Name}/mainStream", hub));
        var demoService = new Neolink.Demo.DemoCameraService(cam.Name, source, hub);
        demoService.SetSuspended(cameraState.Suspended(cam.Name));
        demoServices.Add(demoService);
        tasks.Add(Task.Run(() => demoService.RunAsync(shutdown.Token)));
        control = new Neolink.Demo.DemoCameraControl(cam.Name, demoService, source.Thumb);
    }
    else if (cam.IsGenericRtsp)
    {
        // Generic (non-Reolink) camera: pull its RTSP URL(s) into hubs. It streams
        // and records, but has no Baichuan control surface and no motion pushes.
        int rtspIndex = 0;
        void AddRtsp(string url, string suffix, bool alsoRoot)
        {
            var hub = new StreamHub($"{cam.Name} {suffix}");
            Mount($"/{cam.Name}/{suffix}", hub);
            if (alsoRoot)
                Mount($"/{cam.Name}", hub);
            webStreams.Add(new WebStreamInfo(suffix, $"/{cam.Name}/{suffix}", hub));
            var service = new RtspCameraService($"{cam.Name} {suffix}", url, hub,
                TimeSpan.FromSeconds(2 * rtspIndex++));
            service.SetSuspended(cameraState.Suspended(cam.Name)); // restore persisted suspend
            pullServices.Add(service);
            tasks.Add(Task.Run(() => RunRtspGuardedAsync(service, $"{cam.Name} ({suffix})", shutdown.Token)));
        }
        if (cam.RtspMain != null) AddRtsp(cam.RtspMain, "mainStream", alsoRoot: true);
        if (cam.RtspSub != null) AddRtsp(cam.RtspSub, "subStream", alsoRoot: cam.RtspMain == null);
        // ONVIF is where ALL of a non-Reolink camera's settings come from: device
        // identity, encoder profiles, picture, PTZ, overlays, reboot. It is found on
        // the stream URL's own host unless onvif_address says otherwise, and it
        // signs in with the login that URL carries (onvif_address can carry its own
        // when the camera keeps separate accounts). A camera with ONVIF switched off
        // is unaffected: it streams and records exactly as before.
        var rtspUrls = new List<(string Kind, string Url)>();
        if (cam.RtspMain != null) rtspUrls.Add(("mainStream", cam.RtspMain));
        if (cam.RtspSub != null) rtspUrls.Add(("subStream", cam.RtspSub));
        // The same construction the camera editor's test probe uses, so the two
        // agree on the ports tried and the login used.
        var genericOnvif = OnvifClient.ForGenericCamera(cam.OnvifAddress, rtspUrls.FirstOrDefault().Url, cam.Name);
        var genericControl = new GenericCameraControl(cam.Name, pullServices, genericOnvif, rtspUrls);
        control = genericControl;
        // Detections. A Reolink camera pushes its alarms down the Baichuan
        // connection; the open standard has no equivalent, so this holds a
        // pull-point subscription and long-polls it. A camera whose ONVIF has no
        // event service (or none reachable) simply never subscribes, and everything
        // that depends on detections stays off for it exactly as it was before.
        // Only when something will consume them: a subscription is one of the few standing
        // connections the camera may have room for, so a relay-only setup holds none.
        if (genericOnvif != null && ((eventStore != null && recordingSettings != null) || config.Mqtt != null))
        {
            onvifEvents = new OnvifEventService(cam.Name, genericOnvif, genericControl.OtherChannelTokensAsync);
            onvifEvents.SetSuspended(cameraState.Suspended(cam.Name));
            var events = onvifEvents;
            tasks.Add(Task.Run(() => events.RunAsync(shutdown.Token)));
        }
    }
    else
    {
        bool main = cam.Stream is "both" or "all" or "mainStream";
        bool sub = cam.Stream is "both" or "all" or "subStream";
        bool ext = cam.Stream is "all" or "externStream";

        // Stagger the streams of one camera by 2s each so their logins don't collide.
        int streamIndex = 0;
        var camMounts = new List<RtspMount>();
        void AddStream(StreamKind kind, string suffix, bool alsoRoot)
        {
            var hub = new StreamHub($"{cam.Name} {suffix}");
            camMounts.Add(Mount($"/{cam.Name}/{suffix}", hub));
            if (alsoRoot)
                camMounts.Add(Mount($"/{cam.Name}", hub));
            webStreams.Add(new WebStreamInfo(suffix, $"/{cam.Name}/{suffix}", hub));
            var service = new CameraService(cam, kind, hub, TimeSpan.FromSeconds(2 * streamIndex++),
                TimeSpan.FromHours(config.WakeHints?.TrustHours ?? WakeHintConfig.DefaultTrustHours),
                cameraState.LastWakeHintUtc(cam.Name),
                utc => cameraState.SetLastWakeHintUtc(cam.Name, utc));
            service.SetSuspended(cameraState.Suspended(cam.Name)); // restore persisted suspend
            (service.KnownUid, service.LastKnownHost) = cameraState.Identity(cam.Name);
            service.IdentitySeen = (uid, host) => cameraState.SetIdentity(cam.Name, uid, host);
            service.MissingLenses = lenses => cam.MissingLenses(config.Cameras, lenses);
            primaryService ??= service;
            camServices.Add(service);
            tasks.Add(Task.Run(() => RunCameraGuardedAsync(service, $"{cam.Name} ({kind})", shutdown.Token)));
        }

        // The bare /name mount points at the "best" configured stream
        if (main) AddStream(StreamKind.Main, "mainStream", alsoRoot: true);
        if (sub) AddStream(StreamKind.Sub, "subStream", alsoRoot: !main);
        if (ext) AddStream(StreamKind.Extern, "externStream", alsoRoot: !main && !sub);
        // A login reset while a sibling streams means the camera takes one client at a time.
        foreach (var s in camServices)
        {
            var self = s;
            self.StreamingSibling = () => camServices.FirstOrDefault(o => o != self && o.ReceivingMedia)?.Kind.ToString();
            self.MediaStopped = () => { foreach (var o in camServices) if (o != self) o.SiblingStopped(); };
        }

        // Control commands (capabilities, PTZ, LED, ...) ride the primary stream's
        // connection: cameras have session limits, so no extra login is spent.
        // Some controls (stream encode writes, white-LED brightness) go over the
        // camera's HTTP API. Use an explicit http_address when set, otherwise derive
        // it from the Baichuan host (same box, port 80): UID-only cameras have no
        // host and get none. Unreachable HTTP just fails those calls gracefully.
        var httpAddr = cam.HttpAddress
            ?? (string.IsNullOrWhiteSpace(cam.Host) ? null : cam.Host);
        var httpApi = httpAddr == null ? null
            : new ReolinkHttpApi(httpAddr, cam.Username, cam.Password, cam.ChannelId);
        // ONVIF is a picture-settings FALLBACK for models with no Reolink HTTP CGI
        // API (Lumus and other spotlight/battery lines): same host, the standard
        // /onvif/device_service path, or an explicit onvif_address override. It is
        // only ever contacted when the HTTP path yields nothing, so building it for
        // every camera costs nothing until it is actually needed.
        var onvifAddr = cam.OnvifAddress
            ?? (string.IsNullOrWhiteSpace(cam.Host) ? null : cam.Host);
        var onvif = onvifAddr == null ? null
            : new OnvifClient(onvifAddr, cam.Username, cam.Password, cam.Name);
        // A followed camera takes its derived HTTP/ONVIF endpoints along; explicit overrides stay.
        foreach (var s in camServices)
            s.HostChanged = host =>
            {
                if (cam.HttpAddress == null) httpApi?.Rehost(host);
                if (cam.OnvifAddress == null) onvif?.Rehost(host);
            };
        // The camera's own port table leads the ONVIF probe (Reolink's 8000 is only the usual case).
        if (onvif != null)
            foreach (var s in camServices)
                s.ServicesAudited = ports =>
                {
                    if (ports.FirstOrDefault(p => p.Service == "onvif") is { } o) onvif.NoteReportedService(o.Port, o.Enabled);
                };
        var primary = primaryService
            ?? throw new InvalidOperationException($"camera '{cam.Name}' has no streams");
        // All stream services: the camera is online if ANY session is live (a
        // viewer watching only the sub stream must not read as "offline"), and
        // commands fall back to whichever session exists.
        var reolink = new CameraControl(primary, httpApi, camServices, onvif) { HttpExplicit = cam.HttpAddress != null };
        control = reolink;
        cameraLogins.Add(cam, camServices, reolink, httpApi, onvif);

        // Two-way talk is opt-in (ui.talk). When on, this camera's RTSP mounts can
        // serve an ONVIF audio backchannel (go2rtc / HA WebRTC): DESCRIBE still
        // gates the SDP track on the camera actually having a speaker.
        if (config.Ui.Talk)
            foreach (var m in camMounts) m.Talk = control;
    }
    if (webStreams.Count == 0)
        throw new InvalidOperationException($"camera '{cam.Name}' has no streams");
    Action<MotionPush>? recorderSink = null;
    EventRecorder? eventRecorder = null;
    ContinuousRecorder? continuousRecorder = null;

    // Recording: alarm pushes ride the primary connection; event clips and
    // continuous segments are cut from the configured stream's hub (auto = main
    // when served, else the first stream). The per-camera on/off switches live in
    // RecordingSettings and are flipped from the web UI at runtime; the config's
    // "record" flag only seeds the initial events default.
    string? recordStreamKind = null; // which served stream records (wake-probe owner)
    if (eventStore != null && recordingSettings != null)
    {
        var recordStream = config.Recording!.Stream == "auto"
            ? webStreams.FirstOrDefault(s => s.Kind == "mainStream") ?? webStreams[0]
            : webStreams.FirstOrDefault(s => s.Kind == config.Recording.Stream);
        recordStreamKind = recordStream?.Kind;
        if (recordStream == null)
        {
            Log.Warn($"{cam.Name}: recording.stream '{config.Recording.Stream}' is not served " +
                     $"by this camera (stream = \"{cam.Stream}\"); recording disabled for it");
        }
        else
        {
            // A camera with no way to detect anything can never trigger an event
            // clip, only continuous (24/7) applies to it. A non-Reolink camera CAN
            // detect, through its ONVIF event service, so it is seeded like any
            // other; if it turns out to have none, the switch simply never fires.
            recordingSettings.Seed(cam.Name,
                eventsDefault: cam.Record && (!cam.IsGenericRtsp || onvifEvents != null));
            // A stored Detection events = off on a generic camera predates ONVIF detections
            // and was never the user's choice, so it is reset to the new default exactly once.
            if (cam.IsGenericRtsp && onvifEvents != null && cam.Record
                && recordingSettings.MigrationDue(RecordingSettings.OnvifEventsMigration))
                recordingSettings.ResetEvents(cam.Name, eventsDefault: true);
            // The user can retarget recording to another served stream at runtime
            // (per camera, from the web UI); the config stream stays the default.
            var hubsByKind = webStreams.ToDictionary(s => s.Kind, s => s.Hub, StringComparer.Ordinal);
            // Anything that can produce a detection gets an event recorder: Baichuan
            // always, a non-Reolink camera once ONVIF events are in play.
            if (!cam.IsGenericRtsp || onvifEvents != null)
            {
                // Strip previews are cut from the sub stream when it is served and
                // differs from the recording stream (no point recording twice).
                var previewStream = webStreams.FirstOrDefault(s => s.Kind == "subStream");
                if (previewStream == recordStream) previewStream = null;
                var events = onvifEvents;
                var recorder = new EventRecorder(cam.Name, recordStream.Hub, control, eventStore,
                    config.Recording, recordingSettings, previewStream?.Hub, hubsByKind,
                    hasRoom: storage == null ? null : () => storage.HasRoom(StorageRole.Clips),
                    onWriteError: recordingHealth.MarkWriteError,
                    ai: aiDescriber,
                    // A generic camera buffers no pre-roll until its ONVIF events are known to work.
                    prerollWanted: cam.IsGenericRtsp && events != null ? () => events.EverSubscribed : null,
                    phoneWriteHealth: recordingHealth);
                eventEmailer ??= new Neolink.Notifications.EventEmailer(
                    notificationStore, notifier, recordingSettings, eventStore)
                {
                    Emergency = emergencyStore.Snapshot,
                };
                eventEmailer.RegisterHub(cam.Name, recordStream.Hub);
                // The delay setting decides at event time which hook sends.
                recorder.EventStarted += eventEmailer.OnEventStarted;
                recorder.EventStarted += pushService.OnEventStarted;
                // The camera's own copy of each event from its SD card (battery cameras).
                sdFill ??= new Neolink.Recording.SdFill(eventStore, recordingSettings, shutdown.Token);
                sdFill.Register(cam.Name, control, () => camServices.Any(s => s.SleepFriendly),
                    span => HoldOne(camServices, span));
                var emailer = eventEmailer;
                var filler = sdFill;
                emailer.CameraCopy ??= filler.WaitAsync;
                recorder.OnLabelsAdded = rec =>
                {
                    emailer.OnEventLabelsAdded(rec);
                    pushService.OnEventLabelsAdded(rec);
                };
                recorder.OnEventClosed = rec =>
                {
                    // The fill registers first: the notification may wait for the camera's copy.
                    filler.OnEventClosed(rec);
                    emailer.OnEventClosed(rec);
                    pushService.OnEventClosed(rec);
                };
                recorderSink = recorder.OnMotion;
                eventRecorder = recorder;
                tasks.Add(Task.Run(() => recorder.RunAsync(shutdown.Token)));
            }

            // Continuous (24/7) recording is temporarily disabled: see
            // RecordingConfig.ContinuousEnabled.
            if (RecordingConfig.ContinuousEnabled)
            {
                var scrubStream = webStreams.FirstOrDefault(s => s.Kind == "subStream");
                var continuous = new ContinuousRecorder(cam.Name, recordStream.Hub, eventStore,
                    recordingSettings, config.Recording, hubsByKind,
                    hasRoom: storage == null ? null : () => storage.HasRoom(StorageRole.Main),
                    onWriteError: recordingHealth.MarkWriteError,
                    // Sleep veto, evaluated live (battery status can heal in after
                    // connect): a dozing battery camera never tapes 24/7, the
                    // recorder's frame demand would hold it awake until it dies.
                    blocked: () => camServices.Any(s => s.SleepFriendly),
                    scrubHub: scrubStream?.Hub,
                    scrubStore: scrubStore, timelineScrubSettings: timelineScrubSettings,
                    phoneWriteHealth: recordingHealth);
                continuousRecorder = continuous;
                tasks.Add(Task.Run(() => continuous.RunAsync(shutdown.Token)));
            }
        }
    }

    // Wake-capture: exactly ONE stream service probes the sleeping camera and
    // connects on its self-wake, the stream that records the event, falling back
    // to the primary. Siblings park until a viewer asks. Before this, every
    // served stream probed and connected independently: double discovery traffic
    // at the camera and two full sessions per wake, for a battery camera that
    // only needed the recording stream up (issue #44).
    if (camServices.Count > 1)
    {
        static string SuffixOf(StreamKind k) => k switch
        {
            StreamKind.Main => "mainStream",
            StreamKind.Sub => "subStream",
            _ => "externStream",
        };
        var wakeOwner = camServices.FirstOrDefault(s => SuffixOf(s.Kind) == recordStreamKind)
                        ?? camServices[0];
        foreach (var s in camServices) s.WakeProbeOwner = ReferenceEquals(s, wakeOwner);
    }
    // Router wake hints go to the probe owner: the stream whose park loop
    // watches for self-wakes. Harmless for cameras that never park.
    wakeHintTargets.AddRange(camServices.Where(s => s.WakeProbeOwner));

    // On-demand video: while nothing consumes this camera's frames the stream
    // services hold control-only connections and subscribe video only on demand.
    // "Consumes" is evaluated LIVE: the per-camera recording switches count, so
    // a camera whose events/24-7 toggles are off idles even though a recorder
    // object is wired, and flipping a switch on wakes the video within a moment.
    // Sensors, detections and controls ride the control channel and stay live
    // throughout; whether a service opts in at all is decided by
    // CameraService.MediaOnDemandPolicy (wired cameras, default power settings).
    {
        var er = eventRecorder;
        var cr = continuousRecorder;
        Func<bool>? recorderWants = er == null && cr == null
            ? null
            : () => (er != null && (er.EventsEnabled || er.OnDemand != null))
                 || (cr != null && cr.ContinuousEnabled);
        foreach (var s in camServices)
        {
            s.MediaOnDemand = true;
            s.RecorderWantsFrames = recorderWants;
        }
    }

    // Registered after the recorders so the web API can report live REC state.
    // Battery/siren/privacy readings scan every stream service (primary first,
    // camServices[0]): each session probes and receives pushes on its own, so a
    // viewer watching only the sub stream still gets fresh readings.
    var battery = primaryService;
    var readers = camServices;
    var sleepers = camServices;
    // Suspend applies to every stream of the camera (Baichuan or generic RTSP);
    // reading it back is "all streams held" (they toggle together). Persist here so
    // the API/bridge just flip one switch. Both service lists exist; only one is
    // populated per camera, so concatenating covers both kinds.
    var suspendables = camServices.Cast<object>().Concat(pullServices).Concat(demoServices).ToList();
    void SetCamSuspended(bool v)
    {
        foreach (var s in camServices) s.SetSuspended(v);
        foreach (var s in pullServices) s.SetSuspended(v);
        foreach (var s in demoServices) s.SetSuspended(v);
        // Suspended means Neolink holds no connection to the camera, and an event
        // subscription is a connection: leaving it up would keep polling a camera
        // the user has told us to leave alone.
        onvifEvents?.SetSuspended(v);
        cameraState.SetSuspended(cam.Name, v);
    }
    bool IsCamSuspended() =>
        (camServices.Count > 0 && camServices.All(s => s.Suspended))
        || (pullServices.Count > 0 && pullServices.All(s => s.Suspended))
        || (demoServices.Count > 0 && demoServices.All(s => s.Suspended));
    // Configured address for the settings identity strip: host, plus :port when
    // the camera is on a non-default Baichuan port. A generic RTSP camera keeps its
    // address inside the stream URL, so the host is lifted out of that (never the
    // login, which is not the strip's business).
    var camAddress = cam.IsGenericRtsp
        ? NetUtil.SplitRtspUrl(cam.RtspMain ?? cam.RtspSub).Display
        : string.IsNullOrWhiteSpace(cam.Host) ? null
        : cam.Port is 9000 or 0 ? cam.Host : $"{cam.Host}:{cam.Port}";
    webCameras.Add(new WebCameraInfo(cam.Name, webStreams, control, permitted,
        ContinuousActive: continuousRecorder == null ? null : () => continuousRecorder.IsWriting,
        SupportsEvents: !cam.IsGenericRtsp,
        Battery: battery == null ? null : () => readers.Select(s => s.Battery).FirstOrDefault(b => b != null),
        WifiSignal: battery == null ? null : () => readers.Select(s => s.WifiSignal).FirstOrDefault(v => v != null),
        NetType: battery == null ? null : () => readers.Select(s => s.NetType).FirstOrDefault(v => v != null),
        // Asleep = every stream of the camera is parked on purpose (battery doze),
        // as opposed to offline-because-unreachable.
        Asleep: sleepers.Count == 0 ? null : () => sleepers.All(s => s.Parked),
        SirenOn: battery == null ? null : () => readers.Select(s => s.SirenOn).FirstOrDefault(v => v != null),
        PrivacyOn: battery == null ? null : () => readers.Select(s => s.PrivacyOn).FirstOrDefault(v => v != null),
        Suspended: suspendables.Count == 0 ? null : IsCamSuspended,
        SetSuspended: suspendables.Count == 0 ? null : SetCamSuspended,
        // The open segment from the recorder's memory: the day listing trusts
        // this over the file's mtime, which is stale while the handle is open.
        ActiveSegment: continuousRecorder == null ? null : () => continuousRecorder.ActiveSegment,
        // 24/7 recording on/off: the same persisted setting the web UI toggles;
        // the recorder reads it live, so flipping it starts/stops taping at once.
        // Offered (Baichuan and generic RTSP alike) whenever a continuous recorder
        // runs. Reported EFFECTIVE (setting minus the sleep veto) so the HA switch
        // never claims a dozing battery camera is taping.
        ContinuousEnabled: continuousRecorder == null || recordingSettings == null ? null
            : () => continuousRecorder.ContinuousEnabled,
        SetContinuousEnabled: continuousRecorder == null || recordingSettings == null ? null
            : v =>
            {
                if (v && camServices.Any(s => s.SleepFriendly))
                {
                    Log.Warn($"{cam.Name}: 24/7 recording refused: this battery camera is " +
                             "allowed to sleep, and taping around the clock would hold it awake " +
                             "until the battery dies; set always_on = true to enable it");
                    return;
                }
                recordingSettings.Update(cam.Name, events: null, continuous: v, eventTypes: null, setEventTypes: false);
            })
        // The recorder rides along so the web API and the MQTT bridge share one
        // on-demand recording session per camera (UI button ≡ HA Record switch).
        {
            EventRecorder = eventRecorder, Address = camAddress, Udp = cam.Udp,
            Lenses = camServices.Count == 0 ? null : () => camServices.Select(s => s.Lenses).FirstOrDefault(n => n != null),
            // Read live: a relocated camera's host changes in place.
            LiveAddress = cam.IsGenericRtsp || cam.Demo ? null
                : () => string.IsNullOrWhiteSpace(cam.Host) ? null
                    : cam.Port is 9000 or 0 ? cam.Host : $"{cam.Host}:{cam.Port}",
            // A non-Reolink camera's detections depend on an ONVIF event service
            // that has to be asked, so its answer is a probe rather than a constant.
            EventsProbe = onvifEvents == null ? null : () => onvifEvents.EverSubscribed,
            // External wake hints (the wake-hint API endpoint) land on the same
            // probe-owner path the syslog listener feeds.
            WakeHint = camServices.Count == 0 ? null : detail =>
            {
                foreach (var s in camServices)
                    if (s.WakeProbeOwner) s.NotifyWakeHint(detail);
            },
            // Emergency mode holds a dozing battery camera awake for the duration.
            SetHoldAwake = camServices.Count == 0 ? null : hold =>
            {
                foreach (var s in camServices) s.HoldAwake = hold;
            },
            // SD-card browsing holds it for a few minutes at a time.
            HoldAwake = camServices.Count == 0 ? null : span => HoldOne(camServices, span),
            // Any stream service saying it may doze makes the camera sleep-friendly:
            // the policy is per camera (battery + no always_on), so the streams agree.
            SleepFriendly = readers.Count == 0 ? null : () => readers.Any(s => s.SleepFriendly),
        });
    if (primaryService != null)
        motionTargets.Add((camServices, cam.Name, recorderSink));

    // Wired after the loop, where the MQTT bridge exists (see onvifEventTargets).
    if (onvifEvents != null)
        onvifEventTargets.Add((onvifEvents, cam.Name, recorderSink));

    // PTZ for Frigate over ONVIF (ptz_share / ptz_port), started after the loop. Validation has
    // already turned it off (PtzOff) where it cannot work.
    if (cam.PtzMode != "off" && cam.PtzOff == null && primaryService != null)
    {
        var mainHub = (webStreams.FirstOrDefault(s => s.Kind == "mainStream") ?? webStreams.FirstOrDefault())?.Hub;
        var hubs = webStreams.Select(s => s.Hub).ToList();
        var ptzCam = new Neolink.Onvif.OnvifPtzCamera(cam.Name, control, permitted,
            mainHub == null ? null : () => (mainHub.Width, mainHub.Height))
        {
            Relative = cam.PtzRelative,
            AnyStreamSize = () => hubs.Where(h => h.Width > 0 && h.Height > 0).Select(h => (h.Width, h.Height)).FirstOrDefault(),
        };
        if (cam.PtzRelative is { } rel)
            Log.Info($"{cam.Name}: relative PTZ moves on (experimental): view {rel.FovH:0.#}°, pan {rel.PanRate:0.#}°/s, " +
                     (rel.TiltRate is { } tilt ? $"tilt {tilt:0.#}°/s" : "tilt as fast as pan (set ptz_tilt_rate if up and down moves miss)") +
                     (rel.Speed is { } speed ? $", at speed {speed:0}" : ""));
        if (cam.PtzMode == "own") StartPtzEndpoint($"{cam.Name}: ONVIF PTZ", cam.PtzPort!.Value, new[] { ptzCam });
        else sharedPtzCameras.Add(ptzCam);
    }

    // Demo cameras have no camera to push detections, so a pulse task plays the
    // camera's part: a labelled push every minute or three, straight into the
    // same recorder sink a Baichuan push lands in. 24/7 recording defaults ON:
    // the timeline page is half the show.
    if (cam.Demo)
    {
        recordingSettings?.Update(cam.Name, events: null, continuous: true, eventTypes: null, setEventTypes: false);
        if (recorderSink is { } demoSink)
        {
            var source = demoRig!.Sources[cam.Name];
            tasks.Add(Task.Run(() => Neolink.Demo.DemoRig.RunPulsesAsync(cam.Name, source, demoSink, shutdown.Token)));
        }
    }
}
// The generic cameras' Detection events switch has been brought up to the new
// default where it was never a choice (see the seed above); from now on it is.
recordingSettings?.CompleteMigration(RecordingSettings.OnvifEventsMigration);

// One port for every camera sharing it, each an ONVIF profile named after the camera (Frigate's onvif.profile).
if (sharedPtzCameras.Count > 0)
    StartPtzEndpoint($"ONVIF PTZ (shared port {config.PtzPort})", config.PtzPort, sharedPtzCameras);

void StartPtzEndpoint(string tag, int port, IReadOnlyList<Neolink.Onvif.OnvifPtzCamera> ptzCameras)
{
    var endpoint = new Neolink.Onvif.OnvifPtzServer(tag, users, ptzCameras);
    var bind = config.PtzBind ?? config.BindAddr;
    tasks.Add(Task.Run(() => RunListenerAsync(ct => endpoint.RunAsync(bind, port, ct),
        ex => $"{tag} cannot listen on tcp:{port} ({ex.Message}); retrying every minute. The cameras are unaffected.",
        TimeSpan.FromMinutes(1), shutdown.Token)));
}

// Router wake hints: instant, event-grade wake signals for battery cameras from
// the camera's own "call the Reolink push service" moment. Two independent
// sources share one dispatcher, OPNsense/pfSense remote syslog (the router sees
// the call, WakeHintListener) and the decoy push service (a DNS override steers
// the call to us, PushSinkListener). Each restarts itself on unexpected errors
// so a transient socket failure can't silently kill the feature.
if (config.WakeHints is { } wakeHintCfg &&
    (wakeHintCfg.SyslogPort > 0 || wakeHintCfg.PushPorts.Count > 0))
{
    Action<System.Net.IPAddress, string> dispatchHint = (ip, detail) =>
    {
        // Battery cameras ONLY: checked per hint, not at wiring, because
        // battery detection is learned from the camera at runtime. A mains
        // camera calls the same push service on every event, so routing its
        // hints spammed an INF line per connection for a camera that hints
        // can never help (it is always awake).
        bool matched = false;
        foreach (var s in wakeHintTargets)
            if (s.SleepFriendly && s.MatchesAddress(ip)) { s.NotifyWakeHint(detail); matched = true; }
        // Matched hints are rare (one per camera event) and worth seeing even
        // when the camera isn't parked. Everything else, unknown LAN devices
        // and non-battery cameras, is Debug only.
        if (matched)
            Log.Info($"Wake hints: {detail}");
        else
            Log.Debug($"Wake hints: {detail}, not a battery camera's address, ignored");
    };
    if (wakeHintCfg.SyslogPort > 0)
    {
        var hintListener = new WakeHintListener(
            wakeHintCfg.SyslogPort, wakeHintCfg.Bind ?? config.BindAddr, dispatchHint);
        tasks.Add(Task.Run(() => RunListenerAsync(hintListener.RunAsync,
            e => $"Wake hints: listener failed ({e.Message}); retrying in 30s. " +
                 $"If another service owns udp:{wakeHintCfg.SyslogPort}, change wake_hints.syslog_port.",
            TimeSpan.FromSeconds(30), shutdown.Token)));
    }
    var pushPorts = wakeHintCfg.PushPorts.Where(p => p is > 0 and < 65536).Distinct().ToList();
    if (pushPorts.Count > 0)
    {
        var pushSink = new PushSinkListener(pushPorts, wakeHintCfg.Bind ?? config.BindAddr, dispatchHint);
        tasks.Add(Task.Run(() => RunListenerAsync(pushSink.RunAsync,
            e => $"Wake hints: push decoy failed ({e.Message}); retrying in 30s. " +
                 "If another service owns the port(s), change wake_hints.push_ports.",
            TimeSpan.FromSeconds(30), shutdown.Token)));
    }
}

// Resource sampler: feeds the UI's monitor page AND the server's own Home
// Assistant device, created whenever either consumer runs. ViewerCount
// deliberately excludes the server's own recorder subscriptions: "viewers"
// means humans/externals watching, not us taping.
SystemMonitor? monitor = null;
if (config.WebPort > 0 || config.Mqtt is { StatsIntervalSeconds: > 0 })
{
    monitor = new SystemMonitor(
        diskProbePath: eventStore?.Root ?? stateDir,
        recordingsRoot: eventStore?.Root,
        viewerCount: () => webCameras.Sum(c => c.Streams.Sum(s => s.Hub.ViewerCount)),
        recordingCameras: () => webCameras.Count(c => c.ContinuousActive?.Invoke() == true),
        cameraStates: () => webCameras.Select(c => (c.Name, c.Control.Online)));
    var mon = monitor;
    tasks.Add(Task.Run(() => mon.RunAsync(shutdown.Token)));
}

// Alert monitor: polls health and feeds the notifier (storage full, sustained
// overload, cameras offline past their threshold, recording write failures).
var alertMonitor = new Neolink.Notifications.AlertMonitor(
    notifier, Environment.MachineName, storage, monitor,
    cameras: () => webCameras.Select(c => new Neolink.Notifications.CameraHealth(
        c.Name, c.Control.Online,
        // "Intentionally offline", a dozing battery camera OR one the user
        // suspended, must not raise a camera-offline alert.
        (c.Asleep?.Invoke() ?? false) || (c.Suspended?.Invoke() ?? false))),
    recording: recordingHealth, push: pushService);
if (eventEmailer != null)
    alertMonitor.LastDetectionImages = eventEmailer.LastDetectionImagesAsync;
tasks.Add(Task.Run(() => alertMonitor.RunAsync(shutdown.Token)));
// A restart that came back armed re-latches the sirens and lights once the
// cameras have had a chance to connect, then keeps retrying the ones it could
// not reach: a camera that was asleep when the alarm was raised still gets its
// siren when it wakes.
tasks.Add(Task.Run(async () =>
{
    try
    {
        await Task.Delay(TimeSpan.FromSeconds(30), shutdown.Token);
        await emergency.ResumeAsync(shutdown.Token);
        while (!shutdown.Token.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(60), shutdown.Token);
            await emergency.RetryPendingAsync(shutdown.Token);
        }
    }
    catch (OperationCanceledException) { }
}));

// MQTT / Home Assistant bridge (single connection for all cameras), then wire
// motion: the camera's alarm push goes to the recorder and/or the bridge. The
// alarm-push listener only runs when a MotionSink is set, so this also enables
// motion for MQTT-only setups (recording off).
if (config.Mqtt is { } mqttCfg)
{
    mqtt = new HomeAssistantMqtt(mqttCfg, webCameras, Version)
    {
        Monitor = monitor,
        Storage = storage,
        Emergency = emergency,
    };
    var bridge = mqtt;
    emergency.Changed += bridge.RepublishEmergencyAsync;
}
foreach (var (events, name, recorderSink) in onvifEventTargets)
{
    var bridge = mqtt;
    if (recorderSink == null && bridge == null) continue;
    // One subscription per camera, so there are no cross-session duplicates to
    // suppress: the de-duplication below exists for Baichuan cameras that push the
    // same alarm on every live session, which has no ONVIF equivalent.
    events.MotionSink = push =>
    {
        recorderSink?.Invoke(push);
        bridge?.OnMotion(name, push);
    };
    // The motion sensors themselves appear once the first subscription lands: the
    // bridge's refresh tick notices EventsAvailableNow change and re-announces.
}

foreach (var (services, name, recorderSink) in motionTargets)
{
    var bridge = mqtt;
    if (recorderSink == null && bridge == null) continue;
    // Every stream service listens (each holds its own camera session) and every
    // session may forward: cameras deliver alarm pushes on ONE or ALL of their
    // live sessions depending on model/firmware, so gating to a chosen session
    // can go deaf. The cost is that a camera pushing on all sessions delivers
    // duplicates: suppressed by a short identical-push window: cross-session
    // copies of one event arrive within milliseconds of each other, while a
    // camera's own re-pushes of ongoing motion are seconds apart (and a doorbell
    // cannot physically be pressed twice in 400 ms).
    var dedupGate = new object();
    string? lastSig = null;
    DateTime lastAt = DateTime.MinValue;
    var window = TimeSpan.FromMilliseconds(400);
    foreach (var svc in services)
    {
        var rs = recordingSettings;
        svc.HintKeepAllowed = rs == null ? null : () => rs.Get(name).AllowsLabel("motion");
        svc.MotionSink = push =>
        {
            var sig = $"{push.Status}|{string.Join(",", push.AiTypes)}|{push.External}";
            lock (dedupGate)
            {
                var now = DateTime.UtcNow;
                if (sig == lastSig && now - lastAt < window)
                    return; // the same event, heard on another session
                lastSig = sig;
                lastAt = now;
            }
            recorderSink?.Invoke(push);
            bridge?.OnMotion(name, push);
        };
        // Unsolicited status pushes (Wi-Fi signal, siren, floodlight) only feed the
        // bridge; duplicates are idempotent state sets, so they pass ungated.
        if (bridge != null)
            svc.StatusSink = push => bridge.OnStatus(name, push);
    }
}
// The reverse direction: HA's "Record" switch starting an on-demand recording:
// needs no wiring here: the bridge reaches the recorder via WebCameraInfo.
// AI descriptions land AFTER the event closes, on the describer's own worker:
// mirror them onto the camera's HA sensors as they arrive.
if (aiDescriber != null && mqtt is { } aiBridge)
    aiDescriber.Described += rec => aiBridge.OnAiDescribed(rec);
if (mqtt is { } bridgeToRun)
    tasks.Add(Task.Run(() => bridgeToRun.RunAsync(shutdown.Token)));

// Web API (camera list + fMP4 live streams for browsers); guarded like the cameras.
if (config.WebPort > 0)
{
    // Web-UI accounts (users.json in the state dir). Auth is off until the
    // first account (the admin) is created from the UI itself.
    var userStore = new UserStore(stateDir, legacyDir: configDir, protector: secretProtector);
    if (!userStore.Enabled)
        Log.Info("Web UI authentication is off: create the admin account from the UI to enable it");
    pushService.Users = userStore;
    pushService.Sweep();
    if (config.EffectiveResetAdminPassword)
        Log.Warn("reset_admin_password is TRUE: anyone on the LAN reaching the login page can set a new admin " +
                 "password. The flag turns itself off after one reset.");

    // Daily best-effort check for newer releases (feeds the UI's update banner).
    var updates = new UpdateChecker(Version);
    tasks.Add(Task.Run(() => updates.RunAsync(shutdown.Token)));

    var webOptions = new WebApiOptions
    {
        BindAddr = config.WebBind ?? config.BindAddr,
        Port = config.WebPort,
        WebUi = config.WebUi,
        Cameras = webCameras,
        Users = users,
        RtspPort = config.BindPort,
        Events = eventStore,
        ScrubStore = scrubStore,
        TimelineScrubSettings = timelineScrubSettings,
        RecordingSettings = recordingSettings,
        Recording = config.Recording,
        ArchiveAvailable = storage?.HasArchiveTier ?? false,
        Storage = storage,
        Forecast = storageForecast,
        Secrets = secretProtector,
        UserStore = userStore,
        ResetAdminPassword = config.EffectiveResetAdminPassword,
        AllowRemoteSetup = config.Ui.RemoteSetup,
        CorsOrigins = config.Ui.CorsOrigins,
        TrickleSpeed = config.Ui.TrickleSpeed,
        TalkEnabled = config.Ui.Talk,
        ShowBackgroundTasks = config.Ui.ShowBackgroundTasks,
        ConfigLanguage = config.Ui.Language,
        Version = Version,
        ConfigPath = Path.GetFullPath(configPath),
        Demo = demoMode,
        Updates = updates,
        Monitor = monitor,
        Viewers = viewers,
        RecordingHealth = recordingHealth,
        Notifier = notifier,
        Push = pushService,
        Apps = new MobileApps(stateDir),
        Ai = aiStore,
        Emergency = emergency,
        Detect = (detectStore, detectAssets),
        CameraClock = cameraClockStore,
        AiPending = aiDescriber != null ? aiDescriber.IsPending : null,
        Logs = logBuffer,
        // Graceful shutdown; docker's restart policy (systemd, or the HA
        // add-on's Watchdog toggle) starts us again. As a Windows service the
        // exit must LOOK like a failure: the SCM's recovery actions (set up by
        // the installer) are the only thing that restarts a service, and they
        // never fire on a clean stop.
        RestartRequested = () =>
        {
            Log.Warn("Shutting down for a UI-requested restart");
            if (runningAsService) WindowsService.ExitForRestart();
            shutdown.Cancel();
        },
        // Let a web-UI setting change reflect in Home Assistant right away, rather
        // than on the bridge's ~20s refresh, so automations don't act on a stale switch.
        OnCameraChanged = mqtt == null ? null : mqtt.RepublishCameraAsync,
        CameraState = cameraState,
        Logins = cameraLogins,
    };

    tasks.Add(Task.Run(async () =>
    {
        try
        {
            await WebApi.RunAsync(webOptions, shutdown.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error($"Web API failed (RTSP continues): {Log.Flatten(ex)}");
        }
    }));
}

// The RTSP server is the one component nothing works without: run the process
// for as long as it lives. Camera tasks are individually guarded and can never
// fault; each reconnects on its own schedule.
int exitCode = 0;
try
{
    await server.RunAsync(config.BindAddr, config.BindPort, shutdown.Token);
}
catch (OperationCanceledException) { }
catch (Exception ex)
{
    Log.Error($"RTSP server failed: {Log.Flatten(ex)}");
    exitCode = 1;
}

// Server is done (Ctrl+C or fatal error): wind down the camera tasks gracefully.
shutdown.Cancel();
try
{
    await Task.WhenAll(tasks);
}
catch (OperationCanceledException) { }
pushService.Flush();

Log.Info("Goodbye");
if (runningAsService) WindowsService.NotifyStopped(exitCode);
return exitCode;

// Safety net around one camera stream: a crash in CameraService must never take
// the process (and the other cameras) down. Log it and start the service again.
// Runs a listener until shutdown, restarting it after a failure so a port freed elsewhere needs no
// restart. The first failure is an error; its repeats are logged quietly.
static async Task RunListenerAsync(Func<CancellationToken, Task> run, Func<Exception, string> failed,
    TimeSpan retry, CancellationToken ct)
{
    for (bool first = true; !ct.IsCancellationRequested; first = false)
    {
        try
        {
            await run(ct);
            return;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            if (first) Log.Error(failed(ex));
            else Log.Debug(failed(ex));
        }
        try { await Task.Delay(retry, ct); }
        catch (OperationCanceledException) { return; }
    }
}

static async Task RunCameraGuardedAsync(CameraService service, string tag, CancellationToken ct)
{
    while (!ct.IsCancellationRequested)
    {
        try
        {
            await service.RunAsync(ct);
            return; // clean exit (shutdown requested)
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Log.Error($"{tag}: camera task crashed unexpectedly: {Log.Flatten(ex)}; restarting in 15s");
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}

// Same safety net for generic RTSP pulls (their own loop already retries; this
// catches anything unexpected escaping it).
static async Task RunRtspGuardedAsync(RtspCameraService service, string tag, CancellationToken ct)
{
    while (!ct.IsCancellationRequested)
    {
        try
        {
            await service.RunAsync(ct);
            return; // clean exit (shutdown requested)
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Log.Error($"{tag}: RTSP pull task crashed unexpectedly: {Log.Flatten(ex)}; restarting in 15s");
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}

/// <summary>Holds one stream's session up for the card (the one that owns wakes): a battery camera
/// on a thin link cannot feed two video streams and a transfer at once.</summary>
static void HoldOne(IReadOnlyList<CameraService> services, TimeSpan span)
{
    var one = services.FirstOrDefault(s => s.WakeProbeOwner) ?? services.FirstOrDefault();
    one?.HoldAwakeFor(span);
}

static int Fail(string message)
{
    Console.Error.WriteLine($"error: {message}");
    Console.Error.WriteLine("Run with --help for usage.");
    // Everything above went to stderr, which a service discards: the file log
    // exists precisely for the run where nobody saw this.
    if (Log.HasFile) Log.Error(message);
    // Also into Environment: as a service, the SCM learns of an early exit from
    // a ProcessExit hook that reads this, Main's return value alone would
    // report a refused start as a CLEAN stop.
    Environment.ExitCode = 2;
    return 2;
}

// Written on first run when --config points at a file that doesn't exist yet, so
// a fresh container boots to the web UI instead of crash-looping. Cameras start
// empty (the app runs, the wall is empty); the user fills in a block and restarts.
// The loader accepts // comments and trailing commas, so this stays valid as-is.
// recordingPath (the Windows-service install) turns the commented recording hint
// into a live block: retention defaults keep it bounded (7 days).
static string StarterConfig(string? recordingPath = null)
{
    var starter =
    """
    {
      // Neolink.NET wrote this starter config because none existed here.
      // Add your cameras below, then restart. Full reference + all options:
      // https://github.com/borexola/neolink.net (see config.example.json)

      "bind": "0.0.0.0",
      "bind_port": 8654,   // RTSP
      "web_port": 8655,    // web UI + API
      "webui": true,
      "bootstrap_instant_timeline_scrubbing": true,

      // One entry per camera. Uncomment a block and fill in your camera's IP and
      // the same username/password you use in the Reolink app. Until you add at
      // least one, the web UI runs but shows no cameras.
      "cameras": [
        // {
        //   "name": "driveway",
        //   "username": "admin",
        //   "password": "CHANGE-ME",
        //   "address": "192.168.1.187:9000"
        // }
      ]

      // To record, add a recording block (and map a volume at the path):
      // ,"recording": { "path": "/recordings" }
    }
    """;
    if (recordingPath != null)
        starter = starter.Replace(
            "// ,\"recording\": { \"path\": \"/recordings\" }",
            $",\"recording\": {{ \"path\": {System.Text.Json.JsonSerializer.Serialize(recordingPath)} }}");
    return starter;
}

static void PrintHelp()
{
    Console.WriteLine(
        """
        Neolink.NET - RTSP bridge for Reolink cameras that speak the Baichuan protocol (port 9000)

        USAGE:
            neolink.net [rtsp] --config <config.json>     Serve all configured cameras over RTSP
            neolink.net selftest [--config <samples-dir>] Run built-in protocol self-tests
            neolink.net probe --config <config.json>      Run the camera-discovery diagnostic once and exit
            neolink.net --version
            neolink.net --help

        OPTIONS:
            -c, --config <PATH>   Path to the configuration file (JSON; legacy TOML also accepted)
                                  (defaults to ./config.json if present)
            -v, --verbose         Debug logging (or set NEOLINK_LOG=debug|trace)
            --log <PATH>          Also write the log to a file (rolls to .old at 10 MB)
            --service             Run as a Windows service (what the installed
                                  service uses; harmless from a console)
            --demo                Showroom mode: four synthetic cameras with live
                                  motion, events and recordings, no hardware, no
                                  config, nothing saved (needs ffmpeg on PATH)

        Streams are served at rtsp://<bind>:<port>/<camera-name>[/mainStream|/subStream]
        """);
}
