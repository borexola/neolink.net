// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Text.Json;

namespace Neolink.Web;

/// <summary>
/// Once a day, asks GitHub whether a newer release of Neolink.NET exists.
/// Best-effort by design: offline/LAN-only boxes just never see the banner.
/// Only the latest version STRING is exposed: the UI links to the repo, no
/// code or artifacts are ever fetched.
/// </summary>
public sealed class UpdateChecker
{
    public const string RepoUrl = "https://github.com/borexola/neolink.net";
    /// <summary>The mobile app's releases page, suggested once it has a public release.</summary>
    public const string MobileReleasesUrl = "https://github.com/borexola/neolink.net-mobile/releases";
    private const string DefaultApi = "https://api.github.com";
    private readonly string _api;
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    private static readonly TimeSpan NudgeFloor = TimeSpan.FromHours(6);

    private readonly System.Version _current;
    private volatile string? _latest;
    private volatile string? _mobileTag;
    private long _checkedTicks; // UTC ticks of the last clear answer about this repo's newest release; 0 = none
    private long _lastAttemptMs;   // Environment.TickCount64 when a check last STARTED
    private int _checking;         // one check in flight, ever

    public UpdateChecker(string currentVersion) : this(currentVersion, null) { }

    /// <summary><paramref name="api"/> replaces GitHub's API address, for the self-test.</summary>
    internal UpdateChecker(string currentVersion, string? api)
    {
        _api = string.IsNullOrWhiteSpace(api) ? DefaultApi : api.TrimEnd('/');
        // Only the numeric prefix counts: "0.8.5-events-test" compares as 0.8.5.
        // System.Version can't parse suffixed versions, and falling back to 0.0
        // made every test build see every release as an "update" (a downgrade
        // banner on 0.8.5-test when 0.8.4 was the latest release).
        var numeric = currentVersion.Split('-', '+')[0];
        System.Version.TryParse(numeric, out var v);
        _current = v ?? new System.Version(0, 0);
    }

    /// <summary>The newest available version, only when strictly newer than the running one.</summary>
    public string? Latest => _latest;

    /// <summary>The mobile app's releases page once it has a public release; null before (a private repo answers 404).</summary>
    public string? MobileRelease => _mobileTag != null ? MobileReleasesUrl : null;

    /// <summary>When GitHub last gave a clear answer about the server's own newest release; null when never since the start.</summary>
    public DateTime? CheckedUtc => Interlocked.Read(ref _checkedTicks) is > 0 and var t ? new DateTime(t, DateTimeKind.Utc) : null;

    /// <summary>The mobile app's newest public release tag (m1.12, 1.0.0); null before the first.</summary>
    public string? MobileTag => _mobileTag;

    /// <summary>A page load can pull the next daily check forward: /api/features
    /// calls this, so a full refresh means "check now" instead of "wait for the
    /// 24-hour timer": a release landing hours after the daily poll used to be
    /// invisible until the next one. Throttled hard: at most one check per six
    /// hours and one in flight, whoever asks, GitHub's unauthenticated rate
    /// limit is per-IP and not ours to spend on every request.</summary>
    public void Nudge()
    {
        if (Environment.TickCount64 - Interlocked.Read(ref _lastAttemptMs) < NudgeFloor.TotalMilliseconds)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                await CheckGuardedAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Debug($"Update check (page-load nudge) failed: {Log.Flatten(ex)}");
            }
        });
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await CheckGuardedAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Debug($"Update check failed: {Log.Flatten(ex)}");
            }
            try { await Task.Delay(Interval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    internal Task CheckNowAsync(CancellationToken ct) => CheckGuardedAsync(ct);

    private async Task CheckGuardedAsync(CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _checking, 1, 0) != 0) return;
        try { await CheckAsync(ct).ConfigureAwait(false); }
        finally { Interlocked.Exchange(ref _checking, 0); }
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        // Stamped at the attempt, success or not: an offline box must not retry
        // GitHub on every page load just because its checks keep failing.
        Interlocked.Exchange(ref _lastAttemptMs, Environment.TickCount64);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"neolink.net/{_current}"); // GitHub requires a UA

        try { await CheckMobileAsync(http, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.Debug($"Mobile app release check failed: {Log.Flatten(ex)}");
        }

        var tag = await FetchTagAsync(http, ct).ConfigureAwait(false);
        if (tag == null || !System.Version.TryParse(tag.TrimStart('v', 'V'), out _)) return;
        Interlocked.Exchange(ref _checkedTicks, DateTime.UtcNow.Ticks);

        if (IsNewer(tag))
        {
            if (_latest != tag)
                Log.Info($"Update available: {tag} (running {_current}), {RepoUrl}");
            _latest = tag;
        }
    }

    /// <summary>True when the tag (with or without a leading v) parses and is strictly newer than the running version.</summary>
    internal bool IsNewer(string tag) =>
        System.Version.TryParse(tag.TrimStart('v', 'V'), out var latest) && latest > _current;

    /// <summary>Whether the mobile repo has a published release: 200 with a tag says yes, 404 says no, anything else keeps the last answer.</summary>
    private async Task CheckMobileAsync(HttpClient http, CancellationToken ct)
    {
        using var res = await http.GetAsync($"{_api}/repos/borexola/neolink.net-mobile/releases/latest", ct).ConfigureAwait(false);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound) { _mobileTag = null; return; }
        if (!res.IsSuccessStatusCode) return;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        _mobileTag = doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("tag_name", out var t) && t.GetString() is { Length: > 0 and <= 64 } tag
            && tag.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+') ? tag : null;
    }

    private async Task<string?> FetchTagAsync(HttpClient http, CancellationToken ct)
    {
        using var res = await http.GetAsync($"{_api}/repos/borexola/neolink.net/releases/latest", ct).ConfigureAwait(false);
        if (res.IsSuccessStatusCode)
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            return doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
        }
        if (res.StatusCode != System.Net.HttpStatusCode.NotFound)
            return null;

        // No formal releases yet: fall back to the newest tag.
        using var tagsRes = await http.GetAsync($"{_api}/repos/borexola/neolink.net/tags", ct).ConfigureAwait(false);
        if (!tagsRes.IsSuccessStatusCode) return null;
        using var tags = JsonDocument.Parse(await tagsRes.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (tags.RootElement.ValueKind != JsonValueKind.Array) return null;
        return PickNewestTag(tags.RootElement.EnumerateArray()
            .Select(t => t.TryGetProperty("name", out var n) ? n.GetString() : null));
    }

    /// <summary>The highest parseable version among tag names. GitHub's tag list
    /// carries no version ordering guarantee (lexically, v1.9 outranks v1.10).</summary>
    internal static string? PickNewestTag(IEnumerable<string?> names)
    {
        string? best = null;
        System.Version? bestVersion = null;
        foreach (var name in names)
        {
            if (name == null || !System.Version.TryParse(name.TrimStart('v', 'V'), out var v)) continue;
            if (bestVersion == null || v > bestVersion) { bestVersion = v; best = name; }
        }
        return best;
    }
}
