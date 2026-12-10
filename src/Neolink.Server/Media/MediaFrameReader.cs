// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
//
// The Baichuan protocol format and the encryption/decryption schemes implemented
// in this file derive from the reverse-engineering work of the original Neolink
// project by George Hilliard (github.com/thirtythreeforty/neolink) and its
// actively maintained fork by @QuantumEntangledAndy
// (github.com/QuantumEntangledAndy/neolink).
using System.Buffers.Binary;
using System.Text;
using System.Threading.Channels;

namespace Neolink.Media;

/// <summary>
/// Parses the BcMedia sub-stream (the binary payload inside MSG_ID_VIDEO messages)
/// into discrete media frames.
///
/// Packet types (little-endian magic):
///   0x31303031 "1001"  InfoV1     (header_size=32)
///   0x32303031 "1002"  InfoV2     (header_size=32)
///   0x63643030-39      IFrame     ("00dc".."90dc"; low digit = channel)
///   0x63643130-39      PFrame     ("01dc".."91dc")
///   0x62773530-39      AAC        ("05wb".."95wb"; only "05wb" is a confirmed layout)
///   0x62773130-39      ADPCM      ("01wb".."91wb"; only "01wb" is a confirmed layout)
/// Payloads are padded to 8-byte boundaries.
/// </summary>
public sealed class MediaFrameReader
{
    private const uint MagicInfoV1 = 0x31303031;
    private const uint MagicInfoV2 = 0x32303031;
    private const uint MagicIframeFirst = 0x63643030;
    private const uint MagicIframeLast = 0x63643039;
    private const uint MagicPframeFirst = 0x63643130;
    private const uint MagicPframeLast = 0x63643139;
    private const uint MagicAacFirst = 0x62773530;
    private const uint MagicAacLast = 0x62773539;
    private const uint MagicAdpcmFirst = 0x62773130;
    private const uint MagicAdpcmLast = 0x62773139;
    private const int PadSize = 8;
    private const int MaxWarnedMagics = 16;
    private const long DesyncWarnEveryMs = 60_000;

    private readonly ChunkStream _stream;
    private readonly string _prefix;
    private readonly HashSet<uint> _warned = new();
    private long? _desyncWarnedAt;
    private int _desyncs;

    /// <summary>Millisecond clock behind the desync warning limit; replaced in tests.</summary>
    internal Func<long> Clock = () => Environment.TickCount64;

    /// <param name="tag">Names the camera and stream in this reader's warnings.</param>
    public MediaFrameReader(ChannelReader<byte[]> chunks, string? tag = null)
    {
        _stream = new ChunkStream(chunks);
        _prefix = tag == null ? "" : tag + ": ";
    }

    /// <summary>Reads the next media frame. Throws EndOfStreamException when the source completes.</summary>
    public async ValueTask<MediaFrame> ReadFrameAsync(CancellationToken ct)
    {
        bool wasSynced = true;
        while (true)
        {
            var peek = await _stream.PeekAsync(4, ct).ConfigureAwait(false);
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(peek.Span);

            bool known = magic is MagicInfoV1 or MagicInfoV2
                or (>= MagicIframeFirst and <= MagicIframeLast)
                or (>= MagicPframeFirst and <= MagicPframeLast)
                or (>= MagicAacFirst and <= MagicAacLast)
                or (>= MagicAdpcmFirst and <= MagicAdpcmLast);

            if (IsDigitsWb(magic) && magic is not (MagicAacFirst or MagicAdpcmFirst))
            {
                // Unconfirmed layout: trusted only when it repeats its u16 size, as "05wb" and "01wb" do.
                var head = await _stream.PeekAsync(8, ct).ConfigureAwait(false);
                ushort size = BinaryPrimitives.ReadUInt16LittleEndian(head.Span[4..]);
                if (size != BinaryPrimitives.ReadUInt16LittleEndian(head.Span[6..]))
                    known = false;
                else if (!known)
                {
                    WarnOnce(magic, "of an unknown type; skipping them");
                    await SkipAsync(8 + size + Padding(size), ct).ConfigureAwait(false);
                    continue;
                }
            }
            if (!known)
            {
                // Desynchronized: slide one byte forward and hunt for the next magic.
                // (More robust than the original, which tears down the whole connection.)
                if (wasSynced)
                {
                    WarnDesync(magic);
                    wasSynced = false;
                }
                _stream.Consume(1);
                continue;
            }
            _stream.Consume(4);

            MediaFrame? audio;
            switch (magic)
            {
                case MagicInfoV1:
                case MagicInfoV2:
                    return await ReadInfoAsync(ct).ConfigureAwait(false);
                case >= MagicIframeFirst and <= MagicIframeLast:
                    return await ReadVideoAsync(keyframe: true, ct).ConfigureAwait(false);
                case >= MagicPframeFirst and <= MagicPframeLast:
                    return await ReadVideoAsync(keyframe: false, ct).ConfigureAwait(false);
                case >= MagicAacFirst and <= MagicAacLast:
                    audio = await ReadAacAsync(magic != MagicAacFirst, ct).ConfigureAwait(false);
                    break;
                default:
                    audio = await ReadAdpcmAsync(magic != MagicAdpcmFirst, ct).ConfigureAwait(false);
                    break;
            }
            if (audio != null) return audio;
            WarnOnce(magic, "that do not hold the expected audio; dropping them");
        }
    }

    private static bool IsDigitsWb(uint magic) =>
        magic >> 16 == 0x6277 && (byte)magic is >= 0x30 and <= 0x39 && (byte)(magic >> 8) is >= 0x30 and <= 0x39;

    private static string MagicText(uint magic) =>
        string.Create(4, magic, static (s, m) => { for (int i = 0; i < 4; i++) s[i] = (char)(byte)(m >> (8 * i)); });

    /// <summary>One warning per distinct "NNwb" magic for the life of this reader, up to a small cap.</summary>
    private void WarnOnce(uint magic, string what)
    {
        if (_warned.Count >= MaxWarnedMagics || !_warned.Add(magic)) return;
        Log.Warn($"{_prefix}media stream has \"{MagicText(magic)}\" packets {what} (magic 0x{magic:x8})");
    }

    /// <summary>Warns on the first desync, then at most once a minute with the count since.</summary>
    private void WarnDesync(uint magic)
    {
        _desyncs++;
        long now = Clock();
        if (_desyncWarnedAt is { } at && now - at < DesyncWarnEveryMs) return;
        Log.Warn($"{_prefix}Media stream desynchronized (magic 0x{magic:x8}); resynchronizing" +
                 (_desyncs > 1 ? $" ({_desyncs} times since the last warning)" : ""));
        _desyncWarnedAt = now;
        _desyncs = 0;
    }

    // Headers are parsed IN PLACE from the peek buffer (parse, then consume):
    // this path runs for every frame, and allocating throwaway header arrays was
    // measurable GC noise across many streams. Only the payload gets its own
    // array, because the frame owns it beyond this call.

    private async ValueTask<MediaInfo> ReadInfoAsync(CancellationToken ct)
    {
        var buf = await _stream.PeekAsync(28, ct).ConfigureAwait(false);
        // [0..4] header_size (=32), [4..8] width, [8..12] height, [12] unknown, [13] fps, then dates
        uint width = BinaryPrimitives.ReadUInt32LittleEndian(buf.Span[4..]);
        uint height = BinaryPrimitives.ReadUInt32LittleEndian(buf.Span[8..]);
        byte fps = buf.Span[13];
        _stream.Consume(28);
        return new MediaInfo(width, height, fps);
    }

    private async ValueTask<VideoFrame> ReadVideoAsync(bool keyframe, CancellationToken ct)
    {
        var head = await _stream.PeekAsync(20, ct).ConfigureAwait(false);
        var hs = head.Span;
        // Byte compare, not GetString: this runs per frame, and the string is
        // only ever needed for the error message.
        var codec = hs[0] == (byte)'H' && hs[1] == (byte)'2' && hs[2] == (byte)'6' && hs[3] == (byte)'4'
            ? VideoCodec.H264
            : hs[0] == (byte)'H' && hs[1] == (byte)'2' && hs[2] == (byte)'6' && hs[3] == (byte)'5'
                ? VideoCodec.H265
                : throw new InvalidDataException(
                    $"Unrecognised video type '{Encoding.ASCII.GetString(hs[..4])}'");
        uint payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(hs[4..]);
        uint additionalHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(hs[8..]);
        uint microseconds = BinaryPrimitives.ReadUInt32LittleEndian(hs[12..]);
        _stream.Consume(20); // 16-byte header + 4 unknown

        // Bounded like the payload below: unchecked, this length feeds the
        // buffered reader, which grows to whatever the header claims.
        if (additionalHeaderSize > 64 * 1024)
            throw new InvalidDataException($"Implausible additional header size {additionalHeaderSize}");

        uint? unixTime = null;
        if (additionalHeaderSize >= 4)
        {
            var t = await _stream.PeekAsync(4, ct).ConfigureAwait(false);
            if (keyframe)
                unixTime = BinaryPrimitives.ReadUInt32LittleEndian(t.Span);
            _stream.Consume(4);
            if (additionalHeaderSize > 4)
                await SkipAsync((int)(additionalHeaderSize - 4), ct).ConfigureAwait(false);
        }

        if (payloadSize > 32 * 1024 * 1024)
            throw new InvalidDataException($"Implausible video payload size {payloadSize}");

        var data = await ReadBytesAsync((int)payloadSize, ct).ConfigureAwait(false);
        await SkipAsync(Padding(payloadSize), ct).ConfigureAwait(false);
        return new VideoFrame(codec, keyframe, microseconds, unixTime, data);
    }

    /// <summary>Null when a packet of an unconfirmed layout does not start with an ADTS header.</summary>
    private async ValueTask<AacFrame?> ReadAacAsync(bool unconfirmed, CancellationToken ct)
    {
        var head = await _stream.PeekAsync(4, ct).ConfigureAwait(false);
        ushort payloadSize = BinaryPrimitives.ReadUInt16LittleEndian(head.Span);
        _stream.Consume(4);
        if (unconfirmed)
        {
            // ADTS: 12-bit sync word 0xFFF, then layer 0.
            var body = await _stream.PeekAsync(payloadSize + Padding(payloadSize), ct).ConfigureAwait(false);
            if (payloadSize < 2 || body.Span[0] != 0xFF || (body.Span[1] & 0xF6) != 0xF0)
            {
                _stream.Consume(body.Length);
                return null;
            }
        }
        var data = await ReadBytesAsync(payloadSize, ct).ConfigureAwait(false);
        await SkipAsync(Padding(payloadSize), ct).ConfigureAwait(false);
        return new AacFrame(data);
    }

    /// <summary>Null when a packet of an unconfirmed layout lacks the ADPCM sub-header.</summary>
    private async ValueTask<AdpcmFrame?> ReadAdpcmAsync(bool unconfirmed, CancellationToken ct)
    {
        var head = await _stream.PeekAsync(4, ct).ConfigureAwait(false);
        ushort payloadSize = BinaryPrimitives.ReadUInt16LittleEndian(head.Span);
        _stream.Consume(4);
        if (unconfirmed)
        {
            var body = await _stream.PeekAsync(payloadSize + Padding(payloadSize), ct).ConfigureAwait(false);
            if (payloadSize < 4 || BinaryPrimitives.ReadUInt16LittleEndian(body.Span) != 0x0100)
            {
                _stream.Consume(body.Length);
                return null;
            }
        }
        // Sub-header: u16 magic 0x0100, u16 half block size
        var sub = await _stream.PeekAsync(4, ct).ConfigureAwait(false);
        ushort subMagic = BinaryPrimitives.ReadUInt16LittleEndian(sub.Span);
        _stream.Consume(4);
        if (subMagic != 0x0100)
            throw new InvalidDataException($"ADPCM data magic 0x{subMagic:x4} is invalid");
        if (payloadSize < 4)
            throw new InvalidDataException("ADPCM payload too small");
        var data = await ReadBytesAsync(payloadSize - 4, ct).ConfigureAwait(false);
        await SkipAsync(Padding(payloadSize), ct).ConfigureAwait(false);
        return new AdpcmFrame(data);
    }

    private static int Padding(uint payloadSize)
    {
        uint rem = payloadSize % PadSize;
        return rem == 0 ? 0 : (int)(PadSize - rem);
    }

    private async ValueTask<byte[]> ReadBytesAsync(int count, CancellationToken ct)
    {
        var mem = await _stream.PeekAsync(count, ct).ConfigureAwait(false);
        var result = mem.ToArray();
        _stream.Consume(count);
        return result;
    }

    private async ValueTask SkipAsync(int count, CancellationToken ct)
    {
        if (count <= 0) return;
        await _stream.PeekAsync(count, ct).ConfigureAwait(false);
        _stream.Consume(count);
    }

    /// <summary>
    /// Buffered reader over a channel of byte[] chunks with peek/consume semantics
    /// (needed for magic-based resynchronization).
    /// </summary>
    private sealed class ChunkStream
    {
        private readonly ChannelReader<byte[]> _chunks;
        private byte[] _buffer = new byte[64 * 1024];
        private int _start;
        private int _end;

        public ChunkStream(ChannelReader<byte[]> chunks) => _chunks = chunks;

        private int Available => _end - _start;

        public async ValueTask<ReadOnlyMemory<byte>> PeekAsync(int count, CancellationToken ct)
        {
            while (Available < count)
            {
                byte[] chunk;
                try
                {
                    chunk = await _chunks.ReadAsync(ct).ConfigureAwait(false);
                }
                catch (ChannelClosedException ex)
                {
                    throw new EndOfStreamException("media stream ended", ex.InnerException);
                }
                Append(chunk);
            }
            return _buffer.AsMemory(_start, count);
        }

        public void Consume(int count)
        {
            _start += count;
            if (_start == _end) { _start = 0; _end = 0; }
        }

        private void Append(byte[] chunk)
        {
            int needed = Available + chunk.Length;
            if (_end + chunk.Length > _buffer.Length)
            {
                if (needed > _buffer.Length)
                {
                    int newSize = Math.Max(_buffer.Length * 2, needed);
                    var nb = new byte[newSize];
                    Array.Copy(_buffer, _start, nb, 0, Available);
                    _end = Available;
                    _start = 0;
                    _buffer = nb;
                }
                else
                {
                    Array.Copy(_buffer, _start, _buffer, 0, Available);
                    _end = Available;
                    _start = 0;
                }
            }
            Array.Copy(chunk, 0, _buffer, _end, chunk.Length);
            _end += chunk.Length;
        }
    }
}
