// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using Neolink.Media;

namespace Neolink.Recording;

/// <summary>
/// Serves OLD-FORMAT (fragmented) recordings as if they were classic indexed
/// MP4s, without touching a byte on disk. New recordings are finalized into
/// the classic layout when they close, but installs upgraded from earlier
/// versions may sit on terabytes of per-frame-fragmented footage, and a file
/// still being recorded is fragmented by design. Rewriting archives at that
/// scale is a migration nobody should need: instead, the one-time header walk
/// that finalization does on disk (~50 ms for a 256 MB segment, cached) is
/// done in memory here, and the file is presented byte-mapped as
///   ftyp · free-span (the retired header + all fragments) · synthesized moov
/// so players seek by byte offset exactly like they do on new files.
///
/// <see cref="Open"/> returns a plain FileStream for anything that is not an
/// old-format file (already classic, foreign, unparseable): serving then
/// behaves exactly as before, making this a pure fast-path with a safe
/// fallback. Growing (still-recording) files work too: requests inside a short
/// window share one pinned snapshot covering the samples complete at scan time.
/// </summary>
public static class VirtualMp4
{
    /// <summary>Synthesized moovs by path, keyed on length+mtime so a grown or
    /// replaced file never reuses a stale index. Closed files hit this forever;
    /// a growing file re-scans once its pinned snapshot expires (~tens of ms).</summary>
    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new();
    private const int CacheLimit = 32;

    /// <summary>How long a growing file's scan keeps serving. A media element
    /// parses an MP4 as a burst of range requests that must agree; re-scanning
    /// per request makes If-Range restarts chase the writer forever.</summary>
    private const long SnapshotTtlMs = 8000;

    /// <summary>Snapshots a player asked to keep (<see cref="OpenPinned"/>), by path and the player's own id.</summary>
    private static readonly ConcurrentDictionary<(string Path, string Id), CacheEntry> Pinned = new();
    private const int PinnedLimit = 96;
    private static long _pinCount;
    private static readonly Timer PinnedSweep = new(_ => TrimPinned(""), null, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));

    private sealed record CacheEntry(long Length, DateTime MTime, byte[] Moov, long FragEnd, long MoovOff)
    {
        public long LastUse;
        public long Created;
    }

    /// <summary>
    /// Opens a recording for HTTP serving: the file itself when it is already
    /// seekable, otherwise a read-only virtual view with the classic index
    /// synthesized at the end. The returned stream is seekable and reports the
    /// VIRTUAL length; hand it to range-processing file serving as-is.
    /// </summary>
    public static Stream Open(string path) => Open(path, out _, out _, out _);

    /// <summary>The snapshot outputs identify the served file state: the
    /// caller's ETag must come from these, not a fresh FileInfo. `growing` =
    /// fragmented with a fresh mtime, i.e. still being written.</summary>
    public static Stream Open(string path, out long snapshotLength, out DateTime snapshotMTime,
        out bool growing)
    {
        // The vault sniffs the format: encrypted footage decrypts transparently,
        // plaintext gets a big sequential-read buffer as before.
        var file = FootageVault.OpenRead(path);
        try
        {
            var info = new FileInfo(path);
            snapshotLength = info.Length;
            snapshotMTime = info.LastWriteTimeUtc;
            growing = false;
            if (!ClipWriter.IsFragmented(file))
                return WithRealisticLevel(path, file, info); // classic already: served as it is on disk
            // The writer flushes at least per GOP, so an old mtime means an
            // old-format archive, not a recording in progress.
            growing = DateTime.UtcNow - info.LastWriteTimeUtc < TimeSpan.FromSeconds(15);

            var key = path;
            if (!Cache.TryGetValue(key, out var entry)
                || ((entry.Length != info.Length || entry.MTime != info.LastWriteTimeUtc)
                    && Environment.TickCount64 - entry.Created > SnapshotTtlMs))
            {
                var scan = ClipWriter.ScanFragmented(file);
                entry = new CacheEntry(info.Length, info.LastWriteTimeUtc,
                    ClipWriter.BuildClassicMoov(scan.Init, scan.Layout, scan.Samples, scan.AudioRate),
                    scan.FragEnd, scan.Layout.MoovOff)
                {
                    Created = Environment.TickCount64,
                };
                // Stamped before publishing: an entry inserted with LastUse 0 sorts
                // as the oldest and a concurrent Open would trim it straight back out.
                entry.LastUse = Environment.TickCount64;
                Cache[key] = entry;
                TrimCache(key);
            }
            entry.LastUse = Environment.TickCount64;
            snapshotLength = entry.Length;
            snapshotMTime = entry.MTime;
            return new VirtualClassicStream(file, entry.MoovOff, entry.FragEnd, entry.Moov);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>How far each growing file has been read, so the next snapshot reads only what was added since.</summary>
    private static readonly ConcurrentDictionary<string, GrowingScan> Scans = new();
    private sealed class GrowingScan
    {
        public ClipWriter.FragmentedScan? Scan;
        public long LastUse = Environment.TickCount64;
    }

    /// <summary>Opens a growing recording as it was when this <paramref name="id"/> ("player-number") first asked, so the
    /// player can seek in it. Null when the file is already closed: serve it as usual.</summary>
    public static Stream? OpenPinned(string path, string id, out long snapshotLength, out DateTime snapshotMTime)
    {
        // Frames are only ever added behind the snapshot, and closing the file leaves them in place, so it stays valid.
        var file = FootageVault.OpenRead(path);
        try
        {
            (snapshotLength, snapshotMTime) = (0, default);
            if (!Pinned.TryGetValue((path, id), out var entry))
            {
                if (!ClipWriter.IsFragmented(file))
                {
                    file.Dispose();
                    return null;
                }
                var growing = Scans.GetOrAdd(path, _ => new GrowingScan());
                lock (growing) // requests that race on a new id agree on one snapshot
                {
                    if (!Pinned.TryGetValue((path, id), out entry))
                    {
                        var scan = ClipWriter.ScanFragmented(file,
                            growing.Scan is { } known && known.FragEnd <= file.Length ? known : null);
                        growing.Scan = scan;
                        growing.LastUse = Environment.TickCount64;
                        entry = new CacheEntry(scan.FragEnd, File.GetLastWriteTimeUtc(path),
                            ClipWriter.BuildClassicMoov(scan.Init, scan.Layout, scan.Samples, scan.AudioRate),
                            scan.FragEnd, scan.Layout.MoovOff)
                        {
                            Created = Interlocked.Increment(ref _pinCount), LastUse = Environment.TickCount64,
                        };
                        Pinned[(path, id)] = entry;
                    }
                }
                TrimPinned(id);
            }
            entry.LastUse = Environment.TickCount64;
            snapshotLength = entry.Length;
            snapshotMTime = entry.MTime;
            // An encrypted file's length is fixed when it is opened, which may be just before the snapshot was made.
            if (file.Length < entry.FragEnd)
            {
                file.Dispose();
                file = FootageVault.OpenRead(path);
            }
            return new VirtualClassicStream(file, entry.MoovOff, entry.FragEnd, entry.Moov);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>This player's snapshot was dropped and the file is still growing: a new one would not match what it already read.</summary>
    public static bool SnapshotGone(string path, string id)
    {
        if (Pinned.ContainsKey((path, id))) return false;
        using var file = FootageVault.OpenReadUnbuffered(path);
        return ClipWriter.IsFragmented(file);
    }

    /// <summary>Drops what is no longer needed: a player keeps its new snapshot and the one before, and idle ones go.</summary>
    private static void TrimPinned(string id)
    {
        long idle = Environment.TickCount64 - 60 * 60_000;
        string player = id[..(id.LastIndexOf('-') + 1)];
        // ToArray first: sorting the live dictionary can throw while another player adds to it.
        var byUse = Pinned.ToArray().OrderByDescending(kv => kv.Value.LastUse).ToList();
        var own = player.Length == 0 ? new() : byUse.Where(kv => kv.Key.Id.StartsWith(player, StringComparison.Ordinal))
            .OrderByDescending(kv => kv.Value.Created).ToList();
        foreach (var old in byUse.Where((kv, i) => i >= PinnedLimit || kv.Value.LastUse < idle).Concat(own.Skip(2)))
            Pinned.TryRemove(old.Key, out _);
        foreach (var old in Scans.ToArray().OrderByDescending(kv => kv.Value.LastUse)
                     .Where((kv, i) => i >= PinnedLimit || kv.Value.LastUse < Environment.TickCount64 - 10 * 60_000).ToList())
            Scans.TryRemove(old.Key, out _);
    }

    /// <summary>Where a classic file's overstated H.264 level sits, by path; AvcCPos -1 = nothing to fix.</summary>
    private static readonly ConcurrentDictionary<string, LevelFix> LevelFixes = new();
    private sealed record LevelFix(long Length, DateTime MTime, long AvcCPos, long SpsPos, byte Level);

    /// <summary>The file itself, or a view of it with an overstated H.264 level corrected
    /// (see <see cref="H26x.RealisticH264Level"/>). The file on disk is not touched.</summary>
    private static Stream WithRealisticLevel(string path, Stream file, FileInfo info)
    {
        if (!LevelFixes.TryGetValue(path, out var fix) || fix.Length != info.Length || fix.MTime != info.LastWriteTimeUtc)
        {
            fix = new LevelFix(info.Length, info.LastWriteTimeUtc, -1, -1, 0);
            try
            {
                if (FindMoov(file) is { } moov)
                {
                    var head = new byte[(int)Math.Min(moov.Size, 8192)]; // the video track's codec config sits early
                    file.Seek(moov.Off, SeekOrigin.Begin);
                    file.ReadExactly(head);
                    if (FMp4.FindOverstatedAvcLevel(head) is { } f)
                        fix = fix with { AvcCPos = moov.Off + f.AvcC, SpsPos = moov.Off + f.Sps, Level = f.Level };
                }
            }
            catch { } // a file we cannot follow is served untouched
            if (LevelFixes.Count >= 512) LevelFixes.Clear();
            LevelFixes[path] = fix;
        }
        file.Seek(0, SeekOrigin.Begin);
        return fix.AvcCPos < 0 ? file : new LevelPatchStream(file, fix.AvcCPos, fix.SpsPos, fix.Level);
    }

    /// <summary>Finds the top-level moov by walking box heads: a handful of small reads.</summary>
    private static (long Off, long Size)? FindMoov(Stream file)
    {
        var h = new byte[16];
        long pos = 0, len = file.Length;
        for (int i = 0; i < 16 && pos + 8 <= len; i++)
        {
            file.Seek(pos, SeekOrigin.Begin);
            int got = file.ReadAtLeast(h, 8, throwOnEndOfStream: false);
            if (got < 8) return null;
            long size = BinaryPrimitives.ReadUInt32BigEndian(h);
            if (size == 1 && got == 16) size = (long)BinaryPrimitives.ReadUInt64BigEndian(h.AsSpan(8));
            else if (size == 0) size = len - pos;
            if (size < 8) return null;
            if (h.AsSpan(4, 4).SequenceEqual("moov"u8)) return (pos, size);
            pos += size;
        }
        return null;
    }

    /// <summary>A read-only view of a file with its two H.264 level bytes replaced.</summary>
    private sealed class LevelPatchStream(Stream inner, long avcCPos, long spsPos, byte level) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            long pos = inner.Position;
            int n = inner.Read(buffer);
            Patch(buffer[..n], pos);
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            long pos = inner.Position;
            int n = await inner.ReadAsync(buffer, ct).ConfigureAwait(false);
            Patch(buffer.Span[..n], pos);
            return n;
        }

        private void Patch(Span<byte> got, long pos)
        {
            if (avcCPos >= pos && avcCPos < pos + got.Length) got[(int)(avcCPos - pos)] = level;
            if (spsPos >= pos && spsPos < pos + got.Length) got[(int)(spsPos - pos)] = level;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private static void TrimCache(string keep)
    {
        if (Cache.Count <= CacheLimit) return;
        foreach (var stale in Cache.OrderBy(kv => kv.Value.LastUse)
                     .Take(Cache.Count - CacheLimit).Select(kv => kv.Key))
        {
            if (stale != keep)
                Cache.TryRemove(stale, out _);
        }
    }

    /// <summary>
    /// The byte-mapped view: bytes [0, FragEnd) come from the file, except the
    /// 8/16 bytes at the retired header, replaced by a free-box head spanning
    /// the whole fragment region, and the synthesized moov follows at FragEnd.
    /// </summary>
    private sealed class VirtualClassicStream : Stream
    {
        private readonly Stream _file;
        private readonly byte[] _moov;
        private readonly long _fragEnd;
        private readonly byte[] _patch;
        private readonly long _patchPos;
        private long _pos;
        private long _filePos = -1;

        public VirtualClassicStream(Stream file, long moovOff, long fragEnd, byte[] moov)
        {
            _file = file;
            _fragEnd = fragEnd;
            _moov = moov;
            _patch = ClipWriter.FreeHeader(fragEnd - moovOff);
            _patchPos = moovOff;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _fragEnd + _moov.Length;

        public override long Position
        {
            get => _pos;
            set => _pos = value;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_pos >= Length || buffer.Length == 0) return 0;

            int n;
            if (_pos < _fragEnd)
            {
                int want = (int)Math.Min(buffer.Length, _fragEnd - _pos);
                SeekFileIfNeeded();
                n = _file.Read(buffer[..want]);
                if (n <= 0) return 0; // file shrank underneath us: treat as EOF
                _filePos = _pos + n;
                ApplyPatch(buffer, _pos, n);
            }
            else
            {
                int start = (int)(_pos - _fragEnd);
                n = Math.Min(buffer.Length, _moov.Length - start);
                _moov.AsSpan(start, n).CopyTo(buffer);
            }
            _pos += n;
            return n;
        }

        // Serving is overwhelmingly sequential, and Stream's own async fallback
        // would run each of these reads on a pool thread. Both matter on the
        // export path, which copies gigabytes through here one sample at a time.
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_pos >= Length || buffer.Length == 0) return 0;

            int n;
            if (_pos < _fragEnd)
            {
                int want = (int)Math.Min(buffer.Length, _fragEnd - _pos);
                SeekFileIfNeeded();
                n = await _file.ReadAsync(buffer[..want], ct).ConfigureAwait(false);
                if (n <= 0) return 0;
                _filePos = _pos + n;
                ApplyPatch(buffer.Span, _pos, n);
            }
            else
            {
                int start = (int)(_pos - _fragEnd);
                n = Math.Min(buffer.Length, _moov.Length - start);
                _moov.AsSpan(start, n).CopyTo(buffer.Span);
            }
            _pos += n;
            return n;
        }

        /// <summary>A FileStream drops its read-ahead buffer on every seek, so the
        /// underlying position is tracked and only corrected when it has actually
        /// drifted. -1 means unknown (a read failed, or we have not read yet).</summary>
        private void SeekFileIfNeeded()
        {
            if (_filePos != _pos) _file.Seek(_pos, SeekOrigin.Begin);
            _filePos = -1; // unknown until the read reports how far it got
        }

        /// <summary>Overlays the free-box head over whatever the disk still says.</summary>
        private void ApplyPatch(Span<byte> buffer, long at, int n)
        {
            long start = Math.Max(at, _patchPos);
            long end = Math.Min(at + n, _patchPos + _patch.Length);
            for (long p = start; p < end; p++)
                buffer[(int)(p - at)] = _patch[p - _patchPos];
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            _pos = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _pos + offset,
                _ => Length + offset,
            };
            return _pos;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _file.Dispose();
            base.Dispose(disposing);
        }
    }
}
