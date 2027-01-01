// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using Neolink.Recording;
using Neolink.Web;

namespace Neolink.Notifications;

/// <summary>A camera's health as the alert monitor sees it.</summary>
public readonly record struct CameraHealth(string Name, bool Online, bool Asleep);

/// <summary>Polls server health and reports problems, recoveries and reminders.</summary>
public sealed class AlertMonitor
{
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(30);
    private const double OverloadCpuPercent = 90;
    private static readonly TimeSpan OverloadWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan WriteErrorWindow = TimeSpan.FromMinutes(2);

    private readonly Notifier _notifier;
    private readonly PushService? _push;
    private readonly StorageLocations? _storage;
    private readonly SystemMonitor? _monitor;
    private readonly Func<IEnumerable<CameraHealth>> _cameras;
    private readonly RecordingHealth? _recording;
    private readonly Dictionary<string, DateTime> _offlineSince = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<EmailAttachment>> _offlineImages =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _phoneOfflineSince = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<StorageRole> _phoneFullTiers = new();
    private readonly string _server;
    internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    public AlertMonitor(Notifier notifier, string serverName, StorageLocations? storage,
        SystemMonitor? monitor, Func<IEnumerable<CameraHealth>> cameras, RecordingHealth? recording,
        PushService? push = null)
    {
        _notifier = notifier;
        _push = push;
        _server = string.IsNullOrWhiteSpace(serverName) ? "server" : serverName;
        _storage = storage;
        _monitor = monitor;
        _cameras = cameras;
        _recording = recording;
    }

    /// <summary>Snapshots from a camera's last detection, attached to its offline
    /// alert when the setting is on. Null leaves the alert text-only.</summary>
    public Func<string, DateTime, Task<IReadOnlyList<EmailAttachment>>>? LastDetectionImages { get; set; }

    /// <summary>Decoding a clip can take many seconds; the monitor drives three
    /// other alert types on this same tick and must not stall behind it.</summary>
    private static readonly TimeSpan ImageFetchBudget = TimeSpan.FromSeconds(25);

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await TickAsync().ConfigureAwait(false); }
            catch (Exception ex) { Log.Debug($"Alert monitor tick failed: {ex.Message}"); }
            try { await Task.Delay(Period, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    internal async Task TickAsync()
    {
        var cfg = _notifier.Store.Snapshot();
        bool phone = _push?.HasHealthDevices == true;
        if (!phone) _push?.CancelHealth();
        if (!phone || !cfg.AlertCameraOffline) _phoneOfflineSince.Clear();
        if (!phone || !cfg.AlertStorage) _phoneFullTiers.Clear();
        if (!cfg.Enabled && !phone) return;

        if (cfg.AlertStorage && _storage != null) ReportStorage(cfg.Enabled, phone);
        else if (phone) _push!.CancelHealth("storage");
        if (cfg.AlertOverload && _monitor != null) ReportOverload(cfg.Enabled, phone);
        else if (phone) _push!.CancelHealth("overload");
        if (cfg.AlertCameraOffline) await ReportCamerasAsync(cfg, phone).ConfigureAwait(false);
        else if (phone) _push!.CancelHealth("camera");
        if (cfg.AlertWriteFailure && _recording != null) ReportWriteFailures(cfg.Enabled, phone);
        else if (phone) _push!.CancelHealth("writefail");
    }

    private void ReportStorage(bool legacy, bool phone)
    {
        var samples = _storage!.Sample();
        var full = samples.FirstOrDefault(s => s.Full);
        if (phone)
        {
            if (full != null)
            {
                foreach (var tier in samples)
                    if (tier.Full) _phoneFullTiers.Add(tier.Role);
                _push!.ReportHealth("storage", active: true);
            }
            else if (_phoneFullTiers.Count > 0 && _phoneFullTiers.All(role =>
                samples.Any(s => s.Role == role && s.Online && s.TotalBytes > 0 && !s.Full)))
            {
                _phoneFullTiers.Clear();
                _push!.ReportHealth("storage", active: false);
            }
        }
        if (!legacy) return;
        _notifier.Report("storage", full != null,
            () => new Alert("storage", false, $"{_server}: storage full",
                "Recording has stopped: a drive is out of space",
                $"The \"{full!.Label}\" volume ({full.Path}) has no room left, so recording to it has halted. " +
                "Free up space, or lower retention / enable archiving to another drive.",
                $"{full!.Label}: {Gb(full.FreeBytes)} free of {Gb(full.TotalBytes)}"),
            () => new Alert("storage", true, $"{_server}: storage recovered",
                "Recording resumed: storage has space again",
                "A recording drive that had filled up now has free space, and recording has resumed."));
    }

    private void ReportOverload(bool legacy, bool phone)
    {
        var since = new DateTimeOffset(UtcNow()).Subtract(OverloadWindow).ToUnixTimeMilliseconds();
        var samples = _monitor!.Since(since);
        double avg = samples.Count > 0 ? samples.Average(s => s.CpuPercent) : 0;
        bool overloaded = samples.Count >= 5 && avg >= OverloadCpuPercent;
        if (phone && samples.Count >= 5) _push!.ReportHealth("overload", overloaded);
        if (!legacy) return;
        _notifier.Report("overload", overloaded,
            () => new Alert("overload", false, $"{_server}: sustained high load",
                "The server has been running at very high CPU",
                "CPU has stayed near maximum for several minutes: live streams or recording may be lagging. " +
                "Check for a stuck camera reconnect loop, or a host that's overcommitted.",
                $"~{avg:0}% CPU averaged over {OverloadWindow.TotalMinutes:0} minutes"),
            () => new Alert("overload", true, $"{_server}: load back to normal",
                "Server load has returned to normal", "CPU usage has dropped back to normal levels."));
    }

    private async Task ReportCamerasAsync(NotificationSettings cfg, bool phone)
    {
        // One budget for the whole tick, not per camera: a site with six cameras
        // off the air must not push the storage and overload checks minutes late.
        var deadline = DateTime.UtcNow + ImageFetchBudget;
        var missing = phone ? new HashSet<string>(_phoneOfflineSince.Keys, StringComparer.OrdinalIgnoreCase) : null;
        foreach (var cam in _cameras())
        {
            int minutes = cfg.OfflineMinutesFor(cam.Name);
            if (phone)
            {
                missing!.Remove(cam.Name);
                bool phoneActive = IsOffline(cam, minutes, _phoneOfflineSince);
                if (cam.Asleep || minutes <= 0) _push!.CancelHealth("camera", cam.Name);
                else if (phoneActive || cam.Online) _push!.ReportHealth("camera", phoneActive, cam.Name);
            }
            if (!cfg.Enabled) continue;
            bool active = IsOffline(cam, minutes, _offlineSince);

            var name = cam.Name; var min = minutes;
            // What the camera last saw, fetched once per outage (the answer cannot
            // change while it stays offline) and only when the alert is armed.
            if (!active || !cfg.OfflineAttachSnapshots) _offlineImages.Remove(name);
            else if (LastDetectionImages != null && !_offlineImages.ContainsKey(name)
                     // Nothing to attach them to if no channel can carry the alert.
                     && (Notifier.EmailReady(cfg) || (Notifier.WebhookReady(cfg) && cfg.WebhookServerAlerts)))
            {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero)
                {
                    // Out of budget this tick; the next one picks it up.
                    Log.Debug($"{name}: offline-alert snapshots deferred: tick budget spent");
                }
                else
                {
                    try
                    {
                        _offlineImages[name] = await LastDetectionImages(name, _offlineSince[name])
                            .WaitAsync(left).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        _offlineImages[name] = Array.Empty<EmailAttachment>();
                        Log.Debug($"{name}: offline-alert snapshots gave up after {ImageFetchBudget.TotalSeconds:0}s");
                    }
                }
            }
            var shots = _offlineImages.TryGetValue(name, out var imgs) && imgs.Count > 0 ? imgs : null;
            var evidence = shots == null ? "" :
                $" The last {shots.Count} image(s) it captured before going offline are attached.";
            _notifier.Report($"camera:{name}", active,
                () => new Alert($"camera:{name}", false, $"{_server}: {name} is offline",
                    $"Camera \"{name}\" is offline",
                    $"{name} has been unreachable for more than {min} minute(s). Check its power and network connection.{evidence}",
                    name, shots),
                () => new Alert($"camera:{name}", true, $"{_server}: {name} is back online",
                    $"Camera \"{name}\" is back online", $"{name} has reconnected and is streaming again.", name));
        }
        if (missing != null)
            foreach (var name in missing)
            {
                _phoneOfflineSince.Remove(name);
                _push!.CancelHealth("camera", name);
            }
    }

    private bool IsOffline(CameraHealth cam, int minutes, Dictionary<string, DateTime> since)
    {
        if (cam.Asleep || minutes <= 0 || cam.Online)
        {
            since.Remove(cam.Name);
            return false;
        }

        var now = UtcNow();
        if (!since.TryGetValue(cam.Name, out var start)) since[cam.Name] = start = now;
        return now - start >= TimeSpan.FromMinutes(minutes);
    }

    private void ReportWriteFailures(bool legacy, bool phone)
    {
        if (phone) _push!.ReportHealth("writefail", _recording!.HasUnrecoveredPhoneWriteErrors);
        if (!legacy) return;
        var bad = _recording!.CamerasWithRecentErrors(WriteErrorWindow);
        _notifier.Report("writefail", bad.Count > 0,
            () => new Alert("writefail", false, $"{_server}: recording write errors",
                "Recording is failing to write to disk",
                "The server hit errors writing footage to disk: a failing or disconnected drive, or a permissions " +
                "problem. Recent recordings may be incomplete. (This is different from a drive simply being full.)",
                string.Join(", ", bad)),
            () => new Alert("writefail", true, $"{_server}: recording writes recovered",
                "Recording writes have recovered", "Footage is being written to disk normally again."));
    }

    private static string Gb(long bytes) =>
        bytes >= 1024L * 1024 * 1024 * 1024 ? $"{bytes / (1024.0 * 1024 * 1024 * 1024):0.#} TB"
        : $"{bytes / (1024.0 * 1024 * 1024):0.#} GB";
}
