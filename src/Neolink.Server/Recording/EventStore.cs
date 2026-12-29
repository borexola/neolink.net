// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Text.Json;

namespace Neolink.Recording;

/// <summary>One detection event: what was seen, when, and what was captured.</summary>
public sealed class EventRecord
{
    public required string Id { get; init; }
    public required string Camera { get; init; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    /// <summary>Normalized labels: "person", "vehicle", "animal", "motion".</summary>
    public List<string> Labels { get; set; } = new();
    /// <summary>Set once the user has looked at the event (dismissed from the review bar).</summary>
    public bool Reviewed { get; set; }
    /// <summary>Still being extended by ongoing detections.</summary>
    public bool Ongoing { get; set; }
    public bool HasClip { get; set; }
    public bool HasThumb { get; set; }
    /// <summary>A low-res sub-stream twin of the clip exists (preview.mp4), for strip previews.</summary>
    public bool HasPreview { get; set; }
    /// <summary>The camera's own recording of the event (camera.mp4), fetched from its SD card.</summary>
    public bool HasCameraClip { get; set; }
    public DateTime? CameraClipStartUtc { get; set; }
    public double? CameraClipSeconds { get; set; }
    /// <summary>Seconds of video actually in clip.mp4; shorter than the event when the stream died.</summary>
    public double? ClipSeconds { get; set; }
    /// <summary>What an LLM said it saw (AI event descriptions, opt-in): written
    /// after the event closes, once the model answers; null until/unless it does.</summary>
    public string? AiDescription { get; set; }
    /// <summary>What the model says is IN the frames: "person", "white van",
    /// "package": most important first. The camera's own labels say which of four
    /// kinds of thing tripped the detector; this says what was actually there, in
    /// words a person would search for. Empty until a description arrives, and on
    /// every event described before this existed.</summary>
    public List<string> AiObjects { get; set; } = new();
    /// <summary>The model's threat classification: "green" (routine), "yellow"
    /// (suspicious) or "red" (danger, weapon, fighting, break-in, fire).</summary>
    public string? AiLevel { get; set; }
    /// <summary>The model that produced <see cref="AiDescription"/>, as the server reported it.</summary>
    public string? AiModel { get; set; }
    public DateTime? AiDescribedUtc { get; set; }
}

/// <summary>
/// File-based event storage: deliberately no database, keeping the zero-dependency
/// rule. Layout: everything for one camera-day lives under one date folder:
///   {root}/{camera}/{yyyy-MM-dd}/detections/{HHmmss}-{suffix}/   event.json, clip.mp4, thumb.jpg, preview.mp4
///   {root}/{camera}/{yyyy-MM-dd}/continuous/{HH-mm-ss}.mp4       24/7 segment files
/// Retention works per day AND per type: an expired day loses its detections or
/// its continuous footage independently, and the date folder disappears once both
/// are gone. An in-memory index (loaded by scanning at startup) serves queries;
/// JSON files are the source of truth across restarts. Pre-existing storage in the
/// old layout ({camera}/{date}/{event} and {camera}/continuous/{date}) is migrated
/// by rename on load: instant even for terabytes, and idempotent.
/// </summary>
public sealed class EventStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _root;
    private readonly string _clipsRoot;   // where NEW event folders go (== _root unless tiered)
    private readonly string? _archiveRoot; // aged footage moves here instead of being deleted
    private readonly object _gate = new();
    private readonly Dictionary<string, (EventRecord Record, string Dir)> _byId = new();
    // The same records ordered by StartUtc (ties: newest insert first), so the
    // newest-first listings the UI polls walk from the end and stop at the limit.
    private readonly List<EventRecord> _byStart = new();

    public EventStore(string root, string? clipsRoot = null, string? archiveRoot = null)
    {
        _root = Path.GetFullPath(root);
        _clipsRoot = clipsRoot == null ? _root : Path.GetFullPath(clipsRoot);
        _archiveRoot = archiveRoot == null ? null : Path.GetFullPath(archiveRoot);
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_clipsRoot);
        if (_archiveRoot != null) Directory.CreateDirectory(_archiveRoot);
    }

    public string Root => _root;

    /// <summary>Every distinct root that can hold footage, main first (then the
    /// clips tier and the archive, when configured and distinct).</summary>
    private IEnumerable<string> Roots
    {
        get
        {
            yield return _root;
            if (!SamePath(_clipsRoot, _root)) yield return _clipsRoot;
            if (_archiveRoot != null && !SamePath(_archiveRoot, _root) && !SamePath(_archiveRoot, _clipsRoot))
                yield return _archiveRoot;
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Scans every storage root and rebuilds the in-memory index.</summary>
    public void Load()
    {
        try { MigrateLegacyLayout(); }
        catch (Exception ex) { Log.Warn($"Recordings: layout migration pass failed: {ex.Message}"); }
        int loaded = 0;
        foreach (var root in Roots)
        {
            foreach (var file in Directory.EnumerateFiles(root, "event.json", SearchOption.AllDirectories))
            {
                try
                {
                    var rec = JsonSerializer.Deserialize<EventRecord>(File.ReadAllText(file), JsonOpts);
                    if (rec == null) continue;
                    rec.Ongoing = false; // whatever was ongoing did not survive the restart
                    lock (_gate) { PutLocked(rec, Path.GetDirectoryName(file)!); }
                    loaded++;
                }
                catch (Exception ex)
                {
                    Log.Warn($"Events: skipping unreadable {file}: {ex.Message}");
                }
            }
        }
        if (loaded > 0)
            Log.Info($"Events: indexed {loaded} stored event(s) under {string.Join(" + ", Roots)}");
    }

    /// <summary>Creates a new event and its directory, and persists the initial record.</summary>
    public EventRecord Create(string camera, DateTime startUtc, IEnumerable<string> labels)
    {
        var local = startUtc.ToLocalTime();
        var suffix = Convert.ToHexString(Guid.NewGuid().ToByteArray()[..2]).ToLowerInvariant();
        var folder = $"{local:HHmmss}-{suffix}";
        var id = $"{camera}~{local:yyyy-MM-dd}~{folder}";
        // New detections land on the clips tier (the fast/SSD path when configured).
        var dir = Path.Combine(_clipsRoot, SafeName(camera), $"{local:yyyy-MM-dd}", "detections", folder);
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            // A dead/full clips volume must not kill the event: it still registers
            // (in memory, so the UI and HA see it), only its artifacts are lost,
            // and every artifact write logs its own failure.
            Log.Error($"{camera}: cannot create event folder {dir}: {ex.Message}");
        }

        var rec = new EventRecord
        {
            Id = id,
            Camera = camera,
            StartUtc = startUtc,
            EndUtc = startUtc,
            Labels = labels.Distinct().ToList(),
            Ongoing = true,
        };
        lock (_gate) { PutLocked(rec, dir); }
        Save(rec);
        return rec;
    }

    private void PutLocked(EventRecord rec, string dir)
    {
        if (_byId.TryGetValue(rec.Id, out var old))
            UnindexLocked(old.Record);
        _byId[rec.Id] = (rec, dir);
        _byStart.Insert(LowerBoundLocked(rec.StartUtc), rec);
    }

    private void RemoveLocked(string id)
    {
        if (_byId.Remove(id, out var e))
            UnindexLocked(e.Record);
    }

    /// <summary>First index whose StartUtc is not below <paramref name="at"/>.</summary>
    private int LowerBoundLocked(DateTime at)
    {
        int lo = 0, hi = _byStart.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_byStart[mid].StartUtc < at) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>Drops the record from the sorted index: a binary search to its
    /// StartUtc run, then a scan of that run, retention prunes whole days under
    /// the lock the recorder needs, so this must not be linear in the index.</summary>
    private void UnindexLocked(EventRecord rec)
    {
        for (int i = LowerBoundLocked(rec.StartUtc); i < _byStart.Count && _byStart[i].StartUtc == rec.StartUtc; i++)
        {
            if (ReferenceEquals(_byStart[i], rec)) { _byStart.RemoveAt(i); return; }
        }
        _byStart.Remove(rec); // StartUtc changed underneath (it never should): fall back to a scan
    }

    /// <summary>Persists the record (atomic replace so a crash can't corrupt it).</summary>
    public void Save(EventRecord rec)
    {
        string dir;
        lock (_gate)
        {
            if (!_byId.TryGetValue(rec.Id, out var entry)) return; // expired mid-write
            dir = entry.Dir;
        }
        try
        {
            var tmp = Path.Combine(dir, "event.json.tmp");
            File.WriteAllText(tmp, JsonSerializer.Serialize(rec, JsonOpts));
            File.Move(tmp, Path.Combine(dir, "event.json"), overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn($"Events: cannot persist {rec.Id}: {ex.Message}");
        }
    }

    public string EventDir(EventRecord rec)
    {
        lock (_gate) { return _byId[rec.Id].Dir; }
    }

    /// <summary>Fills in clip lengths for events stored before they were recorded: one file at a time, unhurried.</summary>
    public async Task BackfillClipLengthsAsync(CancellationToken ct)
    {
        List<EventRecord> todo;
        lock (_gate) { todo = _byId.Values.Select(e => e.Record).Where(r => r.ClipSeconds == null && r.HasClip && !r.Ongoing).ToList(); }
        if (todo.Count == 0) return;
        Log.Info($"Events: reading the clip length of {todo.Count} earlier event(s) in the background");
        foreach (var rec in todo)
        {
            if (ct.IsCancellationRequested) return;
            ClipSecondsOrProbe(rec);
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The clip's length, read from the file once for events recorded before it was stored (0 = unknown).</summary>
    public double? ClipSecondsOrProbe(EventRecord rec)
    {
        if (rec.ClipSeconds != null || !rec.HasClip || rec.Ongoing) return rec.ClipSeconds;
        double seconds = 0;
        try
        {
            if (ArtifactPath(rec.Id, "clip.mp4") is { } path)
            {
                using var file = FootageVault.OpenRead(path);
                seconds = Math.Round(ClipLength(file) ?? 0, 1);
            }
        }
        catch (Exception ex) { Log.Debug($"Events: clip length of {rec.Id} unknown: {ex.Message}"); }
        rec.ClipSeconds = seconds;
        Save(rec);
        return seconds;
    }

    /// <summary>Seconds in the mvhd of a closed MP4 (moov at either end); null for a fragmented or odd file.</summary>
    internal static double? ClipLength(Stream file)
    {
        Span<byte> head = stackalloc byte[8];
        Span<byte> wide = stackalloc byte[8];
        var be = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian;
        for (long at = 0; at + 8 <= file.Length;)
        {
            file.Position = at;
            if (file.Read(head) < 8) return null;
            long size = be(head);
            if (size == 1)
            {
                // 64-bit "largesize": the free span of a classic-finalized file past 4 GB.
                if (file.Read(wide) < 8) return null;
                size = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(wide);
            }
            if (size < 8) return null;
            if (head[4..].SequenceEqual("moov"u8))
            {
                if (size > 64 * 1024 * 1024) return null;
                // The mvhd leads the moov, so a small probe usually answers without
                // pulling the sample tables (hundreds of KB on a long segment).
                var moov = new byte[Math.Min(size, 4096)];
                file.Position = at;
                file.ReadExactly(moov);
                var fromProbe = Media.Mp4Pipe.MoovSeconds(moov);
                if (fromProbe != null || moov.Length == size) return fromProbe;
                moov = new byte[size];
                file.Position = at;
                file.ReadExactly(moov);
                return Media.Mp4Pipe.MoovSeconds(moov);
            }
            at += size;
        }
        return null;
    }

    public EventRecord? Find(string id)
    {
        lock (_gate) { return _byId.TryGetValue(id, out var e) ? e.Record : null; }
    }

    /// <summary>Absolute path of a stored artifact ("clip.mp4"/"thumb.jpg"), or null.</summary>
    public string? ArtifactPath(string id, string fileName)
    {
        string? dir;
        lock (_gate) { dir = _byId.TryGetValue(id, out var e) ? e.Dir : null; }
        if (dir == null) return null;
        var path = Path.Combine(dir, fileName);
        return File.Exists(path) ? path : null;
    }

    public bool SetReviewed(string id, bool reviewed)
    {
        EventRecord? rec;
        lock (_gate) { rec = _byId.TryGetValue(id, out var e) ? e.Record : null; }
        if (rec == null) return false;
        rec.Reviewed = reviewed;
        Save(rec);
        return true;
    }

    /// <summary>The on-disk size of one event's stored artifacts (clip, thumb,
    /// preview, event.json) in bytes: 0 when the event is unknown or its folder
    /// is already gone. Used to tell the user how much a deletion will free.</summary>
    public long EventSize(string id)
    {
        string? dir;
        lock (_gate) { dir = _byId.TryGetValue(id, out var e) ? e.Dir : null; }
        return dir == null ? 0 : DirSize(dir);
    }

    /// <summary>
    /// Permanently deletes one event: its folder and every artifact under it, and
    /// its index entry. Refuses an event still being recorded (Ongoing): deleting
    /// under the writer would race it. Empty parent day/camera folders are pruned
    /// so the tree does not accumulate hollow directories. Returns false when the
    /// event is unknown, ongoing, or the folder could not be removed (logged).
    /// </summary>
    public bool DeleteEvent(string id)
    {
        string dir;
        lock (_gate)
        {
            if (!_byId.TryGetValue(id, out var e)) return false;
            if (e.Record.Ongoing) return false; // still being written, never delete under the recorder
            dir = e.Dir;
        }
        if (!DeleteTree(dir)) return false;
        lock (_gate) { RemoveLocked(id); }
        // {root}/{camera}/{date}/detections/{event} → prune detections, then the day.
        try
        {
            var detections = Path.GetDirectoryName(dir);   // .../detections
            TryDeleteIfEmpty(detections!);
            var dayDir = Path.GetDirectoryName(detections!); // .../{date}
            TryDeleteIfEmpty(dayDir!);
        }
        catch { /* pruning is best-effort; the event itself is already gone */ }
        return true;
    }

    /// <summary>Newest-first event listing with optional filters. <paramref name="localDate"/>
    /// matches the server-local calendar day.
    /// <paramref name="excludeWakeOnly"/> drops records whose only label is "wake"
    /// (tentative self-wake recordings, and wake events from older versions)
    /// before the limit is applied, so they cannot consume list slots. Off by
    /// default: internal callers (the HA last-event sensor) see every record.
    /// Date-scoped queries allow a far higher cap: the day itself bounds the
    /// reply, and the day views must show a busy day whole.</summary>
    public List<EventRecord> List(string? camera = null, bool? reviewed = null, int limit = 200,
        DateTime? localDate = null, bool excludeWakeOnly = false, DateTime? localTo = null,
        IReadOnlySet<string>? onlyCameras = null)
    {
        limit = Math.Clamp(limit, 1, 100_000);
        // A lone date is a one-day range, which is what every existing caller asks
        // for; a lone end is everything up to it.
        var from = localDate?.Date;
        var to = localTo?.Date ?? localDate?.Date;
        var matched = new List<EventRecord>(Math.Min(limit, 512));
        lock (_gate)
        {
            // Newest first off the sorted index, stopping at the limit, and, for
            // a dated query, at the first event older than the range.
            for (int i = _byStart.Count - 1; i >= 0 && matched.Count < limit; i--)
            {
                var r = _byStart[i];
                if (camera != null && !string.Equals(r.Camera, camera, StringComparison.OrdinalIgnoreCase)) continue;
                if (onlyCameras != null && !onlyCameras.Contains(r.Camera)) continue;
                if (reviewed != null && r.Reviewed != reviewed) continue;
                if (excludeWakeOnly && r.Labels is ["wake"]) continue;
                if (from != null || to != null)
                {
                    var rd = r.StartUtc.ToLocalTime().Date;
                    if (to is { } hi && rd > hi) continue;
                    if (from is { } lo && rd < lo) break;
                }
                matched.Add(r);
            }
        }
        return matched;
    }

    /// <summary>
    /// Every local day ("yyyy-MM-dd") that holds any recorded content, detection
    /// events or continuous footage, for any camera, newest first. Feeds the
    /// timeline's calendar so days with footage can be highlighted at a glance.
    /// </summary>
    // The day walks touch every camera×day directory, on a NAS mount that is a
    // network round-trip each, and every calendar open repeats them verbatim.
    // A few seconds of staleness is invisible next to how slowly days change.
    private static readonly TimeSpan DaysCacheTtl = TimeSpan.FromSeconds(5);
    private readonly object _daysGate = new();
    private (List<string> Days, DateTime At)? _contentDays;
    private readonly Dictionary<string, (List<string> Days, DateTime At)> _continuousDays =
        new(StringComparer.OrdinalIgnoreCase);

    /// <param name="onlyCameras">Just these cameras' days (an account's limit); not cached.</param>
    public List<string> ListContentDays(IReadOnlyCollection<string>? onlyCameras = null)
    {
        if (onlyCameras == null)
            lock (_daysGate)
                if (_contentDays is { } c && DateTime.UtcNow - c.At < DaysCacheTtl)
                    return c.Days;

        var dirs = onlyCameras?.Select(SafeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var days = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in Roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var camDir in Directory.EnumerateDirectories(root))
            {
                if (dirs != null && !dirs.Contains(Path.GetFileName(camDir))) continue;
                foreach (var dayDir in Directory.EnumerateDirectories(camDir))
                {
                    var name = Path.GetFileName(dayDir)!;
                    if (IsDayName(name)) days.Add(name);
                }
            }
        }
        var result = days.OrderByDescending(d => d).ToList();
        if (onlyCameras == null)
            lock (_daysGate) _contentDays = (result, DateTime.UtcNow);
        return result;
    }

    /// <summary>Days held and the oldest day ("yyyy-MM-dd", null when none).</summary>
    public sealed record FootageSpan(int Days, string? Oldest);

    /// <summary>One camera folder's footage: 24/7 and events, live and in the archive.</summary>
    public sealed record FolderFootage(string Folder, FootageSpan Continuous, FootageSpan ArchiveContinuous,
        FootageSpan Events, FootageSpan ArchiveEvents);

    // Days per camera change slowly. The TTL must outlast the monitor's 60 s poll,
    // or every poll recomputes.
    private static readonly TimeSpan FootageCacheTtl = TimeSpan.FromMinutes(5);
    private readonly object _footageGate = new();
    private (List<FolderFootage> List, DateTime At)? _footage;

    /// <summary>Days of footage per camera folder (24/7 and events, live and
    /// archive), sorted by folder. Unfiltered: caller-side permission checks.</summary>
    public List<FolderFootage> FootageByFolder()
    {
        lock (_footageGate)
            if (_footage is { } c && DateTime.UtcNow - c.At < FootageCacheTtl)
                return c.List;

        var liveCont = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var archCont = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        bool hasArchive = _archiveRoot != null && !SamePath(_archiveRoot, _root) && !SamePath(_archiveRoot, _clipsRoot); // an archive on the main or clips root is not a separate tier
        foreach (var root in ContinuousRoots)
        {
            var into = hasArchive && SamePath(root, _archiveRoot!) ? archCont : liveCont;
            foreach (var camDir in SafeDirs(root))
            {
                var folder = Path.GetFileName(camDir)!;
                foreach (var dayDir in SafeDirs(camDir))
                {
                    var day = Path.GetFileName(dayDir)!;
                    if (IsDayName(day) && Directory.Exists(Path.Combine(dayDir, "continuous")))
                        DaysOf(into, folder).Add(day);
                }
            }
        }

        var liveEvents = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var archEvents = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var archPrefix = hasArchive ? _archiveRoot + Path.DirectorySeparatorChar : null;
        var eventKeys = new List<(string Camera, DateTime StartUtc, string Dir)>();
        lock (_gate)
        {
            foreach (var (rec, dir) in _byId.Values)
            {
                if (rec.Labels is ["wake"]) continue; // a tentative self-wake is not footage
                eventKeys.Add((rec.Camera, rec.StartUtc, dir));
            }
        }
        foreach (var (camera, startUtc, dir) in eventKeys)
        {
            var folder = SafeName(camera);
            var day = startUtc.ToLocalTime().ToString("yyyy-MM-dd");
            bool archived = archPrefix != null && dir.StartsWith(archPrefix, StringComparison.OrdinalIgnoreCase);
            DaysOf(archived ? archEvents : liveEvents, folder).Add(day);
        }

        var folders = liveCont.Keys.Concat(archCont.Keys).Concat(liveEvents.Keys).Concat(archEvents.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = folders
            .Select(f => new FolderFootage(f, SpanOf(liveCont, f), SpanOf(archCont, f),
                SpanOf(liveEvents, f), SpanOf(archEvents, f)))
            .OrderBy(x => x.Folder, StringComparer.Ordinal)
            .ToList();
        lock (_footageGate) _footage = (result, DateTime.UtcNow);
        return result;
    }

    private static HashSet<string> DaysOf(Dictionary<string, HashSet<string>> map, string folder)
    {
        if (!map.TryGetValue(folder, out var days)) map[folder] = days = new HashSet<string>(StringComparer.Ordinal);
        return days;
    }

    private static FootageSpan SpanOf(Dictionary<string, HashSet<string>> map, string folder) =>
        !map.TryGetValue(folder, out var days) || days.Count == 0
            ? new FootageSpan(0, null)
            : new FootageSpan(days.Count, days.Min(StringComparer.Ordinal));

    /// <summary>Configured cameras the caller may see, each with its folder's footage (empty when none), then,
    /// when <paramref name="showUnclaimed"/>, folders no configured camera claims (renamed or removed cameras).</summary>
    public static List<(string? Camera, FolderFootage Footage)> FootageForCameras(IReadOnlyList<FolderFootage> all,
        IEnumerable<string> cameras, Func<string, bool> canSee, bool showUnclaimed)
    {
        var names = cameras.ToList();
        var rows = new List<(string? Camera, FolderFootage Footage)>(names.Count);
        foreach (var name in names)
        {
            if (!canSee(name)) continue;
            var folder = SafeName(name);
            var found = all.FirstOrDefault(f => string.Equals(f.Folder, folder, StringComparison.OrdinalIgnoreCase));
            rows.Add((name, found ?? new FolderFootage(folder, new FootageSpan(0, null),
                new FootageSpan(0, null), new FootageSpan(0, null), new FootageSpan(0, null))));
        }
        if (!showUnclaimed) return rows;
        var claimed = names.Select(SafeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in all)
            if (!claimed.Contains(f.Folder)) rows.Add((null, f));
        return rows;
    }

    // ------------------------------------------------------------------ continuous recordings

    /// <summary>Path for a new continuous-recording segment starting now (creates the day dir).
    /// A taken name moves to the next free second: the hour that repeats when clocks go
    /// back must not overwrite the first pass.</summary>
    public string NewSegmentPath(string camera, DateTime local)
    {
        for (int bump = 0; bump < 3600; bump++)
        {
            var at = local.AddSeconds(bump);
            if (SegmentExists(camera, at)) continue;
            var dir = Path.Combine(_root, SafeName(camera), $"{at:yyyy-MM-dd}", "continuous");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, $"{at:HH-mm-ss}.mp4");
        }
        throw new IOException($"no free segment name for {camera} within an hour of {local:HH:mm:ss}");
    }

    private bool SegmentExists(string camera, DateTime local) =>
        ContinuousRoots.Any(root => File.Exists(Path.Combine(root, SafeName(camera),
            $"{local:yyyy-MM-dd}", "continuous", $"{local:HH-mm-ss}.mp4")));

    /// <summary>Path for a new keyframe scrub-track file starting now (creates the day dir).</summary>
    public string NewScrubPath(string camera, DateTime local)
    {
        for (int bump = 0; bump < 3600; bump++)
        {
            var at = local.AddSeconds(bump);
            if (ScrubFileExists(camera, at)) continue;
            var dir = Path.Combine(_root, SafeName(camera), $"{at:yyyy-MM-dd}", "continuous");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, $"scrub-{at:HH-mm-ss}.nkf");
        }
        throw new IOException($"no free scrub-track name for {camera} within an hour of {local:HH:mm:ss}");
    }

    private bool ScrubFileExists(string camera, DateTime local) =>
        ContinuousRoots.Any(root => File.Exists(Path.Combine(root, SafeName(camera),
            $"{local:yyyy-MM-dd}", "continuous", $"scrub-{local:HH-mm-ss}.nkf")));

    /// <summary>All scrub-track files (<c>scrub-*.nkf</c>) for one camera-day across
    /// live and archive storage, sorted chronologically by filename.</summary>
    public List<string> ListScrubFiles(string camera, string date)
    {
        if (!IsDayName(date)) return new List<string>();
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in ContinuousRoots)
        {
            var dir = Path.Combine(root, SafeName(camera), date, "continuous");
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "scrub-*.nkf"))
            {
                var name = Path.GetFileName(f);
                seen.TryAdd(name, f);
            }
        }
        return seen.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => kv.Value).ToList();
    }

    /// <summary>The live root plus the archive (when configured): everywhere
    /// continuous footage can live. The timeline reads both transparently.</summary>
    private IEnumerable<string> ContinuousRoots
    {
        get
        {
            yield return _root;
            if (_archiveRoot != null && !SamePath(_archiveRoot, _root)) yield return _archiveRoot;
        }
    }

    /// <summary>Days with continuous footage for a camera (live or archived), newest first ("yyyy-MM-dd").</summary>
    public List<string> ListContinuousDays(string camera)
    {
        lock (_daysGate)
            if (_continuousDays.TryGetValue(camera, out var c) && DateTime.UtcNow - c.At < DaysCacheTtl)
                return c.Days;

        var days = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in ContinuousRoots)
        {
            var camDir = Path.Combine(root, SafeName(camera));
            if (!Directory.Exists(camDir)) continue;
            foreach (var d in Directory.EnumerateDirectories(camDir).Select(d => Path.GetFileName(d)!))
                if (IsDayName(d) && Directory.Exists(Path.Combine(camDir, d, "continuous")))
                    days.Add(d);
        }
        var result = days.OrderByDescending(d => d).ToList();
        lock (_daysGate) _continuousDays[camera] = (result, DateTime.UtcNow);
        return result;
    }

    /// <summary>Segment files of one day (live and archived merged), oldest first:
    /// (file name, size in bytes, seconds of media). A closed segment's length is
    /// read from its MP4 header (cached by size and mtime); a file without one, still
    /// being written, or never finalized, falls back to mtime minus the start in its
    /// name. The timeline uses it to size coverage truthfully: a segment cut short
    /// (camera suspended/offline) must not claim minutes it doesn't have, or the
    /// cursor is sent past the end of the media.</summary>
    public List<(string File, long Size, double Seconds)> ListSegments(string camera, string date) =>
        ListSegments(camera, date, settle: false);

    /// <param name="settle">Save the day's lengths even when this listing read no new header.</param>
    private List<(string File, long Size, double Seconds)> ListSegments(string camera, string date, bool settle)
    {
        if (!IsDayName(date)) return new List<(string, long, double)>();
        var lengths = new DayLengths(LengthsFile(camera, date));
        bool haveDay = DateTime.TryParseExact(date, "yyyy-MM-dd", null,
            System.Globalization.DateTimeStyles.None, out var day);
        var seen = new Dictionary<string, (long Size, double Seconds)>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in ContinuousRoots)
        {
            var dir = Path.Combine(root, SafeName(camera), date, "continuous");
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*.mp4").Select(f => new FileInfo(f)))
            {
                if (!IsSegmentName(f.Name) || seen.ContainsKey(f.Name)) continue;
                double seconds = 0;
                if (SegmentHeaderSeconds(f, lengths) is { } fromHeader)
                    seconds = fromHeader;
                else if (haveDay && TimeSpan.TryParseExact(Path.GetFileNameWithoutExtension(f.Name),
                        @"hh\-mm\-ss", null, out var start))
                    seconds = Math.Max(0, (f.LastWriteTime - (day + start)).TotalSeconds);
                seen[f.Name] = (f.Length, seconds);
            }
        }
        lengths.Save(settle);
        return seen.OrderBy(kv => kv.Key)
            .Select(kv => (kv.Key, kv.Value.Size, kv.Value.Seconds)).ToList();
    }

    /// <summary>Header lengths by path, keyed on size+mtime so a grown file is re-read.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, DateTime MTime, double? Seconds)>
        _segmentSeconds = new();
    private const int SegmentSecondsCacheLimit = 20_000;

    /// <summary>Seconds in a segment's mvhd; null when it has none yet (open or unfinalized file).</summary>
    private double? SegmentHeaderSeconds(FileInfo f, DayLengths day)
    {
        // Under write (the writer flushes at least per GOP): no header length yet.
        if (DateTime.UtcNow - f.LastWriteTimeUtc < TimeSpan.FromSeconds(15)) return null;
        double? seconds;
        if (_segmentSeconds.TryGetValue(f.FullName, out var hit)
            && hit.Length == f.Length && hit.MTime == f.LastWriteTimeUtc)
        {
            seconds = hit.Seconds;
        }
        else
        {
            if (!day.TryFind(f, out seconds))
            {
                try
                {
                    using var file = FootageVault.OpenReadUnbuffered(f.FullName);
                    if (ClipLength(file) is { } s && s > 0) seconds = s;
                }
                catch (Exception ex)
                {
                    Log.Debug($"{f.FullName}: cannot read segment length: {ex.Message}");
                }
                Interlocked.Increment(ref _segmentHeaderReads);
                day.Learned = true;
            }
            if (_segmentSeconds.Count >= SegmentSecondsCacheLimit) _segmentSeconds.Clear();
            _segmentSeconds[f.FullName] = (f.Length, f.LastWriteTimeUtc, seconds);
        }
        day.Note(f, seconds);
        return seconds;
    }

    // ---- segment lengths on disk: one small file per camera and day, outside the footage tree

    private string? _lengthsDir;
    private long _segmentHeaderReads;

    /// <summary>Segment headers opened so far (the self-tests watch it).</summary>
    internal long SegmentHeaderReads => Interlocked.Read(ref _segmentHeaderReads);

    /// <summary>Keeps segment lengths in <paramref name="dir"/> so a restart does not re-read every header.</summary>
    public void UseSegmentLengthIndex(string dir) => _lengthsDir = Path.GetFullPath(dir);

    private string? LengthsFile(string camera, string date) =>
        _lengthsDir == null ? null : Path.Combine(_lengthsDir, SafeName(camera), date + ".tsv");

    /// <summary>One camera-day of saved lengths: read on the first miss, rewritten when a listing learned something.</summary>
    private sealed class DayLengths(string? file)
    {
        private Dictionary<string, (long Size, long MTime, double Seconds)>? _saved;
        private readonly List<string> _lines = new();
        public bool Learned;

        /// <summary>True when the saved file knows this exact file; seconds stay null for one without a header.</summary>
        public bool TryFind(FileInfo f, out double? seconds)
        {
            seconds = null;
            if (file == null) return false;
            _saved ??= Read(file);
            if (!_saved.TryGetValue(f.Name, out var e) || e.Size != f.Length || e.MTime != f.LastWriteTimeUtc.Ticks)
                return false;
            if (e.Seconds > 0) seconds = e.Seconds;
            return true;
        }

        /// <summary>Records one listed file; 0 seconds stands for "has no header".</summary>
        public void Note(FileInfo f, double? seconds) =>
            _lines.Add(FormattableString.Invariant($"{f.Name}\t{f.Length}\t{f.LastWriteTimeUtc.Ticks}\t{seconds ?? 0:R}"));

        public void Save(bool force)
        {
            if (file == null || !(Learned || force)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var tmp = $"{file}.{Guid.NewGuid():N}.tmp";
                File.WriteAllLines(tmp, _lines);
                File.Move(tmp, file, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Debug($"{file}: cannot save segment lengths: {ex.Message}");
            }
        }

        private static Dictionary<string, (long, long, double)> Read(string file)
        {
            var map = new Dictionary<string, (long, long, double)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                foreach (var line in File.ReadLines(file))
                {
                    var p = line.Split('\t');
                    if (p.Length == 4 && long.TryParse(p[1], out var size) && long.TryParse(p[2], out var mtime)
                        && double.TryParse(p[3], System.Globalization.NumberStyles.Float, inv, out var seconds))
                        map[p[0]] = (size, mtime, seconds);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // No file yet (a day never listed), or unreadable: the headers answer instead.
            }
            return map;
        }
    }

    /// <summary>Keeps the saved lengths complete, so a day nobody has opened yet lists fast too: shortly after start, then hourly.</summary>
    public async Task RunSegmentLengthIndexAsync(CancellationToken ct)
    {
        if (_lengthsDir == null) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            for (bool first = true; ; first = false)
            {
                try { await IndexSegmentLengthsAsync(first, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Debug($"Recordings: segment length pass failed: {Log.Flatten(ex)}");
                }
                await Task.Delay(TimeSpan.FromHours(1), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>One pass: lists every camera-day whose saved lengths are missing or out of date, and retires those of days that are gone.</summary>
    internal async Task IndexSegmentLengthsAsync(bool announce, CancellationToken ct)
    {
        if (_lengthsDir == null) return;
        var today = DateTime.Today;
        TidySegmentLengths(); // first: a day whose storage came back gets its saved lengths back before it is judged
        var todo = new HashSet<(string Camera, string Day)>();
        foreach (var root in ContinuousRoots)
            foreach (var camDir in SafeDirs(root))
                foreach (var dayDir in SafeDirs(camDir))
                {
                    var (cam, day) = (Path.GetFileName(camDir)!, Path.GetFileName(dayDir)!);
                    if (IsDayName(day) && Directory.Exists(Path.Combine(dayDir, "continuous"))
                        && !LengthsSettled(cam, day, today))
                        todo.Add((cam, day));
                }
        int past = todo.Count(t => string.CompareOrdinal(t.Day, $"{today:yyyy-MM-dd}") < 0);
        if (announce && past > 0)
            Log.Info($"Recordings: saving the segment lengths of {past} earlier camera day(s) in the background");
        foreach (var (cam, day) in todo.OrderByDescending(t => t.Day))
        {
            ct.ThrowIfCancellationRequested();
            ListSegments(cam, day, settle: true);
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    /// <summary>A past day is settled once its lengths were saved after its last segment could have closed,
    /// and after the last time files were added to or removed from its folder (an archive move, a cleanup).</summary>
    private bool LengthsSettled(string camera, string day, DateTime today)
    {
        var date = DateTime.ParseExact(day, "yyyy-MM-dd", null);
        if (date >= today) return false;
        try
        {
            var file = new FileInfo(LengthsFile(camera, day)!);
            return file.Exists && file.LastWriteTime > date.AddDays(1).AddMinutes(30)
                && ContinuousRoots.Select(root => new DirectoryInfo(Path.Combine(root, camera, day, "continuous")))
                    .All(dir => !dir.Exists || dir.LastWriteTimeUtc <= file.LastWriteTimeUtc);
        }
        catch { return false; }
    }

    /// <summary>How long saved lengths outlive their footage folder: an archive drive that is offline for a while costs nothing.</summary>
    private static readonly TimeSpan LengthsGrace = TimeSpan.FromDays(7);

    /// <summary>Saved lengths whose footage folder is missing in every root are set aside (".gone"),
    /// deleted after the grace period, and put back if the folder returns.</summary>
    private void TidySegmentLengths()
    {
        foreach (var camDir in SafeDirs(_lengthsDir!))
        {
            var cam = Path.GetFileName(camDir)!;
            foreach (var file in SafeFiles(camDir))
            {
                try
                {
                    var name = Path.GetFileName(file)!;
                    if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    {
                        // Left by a crash mid-save.
                        if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1)) File.Delete(file);
                        continue;
                    }
                    bool gone = name.EndsWith(".tsv.gone", StringComparison.OrdinalIgnoreCase);
                    if (!gone && !name.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase)) continue;
                    var day = name[..Math.Min(10, name.Length)];
                    if (!IsDayName(day)) continue;
                    bool footage = ContinuousRoots.Any(root => Directory.Exists(Path.Combine(root, cam, day, "continuous")));
                    var live = Path.Combine(camDir, day + ".tsv");
                    if (!gone && !footage)
                    {
                        File.Move(file, live + ".gone", overwrite: true);
                        File.SetLastWriteTimeUtc(live + ".gone", DateTime.UtcNow); // the grace period starts now
                    }
                    else if (gone && footage)
                    {
                        if (File.Exists(live)) File.Delete(file);
                        else File.Move(file, live);
                    }
                    else if (gone && File.GetLastWriteTimeUtc(file) < DateTime.UtcNow - LengthsGrace)
                    {
                        File.Delete(file);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Debug($"{file}: cannot tidy saved segment lengths: {ex.Message}");
                }
            }
            TryDeleteIfEmpty(camDir);
        }
    }

    /// <summary>Absolute path of one segment (live first, then archive); strict name validation (no traversal).</summary>
    public string? SegmentPath(string camera, string date, string file)
    {
        if (!IsDayName(date) || !IsSegmentName(file)) return null;
        foreach (var root in ContinuousRoots)
        {
            var path = Path.Combine(root, SafeName(camera), date, "continuous", file);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static bool IsDayName(string s) =>
        s.Length == 10 && DateTime.TryParseExact(s, "yyyy-MM-dd",
            null, System.Globalization.DateTimeStyles.None, out _);

    private static bool IsSegmentName(string s) =>
        s.Length == 12 && s.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
        && s[..8].Replace("-", "").All(char.IsAsciiDigit) && s[2] == '-' && s[5] == '-';

    // ------------------------------------------------------------------ retention

    /// <summary>
    /// One camera's storage lifecycle. Archiving is the per-camera, per-type
    /// opt-in: with <paramref name="ArchiveEvents"/>/<paramref name="ArchiveContinuous"/>
    /// (and an archive root configured), footage whose live retention window
    /// (EventDays/ContinuousDays) expires is MOVED to the archive instead of
    /// deleted, then finally deleted from the archive after
    /// <paramref name="ArchiveDeleteDays"/> (0 = never). With both flags off,
    /// EventDays/ContinuousDays delete exactly as they always have.
    /// </summary>
    public sealed record CameraStoragePolicy(int EventDays, int ContinuousDays,
        bool ArchiveEvents = false, bool ArchiveContinuous = false, int ArchiveDeleteDays = 0);

    /// <summary>Same retention window for every camera (used by tests and simple hosts).</summary>
    public void Cleanup(int retentionDays, int continuousRetentionDays) =>
        Cleanup(_ => (retentionDays, continuousRetentionDays));

    /// <summary>Delete-only cleanup (no archiving): the pre-archive signature.</summary>
    public void Cleanup(Func<string, (int EventDays, int ContinuousDays)> retentionFor) =>
        Cleanup(cam =>
        {
            var (e, c) = retentionFor(cam);
            return new CameraStoragePolicy(e, c);
        });

    /// <summary>
    /// Applies each camera's storage lifecycle: expired footage is deleted, or,
    /// for cameras with archiving enabled, moved to the archive tier and deleted
    /// from there once past the archive window. Detections and continuous footage
    /// expire independently; a date folder disappears once both halves are gone.
    /// <paramref name="policyFor"/> maps a camera storage-directory name to its policy.
    /// </summary>
    public void Cleanup(Func<string, CameraStoragePolicy> policyFor)
    {
        int events = 0, segments = 0, archivedHalves = 0, archiveDeleted = 0;

        // Measure the archive work up front (read-only pass over the same
        // conditions), so the admin's progress strip can show a real percentage
        // while folders move: a cross-volume archive of a day's footage is the
        // one retention step slow enough to watch. No archive work, no strip.
        var (planHalves, planBytes) = MeasureArchivePlan(policyFor);
        using var archTask = planHalves > 0
            ? BackgroundTasks.Begin("Archiving footage",
                $"moving {planHalves} folder(s), {SizeText(planBytes)}, to the archive", 0)
            : null;
        long movedBytes = 0;
        double lastPct = -1;
        string curItem = "";
        void OnArchiveBytes(long b)
        {
            movedBytes += b;
            double pct = planBytes > 0 ? Math.Min(100, movedBytes * 100.0 / planBytes) : 0;
            if (pct - lastPct >= 0.5) // throttle: one report per half-percent
            {
                lastPct = pct;
                archTask?.Report($"{curItem}: {SizeText(movedBytes)} of {SizeText(planBytes)}", pct);
            }
        }
        void Announce(string cam, string day)
        {
            curItem = $"{cam} · {day}";
            archTask?.Report($"{curItem}: {SizeText(movedBytes)} of {SizeText(planBytes)}");
        }

        // The live pass covers every root that holds fresh footage (main +
        // the clips tier when distinct); the archive root is handled after.
        foreach (var root in Roots.Where(r => _archiveRoot == null || !SamePath(r, _archiveRoot)))
        {
            foreach (var cameraDir in Directory.EnumerateDirectories(root))
            {
                var camName = Path.GetFileName(cameraDir)!;
                var policy = policyFor(camName);
                // Clamp to 100 years: an absurd day count (hand-edited settings/config)
                // would overflow AddDays and abort the whole pass for every camera.
                int retentionDays = Math.Min(policy.EventDays, 36500);
                int continuousRetentionDays = Math.Min(policy.ContinuousDays, 36500);
                // Archiving changes what happens at the SAME moment: when a
                // type's retention expires, its footage moves to the archive
                // instead of being deleted (retention 0 = forever = nothing
                // ever expires, so nothing archives either).
                bool archiveEvents = policy.ArchiveEvents && _archiveRoot != null;
                bool archiveCont = policy.ArchiveContinuous && _archiveRoot != null;

                var eventCutoff = DateTime.Now.Date.AddDays(-retentionDays);
                var contCutoff = DateTime.Now.Date.AddDays(-continuousRetentionDays);
                bool eventActs = retentionDays > 0;
                bool contActs = continuousRetentionDays > 0;
                // The policy this pass ACTUALLY applied, per camera. Field reports
                // of "I shortened retention and nothing was deleted" are otherwise
                // unanswerable: the number the server is using (which is not the
                // number in a config file it has not reloaded) never appeared
                // anywhere. Debug-level: hourly, one line per camera.
                Log.Debug($"Retention [{camName}]: events {(eventActs ? $"{retentionDays}d, cutoff {eventCutoff:yyyy-MM-dd}" : "forever")}" +
                          $"{(archiveEvents ? " (archive)" : "")}; " +
                          $"continuous {(contActs ? $"{continuousRetentionDays}d, cutoff {contCutoff:yyyy-MM-dd}" : "forever")}" +
                          $"{(archiveCont ? " (archive)" : "")}");

                foreach (var dayDir in Directory.EnumerateDirectories(cameraDir))
                {
                    var dayName = Path.GetFileName(dayDir)!;
                    if (!DateTime.TryParseExact(dayName, "yyyy-MM-dd",
                            null, System.Globalization.DateTimeStyles.None, out var day))
                        continue; // e.g. a pre-migration "continuous" tree, swept below
                    if (eventActs && day < eventCutoff)
                    {
                        if (archiveEvents)
                        {
                            Announce(camName, dayName);
                            archivedHalves += ArchiveEventEntries(dayDir, camName, dayName, OnArchiveBytes) ? 1 : 0;
                        }
                        else
                            events += DeleteEventEntries(dayDir);
                    }
                    if (contActs && day < contCutoff)
                    {
                        var contDir = Path.Combine(dayDir, "continuous");
                        if (archiveCont)
                        {
                            if (Directory.Exists(contDir)) Announce(camName, dayName);
                            if (Directory.Exists(contDir) && MoveTree(contDir,
                                    Path.Combine(_archiveRoot!, camName, dayName, "continuous"), OnArchiveBytes))
                                archivedHalves++;
                        }
                        else if (DeleteTree(contDir))
                        {
                            segments++;
                        }
                    }
                    TryDeleteIfEmpty(dayDir); // both halves gone: the day is done here
                }

                // Pre-migration leftovers ({camera}/continuous/{date}), only present
                // when a migration pass could not complete; expire them all the same
                // (delete-only: anything this old predates archiving entirely).
                var legacyCont = Path.Combine(cameraDir, "continuous");
                if (!archiveCont && continuousRetentionDays > 0 && Directory.Exists(legacyCont))
                {
                    foreach (var dateDir in Directory.EnumerateDirectories(legacyCont))
                    {
                        if (DateTime.TryParseExact(Path.GetFileName(dateDir), "yyyy-MM-dd",
                                null, System.Globalization.DateTimeStyles.None, out var day)
                            && day < contCutoff && DeleteTree(dateDir))
                            segments++;
                    }
                    TryDeleteIfEmpty(legacyCont);
                }
            }
        }

        archiveDeleted = CleanupArchive(policyFor);

        if (events > 0)
            Log.Info($"Events: retention removed {events} expired detection folder(s)");
        if (segments > 0)
            Log.Info($"Recordings: retention removed {segments} expired continuous day folder(s)");
        if (archivedHalves > 0)
            Log.Info($"Recordings: retention archived {archivedHalves} aged folder(s) to {_archiveRoot}");
        if (archiveDeleted > 0)
            Log.Info($"Recordings: archive retention removed {archiveDeleted} expired day folder(s)");
    }

    /// <summary>
    /// Read-only twin of the archive branches in <see cref="Cleanup"/>: counts the
    /// folder halves that WILL move to the archive this pass and sums their bytes,
    /// so the move loop can report a real percentage. Keep its conditions in
    /// lockstep with the archiving branches above.
    /// </summary>
    internal (int Halves, long Bytes) MeasureArchivePlan(Func<string, CameraStoragePolicy> policyFor)
    {
        if (_archiveRoot == null) return (0, 0);
        int halves = 0;
        long bytes = 0;
        try
        {
            foreach (var root in Roots.Where(r => !SamePath(r, _archiveRoot)))
            {
                foreach (var cameraDir in Directory.EnumerateDirectories(root))
                {
                    var policy = policyFor(Path.GetFileName(cameraDir)!);
                    int retentionDays = Math.Min(policy.EventDays, 36500);
                    int continuousRetentionDays = Math.Min(policy.ContinuousDays, 36500);
                    bool archiveEvents = policy.ArchiveEvents;
                    bool archiveCont = policy.ArchiveContinuous;
                    if (!archiveEvents && !archiveCont) continue;
                    var eventCutoff = DateTime.Now.Date.AddDays(-retentionDays);
                    var contCutoff = DateTime.Now.Date.AddDays(-continuousRetentionDays);

                    foreach (var dayDir in Directory.EnumerateDirectories(cameraDir))
                    {
                        if (!DateTime.TryParseExact(Path.GetFileName(dayDir), "yyyy-MM-dd",
                                null, System.Globalization.DateTimeStyles.None, out var day))
                            continue;
                        if (archiveEvents && retentionDays > 0 && day < eventCutoff)
                        {
                            long b = Directory.EnumerateDirectories(dayDir).Where(IsEventEntry).Sum(TreeSize);
                            if (b > 0 || Directory.EnumerateDirectories(dayDir).Any(IsEventEntry))
                            {
                                halves++;
                                bytes += b;
                            }
                        }
                        var contDir = Path.Combine(dayDir, "continuous");
                        if (archiveCont && continuousRetentionDays > 0 && day < contCutoff
                            && Directory.Exists(contDir))
                        {
                            halves++;
                            bytes += TreeSize(contDir);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Archive: cannot measure the pending work: {ex.Message}");
        }
        return (halves, bytes);
    }

    /// <summary>"512 MB" / "2.4 GB" for the progress strip.</summary>
    internal static string SizeText(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB"
        : bytes >= 1L << 20 ? $"{bytes >> 20} MB"
        : $"{Math.Max(1, bytes >> 10)} KB";

    /// <summary>Deletes archived days that have outlived their camera's archive window.</summary>
    private int CleanupArchive(Func<string, CameraStoragePolicy> policyFor)
    {
        if (_archiveRoot == null || !Directory.Exists(_archiveRoot)) return 0;
        int removed = 0;
        foreach (var cameraDir in Directory.EnumerateDirectories(_archiveRoot))
        {
            var policy = policyFor(Path.GetFileName(cameraDir)!);
            // The archive window applies even if the user has since switched
            // archiving off: footage they chose to expire should still expire.
            int deleteDays = Math.Min(policy.ArchiveDeleteDays, 36500);
            if (deleteDays <= 0) continue; // keep forever
            var cutoff = DateTime.Now.Date.AddDays(-deleteDays);
            foreach (var dayDir in Directory.EnumerateDirectories(cameraDir))
            {
                if (!DateTime.TryParseExact(Path.GetFileName(dayDir), "yyyy-MM-dd",
                        null, System.Globalization.DateTimeStyles.None, out var day) || day >= cutoff)
                    continue;
                bool any = false;
                foreach (var half in Directory.EnumerateDirectories(dayDir)
                             .Where(e => IsEventEntry(e) || Path.GetFileName(e)!.Equals("continuous", StringComparison.OrdinalIgnoreCase)))
                {
                    DropIndexEntriesUnder(half);
                    any |= DeleteTree(half);
                }
                TryDeleteIfEmpty(dayDir);
                if (any) removed++;
            }
            TryDeleteIfEmpty(cameraDir);
        }
        return removed;
    }

    /// <summary>Moves a day's event storage into the archive, keeping the index
    /// pointed at the new location so archived events stay playable.</summary>
    private bool ArchiveEventEntries(string dayDir, string camName, string dayName, Action<long>? onBytes = null)
    {
        bool any = false;
        foreach (var entry in Directory.EnumerateDirectories(dayDir))
        {
            var half = Path.GetFileName(entry)!;
            if (!IsEventEntry(entry)) continue;
            var target = Path.Combine(_archiveRoot!, camName, dayName, half);
            if (!MoveTree(entry, target, onBytes)) continue;
            any = true;
            lock (_gate)
            {
                var srcPrefix = entry + Path.DirectorySeparatorChar;
                foreach (var id in _byId.Keys.ToList())
                {
                    var dir = _byId[id].Dir;
                    if (dir.Equals(entry, StringComparison.OrdinalIgnoreCase))
                        _byId[id] = (_byId[id].Record, target);
                    else if (dir.StartsWith(srcPrefix, StringComparison.OrdinalIgnoreCase))
                        _byId[id] = (_byId[id].Record, Path.Combine(target, dir[srcPrefix.Length..]));
                }
            }
        }
        return any;
    }

    /// <summary>Forgets every indexed event living under a directory (used before
    /// an archive day is finally deleted).</summary>
    private void DropIndexEntriesUnder(string dir)
    {
        lock (_gate)
        {
            var prefix = dir + Path.DirectorySeparatorChar;
            foreach (var id in _byId
                         .Where(kv => kv.Value.Dir.Equals(dir, StringComparison.OrdinalIgnoreCase)
                                   || kv.Value.Dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                         .Select(kv => kv.Key).ToList())
                RemoveLocked(id);
        }
    }

    /// <summary>
    /// Moves a directory tree, surviving both cross-volume moves (Directory.Move
    /// can't cross filesystems, files are moved one by one instead, and File.Move
    /// handles the copy+delete) and an existing target (contents merge). True when
    /// the source is gone afterwards.
    /// </summary>
    internal static bool MoveTree(string src, string dst, Action<long>? onBytes = null)
    {
        if (!Directory.Exists(src)) return false;
        try
        {
            if (!Directory.Exists(dst))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                try
                {
                    Directory.Move(src, dst); // same volume: instant rename
                    onBytes?.Invoke(TreeSize(dst));
                    return true;
                }
                catch (IOException) { /* cross-volume or racing writer: merge below */ }
            }
            Directory.CreateDirectory(dst);
            foreach (var dir in Directory.EnumerateDirectories(src))
                MoveTree(dir, Path.Combine(dst, Path.GetFileName(dir)!), onBytes);
            foreach (var file in Directory.EnumerateFiles(src))
            {
                var target = Path.Combine(dst, Path.GetFileName(file)!);
                long len = 0;
                try { len = new FileInfo(file).Length; } catch { }
                if (File.Exists(target) && new FileInfo(target).Length == len)
                    File.Delete(file);          // archived whole by an earlier pass
                else
                    File.Move(file, target, overwrite: true); // cross-volume safe; redoes a cut-off copy
                onBytes?.Invoke(len); // per file: real progress on slow cross-volume copies
            }
            TryDeleteIfEmpty(src);
            return !Directory.Exists(src);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Archive: cannot move {src} -> {dst}: {ex.Message} (will retry next pass)");
            return false;
        }
    }

    /// <summary>Total bytes of all files under a directory (best effort, errors count 0).</summary>
    internal static long TreeSize(string dir)
    {
        long total = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                try { total += new FileInfo(f).Length; } catch { }
        }
        catch { }
        return total;
    }

    /// <summary>A day folder's event half that Neolink wrote: the detections tree or a
    /// pre-migration event folder. Retention leaves anything else in a shared root alone.</summary>
    internal static bool IsEventEntry(string entry) =>
        Path.GetFileName(entry)!.Equals("detections", StringComparison.OrdinalIgnoreCase)
        || File.Exists(Path.Combine(entry, "event.json"));

    /// <summary>
    /// Deletes a day's event storage, the detections tree plus any pre-migration
    /// event folders, dropping the index entries that pointed inside each
    /// successfully removed tree.
    /// </summary>
    private int DeleteEventEntries(string dayDir)
    {
        int removed = 0;
        foreach (var entry in Directory.EnumerateDirectories(dayDir))
        {
            if (!IsEventEntry(entry)) continue;
            if (!DeleteTree(entry)) continue;
            removed++;
            lock (_gate)
            {
                var prefix = entry + Path.DirectorySeparatorChar;
                foreach (var id in _byId
                             .Where(kv => kv.Value.Dir.Equals(entry, StringComparison.OrdinalIgnoreCase)
                                       || kv.Value.Dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                             .Select(kv => kv.Key).ToList())
                    RemoveLocked(id);
            }
        }
        return removed;
    }

    /// <summary>Total size in bytes of every file under a directory (0 on error).</summary>
    private static long DirSize(string dir)
    {
        try
        {
            long total = 0;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(f).Length; } catch { }
            }
            return total;
        }
        catch { return 0; }
    }

    /// <summary>Recursively deletes a directory; true only when it is actually gone.</summary>
    private static bool DeleteTree(string dir)
    {
        if (!Directory.Exists(dir)) return false;
        try
        {
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Retention: cannot delete expired {dir}: {ex.Message}");
            return false;
        }
    }

    private static void TryDeleteIfEmpty(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
        catch { /* somebody is writing into it: fine, it is not empty then */ }
    }

    // ------------------------------------------------------------------ layout migration

    /// <summary>
    /// One-time move from the old layout to {camera}/{date}/{detections|continuous}:
    ///   {camera}/{date}/{HHmmss-x}/       → {camera}/{date}/detections/{HHmmss-x}/
    ///   {camera}/continuous/{date}/*.mp4  → {camera}/{date}/continuous/
    /// Directory renames on the same volume, instant regardless of footage size.
    /// Idempotent: runs at every load, retrying anything a previous pass missed.
    /// </summary>
    private void MigrateLegacyLayout()
    {
        int moved = 0;
        foreach (var cameraDir in Directory.EnumerateDirectories(_root))
        {
            // Continuous first, so its date folders exist before the event pass.
            var legacyCont = Path.Combine(cameraDir, "continuous");
            if (Directory.Exists(legacyCont))
            {
                foreach (var dateDir in Directory.EnumerateDirectories(legacyCont))
                {
                    var date = Path.GetFileName(dateDir)!;
                    if (!IsDayName(date)) continue;
                    var target = Path.Combine(cameraDir, date, "continuous");
                    try
                    {
                        if (!Directory.Exists(target))
                        {
                            Directory.CreateDirectory(Path.Combine(cameraDir, date));
                            Directory.Move(dateDir, target);
                            moved++;
                        }
                        else
                        {
                            // Both layouts hold footage for this day: merge file by file.
                            foreach (var file in Directory.EnumerateFiles(dateDir))
                            {
                                var dst = Path.Combine(target, Path.GetFileName(file));
                                if (!File.Exists(dst)) { File.Move(file, dst); moved++; }
                            }
                            TryDeleteIfEmpty(dateDir);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn($"Recordings: cannot migrate {dateDir}: {ex.Message}");
                    }
                }
                TryDeleteIfEmpty(legacyCont);
            }

            foreach (var dayDir in Directory.EnumerateDirectories(cameraDir))
            {
                if (!IsDayName(Path.GetFileName(dayDir)!)) continue;
                foreach (var entry in Directory.EnumerateDirectories(dayDir))
                {
                    var name = Path.GetFileName(entry)!;
                    if (name is "detections" or "continuous") continue;
                    // Only recognizable event folders are touched; anything else stays put.
                    if (!File.Exists(Path.Combine(entry, "event.json"))) continue;
                    var target = Path.Combine(dayDir, "detections", name);
                    try
                    {
                        Directory.CreateDirectory(Path.Combine(dayDir, "detections"));
                        if (!Directory.Exists(target))
                        {
                            Directory.Move(entry, target);
                            moved++;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn($"Events: cannot migrate {entry}: {ex.Message}");
                    }
                }
            }
        }
        if (moved > 0)
            Log.Info($"Recordings: migrated {moved} folder(s)/file(s) to the " +
                     "{camera}/{date}/{detections|continuous} layout");
    }

    // ------------------------------------------------------------------ disk pressure

    /// <summary>Pass cadence while every volume has room, and right after a pass that freed footage.</summary>
    internal static TimeSpan PressurePeriod = TimeSpan.FromSeconds(30);
    internal static TimeSpan PressureRecheck = TimeSpan.FromSeconds(5);
    /// <summary>A segment written this recently is the recorder's open file: never freed.</summary>
    internal static TimeSpan OpenSegmentGrace = TimeSpan.FromMinutes(2);

    /// <summary>How long a limit pass waits for the filesystem to report freed space before it is judged.</summary>
    internal static TimeSpan LimitSettle = TimeSpan.FromSeconds(45);
    /// <summary>Limit passes freeing less than this are not judged: new recording would swamp them, and a full pass always frees more.</summary>
    internal static long LimitCheckMinBytes = 2L << 30;

    /// <summary>Pause after the Nth failed judgement in a row: 1, 2, 4, 8, 16, then 24 hours.</summary>
    internal static TimeSpan LimitPauseLength(int streak) => TimeSpan.FromHours(Math.Min(24, 1 << Math.Clamp(streak - 1, 0, 5)));

    /// <summary>Roots whose limit pass freed space that did not come back (snapshots): paused until then.</summary>
    private readonly Dictionary<string, DateTime> _limitPausedUntil = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _limitWarned = new(StringComparer.OrdinalIgnoreCase); // one warning per startup
    private readonly Dictionary<string, (long FreeBefore, long Bytes, DateTime At)> _limitCheck = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _limitPauseStreak = new(StringComparer.OrdinalIgnoreCase);
    private bool _limitUnmetWarned;

    /// <summary>What one pressure pass freed from one root.</summary>
    public sealed record PressureRelief(int Segments, int Events, int ArchivedHalves, long Bytes)
    {
        public bool Any => Bytes > 0 || Segments + Events + ArchivedHalves > 0;

        public PressureRelief Plus(PressureRelief o) =>
            new(Segments + o.Segments, Events + o.Events, ArchivedHalves + o.ArchivedHalves, Bytes + o.Bytes);
    }

    /// <summary>recording.delete_oldest_when_full: every 30 s, a root whose volume is
    /// under the free-space floor has its oldest footage freed back to the target.</summary>
    public async Task RunDiskPressureAsync(StorageLocations storage, Func<string, CameraStoragePolicy> policyFor, CancellationToken ct)
    {
        var stuck = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!ct.IsCancellationRequested)
        {
            bool freed = false;
            try { freed = RelievePressure(storage, policyFor, stuck); }
            catch (Exception ex) { Log.Warn($"Storage: disk-pressure pass failed: {Log.Flatten(ex)}"); }
            try { await Task.Delay(freed ? PressureRecheck : PressurePeriod, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One pass over every root; true when footage was freed. <paramref name="stuck"/>
    /// remembers roots that are low with nothing left to free, so that warning logs once.</summary>
    internal bool RelievePressure(StorageLocations storage, Func<string, CameraStoragePolicy> policyFor, HashSet<string> stuck)
    {
        bool any = false;
        var lowAndEmpty = new List<(string Root, long Free)>();
        // The archive is never rolled: footage there was kept on purpose, and nothing records to it.
        foreach (var root in Roots.Where(r => _archiveRoot == null || !SamePath(r, _archiveRoot)))
        {
            // Judge the last limit pass once the filesystem has had time to report the space.
            bool settling = false;
            if (_limitCheck.TryGetValue(root, out var chk))
            {
                if (DateTime.UtcNow - chk.At > LimitSettle * 10 + TimeSpan.FromMinutes(10)) _limitCheck.Remove(root); // too old to judge fairly
                else if (DateTime.UtcNow - chk.At < LimitSettle) settling = true;
                else if (storage.LimitPressure(root) is { } seen)
                {
                    _limitCheck.Remove(root);
                    if (seen.Free - chk.FreeBefore < chk.Bytes / 2)
                    {
                        int streak = _limitPauseStreak[root] = _limitPauseStreak.GetValueOrDefault(root) + 1;
                        var pause = LimitPauseLength(streak);
                        _limitPausedUntil[root] = DateTime.UtcNow + pause;
                        Log.Warn($"Storage: freed {SizeText(chk.Bytes)} on {storage.LabelFor(root)} but only {SizeText(Math.Max(0, seen.Free - chk.FreeBefore))} came back (snapshots?); the disk limit pauses for {pause.TotalHours:0} h");
                    }
                    else _limitPauseStreak.Remove(root);
                }
            }
            var p = storage.Pressure(root);
            var lim = storage.LimitPressure(root);
            bool belowFloor = p is { } pf && pf.Free < pf.LowWater;
            bool paused = _limitPausedUntil.TryGetValue(root, out var until) && DateTime.UtcNow < until;
            if (lim != null) storage.LimitPaused = paused;
            if (paused) storage.LimitUnmet = false;
            bool belowLimit = lim is { } lf && lf.Free < lf.LowWater && !paused && !settling;
            if (!belowFloor && !belowLimit)
            {
                stuck.Remove(root);
                if (lim is { } ok && ok.Free >= ok.LowWater)
                {
                    storage.LimitUnmet = false;
                    _limitUnmetWarned = false;
                    _limitPauseStreak.Remove(root);
                }
                continue;
            }
            // Early archiving only helps when the archive is a different volume, and each move
            // must leave it above its own floor, or the move just shifts the shortage.
            Func<long, bool>? archiveCanTake = _archiveRoot == null || storage.LooksSameVolume(root, _archiveRoot)
                ? null
                : bytes => storage.Pressure(_archiveRoot) is { } a && a.Free - bytes >= a.LowWater;
            long wasFree = p?.Free ?? lim?.Free ?? 0;
            var relief = new PressureRelief(0, 0, 0, 0);
            if (belowFloor)
            {
                var fp = p!.Value;
                relief = FreeOldest(root, fp.Target - fp.Free,
                    () => storage.Pressure(root) is { } now && now.Free >= fp.Target, policyFor, archiveCanTake);
            }
            if (!settling && storage.LimitPressure(root) is { } lp && lp.Free < lp.LowWater && !paused)
            {
                if (_limitWarned.Add(root))
                    Log.Warn($"Storage: {storage.LabelFor(root)} is over the {storage.DiskLimitPercent}% limit; freeing about {SizeText(lp.Target - lp.Free)} of the oldest footage");
                var keepFrom = DateTime.Now.AddDays(-1).ToString("yyyy-MM-dd");
                var lr = FreeOldest(root, lp.Target - lp.Free,
                    () => storage.LimitPressure(root) is { } now && now.Free >= lp.Target, policyFor, archiveCanTake, keepFrom);
                if (lr.Bytes >= LimitCheckMinBytes) _limitCheck[root] = (lp.Free, lr.Bytes, DateTime.UtcNow);
                bool unmet = lr.Bytes < lp.Target - lp.Free
                             && storage.LimitPressure(root) is { } still && still.Free < still.LowWater;
                if (unmet && !_limitUnmetWarned)
                {
                    Log.Warn($"Storage: the {storage.DiskLimitPercent}% limit on {storage.LabelFor(root)} can't be met: nothing older than yesterday is left to free there; recording continues");
                    _limitUnmetWarned = true;
                }
                storage.LimitUnmet = unmet;
                relief = relief.Plus(lr);
            }
            if (relief.Any)
            {
                any = true;
                stuck.Remove(root);
                Log.Info($"Storage: {storage.LabelFor(root)} was down to {SizeText(wasFree)} free; freed {SizeText(relief.Bytes)} of the oldest footage " +
                         $"({relief.Segments} 24/7 segment(s), {relief.Events} event(s)" +
                         $"{(relief.ArchivedHalves > 0 ? $", {relief.ArchivedHalves} folder(s) moved to the archive" : "")}), " +
                         $"now {SizeText(storage.Pressure(root)?.Free ?? 0)} free");
            }
            else if (belowFloor)
                lowAndEmpty.Add((root, p!.Value.Free));
        }
        // Warn once per episode, and not when another root on the same volume made the room.
        foreach (var (root, free) in lowAndEmpty)
        {
            if (storage.Pressure(root) is { } now && now.Free >= now.LowWater)
                stuck.Remove(root);
            else if (stuck.Add(root))
                Log.Warn($"Storage: {storage.LabelFor(root)} is down to {SizeText(free)} free and holds nothing older to free; " +
                         $"recording there stops below {SizeText(StorageLocations.MinFreeBytes)}");
        }
        return any;
    }

    /// <summary>Frees the oldest footage under <paramref name="root"/> (oldest day first; 24/7 segments before
    /// events) until <paramref name="need"/> bytes are gone or <paramref name="satisfied"/>, whichever comes first.
    /// Days from <paramref name="keepFrom"/> on are never taken.</summary>
    internal PressureRelief FreeOldest(string root, long need, Func<bool> satisfied,
        Func<string, CameraStoragePolicy> policyFor, Func<long, bool>? archiveCanTake, string? keepFrom = null)
    {
        int segments = 0, events = 0, archived = 0;
        long freed = 0;
        bool Done() => freed >= need || satisfied();
        if (_archiveRoot == null || SamePath(root, _archiveRoot)) archiveCanTake = null;
        var openSince = DateTime.UtcNow - OpenSegmentGrace;
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var exhausted = new HashSet<string>(StringComparer.Ordinal); // days with nothing left we may free

        while (!Done())
        {
            // The oldest day holding footage under this root, with every camera that has it.
            string? day = null;
            var dayDirs = new List<(string Camera, string Dir)>();
            foreach (var cameraDir in SafeDirs(root))
            {
                foreach (var dayDir in SafeDirs(cameraDir))
                {
                    var name = Path.GetFileName(dayDir)!;
                    if (exhausted.Contains(name) || !IsDayName(name)) continue;
                    if (keepFrom != null && string.CompareOrdinal(name, keepFrom) >= 0) continue; // the limit never takes recent days
                    int cmp = day == null ? -1 : string.CompareOrdinal(name, day);
                    if (cmp > 0 || !HasFootage(dayDir)) continue;
                    if (cmp < 0)
                    {
                        day = name;
                        dayDirs.Clear();
                    }
                    dayDirs.Add((Path.GetFileName(cameraDir)!, dayDir));
                }
            }
            if (day == null) break;
            long before = freed;

            // 24/7 footage first: this day's segments of every camera, merged oldest first.
            var files = new List<string>();
            foreach (var (camera, dayDir) in dayDirs)
            {
                var contDir = Path.Combine(dayDir, "continuous");
                if (!Directory.Exists(contDir)) continue;
                var segs = SafeFiles(contDir);
                // Archive-on camera: move the half, unless a segment in it is still being written
                // (the move would take the open file) or the archive cannot hold it.
                if (!Done() && archiveCanTake != null && policyFor(camera).ArchiveContinuous
                    && !segs.Any(f => LastWriteUtc(f) > openSince) && archiveCanTake(TreeSize(contDir)))
                {
                    if (MoveTree(contDir, Path.Combine(_archiveRoot!, camera, day, "continuous"), b => freed += b))
                        archived++;
                    else
                        files.AddRange(SafeFiles(contDir)); // whatever the failed move left behind
                }
                else
                    files.AddRange(segs);
            }
            foreach (var file in files.OrderBy(Path.GetFileName, StringComparer.Ordinal))
            {
                if (Done()) break;
                try
                {
                    var info = new FileInfo(file);
                    if (info.LastWriteTimeUtc > openSince) continue; // the recorder's open segment
                    long len = info.Length;
                    info.Delete();
                    freed += len;
                    segments++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn($"Storage: cannot delete {file}: {ex.Message}");
                }
            }

            // Then this day's events, oldest first; the index knows which are still being written.
            if (!Done())
            {
                foreach (var (camera, dayDir) in dayDirs)
                {
                    if (!Done() && archiveCanTake != null && policyFor(camera).ArchiveEvents && !HasOngoingUnder(dayDir)
                        && archiveCanTake(SafeDirs(dayDir).Where(IsEventEntry).Sum(TreeSize))
                        && ArchiveEventEntries(dayDir, camera, day, b => freed += b))
                        archived++;
                }
                List<string> ids;
                lock (_gate)
                {
                    ids = _byId
                        .Where(kv => !kv.Value.Record.Ongoing && dayDirs.Any(d =>
                            kv.Value.Dir.StartsWith(d.Dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                        .OrderBy(kv => kv.Value.Record.StartUtc)
                        .Select(kv => kv.Key)
                        .ToList();
                }
                foreach (var id in ids)
                {
                    if (Done()) break;
                    long size = EventSize(id);
                    if (!DeleteEvent(id)) continue;
                    freed += size;
                    events++;
                }
            }

            // Tidy emptied folders, except today's: a recorder may have just made one for its next segment.
            if (day != today)
            {
                foreach (var (_, dayDir) in dayDirs)
                {
                    TryDeleteIfEmpty(Path.Combine(dayDir, "continuous"));
                    TryDeleteIfEmpty(Path.Combine(dayDir, "detections"));
                    TryDeleteIfEmpty(dayDir);
                }
            }
            if (freed == before) exhausted.Add(day); // only the open segment, ongoing events or foreign files left
        }
        return new PressureRelief(segments, events, archived, freed);
    }

    /// <summary>A day folder with a half Neolink wrote (detections, a legacy event folder, or continuous).</summary>
    private static bool HasFootage(string dayDir) =>
        SafeDirs(dayDir).Any(e => IsEventEntry(e)
            || Path.GetFileName(e)!.Equals("continuous", StringComparison.OrdinalIgnoreCase));

    private bool HasOngoingUnder(string dayDir)
    {
        var prefix = dayDir + Path.DirectorySeparatorChar;
        lock (_gate)
            return _byId.Values.Any(e => e.Record.Ongoing && e.Dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static DateTime LastWriteUtc(string file)
    {
        try { return File.GetLastWriteTimeUtc(file); }
        catch { return DateTime.MaxValue; } // unreadable: treat as live, leave it
    }

    private static List<string> SafeDirs(string dir)
    {
        try { return Directory.EnumerateDirectories(dir).ToList(); }
        catch { return new List<string>(); }
    }

    private static List<string> SafeFiles(string dir)
    {
        try { return Directory.EnumerateFiles(dir).ToList(); }
        catch { return new List<string>(); }
    }

    /// <summary>Runs retention cleanup once at start and then hourly.</summary>
    public async Task RunRetentionAsync(Func<string, CameraStoragePolicy> policyFor, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { Cleanup(policyFor); }
            catch (Exception ex) { Log.Warn($"Events: retention pass failed: {Log.Flatten(ex)}"); }
            try { await Task.Delay(TimeSpan.FromHours(1), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Camera name → its storage-directory name (invalid filename chars replaced).</summary>
    public static string SafeName(string name)
    {
        // "." and ".." are folders of their own; Windows also drops trailing dots and spaces.
        if (name is "." or ".." || (OperatingSystem.IsWindows() && name.All(c => c is '.' or ' ')))
            return new string('_', name.Length);
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}
