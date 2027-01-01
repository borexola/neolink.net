// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Neolink.Media;
using Neolink.Streaming;

namespace Neolink.Recording;

/// <summary>Codec configuration required by WebCodecs (<see cref="Description"/>) and
/// MSE fallback (<see cref="InitSegment"/>) to decode scrub-track keyframes.</summary>
public sealed record ScrubCodecConfig(
    VideoCodec Codec,
    string CodecString,
    byte[] Description,
    byte[] InitSegment,
    uint Width,
    uint Height,
    string Fingerprint);

/// <summary>A single keyframe sample ready to send over the timeline scrub WebSocket.</summary>
public sealed record ScrubFrameResult(
    ScrubCodecConfig Config,
    byte[] Sample,
    double TimeSeconds,
    string FrameKey);

/// <summary>Result of a non-blocking scrub lookup: either a ready frame, an active
/// background index build with progress percent (0..100), or a genuine gap.</summary>
public readonly record struct ScrubLookupResult(
    ScrubFrameResult? Frame,
    bool Indexing,
    int IndexPct);

/// <summary>Progress snapshot emitted while building a camera-day scrub index.</summary>
public readonly record struct ScrubIndexUpdate(
    string Camera,
    string Date,
    int Pct,
    bool Ready);

/// <summary>
/// Binary keyframe scrub-track format (<c>scrub-HH-mm-ss.nkf</c>) and lookup helpers.
///
/// Layout (stored through <see cref="FootageVault"/> so encryption at rest works
/// identically to MP4 segments):
///   12-byte header: "NLNKSCRB" (8 B) | version u16 LE (1) | reserved u16 LE (0)
///   sequential records: type u8 | payloadLen u32 LE | payload
///     type 1 (Config):   codec u8 (1=H264, 2=H265) | width u16 | height u16 |
///                        spsLen u16 + sps | ppsLen u16 + pps | vpsLen u16 + vps
///     type 2 (Keyframe): timeOfDayMs u32 | sampleLen u32 + AVCC/HVCC keyframe bytes
/// </summary>
internal static class ScrubFileFormat
{
    public static readonly byte[] Magic = "NLNKSCRB"u8.ToArray();
    public const ushort Version = 1;
    public const int HeaderLen = 12;
    public const byte TypeConfig = 1;
    public const byte TypeKeyframe = 2;

    public static ScrubCodecConfig BuildConfig(VideoCodec codec, uint width, uint height,
        byte[] sps, byte[] pps, byte[]? vps)
    {
        if (width == 0 || height == 0)
            H26x.TryGetDimensions(codec, sps, out width, out height);
        var desc = FMp4.BuildCodecConfig(codec, sps, pps, vps);
        var codecStr = FMp4.CodecString(codec, sps);
        var init = FMp4.BuildInit(codec, sps, pps, vps, width, height);
        Span<byte> meta = stackalloc byte[5];
        meta[0] = (byte)codec;
        BinaryPrimitives.WriteUInt16LittleEndian(meta[1..], (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(meta[3..], (ushort)height);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(meta);
        sha.AppendData(desc);
        var fp = Convert.ToHexString(sha.GetHashAndReset().AsSpan(0, 12));
        return new ScrubCodecConfig(codec, codecStr, desc, init, width, height, fp);
    }

    public static byte[] EncodeConfigPayload(VideoCodec codec, uint width, uint height,
        byte[] sps, byte[] pps, byte[]? vps)
    {
        int vpsLen = vps?.Length ?? 0;
        var buf = new byte[1 + 2 + 2 + 2 + sps.Length + 2 + pps.Length + 2 + vpsLen];
        int p = 0;
        buf[p++] = codec == VideoCodec.H265 ? (byte)2 : (byte)1;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(p), (ushort)width); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(p), (ushort)height); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(p), (ushort)sps.Length); p += 2;
        sps.CopyTo(buf, p); p += sps.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(p), (ushort)pps.Length); p += 2;
        pps.CopyTo(buf, p); p += pps.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(p), (ushort)vpsLen); p += 2;
        if (vps != null && vpsLen > 0) vps.CopyTo(buf, p);
        return buf;
    }

    public static ScrubCodecConfig? DecodeConfigPayload(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 11) return null;
        int p = 0;
        var codec = payload[p++] == 2 ? VideoCodec.H265 : VideoCodec.H264;
        uint width = BinaryPrimitives.ReadUInt16LittleEndian(payload[p..]); p += 2;
        uint height = BinaryPrimitives.ReadUInt16LittleEndian(payload[p..]); p += 2;
        int spsLen = BinaryPrimitives.ReadUInt16LittleEndian(payload[p..]); p += 2;
        if (p + spsLen + 2 > payload.Length) return null;
        var sps = payload.Slice(p, spsLen).ToArray(); p += spsLen;
        int ppsLen = BinaryPrimitives.ReadUInt16LittleEndian(payload[p..]); p += 2;
        if (p + ppsLen + 2 > payload.Length) return null;
        var pps = payload.Slice(p, ppsLen).ToArray(); p += ppsLen;
        int vpsLen = BinaryPrimitives.ReadUInt16LittleEndian(payload[p..]); p += 2;
        if (p + vpsLen > payload.Length) return null;
        byte[]? vps = vpsLen > 0 ? payload.Slice(p, vpsLen).ToArray() : null;
        return BuildConfig(codec, width, height, sps, pps, vps);
    }

    /// <summary>Finds the nearest entry in a time-sorted list, preferring the closest keyframe
    /// at or before <paramref name="targetMs"/> (or slightly after at the start of coverage).</summary>
    public static int FindNearestIndex<T>(IReadOnlyList<T> items, Func<T, uint> timeOf, uint targetMs, uint maxDistMs)
    {
        int n = items.Count;
        if (n == 0) return -1;
        int lo = 0, hi = n - 1, bestBefore = -1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            uint t = timeOf(items[mid]);
            if (t <= targetMs)
            {
                bestBefore = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        int after = bestBefore + 1;
        uint distBefore = bestBefore >= 0 ? targetMs - timeOf(items[bestBefore]) : uint.MaxValue;
        uint distAfter = after < n ? timeOf(items[after]) - targetMs : uint.MaxValue;

        int picked;
        if (bestBefore >= 0 && distBefore <= maxDistMs)
            picked = (after < n && distAfter < 1500 && distAfter < distBefore) ? after : bestBefore;
        else if (after < n && distAfter <= Math.Min(maxDistMs, 2500u))
            picked = after;
        else if (bestBefore >= 0 && distBefore <= maxDistMs)
            picked = bestBefore;
        else if (after < n && distAfter <= maxDistMs)
            picked = after;
        else
            return -1;
        return picked;
    }

    public static bool ReadExactOrEnd(Stream s, Span<byte> buf)
    {
        int total = 0;
        while (total < buf.Length)
        {
            int n = s.Read(buf[total..]);
            if (n == 0) return false;
            total += n;
        }
        return true;
    }

    public static byte[] ExtractKeyframeSample(VideoCodec codec, byte[] annexB)
    {
        var units = FMp4.SplitAccessUnitsRaw(codec, annexB);
        foreach (var u in units.Units)
        {
            if (!u.Keyframe) continue;
            var w = new Mp4Writer(u.SampleBytes);
            FMp4.WriteSample(w, units, u);
            return w.Detach();
        }
        return FMp4.AnnexBToSample(codec, annexB);
    }
}

/// <summary>
/// Sidecar index file (<c>scrub-HH-mm-ss.nkfi</c>) stored alongside each closed
/// <c>.nkf</c> file so reloading a 2 GB day track takes ~2 ms instead of rescanning
/// tens of thousands of keyframes over disk/NFS.
///
/// Layout (stored through <see cref="FootageVault"/>):
///   28-byte header: "NLNKSCRI" (8 B) | version u16 LE (1) | reserved u16 LE (0) |
///                   sourceLen i64 LE | sourceMtimeTicks i64 LE
///   configCount u16 LE, followed by configCount * (payloadLen u32 LE + raw config payload)
///   entryCount  u32 LE, followed by entryCount  * (timeMs u32 | offset i64 | len u32 | cfgIdx u16)
/// </summary>
internal static class ScrubIndexFile
{
    public static readonly byte[] Magic = "NLNKSCRI"u8.ToArray();
    public const ushort Version = 1;
    public const int HeaderLen = 28;
    public const int EntryLen = 18;

    public readonly record struct RawEntry(uint TimeMs, long SampleOffset, int SampleLen, int ConfigIdx);

    public static string IndexPathFor(string nkfPath) => nkfPath + "i"; // .nkf -> .nkfi

    public static void WriteAtomic(string nkfPath, long sourceLen, long sourceMtimeTicks,
        IReadOnlyList<byte[]> configPayloads, IReadOnlyList<RawEntry> entries)
    {
        if (configPayloads.Count == 0 || entries.Count == 0) return;
        string idxPath = IndexPathFor(nkfPath);
        string tmpPath = idxPath + ".tmp";
        try
        {
            using (var s = FootageVault.Create(tmpPath))
            {
                Span<byte> hdr = stackalloc byte[HeaderLen];
                Magic.CopyTo(hdr);
                BinaryPrimitives.WriteUInt16LittleEndian(hdr[8..], Version);
                BinaryPrimitives.WriteUInt16LittleEndian(hdr[10..], 0);
                BinaryPrimitives.WriteInt64LittleEndian(hdr[12..], sourceLen);
                BinaryPrimitives.WriteInt64LittleEndian(hdr[20..], sourceMtimeTicks);
                s.Write(hdr);

                Span<byte> u16 = stackalloc byte[2];
                Span<byte> u32 = stackalloc byte[4];
                BinaryPrimitives.WriteUInt16LittleEndian(u16, (ushort)configPayloads.Count);
                s.Write(u16);
                foreach (var cfg in configPayloads)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(u32, (uint)cfg.Length);
                    s.Write(u32);
                    s.Write(cfg);
                }

                BinaryPrimitives.WriteUInt32LittleEndian(u32, (uint)entries.Count);
                s.Write(u32);
                Span<byte> ent = stackalloc byte[EntryLen];
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    BinaryPrimitives.WriteUInt32LittleEndian(ent, e.TimeMs);
                    BinaryPrimitives.WriteInt64LittleEndian(ent[4..], e.SampleOffset);
                    BinaryPrimitives.WriteUInt32LittleEndian(ent[12..], (uint)e.SampleLen);
                    BinaryPrimitives.WriteUInt16LittleEndian(ent[16..], (ushort)e.ConfigIdx);
                    s.Write(ent);
                }
                s.Flush();
            }
            File.Move(tmpPath, idxPath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Debug($"{idxPath}: scrub index write skipped: {ex.Message}");
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
        }
    }

    public static bool TryRead(string nkfPath, long expectedLen, long expectedMtimeTicks,
        out List<ScrubCodecConfig> configs, out List<RawEntry> entries)
    {
        configs = new List<ScrubCodecConfig>();
        entries = new List<RawEntry>();
        string idxPath = IndexPathFor(nkfPath);
        if (!File.Exists(idxPath)) return false;
        try
        {
            using var s = FootageVault.OpenRead(idxPath);
            Span<byte> hdr = stackalloc byte[HeaderLen];
            if (!ScrubFileFormat.ReadExactOrEnd(s, hdr)) return false;
            if (!hdr[..8].SequenceEqual(Magic)) return false;
            if (BinaryPrimitives.ReadUInt16LittleEndian(hdr[8..]) != Version) return false;
            long srcLen = BinaryPrimitives.ReadInt64LittleEndian(hdr[12..]);
            long srcMtime = BinaryPrimitives.ReadInt64LittleEndian(hdr[20..]);
            if (srcLen != expectedLen || srcMtime != expectedMtimeTicks) return false;

            Span<byte> u16 = stackalloc byte[2];
            Span<byte> u32 = stackalloc byte[4];
            if (!ScrubFileFormat.ReadExactOrEnd(s, u16)) return false;
            int cfgCount = BinaryPrimitives.ReadUInt16LittleEndian(u16);
            if (cfgCount <= 0 || cfgCount > 4096) return false;
            for (int i = 0; i < cfgCount; i++)
            {
                if (!ScrubFileFormat.ReadExactOrEnd(s, u32)) return false;
                uint len = BinaryPrimitives.ReadUInt32LittleEndian(u32);
                if (len < 11 || len > 1024 * 1024) return false;
                var buf = new byte[len];
                if (!ScrubFileFormat.ReadExactOrEnd(s, buf)) return false;
                var cfg = ScrubFileFormat.DecodeConfigPayload(buf);
                if (cfg == null) return false;
                configs.Add(cfg);
            }

            if (!ScrubFileFormat.ReadExactOrEnd(s, u32)) return false;
            uint entCount = BinaryPrimitives.ReadUInt32LittleEndian(u32);
            if (entCount > 2_000_000) return false;
            entries.Capacity = (int)entCount;
            Span<byte> ent = stackalloc byte[EntryLen];
            for (uint i = 0; i < entCount; i++)
            {
                if (!ScrubFileFormat.ReadExactOrEnd(s, ent)) return false;
                uint timeMs = BinaryPrimitives.ReadUInt32LittleEndian(ent);
                long offset = BinaryPrimitives.ReadInt64LittleEndian(ent[4..]);
                uint sampleLen = BinaryPrimitives.ReadUInt32LittleEndian(ent[12..]);
                int cfgIdx = BinaryPrimitives.ReadUInt16LittleEndian(ent[16..]);
                if (cfgIdx >= configs.Count || offset < 0 || sampleLen > 16 * 1024 * 1024) return false;
                entries.Add(new RawEntry(timeMs, offset, (int)sampleLen, cfgIdx));
            }
            return entries.Count > 0;
        }
        catch (Exception ex)
        {
            Log.Debug($"{idxPath}: scrub index read skipped: {ex.Message}");
            return false;
        }
    }
}

/// <summary>
/// Writes sub-stream keyframes asynchronously to <c>scrub-HH-mm-ss.nkf</c> on a dedicated
/// low-priority thread and serves live frames from the still-open file.
/// </summary>
public sealed class ScrubTrackWriter : IDisposable
{
    private const long QueueBudgetBytes = 4 * 1024 * 1024;
    private const long FirstRetryMs = 60_000, MaxRetryMs = 600_000;
    private readonly string _camera;
    private readonly EventStore _store;
    private readonly ScrubTrackStore? _registry;
    private readonly int _minIntervalMs;

    private readonly record struct QueueItem(
        DateTime LocalNow, uint TimeMs, VideoCodec Codec,
        byte[] Sps, byte[] Pps, byte[]? Vps, uint Width, uint Height, byte[] Sample);

    private readonly record struct LiveEntry(uint TimeMs, long SampleOffset, int SampleLen, int ConfigIdx);

    private readonly BlockingCollection<QueueItem> _queue = new();
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _streamGate = new();
    private readonly List<ScrubCodecConfig> _configs = new();
    private readonly List<byte[]> _configPayloads = new();
    private readonly List<LiveEntry> _entries = new();

    private Stream? _stream;
    private string? _activePath;
    private string? _activeDateStr;
    private DateTime _activeDay;
    private long _writePos;
    private string? _lastConfigKey;

    private long _queuedBytes;
    private long _lastEnqueuedMs = -10_000;
    private long _retryAt = long.MinValue;
    internal Func<long> TickNow { get; init; } = () => Environment.TickCount64;
    internal Func<string, Stream> CreateTrack { get; init; } = FootageVault.CreateNew;
    private DateTime _lastEnqueuedDay;
    private bool _dropping;
    private volatile bool _disposed;

    public ScrubTrackWriter(string camera, EventStore store, ScrubTrackStore? registry = null, int minIntervalMs = 3000)
    {
        _camera = camera;
        _store = store;
        _registry = registry;
        _minIntervalMs = Math.Max(0, minIntervalMs);
        _registry?.RegisterWriter(_camera, this);
        new Thread(WriteLoop)
        {
            IsBackground = true,
            Name = $"scrub-writer-{camera}",
            Priority = ThreadPriority.BelowNormal,
        }.Start();
    }

    internal string? ActivePath
    {
        get { lock (_streamGate) return _activePath; }
    }

    public Task Completion => _done.Task;

    /// <summary>Enqueues a keyframe from <paramref name="hub"/> for scrub-track persistence.
    /// Never blocks on disk I/O.</summary>
    public void Enqueue(HubVideo v, IStreamHub hub, DateTime localNow)
    {
        if (_disposed || !v.Keyframe) return;
        long tick = TickNow();
        if (tick < Volatile.Read(ref _retryAt)) return;
        // The keyframe's own parameters: at a resolution change the hub may already hold the next set.
        var own = v.Params ?? (hub.Codec is { } hc && hub.Sps is { } hs && hub.Pps is { } hp
            ? new VideoParams(hc, hs, hp, hub.Vps, hub.Width, hub.Height) : null);
        if (own is not { Sps.Length: > 0, Pps.Length: > 0 }) return;
        var codec = own.Codec;

        if (localNow.Date == _lastEnqueuedDay && _minIntervalMs > 0 && tick - _lastEnqueuedMs < _minIntervalMs)
            return;

        var sample = ScrubFileFormat.ExtractKeyframeSample(codec, v.AnnexB);
        if (sample.Length == 0) return;

        long queued = Interlocked.Read(ref _queuedBytes);
        if (queued + sample.Length > QueueBudgetBytes)
        {
            if (!_dropping)
            {
                _dropping = true;
                Log.Warn($"{_camera}: scrub writer queue full; dropping keyframes until disk catches up");
            }
            return;
        }
        _dropping = false;
        _lastEnqueuedMs = tick;
        _lastEnqueuedDay = localNow.Date;

        uint timeMs = (uint)Math.Clamp((long)Math.Round(localNow.TimeOfDay.TotalMilliseconds), 0, 86_399_999);
        Interlocked.Add(ref _queuedBytes, sample.Length);
        try
        {
            _queue.Add(new QueueItem(localNow, timeMs, codec, own.Sps, own.Pps, own.Vps, own.Width, own.Height, sample));
        }
        catch (InvalidOperationException)
        {
            Interlocked.Add(ref _queuedBytes, -sample.Length);
        }
    }

    /// <summary>Looks up and reads a keyframe directly from the active open scrub file.</summary>
    public bool TryFindLiveFrame(string date, uint targetMs, uint maxDistMs, out ScrubFrameResult? result)
    {
        result = null;
        lock (_streamGate)
        {
            if (_stream == null || _activeDateStr != date || _entries.Count == 0) return false;
            int idx = ScrubFileFormat.FindNearestIndex(_entries, static e => e.TimeMs, targetMs, maxDistMs);
            if (idx < 0) return false;

            var entry = _entries[idx];
            var cfg = _configs[entry.ConfigIdx];
            var buf = new byte[entry.SampleLen];
            try
            {
                _stream.Position = entry.SampleOffset;
                if (!ScrubFileFormat.ReadExactOrEnd(_stream, buf)) return false;
            }
            finally
            {
                _stream.Position = _writePos;
            }
            result = new ScrubFrameResult(cfg, buf, entry.TimeMs / 1000.0, $"live:{_activePath}:{entry.SampleOffset}");
            return true;
        }
    }

    private void WriteLoop()
    {
        long retryMs = 0;
        try
        {
            foreach (var item in _queue.GetConsumingEnumerable())
            {
                Interlocked.Add(ref _queuedBytes, -item.Sample.Length);
                if (TickNow() < Volatile.Read(ref _retryAt)) continue;
                try
                {
                    WriteItem(item);
                    if (retryMs != 0)
                    {
                        retryMs = 0;
                        Volatile.Write(ref _retryAt, long.MinValue);
                        Log.Info($"{_camera}: scrub-track writing resumed");
                    }
                }
                catch (Exception ex)
                {
                    bool first = retryMs == 0;
                    retryMs = first ? FirstRetryMs : Math.Min(retryMs * 2, MaxRetryMs);
                    Volatile.Write(ref _retryAt, TickNow() + retryMs);
                    CloseActiveStream();
                    if (first) Log.Warn($"{_camera}: scrub-track writes paused, retrying in one minute: {ex.Message}");
                }
            }
        }
        finally
        {
            CloseActiveStream();
            _registry?.UnregisterWriter(_camera, this);
            _done.TrySetResult();
        }
    }

    private void WriteItem(QueueItem item)
    {
        lock (_streamGate)
        {
            if (_stream == null || item.LocalNow.Date != _activeDay)
            {
                CloseActiveStreamLocked();
                var path = _store.NewScrubPath(_camera, item.LocalNow);
                _stream = CreateTrack(path);
                _activePath = path;
                Span<byte> hdr = stackalloc byte[ScrubFileFormat.HeaderLen];
                ScrubFileFormat.Magic.CopyTo(hdr);
                BinaryPrimitives.WriteUInt16LittleEndian(hdr[8..], ScrubFileFormat.Version);
                BinaryPrimitives.WriteUInt16LittleEndian(hdr[10..], 0);
                _stream.Write(hdr);
                _activeDay = item.LocalNow.Date;
                _activeDateStr = item.LocalNow.ToString("yyyy-MM-dd");
                _writePos = ScrubFileFormat.HeaderLen;
                _lastConfigKey = null;
            }

            var cfg = ScrubFileFormat.BuildConfig(item.Codec, item.Width, item.Height, item.Sps, item.Pps, item.Vps);
            if (_configs.Count == 0 || !string.Equals(_lastConfigKey, cfg.Fingerprint, StringComparison.Ordinal))
            {
                var payload = ScrubFileFormat.EncodeConfigPayload(item.Codec, cfg.Width, cfg.Height, item.Sps, item.Pps, item.Vps);
                Span<byte> recHdr = stackalloc byte[5];
                recHdr[0] = ScrubFileFormat.TypeConfig;
                BinaryPrimitives.WriteUInt32LittleEndian(recHdr[1..], (uint)payload.Length);
                _stream!.Position = _writePos;
                _stream.Write(recHdr);
                _stream.Write(payload);
                _writePos += 5 + payload.Length;
                _configs.Add(cfg);
                _configPayloads.Add(payload);
                _lastConfigKey = cfg.Fingerprint;
            }

            Span<byte> kfHead = stackalloc byte[13];
            kfHead[0] = ScrubFileFormat.TypeKeyframe;
            BinaryPrimitives.WriteUInt32LittleEndian(kfHead[1..], (uint)(8 + item.Sample.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(kfHead[5..], item.TimeMs);
            BinaryPrimitives.WriteUInt32LittleEndian(kfHead[9..], (uint)item.Sample.Length);
            _stream!.Position = _writePos;
            _stream.Write(kfHead);
            long sampleOffset = _writePos + 13;
            _stream.Write(item.Sample);
            _stream.Flush();
            _writePos += 13 + item.Sample.Length;

            _entries.Add(new LiveEntry(item.TimeMs, sampleOffset, item.Sample.Length, _configs.Count - 1));
        }
    }

    private void CloseActiveStream()
    {
        lock (_streamGate) CloseActiveStreamLocked();
    }

    private void CloseActiveStreamLocked()
    {
        string? closedPath = _activePath;
        string? closedDate = _activeDateStr;
        List<byte[]>? cfgs = null;
        List<ScrubIndexFile.RawEntry>? idxEntries = null;
        if (_stream != null)
        {
            if (closedPath != null && _configPayloads.Count > 0 && _entries.Count > 0)
            {
                cfgs = new List<byte[]>(_configPayloads);
                idxEntries = new List<ScrubIndexFile.RawEntry>(_entries.Count);
                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    idxEntries.Add(new ScrubIndexFile.RawEntry(e.TimeMs, e.SampleOffset, e.SampleLen, e.ConfigIdx));
                }
            }
            try { _stream.Dispose(); } catch { }
            _stream = null;
        }
        _activePath = null;
        _activeDateStr = null;
        _activeDay = default;
        _writePos = 0;
        _lastConfigKey = null;
        _configs.Clear();
        _configPayloads.Clear();
        _entries.Clear();

        if (closedPath != null && idxEntries == null)
        {
            try { File.Delete(closedPath); } catch { }
        }
        if (closedPath != null && cfgs != null && idxEntries != null)
        {
            try
            {
                var info = new FileInfo(closedPath);
                if (info.Exists)
                    ScrubIndexFile.WriteAtomic(closedPath, info.Length, info.LastWriteTimeUtc.Ticks, cfgs, idxEntries);
            }
            catch { }
        }
        if (closedDate != null)
            _registry?.InvalidateDay(_camera, closedDate);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.CompleteAdding();
        try { _done.Task.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _registry?.UnregisterWriter(_camera, this);
    }
}

/// <summary>
/// Thread-safe lookup across active <see cref="ScrubTrackWriter"/>s and closed
/// <c>scrub-*.nkf</c> files (accelerated by persistent <c>.nkfi</c> sidecar indexes
/// and non-blocking background indexing with progress reporting).
/// </summary>
public sealed class ScrubTrackStore
{
    private const int DayCacheLimit = 32;
    private const long SigCacheTtlMs = 2000;

    private readonly EventStore _events;
    private readonly ConcurrentDictionary<string, ScrubTrackWriter> _writers = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _dayGate = new();
    private readonly Dictionary<string, CachedDay> _dayCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DayBuildState> _dayBuilds = new(StringComparer.OrdinalIgnoreCase);

    public event Action<ScrubIndexUpdate>? IndexProgress;

    private sealed record DayEntry(uint TimeMs, string FilePath, long SampleOffset, int SampleLen, ScrubCodecConfig Config);

    private sealed class CachedDay
    {
        public required string Signature { get; init; }
        public required List<DayEntry> Entries { get; init; }
        public long SigCheckedAt;
        public long LastUse;
    }

    private sealed class DayBuildState
    {
        public required string Signature { get; init; }
        public volatile int Pct;
        public required Task Completion;
    }

    public ScrubTrackStore(EventStore events) => _events = events;

    public void RegisterWriter(string camera, ScrubTrackWriter writer) => _writers[camera] = writer;

    public void UnregisterWriter(string camera, ScrubTrackWriter writer)
    {
        if (_writers.TryGetValue(camera, out var cur) && ReferenceEquals(cur, writer))
            _writers.TryRemove(new KeyValuePair<string, ScrubTrackWriter>(camera, writer));
    }

    internal void InvalidateDay(string camera, string date)
    {
        string cacheKey = $"{camera}|{date}";
        lock (_dayGate)
        {
            _dayCache.Remove(cacheKey);
        }
    }

    /// <summary>Synchronous lookup for tests/callers: waits if the closed scrub index is cold.</summary>
    public ScrubFrameResult? TryGetFrame(string camera, string date, double timeSeconds, double maxDistanceSeconds = 20.0)
    {
        var r = TryGetFrameCore(camera, date, timeSeconds, maxDistanceSeconds, allowAsyncBuild: false);
        return r.Frame;
    }

    /// <summary>Non-blocking lookup for the scrub WebSocket: never stalls the socket while
    /// scanning multi-GB closed <c>.nkf</c> files over disk/NFS; returns <see cref="ScrubLookupResult.Indexing"/>
    /// with 0..100 progress while a background build finishes.</summary>
    public ScrubLookupResult TryGetFrameNonBlocking(string camera, string date, double timeSeconds, double maxDistanceSeconds = 20.0) =>
        TryGetFrameCore(camera, date, timeSeconds, maxDistanceSeconds, allowAsyncBuild: true);

    /// <summary>Starts background indexing for (<paramref name="camera"/>, <paramref name="date"/>) if needed
    /// and returns its current status.</summary>
    public ScrubIndexUpdate EnsureDayIndexStarted(string camera, string date)
    {
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out _))
            return new ScrubIndexUpdate(camera, date, 100, true);

        string cacheKey = $"{camera}|{date}";
        var now = Environment.TickCount64;

        lock (_dayGate)
        {
            if (_dayCache.TryGetValue(cacheKey, out var cached) && now - cached.SigCheckedAt < SigCacheTtlMs)
            {
                cached.LastUse = now;
                return new ScrubIndexUpdate(camera, date, 100, true);
            }
            if (_dayBuilds.TryGetValue(cacheKey, out var running) && !running.Completion.IsCompleted)
            {
                return new ScrubIndexUpdate(camera, date, running.Pct, false);
            }
        }

        var (files, sig) = ListAndSignature(camera, date);
        if (files.Count == 0)
            return new ScrubIndexUpdate(camera, date, 100, true);

        lock (_dayGate)
        {
            if (_dayCache.TryGetValue(cacheKey, out var cached) && cached.Signature == sig)
            {
                cached.SigCheckedAt = now;
                cached.LastUse = now;
                return new ScrubIndexUpdate(camera, date, 100, true);
            }
            if (_dayBuilds.TryGetValue(cacheKey, out var running) && !running.Completion.IsCompleted && running.Signature == sig)
            {
                return new ScrubIndexUpdate(camera, date, running.Pct, false);
            }
            bool allIndexed = files.All(f => File.Exists(ScrubIndexFile.IndexPathFor(f.Path)));
            if (!allIndexed)
            {
                StartDayBuildLocked(camera, date, cacheKey, files, sig);
                return new ScrubIndexUpdate(camera, date, 0, false);
            }
        }
        BuildDaySync(camera, date, cacheKey, files, sig, null);
        return new ScrubIndexUpdate(camera, date, 100, true);
    }

    private ScrubLookupResult TryGetFrameCore(string camera, string date, double timeSeconds,
        double maxDistanceSeconds, bool allowAsyncBuild)
    {
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out _))
            return new ScrubLookupResult(null, false, 100);

        uint targetMs = (uint)Math.Clamp((long)Math.Round(timeSeconds * 1000.0), 0, 86_399_999);
        uint maxDistMs = (uint)Math.Clamp((long)Math.Round(maxDistanceSeconds * 1000.0), 0, 86_400_000);

        ScrubFrameResult? liveHit = null;
        if (_writers.TryGetValue(camera, out var writer))
        {
            if (writer.TryFindLiveFrame(date, targetMs, maxDistMs, out var live) && live != null)
            {
                liveHit = live;
                if (live.TimeSeconds <= timeSeconds)
                    return new ScrubLookupResult(live, false, 100);
            }
        }

        var closed = TryReadFromScrubFiles(camera, date, targetMs, maxDistMs, allowAsyncBuild);
        if (closed.Indexing)
        {
            // Serve nearby live frame while closed files index in the background.
            if (liveHit != null)
                return new ScrubLookupResult(liveHit, true, closed.IndexPct);
            return closed;
        }
        if (liveHit != null)
        {
            if (closed.Frame == null) return new ScrubLookupResult(liveHit, false, 100);
            return Math.Abs(closed.Frame.TimeSeconds - timeSeconds) < Math.Abs(liveHit.TimeSeconds - timeSeconds)
                ? closed
                : new ScrubLookupResult(liveHit, false, 100);
        }
        if (closed.Frame != null) return closed;
        return new ScrubLookupResult(null, false, 100);
    }

    private (List<(string Path, long Length, long MtimeTicks)> Files, string Signature) ListAndSignature(
        string camera, string date)
    {
        var listed = _events.ListScrubFiles(camera, date);
        // The open file is read after the listing: one created in between is then still left out.
        string? excludePath = _writers.TryGetValue(camera, out var w) ? w.ActivePath : null;
        var raw = listed.Where(p => excludePath == null || !string.Equals(p, excludePath, StringComparison.OrdinalIgnoreCase));
        var files = new List<(string Path, long Length, long MtimeTicks)>();
        var sigBuilder = new StringBuilder();
        foreach (var f in raw)
        {
            try
            {
                var info = new FileInfo(f);
                if (!info.Exists) continue;
                long len = info.Length;
                long ticks = info.LastWriteTimeUtc.Ticks;
                files.Add((f, len, ticks));
                sigBuilder.Append(f).Append('|').Append(len).Append('|').Append(ticks).Append(';');
            }
            catch { }
        }
        return (files, sigBuilder.ToString());
    }

    private ScrubLookupResult TryReadFromScrubFiles(string camera, string date,
        uint targetMs, uint maxDistMs, bool allowAsyncBuild)
    {
        var cacheKey = $"{camera}|{date}";
        var now = Environment.TickCount64;
        CachedDay? day = null;
        DayBuildState? runningBuild = null;

        lock (_dayGate)
        {
            if (_dayCache.TryGetValue(cacheKey, out var cached) && now - cached.SigCheckedAt < SigCacheTtlMs)
            {
                cached.LastUse = now;
                day = cached;
            }
            else if (allowAsyncBuild && _dayBuilds.TryGetValue(cacheKey, out var b) && !b.Completion.IsCompleted)
            {
                runningBuild = b;
            }
        }

        if (day == null && runningBuild != null)
            return new ScrubLookupResult(null, true, runningBuild.Pct);

        if (day == null)
        {
            var (files, sig) = ListAndSignature(camera, date);
            if (files.Count == 0)
                return new ScrubLookupResult(null, false, 100);

            lock (_dayGate)
            {
                if (_dayCache.TryGetValue(cacheKey, out var cached) && cached.Signature == sig)
                {
                    cached.SigCheckedAt = now;
                    cached.LastUse = now;
                    day = cached;
                }
                else if (allowAsyncBuild)
                {
                    if (_dayBuilds.TryGetValue(cacheKey, out var b) && !b.Completion.IsCompleted && b.Signature == sig)
                        return new ScrubLookupResult(null, true, b.Pct);

                    // Fast path: if every closed file already has a valid .nkfi sidecar, load
                    // synchronously (~2 ms) instead of flashing an indexing state.
                    bool allIndexed = true;
                    foreach (var f in files)
                    {
                        if (!File.Exists(ScrubIndexFile.IndexPathFor(f.Path)))
                        {
                            allIndexed = false;
                            break;
                        }
                    }
                    if (!allIndexed)
                    {
                        var started = StartDayBuildLocked(camera, date, cacheKey, files, sig);
                        return new ScrubLookupResult(null, true, started.Pct);
                    }
                }
            }

            if (day == null)
            {
                day = BuildDaySync(camera, date, cacheKey, files, sig, null);
            }
        }

        int idx = ScrubFileFormat.FindNearestIndex(day.Entries, static e => e.TimeMs, targetMs, maxDistMs);
        if (idx < 0) return new ScrubLookupResult(null, false, 100);
        var hit = day.Entries[idx];
        try
        {
            using var s = FootageVault.OpenReadUnbuffered(hit.FilePath);
            s.Position = hit.SampleOffset;
            var buf = new byte[hit.SampleLen];
            if (!ScrubFileFormat.ReadExactOrEnd(s, buf)) return new ScrubLookupResult(null, false, 100);
            return new ScrubLookupResult(
                new ScrubFrameResult(hit.Config, buf, hit.TimeMs / 1000.0, $"nkf:{hit.FilePath}:{hit.SampleOffset}"),
                false, 100);
        }
        catch (Exception ex)
        {
            Log.Debug($"{hit.FilePath}: scrub-track read failed: {ex.Message}");
            return new ScrubLookupResult(null, false, 100);
        }
    }

    private DayBuildState StartDayBuildLocked(string camera, string date, string cacheKey,
        List<(string Path, long Length, long MtimeTicks)> files, string sig)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = new DayBuildState { Signature = sig, Pct = 0, Completion = tcs.Task };
        _dayBuilds[cacheKey] = state;
        _ = Task.Run(() =>
        {
            try
            {
                IndexProgress?.Invoke(new ScrubIndexUpdate(camera, date, 0, false));
                BuildDaySync(camera, date, cacheKey, files, sig, pct =>
                {
                    if (pct > state.Pct)
                    {
                        state.Pct = pct;
                        IndexProgress?.Invoke(new ScrubIndexUpdate(camera, date, pct, false));
                    }
                });
                state.Pct = 100;
                IndexProgress?.Invoke(new ScrubIndexUpdate(camera, date, 100, true));
            }
            catch (Exception ex)
            {
                Log.Debug($"{camera}/{date}: scrub index build failed: {ex.Message}");
                IndexProgress?.Invoke(new ScrubIndexUpdate(camera, date, 100, true));
            }
            finally
            {
                lock (_dayGate)
                {
                    if (_dayBuilds.TryGetValue(cacheKey, out var cur) && ReferenceEquals(cur, state))
                        _dayBuilds.Remove(cacheKey);
                }
                tcs.TrySetResult();
            }
        });
        return state;
    }

    private CachedDay BuildDaySync(string camera, string date, string cacheKey,
        List<(string Path, long Length, long MtimeTicks)> files, string sig, Action<int>? onPct)
    {
        long totalBytes = 0;
        foreach (var f in files) totalBytes += Math.Max(1, f.Length);
        long doneBytes = 0;
        var entries = new List<DayEntry>();
        int lastPct = -1;

        foreach (var f in files)
        {
            long baseBytes = doneBytes;
            LoadOrBuildFileIndex(f.Path, f.Length, f.MtimeTicks, entries, pos =>
            {
                if (onPct == null) return;
                int pct = (int)Math.Clamp(((baseBytes + Math.Min(pos, f.Length)) * 100L) / totalBytes, 0, 99);
                if (pct >= lastPct + 4 || (lastPct < 0 && pct >= 0))
                {
                    lastPct = pct;
                    onPct(pct);
                }
            });
            doneBytes += Math.Max(1, f.Length);
            if (onPct != null)
            {
                int pct = (int)Math.Clamp((doneBytes * 100L) / totalBytes, 0, 99);
                if (pct > lastPct)
                {
                    lastPct = pct;
                    onPct(pct);
                }
            }
        }

        entries.Sort(static (a, b) => a.TimeMs.CompareTo(b.TimeMs));
        var now = Environment.TickCount64;
        var day = new CachedDay { Signature = sig, Entries = entries, SigCheckedAt = now, LastUse = now };
        lock (_dayGate)
        {
            _dayCache[cacheKey] = day;
            if (_dayCache.Count > DayCacheLimit)
            {
                var oldest = _dayCache.OrderBy(kv => kv.Value.LastUse).First().Key;
                if (oldest != cacheKey) _dayCache.Remove(oldest);
            }
        }
        return day;
    }

    private static void LoadOrBuildFileIndex(string path, long fileLen, long mtimeTicks,
        List<DayEntry> into, Action<long>? onBytes)
    {
        // Fast path: persistent sidecar .nkfi (~350 KB instead of scanning a 2 GB .nkf file)
        if (ScrubIndexFile.TryRead(path, fileLen, mtimeTicks, out var cachedCfgs, out var cachedEntries))
        {
            for (int i = 0; i < cachedEntries.Count; i++)
            {
                var e = cachedEntries[i];
                into.Add(new DayEntry(e.TimeMs, path, e.SampleOffset, e.SampleLen, cachedCfgs[e.ConfigIdx]));
            }
            onBytes?.Invoke(fileLen);
            return;
        }

        var cfgPayloads = new List<byte[]>();
        var cfgs = new List<ScrubCodecConfig>();
        var rawEntries = new List<ScrubIndexFile.RawEntry>();
        try
        {
            using var s = FootageVault.OpenRead(path);
            Span<byte> hdr = stackalloc byte[ScrubFileFormat.HeaderLen];
            if (!ScrubFileFormat.ReadExactOrEnd(s, hdr)) return;
            if (!hdr[..8].SequenceEqual(ScrubFileFormat.Magic)) return;

            int curCfgIdx = -1;
            long lastReportPos = 0;
            Span<byte> recHdr = stackalloc byte[5];
            Span<byte> kfMeta = stackalloc byte[8];
            while (ScrubFileFormat.ReadExactOrEnd(s, recHdr))
            {
                byte type = recHdr[0];
                uint payloadLen = BinaryPrimitives.ReadUInt32LittleEndian(recHdr[1..]);
                if (payloadLen > 16 * 1024 * 1024) break;

                if (type == ScrubFileFormat.TypeConfig)
                {
                    var buf = new byte[payloadLen];
                    if (!ScrubFileFormat.ReadExactOrEnd(s, buf)) break;
                    var parsed = ScrubFileFormat.DecodeConfigPayload(buf);
                    if (parsed != null)
                    {
                        curCfgIdx = cfgs.Count;
                        cfgs.Add(parsed);
                        cfgPayloads.Add(buf);
                    }
                }
                else if (type == ScrubFileFormat.TypeKeyframe)
                {
                    if (payloadLen < 8 || curCfgIdx < 0)
                    {
                        s.Seek(payloadLen, SeekOrigin.Current);
                        continue;
                    }
                    if (!ScrubFileFormat.ReadExactOrEnd(s, kfMeta)) break;
                    uint timeMs = BinaryPrimitives.ReadUInt32LittleEndian(kfMeta);
                    uint sampleLen = BinaryPrimitives.ReadUInt32LittleEndian(kfMeta[4..]);
                    if (sampleLen > payloadLen - 8) break;
                    long sampleOffset = s.Position;
                    s.Seek(sampleLen, SeekOrigin.Current);
                    rawEntries.Add(new ScrubIndexFile.RawEntry(timeMs, sampleOffset, (int)sampleLen, curCfgIdx));
                    into.Add(new DayEntry(timeMs, path, sampleOffset, (int)sampleLen, cfgs[curCfgIdx]));
                }
                else
                {
                    s.Seek(payloadLen, SeekOrigin.Current);
                }

                if (onBytes != null && s.Position - lastReportPos >= 32L * 1024 * 1024)
                {
                    lastReportPos = s.Position;
                    onBytes(lastReportPos);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"{path}: scrub-track parse skipped: {ex.Message}");
        }

        if (cfgPayloads.Count > 0 && rawEntries.Count > 0)
            ScrubIndexFile.WriteAtomic(path, fileLen, mtimeTicks, cfgPayloads, rawEntries);
    }
}
