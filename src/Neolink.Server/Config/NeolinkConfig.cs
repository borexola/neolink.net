// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Text.Json;

namespace Neolink.Config;

public sealed class NeolinkConfig
{
    public string BindAddr { get; set; } = "0.0.0.0";
    // Defaults chosen to never clash with Frigate/go2rtc (8554 RTSP, 8555 WebRTC).
    public int BindPort { get; set; } = 8654;
    /// <summary>HTTP/WebSocket API port for web clients (camera list + live fMP4); 0 disables it.</summary>
    public int WebPort { get; set; } = 8655;
    /// <summary>Bind address for the web API; defaults to the RTSP bind address.</summary>
    public string? WebBind { get; set; }
    /// <summary>Serve the browser UI on the web port (in addition to the API).</summary>
    public bool WebUi { get; set; } = true;
    /// <summary>Event recording (motion/AI detections + clips); null = disabled.</summary>
    public RecordingConfig? Recording { get; set; }
    /// <summary>Web-UI specific settings ("ui" section).</summary>
    public UiConfig Ui { get; set; } = new();
    /// <summary>MQTT / Home Assistant integration ("mqtt" section); null = disabled.</summary>
    public MqttConfig? Mqtt { get; set; }
    /// <summary>Router wake hints ("wake_hints" section); null = disabled.</summary>
    public WakeHintConfig? WakeHints { get; set; }
    /// <summary>The shared ONVIF PTZ port: every camera with ptz_share is a profile on it. 0 = off.</summary>
    public int PtzPort { get; set; } = DefaultPtzPort;
    public const int DefaultPtzPort = 8656;
    /// <summary>Bind address for the ONVIF PTZ ports; defaults to the RTSP bind address.</summary>
    public string? PtzBind { get; set; }
    /// <summary>Recovery switch (legacy top-level spelling; "ui.reset_admin_password" preferred).</summary>
    public bool ResetAdminPassword { get; set; }

    /// <summary>Either spelling of the admin-password recovery switch.</summary>
    public bool EffectiveResetAdminPassword => ResetAdminPassword || Ui.ResetAdminPassword;
    public List<UserConfig> Users { get; } = new();
    public List<CameraConfig> Cameras { get; } = new();

    /// <summary>The per-camera "stream" values the loader accepts. Public so the web
    /// admin API validates against the SAME list the loader enforces: one source of
    /// truth, or the editor could save a config the loader then rejects on restart.</summary>
    public static readonly string[] ValidCameraStreams =
        { "mainStream", "subStream", "externStream", "both", "all" };

    private static readonly string[] ValidStreams = ValidCameraStreams;
    private static readonly string[] ReservedNames = { "anyone", "anonymous" };

    /// <summary>
    /// Loads a config file. JSON (recommended) and TOML (compatible with the
    /// original Rust neolink) are both supported; the format is detected from
    /// the file extension or content.
    ///
    /// A camera entry the loader cannot use is dropped with an error, so the
    /// rest still start. Pass <paramref name="strict"/> when validating a config
    /// the user is in the middle of SAVING (see <see cref="ConfigEditor.Apply"/>):
    /// there the same entry must be refused to their face, not accepted and then
    /// silently discarded at the next boot.
    /// </summary>
    public static NeolinkConfig Load(string path, bool strict = false, bool resolvePaths = true)
    {
        var text = File.ReadAllText(path);
        bool isJson = path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                      || text.TrimStart().StartsWith('{');
        var config = isJson ? LoadJson(text, strict) : LoadToml(text, strict);
        config.Validate(strict);
        if (resolvePaths) config.ResolveStoragePaths(Path.GetDirectoryName(Path.GetFullPath(path))!);
        return config;
    }

    /// <summary>"E:/x" or "\\nas\share": a Windows-only path, which another OS would quietly treat as relative.</summary>
    internal static bool IsWindowsOnlyPath(string p) =>
        (p.Length >= 2 && char.IsAsciiLetter(p[0]) && p[1] == ':') || p.StartsWith(@"\\");

    /// <summary>A relative storage path means "beside the config file", never the working
    /// directory (System32 for the Windows service).</summary>
    public static string ResolveStoragePath(string p, string configDir) =>
        Path.IsPathFullyQualified(p) ? p : Path.GetFullPath(p, configDir);

    private void ResolveStoragePaths(string configDir)
    {
        if (Recording == null) return;
        Recording.Path = Resolve(Recording.Path);
        if (Recording.ClipsPath.Length > 0) Recording.ClipsPath = Resolve(Recording.ClipsPath);
        if (Recording.ArchivePath.Length > 0) Recording.ArchivePath = Resolve(Recording.ArchivePath);

        string Resolve(string p)
        {
            if (p.Length == 0) return p;
            var full = ResolveStoragePath(p, configDir);
            var old = Path.GetFullPath(p);
            if (old == full || !HasEntries(old)) return full;
            // Footage already at the working-directory location: keep it in use until it is moved.
            bool keepOld = !Directory.Exists(full);
            if (!_moveWarned.ContainsKey(old) && _moveWarned.TryAdd(old, 0))
                Log.Warn(keepOld
                    ? $"Recording path '{p}' now means {full} (beside the config file); still using {old} because footage is there: move the folder, or set an absolute path"
                    : $"Recording path '{p}' now means {full} (beside the config file); earlier footage is still in {old}");
            return keepOld ? old : full;
        }

        static bool HasEntries(string dir)
        {
            try { return Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any(); }
            catch (Exception) { return false; }
        }
    }

    // Old working-directory-relative folders already warned about (Load runs per request).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _moveWarned = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _windowsPathWarned = new();

    // ------------------------------------------------------------------ JSON

    private static NeolinkConfig LoadJson(string text, bool strict)
    {
        var options = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        using var doc = JsonDocument.Parse(text, options);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("Config root must be a JSON object");

        var config = new NeolinkConfig();

        foreach (var prop in root.EnumerateObject())
        {
            switch (Key(prop.Name))
            {
                case "bind":
                    config.BindAddr = prop.Value.GetString() ?? "0.0.0.0";
                    break;
                case "bindport":
                    config.BindPort = prop.Value.GetInt32();
                    break;
                case "webport":
                    config.WebPort = prop.Value.GetInt32();
                    break;
                case "webbind":
                    config.WebBind = prop.Value.GetString();
                    break;
                case "webui":
                    config.WebUi = prop.Value.GetBoolean();
                    break;
                case "certificate":
                    WarnTls();
                    break;
                case "recording":
                    config.Recording = ParseJsonRecording(prop.Value);
                    break;
                case "recordingdisabled":
                    // The UI's Disable recording parks the section here so its
                    // settings survive; it is deliberately not configuration.
                    break;
                case "resetadminpassword":
                    config.ResetAdminPassword = prop.Value.GetBoolean();
                    break;
                case "ui":
                    ParseJsonUi(prop.Value, config);
                    break;
                case "mqtt":
                    config.Mqtt = ParseJsonMqtt(prop.Value);
                    break;
                case "wakehints":
                    config.WakeHints = ParseJsonWakeHints(prop.Value);
                    break;
                case "ptzport":
                    config.PtzPort = prop.Value.GetInt32();
                    break;
                case "ptzbind":
                    config.PtzBind = prop.Value.GetString();
                    break;
                case "users":
                    foreach (var u in prop.Value.EnumerateArray())
                        config.Users.Add(ParseJsonUser(u));
                    break;
                case "cameras":
                    foreach (var c in prop.Value.EnumerateArray())
                    {
                        try { config.Cameras.Add(ParseJsonCamera(c)); }
                        catch (Exception ex) when (!strict && IsBadEntry(ex)) { DropCamera(JsonCameraLabel(c), ex.Message); }
                    }
                    break;
                default:
                    Log.Warn($"Config: ignoring unknown option '{prop.Name}'");
                    break;
            }
        }
        return config;
    }

    private static UserConfig ParseJsonUser(JsonElement el)
    {
        string? name = null, pass = null;
        foreach (var prop in el.EnumerateObject())
        {
            switch (Key(prop.Name))
            {
                case "name" or "username": name = prop.Value.GetString(); break;
                case "pass" or "password": pass = prop.Value.GetString(); break;
            }
        }
        return new UserConfig
        {
            Name = name ?? throw new FormatException("users[] entry missing \"name\""),
            Pass = pass ?? throw new FormatException($"user \"{name}\" missing \"pass\""),
        };
    }

    private static CameraConfig ParseJsonCamera(JsonElement el)
    {
        string? name = null, username = null, password = null, address = null, uid = null, httpAddress = null;
        string? onvifAddress = null;
        int? ptzPort = null;
        bool ptzShare = false;
        var ptzRelative = new Dictionary<string, double?>();
        string? rtspMain = null, rtspSub = null;
        string? audioTranscode = null;
        string? maxEncryption = null;
        bool legacyLogin = false;
        string stream = "both";
        byte channelId = 0;
        bool record = true;
        bool udpProbe = false;
        bool udp = false;
        bool wakeCapture = false;
        double keepAliveHours = 0;
        bool? alwaysOn = null;
        List<string>? permitted = null;

        foreach (var prop in el.EnumerateObject())
        {
            switch (Key(prop.Name))
            {
                case "name": name = prop.Value.GetString(); break;
                case "username": username = prop.Value.GetString(); break;
                case "password": password = prop.Value.GetString(); break;
                case "address": address = prop.Value.GetString(); break;
                case "httpaddress": httpAddress = prop.Value.GetString(); break;
                case "onvifaddress": onvifAddress = prop.Value.GetString(); break;
                // Judged in ValidatePtz, which turns off only the PTZ endpoint, never the camera.
                case "ptzport":
                    ptzPort = prop.Value.ValueKind == JsonValueKind.Null ? null
                        : prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var pp) ? pp
                        : CameraConfig.NotAPort;
                    break;
                case "ptzshare":
                    ptzShare = prop.Value.ValueKind == JsonValueKind.True;
                    if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
                        Log.Warn($"Camera \"{name ?? "?"}\": ptz_share must be true or false (got {prop.Value.GetRawText()}), so it is off");
                    break;
                // Judged in PtzRelativeConfig.From: a bad value turns off relative moves only.
                case "ptzfovh" or "ptzfovv" or "ptztelefovh" or "ptzpanrate" or "ptztiltrate" or "ptzlagms" or "ptzspeed":
                    ptzRelative[Key(prop.Name)] = prop.Value.ValueKind == JsonValueKind.Null ? null
                        : prop.Value.ValueKind == JsonValueKind.Number ? prop.Value.GetDouble() : double.NaN;
                    break;
                case "uid": uid = prop.Value.GetString(); break;
                case "stream": stream = prop.Value.GetString() ?? "both"; break;
                case "channelid":
                    // Name the camera and the legal range: the bare GetByte() throw
                    // surfaced as an anonymous "Failed to load config" that gave a
                    // hand-editing NVR user nothing to go on.
                    channelId = prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetByte(out var chan)
                        ? chan
                        : throw new FormatException(
                            $"camera \"{name ?? "?"}\": channel_id must be a whole number from 0 to 255");
                    break;
                case "record": record = prop.Value.GetBoolean(); break;
                case "alwayson": alwaysOn = prop.Value.GetBoolean(); break;
                case "udpprobe": udpProbe = prop.Value.GetBoolean(); break;
                case "udp": udp = prop.Value.GetBoolean(); break;
                case "wakecapture": wakeCapture = prop.Value.GetBoolean(); break;
                case "keepalivehours": keepAliveHours = Math.Clamp(prop.Value.GetDouble(), 0, 24); break;
                case "audiotranscode": audioTranscode = prop.Value.GetString(); break;
                case "maxencryption": maxEncryption = prop.Value.GetString(); break;
                case "legacylogin": legacyLogin = prop.Value.GetBoolean(); break;
                // Generic (non-Reolink) camera: pull these RTSP URLs directly.
                case "rtsp" or "rtspmain": rtspMain = prop.Value.GetString(); break;
                case "rtspsub": rtspSub = prop.Value.GetString(); break;
                case "permittedusers":
                    permitted = prop.Value.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
                    break;
                case "format":
                    Log.Warn($"Camera '{name}': the 'format' option was removed in favour of auto detection.");
                    break;
                default:
                    Log.Warn($"Config: ignoring unknown camera option '{prop.Name}'");
                    break;
            }
        }

        return BuildCamera(name, username, password, address, uid, stream, channelId, permitted, httpAddress,
            record, rtspMain, rtspSub, alwaysOn, udpProbe, udp, wakeCapture, onvifAddress,
            keepAliveHours, audioTranscode, maxEncryption, legacyLogin, ptzShare, ptzPort,
            PtzRelativeConfig.From(key => ptzRelative.GetValueOrDefault(Key(key))));
    }

    private static RecordingConfig ParseJsonRecording(JsonElement el)
    {
        string? path = null;
        var rec = new RecordingConfig();
        foreach (var prop in el.EnumerateObject())
        {
            switch (Key(prop.Name))
            {
                case "path": path = prop.Value.GetString(); break;
                case "clipspath": rec.ClipsPath = prop.Value.GetString() ?? ""; break;
                case "archivepath": rec.ArchivePath = prop.Value.GetString() ?? ""; break;
                case "retentiondays": rec.RetentionDays = prop.Value.GetInt32(); break;
                case "preseconds": rec.PreSeconds = prop.Value.GetInt32(); break;
                case "postseconds": rec.PostSeconds = prop.Value.GetInt32(); break;
                case "maxclipseconds": rec.MaxClipSeconds = prop.Value.GetInt32(); break;
                case "stream": rec.Stream = prop.Value.GetString() ?? "auto"; break;
                case "segmentminutes": rec.SegmentMinutes = prop.Value.GetInt32(); break;
                case "maxsegmentsizemb": rec.MaxSegmentSizeMb = prop.Value.GetInt32(); break;
                case "continuousretentiondays": rec.ContinuousRetentionDays = prop.Value.GetInt32(); break;
                case "encrypt": rec.Encrypt = prop.Value.GetBoolean(); break;
                case "deleteoldestwhenfull": rec.DeleteOldestWhenFull = prop.Value.GetBoolean(); break;
                default:
                    Log.Warn($"Config: ignoring unknown recording option '{prop.Name}'");
                    break;
            }
        }
        rec.Path = path ?? throw new FormatException("\"recording\" needs a \"path\" (the storage directory)");
        return rec;
    }

    private static MqttConfig ParseJsonMqtt(JsonElement el)
    {
        var mqtt = new MqttConfig();
        string? host = null;
        foreach (var prop in el.EnumerateObject())
        {
            switch (Key(prop.Name))
            {
                case "broker" or "host" or "server": host = prop.Value.GetString(); break;
                case "port": mqtt.Port = prop.Value.GetInt32(); break;
                case "username" or "user": mqtt.Username = prop.Value.GetString(); break;
                case "password" or "pass": mqtt.Password = prop.Value.GetString(); break;
                case "clientid": mqtt.ClientId = prop.Value.GetString() ?? mqtt.ClientId; break;
                case "basetopic" or "topic": mqtt.BaseTopic = prop.Value.GetString() ?? mqtt.BaseTopic; break;
                case "discovery": mqtt.Discovery = prop.Value.GetBoolean(); break;
                case "discoveryprefix": mqtt.DiscoveryPrefix = prop.Value.GetString() ?? mqtt.DiscoveryPrefix; break;
                case "keepalive": mqtt.KeepAliveSeconds = prop.Value.GetInt32(); break;
                case "maxpacketsize" or "maxpacketbytes": mqtt.MaxPacketBytes = prop.Value.GetInt32(); break;
                case "tls" or "ssl": mqtt.Tls = prop.Value.GetBoolean(); break;
                case "statsinterval" or "statsintervalseconds":
                    mqtt.StatsIntervalSeconds = prop.Value.GetInt32(); break;
                default:
                    Log.Warn($"Config: ignoring unknown mqtt option '{prop.Name}'");
                    break;
            }
        }
        mqtt.Broker = host ?? throw new FormatException("\"mqtt\" needs a \"broker\" (the MQTT server host)");
        return mqtt;
    }

    private static WakeHintConfig ParseJsonWakeHints(JsonElement el)
    {
        var wh = new WakeHintConfig();
        foreach (var prop in el.EnumerateObject())
        {
            switch (Key(prop.Name))
            {
                case "trusthours":
                    if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetDouble(out var hours))
                        throw new FormatException("wake_hints.trust_hours must be a number");
                    wh.TrustHours = hours;
                    break;
                case "syslogport" or "port": wh.SyslogPort = prop.Value.GetInt32(); break;
                case "pushports" or "pushport":
                    // A list or a single number, whichever the user reached for.
                    if (prop.Value.ValueKind == JsonValueKind.Array)
                        foreach (var p in prop.Value.EnumerateArray()) wh.PushPorts.Add(p.GetInt32());
                    else
                        wh.PushPorts.Add(prop.Value.GetInt32());
                    break;
                case "bind": wh.Bind = prop.Value.GetString(); break;
                default:
                    Log.Warn($"Config: ignoring unknown wake_hints option '{prop.Name}'");
                    break;
            }
        }
        return wh;
    }

    private static void ParseJsonUi(JsonElement el, NeolinkConfig config)
    {
        foreach (var prop in el.EnumerateObject())
        {
            switch (Key(prop.Name))
            {
                // Grouped aliases of the top-level web options
                case "enabled": config.WebUi = prop.Value.GetBoolean(); break;
                case "port": config.WebPort = prop.Value.GetInt32(); break;
                case "bind": config.WebBind = prop.Value.GetString(); break;
                // UI-only settings
                case "statedir": config.Ui.StateDir = prop.Value.GetString(); break;
                case "resetadminpassword": config.Ui.ResetAdminPassword = prop.Value.GetBoolean(); break;
                case "remotesetup": config.Ui.RemoteSetup = prop.Value.GetBoolean(); break;
                case "tricklespeed": config.Ui.TrickleSpeed = prop.Value.GetDouble(); break;
                case "talk": config.Ui.Talk = prop.Value.GetBoolean(); break;
                case "showbackgroundtasks": config.Ui.ShowBackgroundTasks = prop.Value.GetBoolean(); break;
                case "language": config.Ui.Language = prop.Value.GetString(); break;
                case "oidc": ParseJsonOidc(prop.Value, config.Ui.Oidc); break;
                default:
                    Log.Warn($"Config: ignoring unknown ui option '{prop.Name}'");
                    break;
            }
        }
    }

    private static void ParseJsonOidc(JsonElement el, OidcConfig oidc)
    {
        foreach (var prop in el.EnumerateObject())
        {
            switch (Key(prop.Name))
            {
                case "enabled": oidc.Enabled = prop.Value.GetBoolean(); break;
                case "authority": oidc.Authority = prop.Value.GetString(); break;
                case "clientid": oidc.ClientId = prop.Value.GetString(); break;
                case "displayname": oidc.DisplayName = prop.Value.GetString(); break;
                case "scopes":
                    if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        // A configured list is authoritative: it replaces the defaults, it does not grow them.
                        oidc.Scopes.Clear();
                        foreach (var s in prop.Value.EnumerateArray()) oidc.Scopes.Add(s.GetString() ?? "");
                    }
                    break;
                case "autoredirect": oidc.AutoRedirect = prop.Value.GetBoolean(); break;
                case "provisionusers": oidc.ProvisionUsers = prop.Value.GetBoolean(); break;
                case "adminclaim":
                    if (prop.Value.ValueKind == JsonValueKind.Object)
                        foreach (var c in prop.Value.EnumerateObject())
                            switch (Key(c.Name))
                            {
                                case "name":
                                    // ??=, not assign: a file written {"values":[…],"name":"…"}
                                    // must not have its values dropped by the key order.
                                    oidc.AdminClaim ??= new OidcAdminClaim();
                                    oidc.AdminClaim.Name = c.Value.GetString() ?? "";
                                    break;
                                case "values":
                                    oidc.AdminClaim ??= new OidcAdminClaim();
                                    if (c.Value.ValueKind == JsonValueKind.Array)
                                        foreach (var v in c.Value.EnumerateArray()) oidc.AdminClaim.Values.Add(v.GetString() ?? "");
                                    break;
                                default: Log.Warn($"Config: ignoring unknown ui.oidc.admin_claim option '{c.Name}'"); break;
                            }
                    break;
                default:
                    Log.Warn($"Config: ignoring unknown ui.oidc option '{prop.Name}'");
                    break;
            }
        }
    }

    /// <summary>Normalizes JSON keys: case-insensitive, tolerates snake_case and kebab-case.</summary>
    private static string Key(string name) =>
        name.Replace("_", "").Replace("-", "").ToLowerInvariant();

    // ------------------------------------------------------------------ TOML (legacy)

    private static NeolinkConfig LoadToml(string text, bool strict)
    {
        var root = MiniToml.Parse(text);
        var config = new NeolinkConfig
        {
            BindAddr = MiniToml.GetString(root, "bind") ?? "0.0.0.0",
            BindPort = (int)(MiniToml.GetInt(root, "bind_port") ?? 8654),
            WebPort = (int)(MiniToml.GetInt(root, "web_port") ?? 8655),
            WebBind = MiniToml.GetString(root, "web_bind"),
            PtzPort = (int)(MiniToml.GetInt(root, "ptz_port") ?? DefaultPtzPort),
            PtzBind = MiniToml.GetString(root, "ptz_bind"),
            WebUi = MiniToml.GetBool(root, "web_ui") ?? MiniToml.GetBool(root, "webui") ?? true,
            ResetAdminPassword = MiniToml.GetBool(root, "reset_admin_password") ?? false,
        };

        if (MiniToml.GetString(root, "certificate") != null)
            WarnTls();

        if (MiniToml.GetTable(root, "wake_hints") is { } wh)
        {
            config.WakeHints = new WakeHintConfig
            {
                SyslogPort = (int)(MiniToml.GetInt(wh, "syslog_port") ?? MiniToml.GetInt(wh, "port") ?? 5140),
                Bind = MiniToml.GetString(wh, "bind"),
                TrustHours = wh.ContainsKey("trust_hours")
                    ? MiniToml.GetDouble(wh, "trust_hours")
                        ?? throw new FormatException("wake_hints.trust_hours must be a number")
                    : WakeHintConfig.DefaultTrustHours,
            };
            foreach (var p in MiniToml.GetStringList(wh, "push_ports") ?? new List<string>())
                if (int.TryParse(p, out var port)) config.WakeHints.PushPorts.Add(port);
            if (MiniToml.GetInt(wh, "push_port") is { } single)
                config.WakeHints.PushPorts.Add((int)single);
        }

        if (MiniToml.GetTable(root, "mqtt") is { } mqtt)
        {
            config.Mqtt = new MqttConfig
            {
                Broker = MiniToml.GetString(mqtt, "broker") ?? MiniToml.GetString(mqtt, "host")
                    ?? throw new FormatException("[mqtt] needs a 'broker' (the MQTT server host)"),
                Port = (int)(MiniToml.GetInt(mqtt, "port") ?? 1883),
                Username = MiniToml.GetString(mqtt, "username"),
                Password = MiniToml.GetString(mqtt, "password"),
                ClientId = MiniToml.GetString(mqtt, "client_id") ?? "neolink",
                BaseTopic = MiniToml.GetString(mqtt, "base_topic") ?? "neolink",
                Discovery = MiniToml.GetBool(mqtt, "discovery") ?? true,
                DiscoveryPrefix = MiniToml.GetString(mqtt, "discovery_prefix") ?? "homeassistant",
                KeepAliveSeconds = (int)(MiniToml.GetInt(mqtt, "keepalive") ?? 30),
                MaxPacketBytes = (int)(MiniToml.GetInt(mqtt, "max_packet_size") ?? 2_000_000),
                Tls = MiniToml.GetBool(mqtt, "tls") ?? false,
                StatsIntervalSeconds = (int)(MiniToml.GetInt(mqtt, "stats_interval") ?? 60),
            };
        }

        if (MiniToml.GetTable(root, "ui") is { } ui)
        {
            if (MiniToml.GetBool(ui, "enabled") is { } en) config.WebUi = en;
            if (MiniToml.GetInt(ui, "port") is { } p) config.WebPort = (int)p;
            config.WebBind = MiniToml.GetString(ui, "bind") ?? config.WebBind;
            config.Ui.StateDir = MiniToml.GetString(ui, "state_dir");
            config.Ui.ResetAdminPassword = MiniToml.GetBool(ui, "reset_admin_password") ?? false;
            config.Ui.RemoteSetup = MiniToml.GetBool(ui, "remote_setup") ?? false;
            if (MiniToml.GetInt(ui, "trickle_speed") is { } ts) config.Ui.TrickleSpeed = ts;
            config.Ui.Talk = MiniToml.GetBool(ui, "talk") ?? false;
            config.Ui.ShowBackgroundTasks = MiniToml.GetBool(ui, "show_background_tasks") ?? true;
            config.Ui.Language = MiniToml.GetString(ui, "language");
            // MiniToml reads flat tables only, so the OIDC settings are oidc_* keys here
            // (the JSON spelling is a nested "oidc" object).
            if (MiniToml.GetBool(ui, "oidc_enabled") is { } oe) config.Ui.Oidc.Enabled = oe;
            config.Ui.Oidc.Authority = MiniToml.GetString(ui, "oidc_authority");
            config.Ui.Oidc.ClientId = MiniToml.GetString(ui, "oidc_client_id");
            config.Ui.Oidc.DisplayName = MiniToml.GetString(ui, "oidc_display_name");
            if (MiniToml.GetStringList(ui, "oidc_scopes") is { Count: > 0 } os)
                config.Ui.Oidc.Scopes = os;
            if (MiniToml.GetBool(ui, "oidc_auto_redirect") is { } oar) config.Ui.Oidc.AutoRedirect = oar;
            if (MiniToml.GetBool(ui, "oidc_provision_users") is { } opu) config.Ui.Oidc.ProvisionUsers = opu;
            var oaName = MiniToml.GetString(ui, "oidc_admin_claim_name");
            if (oaName != null)
            {
                config.Ui.Oidc.AdminClaim = new OidcAdminClaim { Name = oaName };
                if (MiniToml.GetStringList(ui, "oidc_admin_claim_values") is { } oav)
                    config.Ui.Oidc.AdminClaim.Values = oav;
            }
        }

        if (MiniToml.GetTable(root, "recording") is { } rec)
        {
            config.Recording = new RecordingConfig
            {
                Path = MiniToml.GetString(rec, "path")
                    ?? throw new FormatException("[recording] needs a 'path' (the storage directory)"),
                ClipsPath = MiniToml.GetString(rec, "clips_path") ?? "",
                ArchivePath = MiniToml.GetString(rec, "archive_path") ?? "",
                RetentionDays = (int)(MiniToml.GetInt(rec, "retention_days") ?? 7),
                PreSeconds = (int)(MiniToml.GetInt(rec, "pre_seconds") ?? 5),
                PostSeconds = (int)(MiniToml.GetInt(rec, "post_seconds") ?? 8),
                MaxClipSeconds = (int)(MiniToml.GetInt(rec, "max_clip_seconds") ?? 120),
                Stream = MiniToml.GetString(rec, "stream") ?? "auto",
                SegmentMinutes = (int)(MiniToml.GetInt(rec, "segment_minutes") ?? 10),
                MaxSegmentSizeMb = (int)(MiniToml.GetInt(rec, "max_segment_size_mb") ?? 256),
                ContinuousRetentionDays = (int?)MiniToml.GetInt(rec, "continuous_retention_days"),
                Encrypt = MiniToml.GetBool(rec, "encrypt") ?? false,
                DeleteOldestWhenFull = MiniToml.GetBool(rec, "delete_oldest_when_full") ?? false,
            };
        }

        foreach (var u in MiniToml.GetTables(root, "users"))
        {
            var name = MiniToml.GetString(u, "name") ?? MiniToml.GetString(u, "username")
                ?? throw new FormatException("[[users]] entry missing 'name'");
            var pass = MiniToml.GetString(u, "pass") ?? MiniToml.GetString(u, "password")
                ?? throw new FormatException($"[[users]] entry '{name}' missing 'pass'");
            config.Users.Add(new UserConfig { Name = name, Pass = pass });
        }

        foreach (var c in MiniToml.GetTables(root, "cameras"))
        {
            if (MiniToml.GetString(c, "format") != null)
                Log.Warn("The 'format' option was removed in favour of auto detection.");
            try
            {
                config.Cameras.Add(BuildCamera(
                    MiniToml.GetString(c, "name"),
                    MiniToml.GetString(c, "username"),
                    MiniToml.GetString(c, "password"),
                    MiniToml.GetString(c, "address"),
                    MiniToml.GetString(c, "uid"),
                    MiniToml.GetString(c, "stream") ?? "both",
                    (byte)(MiniToml.GetInt(c, "channel_id") ?? 0),
                    MiniToml.GetStringList(c, "permitted_users"),
                    MiniToml.GetString(c, "http_address"),
                    MiniToml.GetBool(c, "record") ?? true,
                    MiniToml.GetString(c, "rtsp_main") ?? MiniToml.GetString(c, "rtsp"),
                    MiniToml.GetString(c, "rtsp_sub"),
                    MiniToml.GetBool(c, "always_on"),
                    MiniToml.GetBool(c, "udp_probe") ?? false,
                    MiniToml.GetBool(c, "udp") ?? false,
                    MiniToml.GetBool(c, "wake_capture") ?? false,
                    MiniToml.GetString(c, "onvif_address"),
                    Math.Clamp(MiniToml.GetDouble(c, "keep_alive_hours") ?? 0, 0, 24),
                    MiniToml.GetString(c, "audio_transcode"),
                    MiniToml.GetString(c, "max_encryption"),
                    MiniToml.GetBool(c, "legacy_login") ?? false,
                    MiniToml.GetBool(c, "ptz_share") ?? false,
                    MiniToml.GetInt(c, "ptz_port") is { } ptzPort
                        ? ptzPort is >= 0 and <= 65535 ? (int)ptzPort : CameraConfig.NotAPort : null,
                    PtzRelativeConfig.From(key => c.ContainsKey(key) ? MiniToml.GetDouble(c, key) ?? double.NaN : null)));
            }
            catch (Exception ex) when (!strict && IsBadEntry(ex))
            {
                var name = MiniToml.GetString(c, "name");
                DropCamera(string.IsNullOrWhiteSpace(name) ? "(unnamed)" : $"\"{name}\"", ex.Message);
            }
        }
        return config;
    }

    // ------------------------------------------------------------------ shared

    /// <summary>
    /// A camera entry the loader cannot use is dropped, never fatal. The Home
    /// Assistant add-on merges its options INTO config.json and only ever adds
    /// (see neolink-addon/run.sh), so it can write an entry its own Options page
    /// is then unable to un-write: one of those used to take every other camera
    /// down with it, recoverable only by hand-editing config.json.
    /// </summary>
    private static void DropCamera(string label, string why) =>
        Log.Error($"Config: skipping camera {label}, {why}. Every other camera still starts. " +
                  "A skipped camera is not listed in the web UI, so fix or remove this entry in the " +
                  "config file itself (under the Home Assistant add-on, check its Options too).");

    private static bool IsBadEntry(Exception ex) =>
        ex is FormatException or InvalidOperationException or JsonException or OverflowException;

    /// <summary>Best-effort name for an entry that failed before it became a camera.</summary>
    private static string JsonCameraLabel(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Object)
            foreach (var p in el.EnumerateObject())
                if (Key(p.Name) == "name" && p.Value.ValueKind == JsonValueKind.String)
                    return $"\"{p.Value.GetString()}\"";
        return "(unnamed)";
    }

    private static void WarnTls() =>
        Log.Warn("TLS (certificate) is not supported by Neolink.NET yet; serving plain RTSP. " +
                 "Consider a TLS-terminating proxy if you need rtsps://");

    private static CameraConfig BuildCamera(string? name, string? username, string? password,
        string? address, string? uid, string stream, byte channelId, List<string>? permitted,
        string? httpAddress = null, bool record = true, string? rtspMain = null, string? rtspSub = null,
        bool? alwaysOn = null, bool udpProbe = false, bool udp = false, bool wakeCapture = false,
        string? onvifAddress = null, double keepAliveHours = 0,
        string? audioTranscode = null, string? maxEncryption = null, bool legacyLogin = false,
        bool ptzShare = false, int? ptzPort = null, (PtzRelativeConfig? Config, string? Why) ptzRelative = default)
    {
        if (name == null) throw new FormatException("camera entry missing \"name\"");
        audioTranscode = NormalizeAudioTranscode(name, audioTranscode);
        // Rejected by name rather than defaulted: a typo here would leave the camera
        // on the framing the user is trying to move it off, with nothing to show why.
        if (Bc.BcConstants.ParseMaxEncryption(maxEncryption) == null)
            throw new FormatException(
                $"Camera \"{name}\": invalid max_encryption \"{maxEncryption}\" " +
                $"(expected one of: {string.Join(", ", Bc.BcConstants.MaxEncryptionNames)})");
        maxEncryption = string.IsNullOrWhiteSpace(maxEncryption) ? null : maxEncryption.Trim().ToLowerInvariant();

        // Generic (non-Reolink) camera: RTSP URLs stand in for address/credentials
        // (put the login inside the URL: rtsp://user:pass@host/path).
        if (rtspMain != null || rtspSub != null)
        {
            foreach (var url in new[] { rtspMain, rtspSub })
            {
                if (url != null && !url.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase))
                    throw new FormatException($"Camera \"{name}\": RTSP URLs must start with rtsp:// (got \"{url}\")");
            }
            if (address != null || username != null)
                throw new FormatException(
                    $"Camera \"{name}\": use EITHER address/username (Reolink) OR rtsp_main/rtsp_sub (generic), not both");
            return new CameraConfig
            {
                Name = name,
                Username = "",
                RtspMain = rtspMain,
                RtspSub = rtspSub,
                Stream = stream,
                PermittedUsers = permitted,
                Record = record,
                AudioTranscode = audioTranscode,
                // A non-Reolink camera's settings all come over ONVIF, which is
                // found on the stream URL's own host unless this says otherwise.
                OnvifAddress = string.IsNullOrWhiteSpace(onvifAddress) ? null : onvifAddress.Trim(),
                PtzShare = ptzShare, // refused in ValidatePtz, which says why
                PtzPort = ptzPort,
            };
        }

        if (username == null) throw new FormatException($"Camera \"{name}\" missing \"username\"");
        // UID-only (no address) works over UDP: discovery broadcasts on the local
        // subnets and the camera whose UID matches answers with its own address.
        // TCP has no such lookup, so an address-less entry REQUIRES "udp": true.
        if (uid != null && address == null && !udp)
            throw new FormatException(
                $"Camera \"{name}\": a \"uid\" without an \"address\" needs \"udp\": true, " +
                "broadcast discovery finds the camera by UID, but only over UDP " +
                "(or give the camera a direct \"address\" for TCP)");
        if (address == null && uid == null)
            throw new FormatException($"Camera \"{name}\" needs an \"address\" (host or host:port) or a \"uid\" with \"udp\": true");
        if (udp && string.IsNullOrWhiteSpace(uid))
            throw new FormatException($"Camera \"{name}\": \"udp\": true needs a \"uid\" (from the Reolink app or the sticker)");

        var (host, port) = address == null ? ("", 9000) : SplitHostPort(address);
        return new CameraConfig
        {
            Name = name,
            Username = username,
            Password = password,
            Host = host,
            Port = port,
            Stream = stream,
            ChannelId = channelId,
            PermittedUsers = permitted,
            HttpAddress = string.IsNullOrWhiteSpace(httpAddress) ? null : httpAddress.Trim(),
            OnvifAddress = string.IsNullOrWhiteSpace(onvifAddress) ? null : onvifAddress.Trim(),
            PtzShare = ptzShare,
            PtzPort = ptzPort,
            PtzRelative = ptzRelative.Config,
            PtzRelativeOff = ptzRelative.Why,
            Record = record,
            AlwaysOn = alwaysOn,
            Uid = string.IsNullOrWhiteSpace(uid) ? null : uid.Trim(),
            UdpProbe = udpProbe,
            Udp = udp,
            WakeCapture = wakeCapture,
            KeepAliveHours = keepAliveHours,
            AudioTranscode = audioTranscode,
            MaxEncryption = maxEncryption,
            LegacyLogin = legacyLogin,
        };
    }

    /// <summary>null/off = passthrough; "opus" is the only transcode target so
    /// far. A typo must not silently serve the original codec with no clue why.</summary>
    private static string? NormalizeAudioTranscode(string name, string? value)
    {
        var v = value?.Trim().ToLowerInvariant();
        if (v is null or "" or "off" or "none") return null;
        if (v == "opus") return v;
        Log.Warn($"Camera \"{name}\": unknown audio_transcode \"{value}\", supported: " +
                 "\"opus\" or \"off\". Serving the camera's original audio.");
        return null;
    }

    private void Validate(bool strict)
    {
        void Drop(CameraConfig cam, string why)
        {
            if (strict) throw new FormatException($"Camera \"{cam.Name}\": {why}");
            Cameras.Remove(cam);
            DropCamera($"\"{cam.Name}\"", why);
        }

        if (BindPort is < 0 or > 65535)
            throw new FormatException($"Invalid bind_port {BindPort}");
        if (WebPort is < 0 or > 65535)
            throw new FormatException($"Invalid web_port {WebPort}");

        foreach (var u in Users)
        {
            if (string.IsNullOrWhiteSpace(u.Name) || ReservedNames.Contains(u.Name))
                throw new FormatException($"Invalid or reserved username \"{u.Name}\"");
        }

        foreach (var cam in Cameras.ToList())
        {
            if (!ValidStreams.Contains(cam.Stream))
                Drop(cam, $"invalid stream \"{cam.Stream}\" (expected one of: {string.Join(", ", ValidStreams)})");
        }

        // A second entry under the same name is unreachable anyway, the app matches
        // cameras by name, case-insensitively, so the first one wins.
        foreach (var g in Cameras.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
        {
            foreach (var dupe in g.Skip(1).ToList())
                Drop(dupe, "a camera of that name is already configured");
        }

        // An unknown permitted_users entry drops the CAMERA, never just the entry:
        // a camera with no permitted_users is open to everyone, so pruning the list
        // would quietly widen access instead of removing it.
        foreach (var cam in Cameras.ToList())
        {
            var unknown = (cam.PermittedUsers ?? new List<string>())
                .Where(p => p is not ("anyone" or "anonymous") && Users.All(u => u.Name != p))
                .Distinct().ToList();
            if (unknown.Count > 0)
                Drop(cam, $"permitted_users references undefined user(s): {string.Join(", ", unknown)}");
        }

        // Zero cameras is allowed, not fatal: a fresh install boots to the web UI
        // (empty wall) so the user can set up and add cameras to the config,
        // rather than the process crash-looping on a first-run config.
        if (Cameras.Count == 0)
            Log.Warn("No cameras configured yet: the web UI will run but show no cameras. " +
                     "Add your first under Server settings (the gear icon) in the web UI " +
                     "and restart when it prompts you, or edit the config file directly.");

        // A camera name also becomes a Home Assistant object id and a recordings
        // folder name, by DIFFERENT reductions (HA lowercases and collapses
        // non-alphanumerics to '_'; the folder only replaces characters the
        // filesystem refuses), so each collision is checked on its own. Warnings,
        // not errors, because an install already running that way must keep starting.
        foreach (var g in Cameras
                     .GroupBy(c => new string(c.Name
                         .Select(ch => char.IsAsciiLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '_')
                         .ToArray()))
                     .Where(g => g.Count() > 1))
            Log.Warn($"Camera names {string.Join(" and ", g.Select(c => $"\"{c.Name}\""))} both reduce to " +
                     $"\"{g.Key}\": they will share one Home Assistant device. " +
                     "Rename one so they differ in letters or digits.");
        foreach (var g in Cameras
                     .GroupBy(c => Neolink.Recording.EventStore.SafeName(c.Name),
                         OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                     .Where(g => g.Count() > 1))
            Log.Warn($"Camera names {string.Join(" and ", g.Select(c => $"\"{c.Name}\""))} map to the same " +
                     $"recordings folder \"{g.Key}\": their footage will interleave. Rename one.");

        if (Recording != null)
        {
            // Not fatal: the server must come up so the admin can fix it in Settings → Storage.
            // The value then resolves like any relative path, so footage stays where it is.
            if (!OperatingSystem.IsWindows())
                foreach (var (key, p) in new[] { ("path", Recording.Path), ("clips_path", Recording.ClipsPath), ("archive_path", Recording.ArchivePath) })
                    if (IsWindowsOnlyPath(p) && _windowsPathWarned.TryAdd(p, 0))
                        Log.Warn($"recording.{key} '{p}' is a Windows path, which this system treats as a folder name: " +
                                 "set one like /recordings in Settings → Storage");
            if (Recording.RetentionDays < 0)
                throw new FormatException("recording.retention_days must be >= 0 (0 = keep forever)");
            if (Recording.PreSeconds is < 0 or > 30)
                throw new FormatException("recording.pre_seconds must be 0..30");
            if (Recording.PostSeconds is < 1 or > 120)
                throw new FormatException("recording.post_seconds must be 1..120");
            if (Recording.MaxClipSeconds is < 10 or > 3600)
                throw new FormatException("recording.max_clip_seconds must be 10..3600");
            if (Recording.Stream is not ("auto" or "mainStream" or "subStream" or "externStream"))
                throw new FormatException("recording.stream must be auto, mainStream, subStream or externStream");
            if (Recording.SegmentMinutes is < 1 or > 120)
                throw new FormatException("recording.segment_minutes must be 1..120");
            if (Recording.MaxSegmentSizeMb is < 8 or > 8192)
                throw new FormatException("recording.max_segment_size_mb must be 8..8192");
            if (Recording.ContinuousRetentionDays is < 0)
                throw new FormatException("recording.continuous_retention_days must be >= 0 (0 = keep forever)");
        }

        if (Ui.TrickleSpeed is < 0.25 or > 16)
            throw new FormatException("ui.trickle_speed must be 0.25..16");
        if (Ui.StateDir is { Length: 0 })
            throw new FormatException("ui.state_dir must not be empty when set");
        if (Ui.Language is { Length: > 0 } lang && !Neolink.WebClient.Localization.Lang.IsSupported(lang))
            throw new FormatException(
                $"ui.language '{lang}' is not one of: " +
                string.Join(", ", Neolink.WebClient.Localization.Lang.All.Select(l => l.Code)));

        // OIDC sign-in (off by default). The client secret itself is checked at startup
        // against the environment; here we catch everything a config file can get wrong.
        if (Ui.Oidc.Enabled)
        {
            if (string.IsNullOrWhiteSpace(Ui.Oidc.Authority))
                throw new FormatException("ui.oidc.authority is required when ui.oidc.enabled is true");
            if (!Uri.TryCreate(Ui.Oidc.Authority.TrimEnd('/'), UriKind.Absolute, out var oidcUri)
                || (oidcUri.Scheme != "http" && oidcUri.Scheme != "https"))
                throw new FormatException($"ui.oidc.authority '{Ui.Oidc.Authority}' is not a valid http(s) address");
            if (oidcUri.Scheme == Uri.UriSchemeHttp && !Neolink.Web.OidcOptions.IsLoopbackHost(oidcUri.Host))
                throw new FormatException("ui.oidc.authority must use https (http is only allowed for loopback hosts " +
                                          "such as http://127.0.0.1:8080, for a local test provider)");
            if (string.IsNullOrWhiteSpace(Ui.Oidc.ClientId))
                throw new FormatException("ui.oidc.client_id is required when ui.oidc.enabled is true");
            if (!Ui.Oidc.Scopes.Any(s => string.Equals(s, "openid", StringComparison.OrdinalIgnoreCase)))
                throw new FormatException("ui.oidc.scopes must include \"openid\"");
            if (Ui.Oidc.AdminClaim is { Name.Length: > 0 } claim &&
                (claim.Values.Count == 0 || claim.Values.Any(string.IsNullOrWhiteSpace)))
                throw new FormatException("ui.oidc.admin_claim.values must be one or more non-blank values " +
                                           "when ui.oidc.admin_claim.name is set");
        }

        if (Mqtt != null)
        {
            if (string.IsNullOrWhiteSpace(Mqtt.Broker))
                throw new FormatException("mqtt.broker must not be empty");
            if (Mqtt.Port is < 1 or > 65535)
                throw new FormatException($"Invalid mqtt.port {Mqtt.Port}");
            if (Mqtt.KeepAliveSeconds is < 5 or > 3600)
                throw new FormatException("mqtt.keepalive must be 5..3600");
            if (Mqtt.MaxPacketBytes is < 1024 or > 268_435_455)
                throw new FormatException("mqtt.max_packet_size must be 1024..268435455 (the MQTT protocol maximum)");
            if (string.IsNullOrWhiteSpace(Mqtt.BaseTopic))
                throw new FormatException("mqtt.base_topic must not be empty");
            if (Mqtt.StatsIntervalSeconds is not 0 and (< 5 or > 86400))
                throw new FormatException("mqtt.stats_interval must be 0 (off) or 5..86400 seconds");
        }

        if (WakeHints != null)
        {
            // Reject non-finite, non-positive and overflowing durations at load time.
            if (!double.IsFinite(WakeHints.TrustHours) || WakeHints.TrustHours <= 0
                || WakeHints.TrustHours >= TimeSpan.MaxValue.TotalHours
                || TimeSpan.FromHours(WakeHints.TrustHours) == TimeSpan.Zero)
                throw new FormatException("wake_hints.trust_hours must be positive, finite and representable as a TimeSpan");
            if (WakeHints.SyslogPort is < 0 or > 65535)
                throw new FormatException("wake_hints.syslog_port must be 0 (off) .. 65535");
            foreach (var p in WakeHints.PushPorts)
                if (p is < 1 or > 65535)
                    throw new FormatException($"wake_hints.push_ports: {p} is not a valid port (1-65535)");
            if (WakeHints.PushPorts.Count > 16)
                throw new FormatException("wake_hints.push_ports: at most 16 ports");
            // The listeners do IPAddress.Parse on this: fail at load, not at runtime.
            if (WakeHints.Bind is { } whb && !System.Net.IPAddress.TryParse(whb, out _))
                throw new FormatException($"wake_hints.bind must be an IP address, not \"{whb}\"");
        }

        if (PtzPort is < 0 or > 65535)
            throw new FormatException($"Invalid ptz_port {PtzPort} (1-65535, or 0 for no shared PTZ port)");
        if (PtzBind is { } pb && !System.Net.IPAddress.TryParse(pb, out _))
            throw new FormatException($"ptz_bind must be an IP address, not \"{pb}\"");
        ValidatePtz(strict);
    }

    /// <summary>Turns off a camera's PTZ endpoint that cannot work, recording why in PtzOff; the camera
    /// itself still starts. A save is refused instead.</summary>
    private void ValidatePtz(bool strict)
    {
        var taken = new Dictionary<int, string> { [BindPort] = "the RTSP port (bind_port)" };
        if (WebPort > 0) taken.TryAdd(WebPort, "the web port (web_port)");
        foreach (var p in WakeHints?.PushPorts ?? new List<int>())
            taken.TryAdd(p, "a wake_hints push port");
        // The shared port only has to be free for the cameras that use it.
        string? sharedWhy = PtzPort == 0 ? "the shared PTZ port is off (ptz_port is 0)"
            : taken.TryGetValue(PtzPort, out var sharedOwner)
                ? $"the shared PTZ port {PtzPort} is already {sharedOwner}: set ptz_port to a free one"
            : null;
        if (PtzPort > 0) taken.TryAdd(PtzPort, "the shared PTZ port (ptz_port)");
        // Moving a camera must not be open to the network: with no login, only loopback will do.
        bool loopback = System.Net.IPAddress.TryParse(PtzBind ?? BindAddr, out var bindIp)
                        && System.Net.IPAddress.IsLoopback(bindIp);
        foreach (var cam in Cameras)
        {
            var mode = cam.PtzMode;
            if (cam.PtzRelativeOff is { } bad)
            {
                if (strict) throw new FormatException($"Camera \"{cam.Name}\": relative PTZ moves, {bad}");
                Log.Error($"Camera \"{cam.Name}\": relative PTZ moves are off, {bad}.");
            }
            else if (cam.PtzRelative != null && mode == "off")
                Log.Warn($"Camera \"{cam.Name}\": ptz_fov_h and ptz_pan_rate do nothing until ptz_share or ptz_port turns on PTZ for Frigate");
            if (mode == "off") continue;
            string? why = cam.IsGenericRtsp
                ? "a non-Reolink camera has ONVIF of its own: point Frigate at the camera itself"
                : PermittedUsersFor(cam) == null && !loopback
                    ? "with no RTSP users applying to this camera there is no login, and anyone who can reach the " +
                      "port could move it: add users (Frigate signs in as one), or set ptz_bind to 127.0.0.1 " +
                      "when Frigate runs on this host"
                : mode == "shared" ? sharedWhy
                : cam.PtzPort is not (>= 1 and <= 65535) ? "its own port must be a port number (1-65535)"
                : taken.TryGetValue(cam.PtzPort.Value, out var owner) ? $"port {cam.PtzPort} is already {owner}"
                : null;
            if (why == null)
            {
                if (mode == "own") taken[cam.PtzPort!.Value] = $"camera \"{cam.Name}\"'s own PTZ port";
                continue;
            }
            if (strict) throw new FormatException($"Camera \"{cam.Name}\": PTZ for Frigate, {why}");
            Log.Error($"Camera \"{cam.Name}\": PTZ for Frigate is off, {why}. The camera itself still starts.");
            cam.PtzOff = why;
        }
    }

    private static (string host, int port) SplitHostPort(string address)
    {
        int colon = address.LastIndexOf(':');
        if (colon > 0 && int.TryParse(address[(colon + 1)..], out var port))
            return (address[..colon], port);
        return (address, 9000);
    }

    /// <summary>Resolves the set of users allowed on a camera mount (null = anonymous access).</summary>
    public HashSet<string>? PermittedUsersFor(CameraConfig cam)
    {
        if (Users.Count == 0)
            return null; // no users configured: open access

        if (cam.PermittedUsers == null || cam.PermittedUsers.Contains("anyone"))
            return Users.Select(u => u.Name).ToHashSet();

        if (cam.PermittedUsers.Contains("anonymous"))
            return null;

        return cam.PermittedUsers.ToHashSet();
    }
}

public sealed class UserConfig
{
    public required string Name { get; init; }
    public required string Pass { get; init; }
}

/// <summary>
/// Web-UI settings ("ui" in the config). Note: UI accounts (sign-in) are NOT
/// configured here, they live in users.json under <see cref="StateDir"/> and
/// are managed from the UI itself; the top-level "users" list is RTSP-only.
/// </summary>
public sealed class UiConfig
{
    /// <summary>
    /// Where the UI's server-side state persists (users.json, settings.json).
    /// Defaults to the config file's directory: point it at a persistent volume
    /// if the config is mounted read-only or replaced on deployments.
    /// </summary>
    public string? StateDir { get; set; }
    /// <summary>Recovery: while true, the login screen allows setting a new admin password.</summary>
    public bool ResetAdminPassword { get; set; }
    /// <summary>Let a public address run the first-run admin setup (LAN-only otherwise).</summary>
    public bool RemoteSetup { get; set; }
    /// <summary>Playback rate of the review-strip's ambient clip previews.</summary>
    public double TrickleSpeed { get; set; } = 4;
    /// <summary>Beta: two-way talk (browser microphone → camera speaker). Off by default.</summary>
    public bool Talk { get; set; }
    /// <summary>Show the admin background-process strip (archiving progress, ...) in
    /// the sidebar. On by default; turn off to hide it for everyone.</summary>
    public bool ShowBackgroundTasks { get; set; } = true;
    /// <summary>
    /// Seeds the default UI language ("en", "fr") on a server that has never had
    /// one set, so a provisioned deployment (docker compose, the HA add-on) comes
    /// up in the right language. It is only a SEED: once anyone picks a language
    /// in the UI that choice lives in users.json and wins, because a language must
    /// be changeable without editing a file and restarting.
    /// </summary>
    public string? Language { get; set; }
    /// <summary>
    /// Optional OIDC sign-in (an ADDITIONAL way into the web-UI accounts; local
    /// password login and RTSP auth are untouched). Disabled by default; the
    /// client secret comes from the NEOLINK_OIDC_CLIENT_SECRET environment
    /// variable, never from this file.
    /// </summary>
    public OidcConfig Oidc { get; set; } = new();
}

/// <summary>Optional sign-in through an external identity provider (OIDC).
/// The browser does the standard authorization-code round-trip against the
/// provider; Neolink then maps the provider's stable (issuer, subject) pair to
/// one of its own accounts and issues a regular web-UI session token.</summary>
public sealed class OidcConfig
{
    public bool Enabled { get; set; }
    /// <summary>The provider's base address (e.g. https://auth.example.com/); the OIDC discovery document is fetched from it.</summary>
    public string? Authority { get; set; }
    /// <summary>The client id registered with the provider for this app.</summary>
    public string? ClientId { get; set; }
    /// <summary>Shown on the "Sign in with …" button (e.g. "Authelia"); empty = a generic label.</summary>
    public string? DisplayName { get; set; }
    /// <summary>Requested scopes; must include "openid". Default: openid, profile, email.</summary>
    public List<string> Scopes { get; set; } = new() { "openid", "profile", "email" };
    /// <summary>Send an unauthenticated UI page straight to the provider instead of showing the login screen.</summary>
    public bool AutoRedirect { get; set; }
    /// <summary>Create a local (non-admin) account for an identity that has none yet. Off by default:
    /// then only identities linked by an admin can sign in, and unknown ones get a clear error.</summary>
    public bool ProvisionUsers { get; set; }
    /// <summary>Optional claim whose value may mark a provisioned account as admin (explicit opt-in;
    /// without it the first OIDC user is never an administrator).</summary>
    public OidcAdminClaim? AdminClaim { get; set; }
}

/// <summary>An OIDC claim that grants admin when one of its values matches
/// (e.g. name "groups", values ["admins"]).</summary>
public sealed class OidcAdminClaim
{
    public string Name { get; set; } = "";
    public List<string> Values { get; set; } = new();
}

/// <summary>MQTT / Home Assistant integration settings ("mqtt" in the config).</summary>
public sealed class MqttConfig
{
    /// <summary>MQTT broker host (e.g. the Home Assistant / Mosquitto address).</summary>
    public string Broker { get; set; } = "";
    public int Port { get; set; } = 1883;
    public string? Username { get; set; }
    public string? Password { get; set; }
    /// <summary>Client id presented to the broker (must be unique per connection).</summary>
    public string ClientId { get; set; } = "neolink";
    /// <summary>Root of all state/command topics.</summary>
    public string BaseTopic { get; set; } = "neolink";
    /// <summary>Publish Home Assistant MQTT-discovery config so entities appear automatically.</summary>
    public bool Discovery { get; set; } = true;
    /// <summary>Home Assistant's discovery prefix (matches its MQTT integration setting).</summary>
    public string DiscoveryPrefix { get; set; } = "homeassistant";
    public int KeepAliveSeconds { get; set; } = 30;
    /// <summary>Largest MQTT packet the broker accepts (bytes). Mosquitto 2.1+
    /// defaults to 2 MB and disconnects clients that exceed it; publishes over
    /// this size are dropped with a warning instead of sent. Raise it here AND
    /// on the broker to publish bigger payloads (e.g. 4K camera snapshots).</summary>
    public int MaxPacketBytes { get; set; } = 2_000_000;
    /// <summary>Connect with TLS (broker port is usually 8883). Certificates are not validated.</summary>
    public bool Tls { get; set; }
    /// <summary>How often the server publishes its own health (CPU, memory, disk,
    /// viewers, …) as sensors on a "Neolink.NET Server" device in Home Assistant.
    /// 60 s covers dashboards comfortably; lower it for near-live gauges.
    /// 0 disables the server device entirely.</summary>
    public int StatsIntervalSeconds { get; set; } = 60;
}

/// <summary>Router wake-hint settings ("wake_hints" in the config): instant wake
/// signals for battery cameras from the camera's own "call the Reolink push
/// service" moment. Two independent sources, either or both: a UDP syslog
/// listener for OPNsense/pfSense firewall logs, and a decoy push service the
/// camera is steered to with a router DNS override. See docs/battery-cameras.md
/// for both recipes.</summary>
public sealed class WakeHintConfig
{
    public const double DefaultTrustHours = 2;
    /// <summary>Hours to trust each camera's last wake hint before scan-only
    /// connects resume. Positive fractional hours are supported.</summary>
    public double TrustHours { get; set; } = DefaultTrustHours;
    /// <summary>UDP port to receive the router's remote syslog (filterlog) on.
    /// 5140 by convention: 514 needs elevated privileges on most systems.
    /// 0 turns the syslog listener off (push_ports may still run).</summary>
    public int SyslogPort { get; set; } = 5140;
    /// <summary>TCP ports for the decoy push service (DNS-override mode): a DNS
    /// override on the router points pushx.reolink.com at this host, and the
    /// camera's own event push lands here. Empty = disabled. 443 is what the
    /// captured firmware uses; some firmwares reportedly call out on 53.</summary>
    public List<int> PushPorts { get; } = new();
    /// <summary>Bind address for the listeners; defaults to the server bind address.</summary>
    public string? Bind { get; set; }
}

/// <summary>Event recording settings ("recording" in the config).</summary>
public sealed class RecordingConfig
{
    /// <summary>
    /// Kill switch for continuous (24/7) recording, kept for emergencies.
    /// When false: no ContinuousRecorder runs, the /api/recordings endpoints are
    /// absent, the per-camera switch is hidden, and the timeline page explains
    /// itself. Event recording is unaffected either way.
    /// </summary>
    public static bool ContinuousEnabled => true;

    /// <summary>Storage directory for clips/thumbnails/event metadata (mount a volume here in Docker).</summary>
    public string Path { get; set; } = "";

    /// <summary>Optional fast tier: event clips/thumbnails/metadata are written here
    /// instead of <see cref="Path"/> (continuous 24/7 footage stays on Path). Point
    /// it at an SSD for quick event review. Empty = keep everything under Path.</summary>
    public string ClipsPath { get; set; } = "";

    /// <summary>Optional archive tier: aged footage is MOVED here instead of being
    /// deleted, but only for cameras whose Archive switch is turned ON in the web
    /// UI (per-camera move/delete ages live there too). Point this at a DIFFERENT
    /// drive than <see cref="Path"/> (in Docker, map a second volume). Empty =
    /// no archive tier; expired footage is deleted as always.</summary>
    public string ArchivePath { get; set; } = "";

    /// <summary>Days to keep events; 0 keeps them forever.</summary>
    public int RetentionDays { get; set; } = 7;
    /// <summary>Seconds of video kept from before the detection.</summary>
    public int PreSeconds { get; set; } = 5;
    /// <summary>Seconds of quiet after the last detection before an event closes.</summary>
    public int PostSeconds { get; set; } = 8;
    /// <summary>Hard cap on one event/clip; ongoing activity beyond it starts a new event.</summary>
    public int MaxClipSeconds { get; set; } = 120;
    /// <summary>Stream to record: "auto" (main if served, else first), or an explicit stream name.</summary>
    public string Stream { get; set; } = "auto";
    /// <summary>Time limit for one continuous-recording segment file, in minutes.</summary>
    public int SegmentMinutes { get; set; } = 10;
    /// <summary>Size cap for one continuous-recording segment file, in MB (rolls whichever limit hits first).</summary>
    public int MaxSegmentSizeMb { get; set; } = 256;
    /// <summary>Days to keep continuous footage; null = same as RetentionDays.</summary>
    public int? ContinuousRetentionDays { get; set; }

    /// <summary>Encrypt newly written footage (clips, 24/7 segments, previews,
    /// thumbnails) at rest with chunked AES-256-GCM. Existing plaintext footage keeps
    /// playing; footage recorded while this was on stays playable after turning it
    /// off. The key is the server secret (NEOLINK_SECRET_KEY or the state dir's
    /// secret.key): losing it means losing the encrypted footage.</summary>
    public bool Encrypt { get; set; }

    /// <summary>When a recording volume runs low, free the oldest footage instead of
    /// halting recording (see <see cref="Neolink.Recording.StorageLocations.PressureLowWater"/>).</summary>
    public bool DeleteOldestWhenFull { get; set; }

    public int EffectiveContinuousRetentionDays => ContinuousRetentionDays ?? RetentionDays;
}

/// <summary>What turns a move across the picture into motor time: the lens's angles (degrees) and the head's
/// rates (degrees per second). A zoom lens gives its widest angle, and its narrowest as TeleFovH.</summary>
public sealed record PtzRelativeConfig(double FovH, double? FovV, double PanRate, double? TiltRate, double? LagMs, double? TeleFovH,
    double? Speed = null)
{
    /// <summary>The tilt rate, which is the pan rate when not given.</summary>
    public double Tilt => TiltRate ?? PanRate;

    /// <summary>The settings as configured (NaN = not a number), or why they cannot be used; none given = neither.</summary>
    internal static (PtzRelativeConfig? Config, string? Why) From(Func<string, double?> value)
    {
        double? fovH = value("ptz_fov_h"), fovV = value("ptz_fov_v"), tele = value("ptz_tele_fov_h"),
            pan = value("ptz_pan_rate"), tilt = value("ptz_tilt_rate"), lag = value("ptz_lag_ms"), speed = value("ptz_speed");
        if (fovH == null && fovV == null && tele == null && pan == null && tilt == null && lag == null && speed == null)
            return (null, null);
        static bool Within(double? v, double min, double max) => v is not { } d || d >= min && d <= max; // NaN fails
        string? why = fovH == null || pan == null ? "ptz_fov_h and ptz_pan_rate are both needed"
            : !Within(fovH, 1, 170) || !Within(fovV, 1, 170) ? "ptz_fov_h and ptz_fov_v are angles of view in degrees (1-170)"
            : !Within(tele, 0.5, fovH.Value) ? "ptz_tele_fov_h is the angle at full zoom: above 0.5 and no wider than ptz_fov_h"
            : !Within(pan, 0.5, 720) || !Within(tilt, 0.5, 720) ? "ptz_pan_rate and ptz_tilt_rate are degrees per second (0.5-720)"
            : !Within(lag, -500, 2000) ? "ptz_lag_ms must be between -500 and 2000"
            : !Within(speed, 1, 64) ? "ptz_speed is the camera's PTZ speed (1-64)"
            : null;
        return why != null ? (null, why)
            : (new PtzRelativeConfig(fovH!.Value, fovV, pan!.Value, tilt, lag, tele, speed), null);
    }
}

public sealed class CameraConfig
{
    public required string Name { get; init; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 9000;
    public required string Username { get; init; }
    /// <summary>Settable: a password changed on the camera applies to the running sessions.</summary>
    public string? Password { get; set; }
    public string Stream { get; init; } = "both";
    /// <summary>Generic (non-Reolink) camera: pull this RTSP URL as the main stream.</summary>
    public string? RtspMain { get; init; }
    /// <summary>Generic (non-Reolink) camera: pull this RTSP URL as the sub stream.</summary>
    public string? RtspSub { get; init; }
    /// <summary>True when this entry is a plain RTSP camera instead of a Baichuan (Reolink) one.</summary>
    public bool IsGenericRtsp => RtspMain != null || RtspSub != null;
    /// <summary>Code-built --demo camera: synthetic looped footage, no network.
    /// Never parsed from a config file: the demo rig is the only author.</summary>
    public bool Demo { get; init; }
    public byte ChannelId { get; init; }

    /// <summary>True when <paramref name="other"/> is another channel of the same Baichuan device.</summary>
    public bool SameDevice(CameraConfig other) =>
        !IsGenericRtsp && !other.IsGenericRtsp
        && (Host.Length > 0
            ? Port == other.Port && string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase)
            : !string.IsNullOrEmpty(Uid) && string.Equals(Uid, other.Uid, StringComparison.OrdinalIgnoreCase));

    /// <summary>Channels of a camera with <paramref name="lenses"/> lenses that no entry in <paramref name="all"/> covers.</summary>
    public List<int> MissingLenses(IEnumerable<CameraConfig> all, int lenses)
    {
        var have = all.Where(SameDevice).Select(c => (int)c.ChannelId).Append(ChannelId).ToHashSet();
        return Enumerable.Range(0, Math.Max(0, lenses)).Where(ch => !have.Contains(ch)).ToList();
    }

    public List<string>? PermittedUsers { get; init; }
    /// <summary>
    /// The camera's Reolink HTTP(S) API ("host", "host:port" or full URL), used for
    /// the settings Baichuan has no verified write path for (stream encode profiles).
    /// </summary>
    public string? HttpAddress { get; init; }

    /// <summary>Optional override for the camera's ONVIF device-service endpoint
    /// (host, host:port, or a full URL, a full URL may carry "user:pass@" when the
    /// ONVIF account differs from the streaming one). Defaults to the Baichuan host,
    /// or a generic camera's stream-URL host, on the standard /onvif/device_service
    /// path. On a Reolink it is the picture-settings fallback for models with no
    /// HTTP CGI API; on a non-Reolink camera it is where ALL its settings come from.</summary>
    public string? OnvifAddress { get; init; }
    /// <summary>Opt-in: Neolink answers ONVIF for this camera's PTZ on the shared ptz_port, as a profile
    /// named after the camera (Frigate 0.18+ picks it with onvif.profile). Reolink cameras only.</summary>
    public bool PtzShare { get; init; }
    /// <summary>Opt-in: this camera's own ONVIF PTZ port, for Frigate before 0.18 (no onvif.profile).
    /// Takes precedence over <see cref="PtzShare"/>; null or 0 = none.</summary>
    public int? PtzPort { get; init; }
    /// <summary>Opt-in: the lens angles and head rates that let the PTZ endpoint take moves by a fraction of
    /// the picture (Frigate's click-to-move and autotracking); null = not offered.</summary>
    public PtzRelativeConfig? PtzRelative { get; init; }
    /// <summary>Why the relative-move settings given cannot be used; null when they can, or none were given.</summary>
    public string? PtzRelativeOff { get; init; }
    /// <summary>A ptz_port value that is not a number, kept for validation to report.</summary>
    internal const int NotAPort = -1;
    /// <summary>Why this camera's PTZ endpoint is off although configured; null when it works.</summary>
    public string? PtzOff { get; set; }

    /// <summary>"off", "shared" (a profile on the shared port) or "own" (its own port), as configured.</summary>
    public string PtzMode => PtzPort is not (null or 0) ? "own" : PtzShare ? "shared" : "off";
    /// <summary>Record detection events for this camera (when recording is configured).</summary>
    public bool Record { get; init; } = true;
    /// <summary>
    /// Battery cameras: true holds the connection (and the camera awake) around the
    /// clock; false lets it sleep, connecting only while someone watches. Unset =
    /// auto: cameras that report a battery sleep, everything else stays always-on.
    /// </summary>
    public bool? AlwaysOn { get; init; }
    /// <summary>The camera's UID (Reolink app → device info, or the sticker; e.g.
    /// "95270000ABCDEFGH"). Used by the UDP discovery probe: UDP-only battery
    /// models (Argus family) answer discovery keyed on it.</summary>
    public string? Uid { get; init; }
    /// <summary>Diagnostic (opt-in): when the camera cannot be reached over TCP,
    /// probe Baichuan-over-UDP discovery, what battery-only models speak instead
    /// of TCP, and log the exchange comprehensively (UID masked, no credentials).
    /// Requires "uid".</summary>
    public bool UdpProbe { get; init; }
    /// <summary>Opt-in: connect to this camera over Baichuan-over-UDP
    /// instead of TCP, for battery-only models (Argus family) that never listen on
    /// TCP. Requires "uid". The default (false) is the unchanged TCP path.</summary>
    public bool Udp { get; init; }
    /// <summary>Battery cameras (opt-in): while sleep-friendly and unwatched, keep a
    /// cheap liveness poll running so Neolink connects the moment the camera wakes
    /// itself (motion) and captures the event, instead of only connecting on viewer
    /// demand. Default false = the classic park-until-viewer behavior. No effect with
    /// always_on (never sleeps) or on non-battery cameras.</summary>
    public bool WakeCapture { get; init; }
    /// <summary>Battery cameras (opt-in): keep this camera awake and connected for
    /// this many hours after startup (0–24, 0 = off), so every event is caught live
    /// instead of relying on the non-waking wake-scan. A deliberate battery cost: the
    /// UI warns about drain and caps it at 24h so it can never hold a camera awake
    /// forever. Only meaningful when the camera is sleep-friendly (battery, no
    /// always_on); ignored otherwise.</summary>
    public double KeepAliveHours { get; init; }
    /// <summary>Diagnostic (opt-in): cap the encryption this camera's login
    /// advertises, "none", "bcencrypt", "aes" or "fullaes" (the default). Only for
    /// firmware that will not answer the default; see docs/troubleshooting.md.</summary>
    public string? MaxEncryption { get; init; }
    /// <summary>Diagnostic (opt-in): open the login with the older framing, the
    /// 32-byte MD5 credential fields, instead of the header-only upgrade. Pairs
    /// with <see cref="MaxEncryption"/>; see docs/troubleshooting.md.</summary>
    public bool LegacyLogin { get; init; }
    /// <summary>Transcode this camera's audio for RTSP clients: "opus" (needs
    /// ffmpeg with libopus; WebRTC ecosystems take Opus natively) or null =
    /// serve the camera's original audio. Recordings, the web player and
    /// two-way talk always keep the original.</summary>
    public string? AudioTranscode { get; init; }
}
