// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Neolink.Web;

/// <summary>One app seen through its X-Neolink-App header: per account and session ("" and null without accounts).</summary>
public sealed class MobileAppRecord
{
    public string User { get; set; } = "";
    public UserStore.SessionRef? Session { get; set; }
    public string Platform { get; set; } = "";
    public string Version { get; set; } = "";
    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }
}

/// <summary>Which mobile apps use this server, so the web app can stop suggesting one. Grants nothing.
/// apps.json in the state dir, written at most once a day per app.</summary>
public sealed partial class MobileApps
{
    public const string Header = "X-Neolink-App";
    public const int MaxPerAccount = 10;
    public const int MaxTotal = 500;
    private static readonly TimeSpan Refresh = TimeSpan.FromDays(1);
    private static readonly TimeSpan Forget = TimeSpan.FromDays(180);
    /// <summary>Requests only change memory; the file follows at most this often, off the request path.</summary>
    internal TimeSpan SaveEvery { get; set; } = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _file;
    private readonly object _gate = new();
    private readonly bool _loadFailed;
    private List<MobileAppRecord> _apps = new();
    private readonly object _fileGate = new();
    private bool _dirty, _pending;
    private DateTime _lastSave = DateTime.MinValue;
    /// <summary>Files written, for the self-test.</summary>
    internal int Writes;

    /// <summary>Clock for the self-test.</summary>
    internal Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    public MobileApps(string stateDir)
    {
        _file = Path.Combine(stateDir, "apps.json");
        try
        {
            if (File.Exists(_file))
                _apps = (JsonSerializer.Deserialize<List<MobileAppRecord?>>(File.ReadAllText(_file), JsonOpts) ?? new())
                    .OfType<MobileAppRecord>().Where(a => a.User != null && a.Platform is { Length: > 0 } && a.Version != null).ToList();
        }
        catch (Exception ex)
        {
            _loadFailed = true; // kept as it is: only a hint is lost
            Log.Warn($"apps.json unreadable ({ex.Message}); mobile apps are not remembered until it is removed");
        }
    }

    [GeneratedRegex(@"^(android)/([A-Za-z0-9.+-]{1,32})$")]
    private static partial Regex HeaderPattern();

    /// <summary>Platform and version from the header, or null when it is absent or not of the strict form.</summary>
    public static (string Platform, string Version)? Parse(string? header)
    {
        if (header is null or { Length: 0 or > 48 }) return null;
        var m = HeaderPattern().Match(header);
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    /// <summary>Records a successful request by an app, in memory only; something new or a day later marks the file for saving.
    /// Per session with accounts; without, per version, as the requests cannot tell phones apart.</summary>
    public void Seen(string user, UserStore.SessionRef? session, string platform, string version)
    {
        var now = Now();
        lock (_gate)
        {
            var rec = _apps.FirstOrDefault(a => Same(a.User, user) && a.Session?.Id == session?.Id && a.Platform == platform
                                                && (session != null || a.Version == version));
            if (rec != null && rec.Version == version && now - rec.LastSeenUtc < Refresh) return;
            if (rec == null)
            {
                rec = new MobileAppRecord { User = user, Session = session, Platform = platform, FirstSeenUtc = now, LastSeenUtc = now };
                _apps.Add(rec);
                PruneLocked(now);
            }
            rec.Version = version;
            rec.LastSeenUtc = now;
            MarkLocked();
        }
    }

    /// <summary>The account's apps (null = every account's), seen in the last 180 days.</summary>
    public List<MobileAppRecord> Of(string? user)
    {
        var since = Now() - Forget;
        lock (_gate)
            return _apps.Where(a => (user == null || Same(a.User, user)) && a.LastSeenUtc >= since).ToList();
    }

    /// <summary>An account was deleted: its apps go too.</summary>
    public void ForgetUser(string user)
    {
        lock (_gate)
            if (_apps.RemoveAll(a => Same(a.User, user)) > 0) MarkLocked();
    }

    /// <summary>Writes what is not saved yet; called at a clean stop.</summary>
    public void Flush() => Save();

    private void PruneLocked(DateTime now)
    {
        _apps.RemoveAll(a => now - a.LastSeenUtc > Forget);
        foreach (var g in _apps.GroupBy(a => a.User, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > MaxPerAccount).ToList())
            foreach (var old in g.OrderBy(a => a.LastSeenUtc).Take(g.Count() - MaxPerAccount).ToList()) _apps.Remove(old);
        if (_apps.Count > MaxTotal)
            foreach (var old in _apps.OrderBy(a => a.LastSeenUtc).Take(_apps.Count - MaxTotal).ToList()) _apps.Remove(old);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>One pending save at a time, no sooner than <see cref="SaveEvery"/> after the last.</summary>
    private void MarkLocked()
    {
        _dirty = true;
        if (_pending || _loadFailed) return;
        _pending = true;
        var wait = _lastSave + SaveEvery - DateTime.UtcNow;
        var batch = SaveEvery < TimeSpan.FromSeconds(1) ? SaveEvery : TimeSpan.FromSeconds(1);
        if (wait < batch) wait = batch;
        _ = Task.Run(async () =>
        {
            await Task.Delay(wait).ConfigureAwait(false);
            Save();
        });
    }

    private void Save()
    {
        if (_loadFailed) return;
        lock (_fileGate)
        {
            List<MobileAppRecord> copy;
            lock (_gate)
            {
                _pending = false;
                if (!_dirty) return;
                _dirty = false;
                _lastSave = DateTime.UtcNow;
                copy = _apps.Select(a => new MobileAppRecord
                {
                    User = a.User, Session = a.Session, Platform = a.Platform, Version = a.Version,
                    FirstSeenUtc = a.FirstSeenUtc, LastSeenUtc = a.LastSeenUtc,
                }).ToList();
            }
            var text = JsonSerializer.Serialize(copy, JsonOpts);
            try
            {
                Neolink.Config.PrivateFile.Write(_file, text);
                Interlocked.Increment(ref Writes);
            }
            catch (Exception ex) { Log.Debug($"apps.json not saved: {ex.Message}"); }
        }
    }
}
