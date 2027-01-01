// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Text.Json;
using Microsoft.AspNetCore.Components;

namespace Neolink.WebClient;

/// <summary>One stream of a camera as reported by the Neolink.Server web API.</summary>
public sealed record ApiStream(string Kind, string Path, bool Ready, string? Codec, uint Width, uint Height, int RtspPort)
{
    public string Label => Kind switch
    {
        "mainStream" => "Main",
        "subStream" => "Sub",
        "externStream" => "Ext",
        _ => Kind,
    };
}

/// <param name="Recording">24/7 footage is being written for this camera right now.</param>
/// <param name="OnDemand">On-demand clip capture state; null when the camera can't record events.</param>
public sealed record ApiCamera(string Name, bool Online, List<ApiStream> Streams, bool Recording = false,
    bool Asleep = false, ApiBattery? Battery = null, ApiOnDemand? OnDemand = null, bool Privacy = false,
    bool Suspended = false, bool CanSuspend = false, string? Address = null, bool Udp = false,
    ApiWifi? WifiSignal = null, bool Sleeps = false, string? CurrentAddress = null);

/// <summary>How a camera is attached to the network, normalized by the server.
/// <c>Kind</c> is "wifi" (with a 0-4 <c>Level</c> for the icon and the reading
/// spelled out in its own unit) or "wired": a camera on a cable is not a camera
/// with no signal, and the two must not look alike. The client never re-derives
/// the level: only the reader knows which unit the camera answered in.</summary>
public sealed record ApiWifi(int Level, string Label, string? Kind = null)
{
    public bool IsWired => string.Equals(Kind, "wired", StringComparison.OrdinalIgnoreCase);
}

/// <summary>On-demand clip capture (the tile record button / HA Record switch):
/// one clip, stopped automatically at MaxSeconds.</summary>
public sealed record ApiOnDemand(bool Active, double RemainingSeconds, int MaxSeconds);

/// <summary>Battery reading of a battery-powered camera (null on mains-powered ones).</summary>
public sealed record ApiBattery(int Percent, bool Charging);

// ------------------------------------------------------------ camera control API

public sealed record ApiVersion(string? Name, string? Model, string? Serial, string? Firmware,
    string? Hardware, string? Build);

/// <summary>Onvif = every setting this camera offers came over ONVIF (a non-Reolink
/// camera). The standard covers less than Reolink's own API, so the panel leaves out
/// what it cannot honour and says where a change is going.</summary>
public sealed record ApiFeatures(bool Ptz, bool Led, bool Pir, bool Battery,
    bool StreamSettings = false, bool Reboot = true,
    bool Zoom = false, bool Siren = false, bool Floodlight = false, bool Privacy = false,
    bool WhiteLed = false, bool Spotlight = false, bool Doorbell = false, bool Imaging = false,
    bool Onvif = false,
    // A spotlight whose brightness and auto mode answer over Baichuan (no HTTP API needed).
    bool SpotlightTasks = false,
    // The camera keeps no detection zone of its own (knowably), so Neolink keeps
    // one for it and the panel offers the editor on a card of its own.
    bool LocalZone = false);

/// <summary>GET/POST /api/cameras/{name}/whiteled: spotlight brightness (0-100),
/// on/off and auto mode, over the camera's HTTP API.</summary>
public sealed record ApiWhiteLed(int Bright, bool On, int Mode);

/// <summary>GET /api/cameras/{name}/httpfeatures: the HTTP-API extras (beta).
/// Null members = that feature is absent on this camera.</summary>
public sealed record ApiHttpFeatures(ApiImageSettings? Image, int? Volume, ApiWifi? WifiSignal,
    List<ApiPtzPreset>? PtzPresets, List<ApiQuickReply>? QuickReplies, bool? AutoTrack,
    List<ApiSdCard>? SdCards, int? MdSensitivity = null,
    List<ApiAiSensitivity>? AiSensitivities = null, ApiOsd? Osd = null,
    bool? RecordAudio = null, int? TalkVolume = null, int? VisitorVolume = null);

/// <summary>GET /api/cameras/{name}/extras: device settings over Baichuan (beta).
/// Null members = that feature is absent on this camera.</summary>
public sealed record ApiDeviceExtras(bool? SdRecording, ApiAutoReboot? AutoReboot, ApiGuard? Guard,
    List<ApiPatrol>? Patrols, ApiPrivacyMasks? PrivacyMasks, List<ApiChime>? Chimes,
    List<ApiSmartRule>? SmartRules, List<ApiSdCard>? SdCards);

public sealed record ApiAutoReboot(bool Enabled, string WeekDay, int Hour, int Minute);

public sealed record ApiGuard(bool Enabled, bool Valid, int? Timeout);

public sealed record ApiPatrol(int Id, string Name, bool Enabled);

public sealed record ApiPrivacyMasks(bool Enabled, int Count);

/// <param name="Volume">0-4.</param>
public sealed record ApiChime(int Id, string Name, bool Online, int? Volume, bool? Led, int? SilentSeconds = null);

/// <param name="Seconds">Stay time (intrusion, loitering) or time threshold (object rules).</param>
public sealed record ApiSmartRule(string Type, int Index, string Name, string AiType, int? Sensitivity,
    int? Seconds, string? Direction);

/// <summary>Picture adjustments (0-255, 128 neutral) + ISP config; null = not reported.
/// Hdr: 0 = off, up to HdrMax (1 = on/off, 2 = off/low/high).</summary>
public sealed record ApiImageSettings(int? Bright, int? Contrast, int? Saturation, int? Hue, int? Sharpen,
    string? DayNight, string? AntiFlicker, bool? Flip, bool? Mirror,
    int? Hdr = null, int? HdrMax = null);

/// <summary>One AI detection type's sensitivity (0-100, higher = more sensitive).</summary>
public sealed record ApiAiSensitivity(string Type, int Sensitivity, int? StayTime)
{
    public string Label => Type switch
    {
        "people" => "Person",
        "vehicle" => "Vehicle",
        "dog_cat" => "Animal",
        "face" => "Face",
        "package" => "Package",
        _ => Type,
    };
}

/// <summary>GET/POST /api/cameras/{name}/detectionzone: the grid of watched ('1')
/// vs ignored ('0') cells, row by row from the top-left. ZoneTypes lists the types
/// with a grid of their own; a single entry means one zone governs every detection
/// type. Storage is "camera" when the grid lives on the camera, "neolink" when the
/// camera keeps none and the server holds it instead.</summary>
public sealed record ApiDetectionZone(string Type, int Cols, int Rows, string Table,
    List<string>? ZoneTypes = null, string? Storage = null)
{
    public bool IsGlobal => ZoneTypes is not { Count: > 1 };

    /// <summary>True when this grid is kept by Neolink because the camera cannot
    /// keep one: it governs what Neolink watches, not what the camera alerts on.</summary>
    public bool StoredOnServer => Storage == "neolink";

    /// <summary>A grid redrawn at another size: each new cell takes the old cell under its centre.
    /// Null when the table does not match its dimensions.</summary>
    public static string? Fit(string table, int cols, int rows, int toCols, int toRows)
    {
        if (cols <= 0 || rows <= 0 || toCols <= 0 || toRows <= 0 || table.Length != (long)cols * rows
            || (long)toCols * toRows > 65536)
            return null;
        if (cols == toCols && rows == toRows) return table;
        var fitted = new char[toCols * toRows];
        for (int r = 0; r < toRows; r++)
        {
            long from = (2L * r + 1) * rows / (2L * toRows) * cols;
            for (int c = 0; c < toCols; c++)
                fitted[r * toCols + c] = table[(int)(from + (2L * c + 1) * cols / (2L * toCols))];
        }
        return new string(fitted);
    }
}

/// <summary>The camera's on-screen-display overlay (name/timestamp/watermark).</summary>
public sealed record ApiOsd(bool ShowName, string? Name, string? NamePos,
    bool ShowTime, string? TimePos, bool? Watermark, List<string>? PosOptions);

/// <summary>GET /api/cameras/{name}/firmware: the read-only update check.</summary>
public sealed record ApiFirmware(bool UpdateAvailable, string? NewVersion);

/// <summary>GET /api/cameras/{name}/sdcard/days: calendar of a month on the camera's SD card.</summary>
public sealed record ApiSdDays(int Year, int Month, List<int> Days);

/// <summary>GET /api/cameras/{name}/sdcard/recordings: one recording on the camera's SD card.</summary>
public sealed record ApiSdRecording(string File, DateTime Start, DateTime End, long SizeBytes, string StreamType)
{
    public string TimeLabel => Start.ToString("HH:mm:ss");
    public string DurationLabel
    {
        get
        {
            var d = End > Start ? End - Start : TimeSpan.Zero;
            return d.TotalHours >= 1 ? d.ToString(@"h\h\ m\m") : d.TotalMinutes >= 1 ? d.ToString(@"m\m\ s\s") : $"{d.Seconds}s";
        }
    }
    public string SizeLabel => SizeBytes >= 1024 * 1024
        ? $"{SizeBytes / (1024.0 * 1024):0} MB"
        : $"{SizeBytes / 1024.0:0} KB";
}

/// <summary>GET /api/cameras/{name}/sdcard/recordings reply.</summary>
public sealed record ApiSdRecordings(string Date, List<ApiSdRecording> Recordings, bool Offline = false);

/// <summary>One PTZ preset slot; disabled slots are free for saving.</summary>
public sealed record ApiPtzPreset(int Id, string Name, bool Enabled);

/// <summary>One doorbell quick-reply audio file.</summary>
public sealed record ApiQuickReply(int Id, string Name);

/// <summary>One SD-card slot on the camera (sizes in MB).</summary>
public sealed record ApiSdCard(int Id, long TotalMb, long FreeMb, bool Formatted, bool Mounted);

/// <summary>GET /api/cameras/{name}/zoomfocus: absolute positions with their ranges.</summary>
public sealed record ApiZoomPos(long Cur, long Min, long Max);
public sealed record ApiZoomFocus(ApiZoomPos? Zoom, ApiZoomPos? Focus);

/// <summary>GET/POST /api/cameras/{name}/floodlight: the spotlight's behavior settings.</summary>
public sealed record ApiFloodlight(long Brightness, long BrightnessMin, long BrightnessMax, bool Auto);

/// <summary>GET /api/cameras/{name}/settings/stream: one stream's CURRENT encode selection.</summary>
public sealed record ApiStreamEnc(string Stream, uint Width, uint Height, uint Framerate, uint Bitrate);

/// <summary>GET /api/cameras/{name}/capabilities: discovered device info and features.</summary>
public sealed record ApiCapabilities(bool Online, ApiVersion? Version, ApiFeatures? Features, JsonElement Support);

public sealed record ApiEncodeProfile(string Type, uint Width, uint Height,
    uint DefaultFramerate, uint DefaultBitrate, List<uint> Framerates, List<uint> Bitrates)
{
    public string Label => Type switch
    {
        "mainStream" => "Main",
        "subStream" => "Sub",
        "externStream" => "Ext",
        _ => Type,
    };
}

/// <summary>GET /api/cameras/{name}/streaminfo: the encode profiles of each stream.</summary>
public sealed record ApiStreamProfiles(List<ApiEncodeProfile> Profiles);

/// <summary>
/// The server's own loopback API address, injected by the host. Blazor circuits
/// run SERVER-side: their HTTP calls must not go out through a reverse proxy's
/// public URL (TLS/hairpin problems) when the target is this very server, they
/// use this instead. Browser-side URLs (video WS, media elements) keep the page
/// origin so they DO flow through the proxy.
/// <see cref="ClientAddressOf"/> names the browser behind a page request, so the
/// circuit's loopback calls can forward it instead of all looking like 127.0.0.1.
/// </summary>
public sealed record LocalApiInfo(string BaseUrl, Func<Microsoft.AspNetCore.Http.HttpContext, string?>? ClientAddressOf = null);

/// <summary>Server capability flags (GET /api/features).</summary>
public sealed record ApiFeaturesInfo(bool Events, bool Continuous, double TrickleSpeed = 4,
    string? Version = null, string? LatestVersion = null, string? RepoUrl = null,
    ApiStorageState? Storage = null, bool Encrypted = false, bool ShowBackgroundTasks = true,
    bool Overload = false, bool WriteFailure = false, string? MobileApp = null);

/// <summary>GET /api/apps: the account's phones (the admin's: everyone's), and whether it has used an app.</summary>
public sealed class ApiApps
{
    public bool Known { get; set; }
    public List<ApiAppPhone> Phones { get; set; } = new();
    /// <summary>A server without accounts: the list is of app versions seen, not of phones.</summary>
    public bool VersionsOnly { get; set; }
}

public sealed class ApiAppPhone
{
    public string Account { get; set; } = "";
    public string? Name { get; set; }
    public string? Platform { get; set; }
    public string? Version { get; set; }
    public DateTime? LastSeen { get; set; }
    public bool Alerts { get; set; }
    /// <summary>Older than the mobile app's newest public release.</summary>
    public bool Older { get; set; }
    /// <summary>Below the lowest app level this server works with.</summary>
    public bool TooOld { get; set; }
}

/// <summary>The worst storage tier's state (in /api/features); null = all healthy.</summary>
public sealed record ApiStorageState(string Label, double UsedPercent, bool Full);

/// <summary>GET /api/storage: one configured storage location and its capacity.
/// ForecastState is "measuring" | "steady" | "filling" (ForecastDays set only when
/// filling); both null when talking to an older server.</summary>
public sealed record ApiStorageLocation(string Role, string Label, string Path,
    long TotalBytes, long FreeBytes, double UsedPercent, bool Online, bool Warn, bool Full,
    string? ForecastState = null, double? ForecastDays = null, bool Rolling = false,
    int? LimitPercent = null, long? LimitFreeBytes = null, bool LimitUnmet = false, bool LimitPaused = false);

/// <summary>GET /api/storage/cameras: days of footage one camera folder holds
/// (24/7 and events, live and archive); Camera is null for a folder no configured camera claims.</summary>
public sealed record ApiCameraFootage(string? Camera, string Folder, int ContinuousDays, string? ContinuousOldest,
    int ArchiveContinuousDays, string? ArchiveContinuousOldest, int EventDays, string? EventOldest,
    int ArchiveEventDays, string? ArchiveEventOldest);

/// <summary>GET /api/admin/config, the editable server settings, plus the live
/// footage-encryption key report (source, one-way fingerprint, never the key).</summary>
public sealed record ApiAdminConfig(string Path, bool Writable, JsonElement Settings,
    ApiKeyInfo? Encryption = null, string? WriteProblem = null);

/// <summary>The running server's secret-key report: where the key comes from
/// ("env"/"file"/"ephemeral"), its SHA-256 fingerprint prefix, the file path when
/// file-based, and whether that file sits on the same disk as the footage.</summary>
public sealed record ApiKeyInfo(bool Enabled, string Source, string Fingerprint,
    string? File, bool OnFootageDisk);

/// <summary>GET /api/admin/cameras: configured cameras for the settings editor.
/// Passwords are never included (only HasPassword); RTSP URLs come masked.</summary>
public sealed record ApiAdminCamera(string Name, string Type, string? Address, string? Username,
    bool HasPassword, int ChannelId, string? HttpAddress, string? RtspMain, string? RtspSub,
    string? Uid = null, string? AlwaysOn = null, string? Stream = null, string? OnvifAddress = null,
    bool Record = true, bool Udp = false, bool UdpProbe = false, bool WakeCapture = false,
    double KeepAliveHours = 0, string? PtzMode = null, int? PtzPort = null, string? PtzOff = null, bool PtzOpen = false,
    string? LearnedUid = null, string? CurrentAddress = null, List<int>? MissingLenses = null,
    bool PtzRelative = false, double? PtzFovH = null, double? PtzFovV = null, double? PtzPanRate = null,
    double? PtzTiltRate = null, double? PtzLagMs = null, double? PtzSpeed = null, double? PtzTeleFovH = null,
    string? PtzRelativeOff = null);
public sealed record ApiAdminCameras(bool Writable, List<ApiAdminCamera> Cameras, ApiAdminPtz? Ptz = null,
    string? WriteProblem = null);

/// <summary>GET /api/cameras/{name}/rtsp-link, where the RTSP streams are served; Users is null unless an admin asks.</summary>
public sealed record ApiRtspLink(string? Host, int Port, bool LoginRequired, List<string>? Users = null,
    int WebPort = 0, bool SnapshotOpen = false);
/// <summary>POST /api/cameras/{name}/rtsp-link: "user:password", percent-encoded, for one RTSP user.</summary>
public sealed record ApiRtspLogin(string UserInfo);

/// <summary>GET /api/admin/discover: the server's own subnets, what the dialog starts with.</summary>
public sealed record ApiLanScanDefaults(List<string> Subnets);
/// <summary>POST /api/admin/discover: plug-in cameras found on the LAN.</summary>
public sealed record ApiLanScan(List<ApiLanCamera> Found);
public sealed record ApiLanCamera(string Address, string? Model, string? Name, bool Baichuan, bool Onvif,
    string? ConfiguredAs);

/// <summary>What the camera editor checks a PTZ port against: the shared ONVIF port, the RTSP and web
/// ports, whether it binds to loopback only, and whether any RTSP users exist.</summary>
public sealed record ApiAdminPtz(int SharedPort, int RtspPort, int WebPort, bool Loopback, bool Users);

/// <summary>GET/PUT /api/admin/notifications: email alert settings. The SMTP
/// password is never returned (only HasPassword); it is sent write-only on PUT.</summary>
public sealed class ApiNotifications
{
    public bool Enabled { get; set; }
    public string Recipient { get; set; } = "";
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 587;
    public string Security { get; set; } = "starttls";
    public string Username { get; set; } = "";
    public bool HasPassword { get; set; }
    public string From { get; set; } = "";
    public string FromName { get; set; } = "Neolink.NET";
    public bool AlertStorage { get; set; } = true;
    public bool AlertOverload { get; set; }
    public bool AlertCameraOffline { get; set; }
    public bool AlertWriteFailure { get; set; }
    public int OfflineThresholdMinutes { get; set; } = 10;
    public Dictionary<string, int> CameraOfflineOverrides { get; set; } = new();
    public int EventSnapshots { get; set; } = 3;
    public int EventCooldownMinutes { get; set; } = 2;
    public int EventEmailDelaySeconds { get; set; } = 5;
    public string EventSnapshotMode { get; set; } = "clip";
    public bool WebhookEnabled { get; set; }
    public string WebhookUrl { get; set; } = "";
    public bool WebhookInsecureTls { get; set; }
    public bool HasWebhookToken { get; set; }
    public string WebhookMethod { get; set; } = "POST";
    public string WebhookBodyMode { get; set; } = "json";
    public string WebhookBodyTemplate { get; set; } = "";
    public List<string> WebhookHeaders { get; set; } = new();
    public string WebhookPreset { get; set; } = "json";
    public bool WebhookServerAlerts { get; set; } = true;
    public bool WebhookEventAnimation { get; set; }
    public string WebhookAnimationDelivery { get; set; } = "inline";
    public string TelegramChatId { get; set; } = "";
    public int TelegramTopicId { get; set; }
    public string TelegramChatName { get; set; } = "";
    public bool HasTelegramToken { get; set; }
    public string PublicUrl { get; set; } = "";
    public bool OfflineAttachSnapshots { get; set; }
    public int OfflineSnapshotCount { get; set; } = 3;
    public int OfflineSnapshotLookbackMinutes { get; set; } = 60;
    public List<string> Cameras { get; set; } = new();
}

/// <summary>A Telegram Connect attempt: the bot and the code first, then where the wait stands.</summary>
public sealed class ApiTelegramConnect
{
    public string Id { get; set; } = "";
    public string BotName { get; set; } = "";
    public string BotUsername { get; set; } = "";
    public string Code { get; set; } = "";
    public int SecondsLeft { get; set; }
    public string StrayFrom { get; set; } = "";
    public string StrayType { get; set; } = "";
    public bool StrayWrong { get; set; }
    public bool StrayStart { get; set; }
    public int Strays { get; set; }
    public string State { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Error { get; set; } = "";
    public string ChatId { get; set; } = "";
    public string ChatTitle { get; set; } = "";
    public int TopicId { get; set; }
}

/// <summary>One camera's emergency overrides; null follows the all-cameras value.</summary>
public sealed class ApiEmergencyCamera
{
    public bool? Email { get; set; }
    public bool? Webhook { get; set; }
    public bool? Siren { get; set; }
    public bool? Lights { get; set; }
}

/// <summary>A camera whose siren or light emergency mode could not set.</summary>
public sealed class ApiEmergencyIssue
{
    public string Camera { get; set; } = "";
    public string Reason { get; set; } = "";
}

/// <summary>GET/PUT /api/admin/emergency: emergency mode (beta).</summary>
public sealed class ApiEmergency
{
    public bool Enabled { get; set; }
    public bool Email { get; set; } = true;
    public bool Webhook { get; set; } = true;
    public bool Siren { get; set; }
    public bool Lights { get; set; }
    public DateTime? ArmedUtc { get; set; }
    public List<string> Cameras { get; set; } = new();
    public bool EmailAvailable { get; set; }
    public bool WebhookAvailable { get; set; }
    public bool DetectionsAvailable { get; set; } = true;
    public List<ApiEmergencyIssue> Issues { get; set; } = new();
    public Dictionary<string, ApiEmergencyCamera> Overrides { get; set; } = new();
}

/// <summary>GET/PUT /api/admin/camera-clock: the server-wide opt-in for correcting camera clocks.</summary>
public sealed record ApiCameraClock(bool Enabled);
public sealed record ApiTimelineScrubbing(bool Enabled);

/// <summary>The state of the files the browser's detector needs: "ready",
/// "missing", "downloading" (with a percentage) or "failed" (with the reason).</summary>
public sealed class ApiDetectAssets
{
    public string State { get; set; } = "missing";
    public int Percent { get; set; }
    public string? Error { get; set; }
    public long Bytes { get; set; }
}

/// <summary>One detection-zone grid on its way to the browser's box overlay: the
/// camera's watched/ignored cells, plus the box groups it governs. A camera with
/// one shared zone sends a single grid naming every group.</summary>
public sealed record DetectZoneGrid(List<string> Groups, int Cols, int Rows, string Table);

/// <summary>GET /api/detect, PUT /api/admin/detect: live object boxes (preview).</summary>
public sealed class ApiDetect
{
    public bool Enabled { get; set; }
    public int MinConfidence { get; set; } = 45;
    public int Fps { get; set; } = 5;
    public List<string> Groups { get; set; } = new();
    public List<string> KnownGroups { get; set; } = new();
    /// <summary>The larger model is wanted; <see cref="DetailedAssets"/> says whether
    /// it is actually here yet, and the browser decides whether it can run it.</summary>
    public bool Detailed { get; set; }
    public ApiDetectAssets Assets { get; set; } = new();
    public ApiDetectAssets DetailedAssets { get; set; } = new();

    /// <summary>The model file the page should ask for.</summary>
    public string ModelFile =>
        Detailed && DetailedAssets.State == "ready" ? "yolov10s.onnx" : "yolov10n.onnx";
}

/// <summary>GET /api/auth/status, whether/how the UI must authenticate.
/// Language is the signed-in account's own choice (null = follows the server's);
/// DefaultLanguage is what everyone else gets, including the sign-in screen.</summary>
public sealed record ApiAuthStatus(bool Enabled, bool SetupRequired, bool ResetAvailable,
    string? User, bool Admin, string? Language = null, string? DefaultLanguage = null, ApiSso? Sso = null, bool Viewer = false,
    string? PageKey = null);

/// <summary>Identity-provider sign-in as the login screen needs it. Home: the page address it works from.</summary>
public sealed record ApiSso(string? Name, bool Auto, string Home);

/// <summary>GET/PUT /api/admin/sso. The secret never comes back; Problem: why the provider could not be reached.</summary>
public sealed class ApiSsoSettings
{
    public bool Enabled { get; set; }
    public string Authority { get; set; } = "";
    public string ClientId { get; set; } = "";
    public bool SecretSet { get; set; }
    public string DisplayName { get; set; } = "";
    public string RedirectUrl { get; set; } = "";
    public bool Auto { get; set; }
    public string UsernameClaim { get; set; } = "";
    public string ClientAuth { get; set; } = "";
    public string? Problem { get; set; }
}

/// <summary>POST /api/auth/login|setup reply.</summary>
public sealed record ApiAuthToken(string Token, string User, bool Admin, bool Viewer = false);

/// <summary>GET /api/users: one account row. Cameras: the only ones it may see; null = all. Viewer: read-only.</summary>
public sealed record ApiUserInfo(string Name, bool Admin, List<string>? Cameras = null,
    string? SsoLogin = null, bool SsoLinked = false, bool Viewer = false);

/// <summary>GET /api/admin/rtsp-users: the config.json "users" names (passwords never leave the server).</summary>
public sealed record ApiRtspUsers(bool Writable, bool RestartNeeded, List<string> Users);

/// <summary>GET/POST /api/cameras/{name}/recording: runtime recording switches.
/// The capture schedule arrives in effective form: ScheduleDays is the full day
/// list (never null in practice), Schedule times are "HH:mm" or "" (= midnight).
/// It only applies while ScheduleEnabled (opt-in; off = capture always).</summary>
public sealed record ApiRecordingSettings(bool Events, bool Continuous,
    List<string>? EventTypes, List<string>? KnownTypes, bool ContinuousAvailable = false,
    int? EventRetentionDays = null, int? ContinuousRetentionDays = null,
    int DefaultEventRetentionDays = 7, int DefaultContinuousRetentionDays = 7,
    bool EventsAvailable = true, string? RecordStream = null,
    string? DefaultRecordStream = null, List<string>? AvailableStreams = null,
    List<string>? ScheduleDays = null, string? ScheduleStart = null, string? ScheduleEnd = null,
    bool ScheduleEnabled = false,
    bool ArchiveAvailable = false, bool ArchiveEvents = false,
    bool ArchiveContinuous = false, int? ArchiveRetentionDays = null,
    List<string>? SupportedAiTypes = null, bool? SupportedDoorbell = null,
    // 24/7 taping would hold a dozing battery camera awake until it dies, so the
    // server vetoes it (no always_on): the panel disables the toggle and says why.
    // WakeTimeline is the replacement offered there: passively tape self-wakes
    // to the timeline (zero battery cost, the frames are already flowing).
    bool ContinuousBlockedBySleep = false, bool WakeTimeline = true,
    // AI descriptions: AiAvailable mirrors the GLOBAL switch (Settings → AI),
    // the per-camera opt-in only renders while it is on. AiContext is the
    // owner's scene notes for the model ("" = none).
    bool AiAvailable = false, bool AiDescribe = false, string? AiContext = null,
    // Event notifications: per-camera opt-in per channel; *Available = that
    // channel is configured (the panel hints at setup otherwise).
    bool EmailEvents = false, bool EmailAvailable = false,
    bool WebhookEvents = false, bool WebhookAvailable = false,
    bool SdFillAvailable = false, bool SdFill = false,
    // The detection types that notify; null = every type that records.
    List<string>? NotifyTypes = null,
    // Effective server setting and capability for Timeline playback.
    bool ScrubAvailable = false, bool Scrub = false)
{
    /// <summary>null EventTypes = every detection type is recorded.</summary>
    public bool TypeEnabled(string label) => EventTypes == null || EventTypes.Contains(label);

    public bool NotifiesFor(string label) => NotifyTypes == null || NotifyTypes.Contains(label);
}

/// <summary>GET/PUT /api/admin/ai: AI event-description settings (admin only).
/// The API key is write-only; HasApiKey just says one is stored.</summary>
/// <summary>Sign-in protection: settings plus the live lock state, as served by
/// /api/admin/security (the users tab's SIGN-IN PROTECTION section).</summary>
public sealed class ApiSecuritySettings
{
    public bool Enabled { get; set; }
    public int MaxAttempts { get; set; } = 10;
    public int LockMinutes { get; set; } = 15;
    public List<ApiLockedAccount> Locked { get; set; } = new();
    public int BlockedAddresses { get; set; }
}

/// <summary>GET/PUT /api/admin/push: phone alerts (Web Push), server-wide.</summary>
public sealed class ApiPushAdmin
{
    public bool Enabled { get; set; }
    public bool AllowPrivate { get; set; }
    public int Count { get; set; }
    public int Accounts { get; set; }
}

public sealed class ApiLockedAccount
{
    public string Name { get; set; } = "";
    public int MinutesLeft { get; set; }
}

public sealed class ApiAiSettings
{
    public bool Enabled { get; set; }
    /// <summary>The active backend: "openai" or "ollama" (both keep their settings).</summary>
    public string Provider { get; set; } = "openai";
    public string Endpoint { get; set; } = "";
    public string Model { get; set; } = "";
    public string OllamaEndpoint { get; set; } = "";
    public string OllamaModel { get; set; } = "";
    public string AnthropicEndpoint { get; set; } = "";
    public string AnthropicModel { get; set; } = "";
    public bool HasAnthropicKey { get; set; }
    public bool HasApiKey { get; set; }
    public string Prompt { get; set; } = "";
    public string DefaultPrompt { get; set; } = "";
    public bool NoThink { get; set; } = true;
    /// <summary>reasoning_effort to send; "" = not sent.</summary>
    public string ReasoningEffort { get; set; } = "";
    public bool InsecureTls { get; set; }
    /// <summary>One frame about every N seconds, as the source allows (the stream
    /// tap can't sample faster than the camera's keyframe cadence).</summary>
    public int SampleEverySeconds { get; set; } = 2;
    /// <summary>Cost ceiling: at most this many frames per event; long events
    /// spread the kept frames end to end.</summary>
    public int MaxFrames { get; set; } = 30;
    public int TimeoutSeconds { get; set; } = 120;
    /// <summary>Whether the server found an ffmpeg (stream sampling, pre-roll
    /// frames, downscaling): surfaced so the UI can say so instead of guessing.</summary>
    public bool Ffmpeg { get; set; }
}

/// <summary>GET /api/system/stats: static facts about the server process/host.</summary>
public sealed record ApiSystemInfo(string? Os, string? Arch, string? Runtime, int Processors,
    long MachineMemory, long StartUtcMs, string? Disk, long SamplePeriodMs = 2000);

/// <summary>GET /api/system/stats: one resource sample (compact keys keep the 2s poll light).</summary>
public sealed record ApiSystemSample(long T, double Cpu, long Ws, long Heap, double Alloc,
    int Thr, int Fd, long DTot, long DFree, long Rec, int View,
    int RecCams = 0, double WMb = 0, long WFiles = 0);

/// <summary>GET /api/system/stats: one camera's availability over the observed window.
/// Runs are run-length transitions: [startUnixMs, 1|0(online)].</summary>
public sealed record ApiCamAvail(string Cam, bool On, double Pct, long Obs,
    int Outs, long Longest, long Since, List<long[]> Runs);

public sealed record ApiSystemStats(ApiSystemInfo? Info, List<ApiSystemSample> Samples,
    List<ApiCamAvail>? Avail = null);

/// <summary>GET /api/system/viewers (admin): one live viewer; Via is "RTSP" or "Web", Since is unix ms.</summary>
public sealed record ApiViewer(string Camera, string Stream, string Via, string? From, string? User, long Since);

/// <summary>GET /api/recordings/{camera}/{date}: one continuous-recording segment.
/// Seconds = media length (0 from servers that predate it); the timeline sizes
/// coverage with it so a cut-short segment doesn't claim minutes it lacks.</summary>
/// <summary>One timeline bookmark: a named [From, To] stretch (seconds of day) of one date's footage.</summary>
public sealed record ApiBookmark(string Id, string Date, double From, double To, string Name);

public sealed record ApiSegment(string File, long Size, double Seconds = 0, bool Live = false)
{
    /// <summary>"HH-mm-ss.mp4" → "HH:mm:ss".</summary>
    public string TimeLabel => File.Length >= 8 ? File[..8].Replace('-', ':') : File;
    public string SizeLabel => Size >= 1024 * 1024
        ? $"{Size / (1024.0 * 1024):0} MB"
        : $"{Size / 1024.0:0} KB";
}

// ------------------------------------------------------------ recorded events

/// <summary>GET /api/events/search: natural-language search. Without q the
/// server reports AI availability only (the search bar's icon).</summary>
public sealed record ApiSearchUnderstood(List<string>? Labels, List<string>? Cameras,
    string? From, string? To, List<string>? Keywords, List<string>? NotLabels = null);
public sealed record ApiEventSearch(bool AiAvailable, bool Ai = false,
    ApiSearchUnderstood? Understood = null, List<ApiEvent>? Events = null,
    bool KeywordsMatched = true, bool KeywordsPartial = false, bool Judged = false);

/// <summary>GET /api/events: one recorded detection event.</summary>
public sealed record ApiEvent(string Id, string Camera, DateTime Start, DateTime End,
    List<string> Labels, bool Reviewed, bool Ongoing, bool HasClip, bool HasThumb,
    bool HasPreview = false, string? AiDescription = null, string? AiLevel = null,
    bool AiPending = false, List<string>? AiObjects = null,
    bool HasCameraClip = false, DateTime? CameraClipStart = null, double? CameraClipSeconds = null,
    double? ClipSeconds = null)
{
    private static readonly (string Label, string Name)[] Known =
    {
        ("person", "Human"),
        ("vehicle", "Vehicle"),
        ("animal", "Animal"),
        ("package", "Package"),
        ("doorbell", "Doorbell"),
        // Crying-sound detection (indoor cams listen through the mic)
        ("crying", "Crying"),
        // Perimeter protection (line/zone crossing configured in the Reolink app)
        ("line-crossing", "Line crossing"),
        ("intrusion", "Intrusion"),
        ("loitering", "Loitering"),
        ("object-left", "Object left"),
        ("object-taken", "Object taken"),
        // Recording held open from outside (the Home Assistant "Record" switch).
        ("external", "External"),
        ("motion", "Motion"),
    };

    /// <summary>Leading icon: the most specific detection wins over plain motion.</summary>
    public string IconName =>
        UiIcon.ForLabel(Known.FirstOrDefault(k => Labels.Contains(k.Label)).Label ?? "motion");


    /// <summary>Cache-key version for artifact URLs. Closed-event responses are
    /// cached immutable, so a fetch made before the event settled must live under
    /// a DIFFERENT URL than the finished clip, never shadow it.</summary>
    public string ArtifactVersion => Ongoing ? "live" : End.Ticks.ToString();

    /// <summary><see cref="ArtifactVersion"/> for the video files. The suffix changes when the server
    /// starts serving existing files differently, so browsers drop the copies they cached.</summary>
    public string VideoVersion => Ongoing ? "live" : $"{End.Ticks}.2";

    /// <summary>"Human detected", "Human + Vehicle detected", ...</summary>
    public string Title => LocalTitle(s => s);

    /// <summary>The title through a translator: every display name and the
    /// sentence pattern go through <paramref name="tr"/>, so "Human detected"
    /// can become "Humain détecté" without this record knowing any French.
    /// The identity function reproduces the English <see cref="Title"/>.</summary>
    public string LocalTitle(Func<string, string> tr)
    {
        var names = Known.Where(k => Labels.Contains(k.Label)).Select(k => tr(k.Name))
            .Concat(Labels.Where(l => Known.All(k => k.Label != l)).Select(Cap))
            .Distinct().ToList();
        if (names.Count == 0) names.Add(tr("Motion"));
        // A lone doorbell event is a button press, not a detection.
        if (names.Count == 1 && names[0] == tr("Doorbell")) return tr("Doorbell pressed");
        // A lone external event was commanded (HA's Record switch), not detected.
        if (names.Count == 1 && names[0] == tr("External")) return tr("Externally triggered");
        return string.Format(tr("{0} detected"), string.Join(" + ", names));
    }

    public TimeSpan Duration => End > Start ? End - Start : TimeSpan.Zero;

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>
/// Flat, minimal inline-SVG icons (feather-style strokes, currentColor) used
/// across the UI instead of emoji/font glyphs, which render inconsistently
/// between platforms and clash with the theme.
/// </summary>
public static class UiIcon
{
    /// <summary>The icon an event label is drawn with, everywhere a label shows.</summary>
    public static string ForLabel(string label) => label switch
    {
        "person" => "user",
        "vehicle" => "car",
        "animal" => "paw",
        "package" => "package",
        "doorbell" => "bell",
        "crying" => "frown",
        "line-crossing" => "line-cross",
        "intrusion" => "shield",
        "loitering" => "clock",
        "object-left" => "boxes",
        "object-taken" => "archive",
        "external" => "rec",
        _ => "activity",
    };

    public static MarkupString Render(string name, int size = 15)
    {
        var body = name switch
        {
            "gear" => "<path d=\"M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z\"/><circle cx=\"12\" cy=\"12\" r=\"3\"/>",
            "refresh" => "<polyline points=\"23 4 23 10 17 10\"/><path d=\"M20.49 15a9 9 0 1 1-2.12-9.36L23 10\"/>",
            "menu" => "<line x1=\"3\" y1=\"6\" x2=\"21\" y2=\"6\"/><line x1=\"3\" y1=\"12\" x2=\"21\" y2=\"12\"/><line x1=\"3\" y1=\"18\" x2=\"21\" y2=\"18\"/>",
            "filter" => "<polygon points=\"22 3 2 3 10 12.46 10 19 14 21 14 12.46 22 3\"/>",
            "layout" => "<rect x=\"3\" y=\"3\" width=\"18\" height=\"18\" rx=\"2\"/><line x1=\"3\" y1=\"9\" x2=\"21\" y2=\"9\"/><line x1=\"9\" y1=\"21\" x2=\"9\" y2=\"9\"/>",
            "clock" => "<circle cx=\"12\" cy=\"12\" r=\"10\"/><polyline points=\"12 6 12 12 16 14\"/>",
            "film" => "<rect x=\"2\" y=\"2\" width=\"20\" height=\"20\" rx=\"2.18\"/><line x1=\"7\" y1=\"2\" x2=\"7\" y2=\"22\"/><line x1=\"17\" y1=\"2\" x2=\"17\" y2=\"22\"/><line x1=\"2\" y1=\"12\" x2=\"22\" y2=\"12\"/><line x1=\"2\" y1=\"7\" x2=\"7\" y2=\"7\"/><line x1=\"2\" y1=\"17\" x2=\"7\" y2=\"17\"/><line x1=\"17\" y1=\"17\" x2=\"22\" y2=\"17\"/><line x1=\"17\" y1=\"7\" x2=\"22\" y2=\"7\"/>",
            "activity" => "<polyline points=\"22 12 18 12 15 21 9 3 6 12 2 12\"/>",
            "logs" => "<path d=\"M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z\"/><polyline points=\"14 2 14 8 20 8\"/><line x1=\"16\" y1=\"13\" x2=\"8\" y2=\"13\"/><line x1=\"16\" y1=\"17\" x2=\"8\" y2=\"17\"/>",
            "expand" => "<polyline points=\"15 3 21 3 21 9\"/><polyline points=\"9 21 3 21 3 15\"/><line x1=\"21\" y1=\"3\" x2=\"14\" y2=\"10\"/><line x1=\"3\" y1=\"21\" x2=\"10\" y2=\"14\"/>",
            "collapse" => "<polyline points=\"4 14 10 14 10 20\"/><polyline points=\"20 10 14 10 14 4\"/><line x1=\"14\" y1=\"10\" x2=\"21\" y2=\"3\"/><line x1=\"3\" y1=\"21\" x2=\"10\" y2=\"14\"/>",
            "fs-enter" => "<path d=\"M8 3H5a2 2 0 0 0-2 2v3\"/><path d=\"M21 8V5a2 2 0 0 0-2-2h-3\"/><path d=\"M3 16v3a2 2 0 0 0 2 2h3\"/><path d=\"M16 21h3a2 2 0 0 0 2-2v-3\"/>",
            "fs-exit" => "<path d=\"M8 3v3a2 2 0 0 1-2 2H3\"/><path d=\"M21 8h-3a2 2 0 0 1-2-2V3\"/><path d=\"M3 16h3a2 2 0 0 1 2 2v3\"/><path d=\"M16 21v-3a2 2 0 0 1 2-2h3\"/>",
            // Object boxes: a viewfinder's corners around something being watched.
            "boxes" => "<path d=\"M3 8V5a2 2 0 0 1 2-2h3\"/><path d=\"M16 3h3a2 2 0 0 1 2 2v3\"/>"
                + "<path d=\"M21 16v3a2 2 0 0 1-2 2h-3\"/><path d=\"M8 21H5a2 2 0 0 1-2-2v-3\"/>"
                + "<rect x=\"8\" y=\"8\" width=\"8\" height=\"8\" rx=\"1.5\"/>",
            "shield" => "<path d=\"M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z\"/>",
            "lock" => "<rect x=\"3\" y=\"11\" width=\"18\" height=\"11\" rx=\"2\"/><path d=\"M7 11V7a5 5 0 0 1 10 0v4\"/>",
            "car" => "<path d=\"M5 17H3v-4l2-5a2 2 0 0 1 1.9-1.3h10.2A2 2 0 0 1 19 8l2 5v4h-2\"/><line x1=\"3\" y1=\"13\" x2=\"21\" y2=\"13\"/><circle cx=\"7\" cy=\"17\" r=\"2\"/><circle cx=\"17\" cy=\"17\" r=\"2\"/>",
            "paw" => "<path d=\"M12 20c-3 0-5.5-1.8-5.5-4 0-1.5 1-2.5 2-3.5s1.5-2.5 3.5-2.5 2.5 1.5 3.5 2.5 2 2 2 3.5c0 2.2-2.5 4-5.5 4z\"/><circle cx=\"6\" cy=\"9\" r=\"1.6\"/><circle cx=\"9.5\" cy=\"5.5\" r=\"1.6\"/><circle cx=\"14.5\" cy=\"5.5\" r=\"1.6\"/><circle cx=\"18\" cy=\"9\" r=\"1.6\"/>",
            "package" => "<path d=\"M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16z\"/><polyline points=\"3.27 6.96 12 12.01 20.73 6.96\"/><line x1=\"12\" y1=\"22.08\" x2=\"12\" y2=\"12\"/>",
            "frown" => "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path d=\"M16 16s-1.5-2-4-2-4 2-4 2\"/><line x1=\"9\" y1=\"9\" x2=\"9.01\" y2=\"9\"/><line x1=\"15\" y1=\"9\" x2=\"15.01\" y2=\"9\"/>",
            "line-cross" => "<line x1=\"12\" y1=\"2\" x2=\"12\" y2=\"22\" stroke-dasharray=\"3 3\"/><line x1=\"4\" y1=\"12\" x2=\"16\" y2=\"12\"/><polyline points=\"12 8 16 12 12 16\"/>",
            "user" => "<path d=\"M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2\"/><circle cx=\"12\" cy=\"7\" r=\"4\"/>",
            "x" => "<line x1=\"18\" y1=\"6\" x2=\"6\" y2=\"18\"/><line x1=\"6\" y1=\"6\" x2=\"18\" y2=\"18\"/>",
            "mic" => "<path d=\"M12 1a3 3 0 0 0-3 3v8a3 3 0 0 0 6 0V4a3 3 0 0 0-3-3z\"/><path d=\"M19 10v2a7 7 0 0 1-14 0v-2\"/><line x1=\"12\" y1=\"19\" x2=\"12\" y2=\"23\"/><line x1=\"8\" y1=\"23\" x2=\"16\" y2=\"23\"/>",
            // Speaker with sound waves; the -x variant is the muted twin.
            "volume" => "<polygon points=\"11 5 6 9 2 9 2 15 6 15 11 19 11 5\"/><path d=\"M15.54 8.46a5 5 0 0 1 0 7.07\"/><path d=\"M19.07 4.93a10 10 0 0 1 0 14.14\"/>",
            "volume-x" => "<polygon points=\"11 5 6 9 2 9 2 15 6 15 11 19 11 5\"/><line x1=\"23\" y1=\"9\" x2=\"17\" y2=\"15\"/><line x1=\"17\" y1=\"9\" x2=\"23\" y2=\"15\"/>",
            "battery" => "<rect x=\"1\" y=\"6\" width=\"18\" height=\"12\" rx=\"2\"/><line x1=\"23\" y1=\"11\" x2=\"23\" y2=\"13\"/>",
            "bolt" => "<polygon points=\"13 2 3 14 12 14 11 22 21 10 12 10 13 2\"/>",
            "moon" => "<path d=\"M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z\"/>",
            // Transport controls are FILLED so they read as playback, not navigation.
            "play" => "<polygon points=\"6 4 20 12 6 20 6 4\" fill=\"currentColor\"/>",
            "pause" => "<rect x=\"5\" y=\"4\" width=\"5\" height=\"16\" rx=\"1\" fill=\"currentColor\"/><rect x=\"14\" y=\"4\" width=\"5\" height=\"16\" rx=\"1\" fill=\"currentColor\"/>",
            "chev-left" => "<polyline points=\"15 18 9 12 15 6\"/>",
            "chev-right" => "<polyline points=\"9 18 15 12 9 6\"/>",
            "chev-down" => "<polyline points=\"6 9 12 15 18 9\"/>",
            "chev-up" => "<polyline points=\"18 15 12 9 6 15\"/>",
            "stop" => "<rect x=\"7\" y=\"7\" width=\"10\" height=\"10\" rx=\"2\"/>",
            "calendar" => "<rect x=\"3\" y=\"4\" width=\"18\" height=\"18\" rx=\"2\"/><line x1=\"16\" y1=\"2\" x2=\"16\" y2=\"6\"/><line x1=\"8\" y1=\"2\" x2=\"8\" y2=\"6\"/><line x1=\"3\" y1=\"10\" x2=\"21\" y2=\"10\"/>",
            "camera" => "<path d=\"M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z\"/><circle cx=\"12\" cy=\"13\" r=\"4\"/>",
            "video-off" => "<path d=\"M16 16v1a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2h2m5.66 0H14a2 2 0 0 1 2 2v3.34l1 1L23 7v10\"/><line x1=\"1\" y1=\"1\" x2=\"23\" y2=\"23\"/>",
            // RJ45 jack, latch down: "this camera is on a cable".
            "lan" => "<rect x=\"5\" y=\"5\" width=\"14\" height=\"12\" rx=\"1.5\"/>"
                + "<path d=\"M10 17v2.5h4V17\"/>"
                + "<line x1=\"8.2\" y1=\"5\" x2=\"8.2\" y2=\"9\"/><line x1=\"10.7\" y1=\"5\" x2=\"10.7\" y2=\"9\"/>"
                + "<line x1=\"13.3\" y1=\"5\" x2=\"13.3\" y2=\"9\"/><line x1=\"15.8\" y1=\"5\" x2=\"15.8\" y2=\"9\"/>",
            "download" => "<path d=\"M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4\"/><polyline points=\"7 10 12 15 17 10\"/><line x1=\"12\" y1=\"15\" x2=\"12\" y2=\"3\"/>",
            "check" => "<polyline points=\"20 6 9 17 4 12\"/>",
            "copy" => "<rect x=\"9\" y=\"9\" width=\"13\" height=\"13\" rx=\"2\"/><path d=\"M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1\"/>",
            "trash" => "<polyline points=\"3 6 5 6 21 6\"/><path d=\"M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2\"/><line x1=\"10\" y1=\"11\" x2=\"10\" y2=\"17\"/><line x1=\"14\" y1=\"11\" x2=\"14\" y2=\"17\"/>",
            "skip-back" => "<polygon points=\"19 20 9 12 19 4 19 20\" fill=\"currentColor\"/><line x1=\"5\" y1=\"19\" x2=\"5\" y2=\"5\"/>",
            "skip-fwd" => "<polygon points=\"5 4 15 12 5 20 5 4\" fill=\"currentColor\"/><line x1=\"19\" y1=\"5\" x2=\"19\" y2=\"19\"/>",
            "zoom" => "<circle cx=\"11\" cy=\"11\" r=\"7\"/><line x1=\"21\" y1=\"21\" x2=\"16\" y2=\"16\"/>",
            // Record: ring with a filled core, the classic ⏺ shape.
            "rec" => "<circle cx=\"12\" cy=\"12\" r=\"9\"/><circle cx=\"12\" cy=\"12\" r=\"4.5\" fill=\"currentColor\" stroke=\"none\"/>",
            // Camera-panel section markers.
            "info" => "<circle cx=\"12\" cy=\"12\" r=\"10\"/><line x1=\"12\" y1=\"16\" x2=\"12\" y2=\"12\"/><line x1=\"12\" y1=\"8\" x2=\"12.01\" y2=\"8\"/>",
            "move" => "<polyline points=\"5 9 2 12 5 15\"/><polyline points=\"9 5 12 2 15 5\"/><polyline points=\"15 19 12 22 9 19\"/><polyline points=\"19 9 22 12 19 15\"/><line x1=\"2\" y1=\"12\" x2=\"22\" y2=\"12\"/><line x1=\"12\" y1=\"2\" x2=\"12\" y2=\"22\"/>",
            "sun" => "<circle cx=\"12\" cy=\"12\" r=\"5\"/><line x1=\"12\" y1=\"1\" x2=\"12\" y2=\"3\"/><line x1=\"12\" y1=\"21\" x2=\"12\" y2=\"23\"/><line x1=\"4.22\" y1=\"4.22\" x2=\"5.64\" y2=\"5.64\"/><line x1=\"18.36\" y1=\"18.36\" x2=\"19.78\" y2=\"19.78\"/><line x1=\"1\" y1=\"12\" x2=\"3\" y2=\"12\"/><line x1=\"21\" y1=\"12\" x2=\"23\" y2=\"12\"/><line x1=\"4.22\" y1=\"19.78\" x2=\"5.64\" y2=\"18.36\"/><line x1=\"18.36\" y1=\"5.64\" x2=\"19.78\" y2=\"4.22\"/>",
            "siren" => "<polygon points=\"11 5 6 9 2 9 2 15 6 15 11 19 11 5\"/><path d=\"M15.54 8.46a5 5 0 0 1 0 7.07\"/><path d=\"M19.07 4.93a10 10 0 0 1 0 14.14\"/>",
            "eye" => "<path d=\"M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z\"/><circle cx=\"12\" cy=\"12\" r=\"3\"/>",
            "eye-off" => "<path d=\"M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94\"/><path d=\"M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19\"/><line x1=\"1\" y1=\"1\" x2=\"23\" y2=\"23\"/>",
            "wrench" => "<path d=\"M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z\"/>",
            "archive" => "<polyline points=\"21 8 21 21 3 21 3 8\"/><rect x=\"1\" y=\"3\" width=\"22\" height=\"5\"/><line x1=\"10\" y1=\"12\" x2=\"14\" y2=\"12\"/>",
            "bell" => "<path d=\"M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9\"/><path d=\"M13.73 21a2 2 0 0 1-3.46 0\"/>",
            // The classic ribbon bookmark.
            "link" => "<path d=\"M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71\"/><path d=\"M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71\"/>",
            "bookmark" => "<path d=\"M19 21l-7-5-7 5V5a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2z\"/>",
            // Globe with meridians: the UI language.
            "globe" => "<circle cx=\"12\" cy=\"12\" r=\"10\"/><line x1=\"2\" y1=\"12\" x2=\"22\" y2=\"12\"/>"
                + "<path d=\"M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z\"/>",
            // AI features (a big and a small four-point star).
            "sparkles" => "<path d=\"M11 3l1.7 4.6L17.3 9.3l-4.6 1.7L11 15.6 9.3 11 4.7 9.3 9.3 7.6z\"/>"
                + "<path d=\"M18.5 14l.9 2.4 2.4.9-2.4.9-.9 2.4-.9-2.4-2.4-.9 2.4-.9z\"/>",
            _ => "",
        };
        return new MarkupString(
            $"<svg class=\"nl-icon\" width=\"{size}\" height=\"{size}\" viewBox=\"0 0 24 24\" fill=\"none\" " +
            "stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" " +
            $"aria-hidden=\"true\">{body}</svg>");
    }

    /// <summary>The battery outline with a fill bar matching the charge level, so
    /// the icon itself reads the percentage at a glance (13 = the inner width of
    /// the "battery" glyph's body minus padding).</summary>
    public static MarkupString RenderBattery(int percent, int size = 15)
    {
        double w = Math.Clamp(percent, 0, 100) / 100.0 * 13;
        var fill = w <= 0 ? "" :
            $"<rect x=\"3.5\" y=\"8.5\" width=\"{w.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}\" " +
            "height=\"7\" rx=\"1\" fill=\"currentColor\" stroke=\"none\"/>";
        return new MarkupString(
            $"<svg class=\"nl-icon\" width=\"{size}\" height=\"{size}\" viewBox=\"0 0 24 24\" fill=\"none\" " +
            "stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" " +
            "aria-hidden=\"true\"><rect x=\"1\" y=\"6\" width=\"18\" height=\"12\" rx=\"2\"/>" +
            $"<line x1=\"23\" y1=\"11\" x2=\"23\" y2=\"13\"/>{fill}</svg>");
    }

    /// <summary>The classic Wi-Fi glyph: a dot with three arcs fanning out above
    /// it. Elements light up to the signal LEVEL (0-4, already normalized by the
    /// server, which is the only place the camera's unit is known), the rest stay
    /// dimmed, so the icon reads signal quality at a glance.</summary>
    public static MarkupString RenderWifi(int signalLevel, int size = 15)
    {
        int level = Math.Clamp(signalLevel, 0, 4);
        string[] elements =
        {
            "<line x1=\"12\" y1=\"20\" x2=\"12.01\" y2=\"20\"",  // the dot (round cap)
            "<path d=\"M8.53 16.11a6 6 0 0 1 6.95 0\"",          // inner arc
            "<path d=\"M5 12.55a11 11 0 0 1 14.08 0\"",          // middle arc
            "<path d=\"M1.42 9a16 16 0 0 1 21.16 0\"",           // outer arc
        };
        var body = new System.Text.StringBuilder();
        for (int i = 0; i < elements.Length; i++)
            body.Append($"{elements[i]} opacity=\"{(i < level ? "1" : "0.35")}\"/>");
        return new MarkupString(
            $"<svg class=\"nl-icon\" width=\"{size}\" height=\"{size}\" viewBox=\"0 0 24 24\" fill=\"none\" " +
            "stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" " +
            $"aria-hidden=\"true\">{body}</svg>");
    }
}

/// <summary>One grid slot: which camera/stream is shown there (or empty).</summary>
public sealed class ViewSlot
{
    public string? Camera { get; set; }
    public string? Kind { get; set; }
    public string? Path { get; set; }
    /// <summary>Grid-cell span (grid mode only), user-resizable via the corner grip.</summary>
    public int Cols { get; set; } = 1;
    public int Rows { get; set; } = 1;

    public ViewSlot Clone() => new() { Camera = Camera, Kind = Kind, Path = Path, Cols = Cols, Rows = Rows };
    public void Clear() { Camera = null; Kind = null; Path = null; Cols = 1; Rows = 1; }
}

/// <summary>A snapshot of the view, used to restore after maximizing a tile.</summary>
public sealed class ViewSnapshot
{
    public string Mode { get; set; } = "grid";
    public int Count { get; set; } = 4;
    public List<ViewSlot> Slots { get; set; } = new();
}

/// <summary>
/// A named, user-saved layout: which cameras sit in which tiles (and, for the
/// freeform mode, the exact tile geometry). Loading one restores the view
/// exactly as it was saved.
/// </summary>
public sealed class SavedLayout
{
    public string Name { get; set; } = "";
    public string Mode { get; set; } = "grid";
    public int Count { get; set; } = 4;
    public List<ViewSlot> Slots { get; set; } = new();
    /// <summary>Freeform tile positions/sizes (the JS "neolink.freegeo" JSON), when saved from free mode.</summary>
    public string? FreeGeometry { get; set; }
}

/// <summary>Everything persisted to localStorage.</summary>
public sealed class PersistedView
{
    public string? Server { get; set; }
    /// <summary>Credentials for control actions (camera settings/PTZ/reboot), when the server has users configured.</summary>
    public string? User { get; set; }
    public string? Pass { get; set; }
    public string Mode { get; set; } = "grid";   // grid | focus | mosaic | theater | free
    public int Count { get; set; } = 4;
    public List<ViewSlot> Slots { get; set; } = new();
    /// <summary>Set while a tile is maximized: the view to restore. Survives reloads.
    /// Legacy (pre in-place maximize); still honored when loading old state.</summary>
    public ViewSnapshot? Backup { get; set; }
    /// <summary>Tile maximized in place, if any: the others stay live but hidden.</summary>
    public int? MaxIndex { get; set; }
    /// <summary>Stream the card showed before maximize auto-switched it to main.</summary>
    public string? MaxPrevKind { get; set; }
    public string? MaxPrevPath { get; set; }
    public string? MaxPrevCamera { get; set; }
    /// <summary>Stream kind the maximize flow placed on the card (what restore undoes).</summary>
    public string? MaxSetKind { get; set; }
    /// <summary>Review-strip filter: event types hidden from the top bar.</summary>
    public List<string> HiddenTypes { get; set; } = new();
    /// <summary>Review-strip filter: cameras hidden from the top bar.</summary>
    public List<string> HiddenCams { get; set; } = new();
    /// <summary>Height of the review strip in px (user-resizable by dragging its bottom edge).</summary>
    public int StripHeight { get; set; } = 160;
    /// <summary>Named layouts the user saved (per account when signed in).</summary>
    public List<SavedLayout> Layouts { get; set; } = new();
    /// <summary>Sidebar camera order (names, first = top). Cameras not listed,
    /// new ones, typically, follow in server order. Empty = server order.</summary>
    public List<string> CamOrder { get; set; } = new();
    /// <summary>Name of the layout currently loaded, if any: drives the "update or save as new" choice.</summary>
    public string? ActiveLayout { get; set; }
}
