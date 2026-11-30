// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Globalization;

namespace Neolink.Notifications;

/// <summary>An animated GIF of an event's footage for webhooks: the whole clip, played back fast.</summary>
internal static class EventAnimation
{
    internal const int Frames = 40;
    internal const int Width = 480;
    internal const int PlayFps = 8;
    /// <summary>Above this the receiver is likely to refuse it (Discord takes 10 MB).</summary>
    internal const long MaxBytes = 8L * 1024 * 1024;

    private const string Palette =
        "split[a][b];[a]palettegen=max_colors=128:stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle";

    /// <summary>Speeds <paramref name="seconds"/> of footage up until it fits in <paramref name="frames"/> frames.</summary>
    internal static string ClipFilter(double seconds, int frames, int width)
    {
        double speed = Math.Max(1, seconds * PlayFps / Math.Max(1, frames));
        return string.Create(CultureInfo.InvariantCulture,
            $"setpts=PTS/{speed:0.######},fps={PlayFps},scale={width}:-2:flags=lanczos,{Palette}");
    }

    internal static string StillsFilter(int width) =>
        string.Create(CultureInfo.InvariantCulture, $"scale={width}:-2:flags=lanczos,{Palette}");

    /// <summary>The clip at <paramref name="path"/> as a GIF; read through the vault, so encrypted footage works.</summary>
    internal static Task<byte[]> FromClipAsync(string ffmpeg, string path, double seconds, int frames, int width) =>
        EventEmailer.RunFfmpegAsync(ffmpeg, new[] { "-i", "pipe:0" },
            new[] { "-an", "-vf", ClipFilter(seconds, frames, width), "-frames:v", frames.ToString(CultureInfo.InvariantCulture), "-f", "gif", "pipe:1" },
            (stdin, ct) => EventEmailer.FeedClipAsync(path, stdin, ct));

    /// <summary>Already decoded JPEG frames as a GIF, for footage that never touched a file.</summary>
    internal static Task<byte[]> FromJpegsAsync(string ffmpeg, IReadOnlyList<byte[]> jpegs, int width) =>
        EventEmailer.RunFfmpegAsync(ffmpeg,
            new[] { "-f", "image2pipe", "-c:v", "mjpeg", "-framerate", PlayFps.ToString(CultureInfo.InvariantCulture), "-i", "pipe:0" },
            new[] { "-vf", StillsFilter(width), "-f", "gif", "pipe:1" },
            async (stdin, ct) =>
            {
                foreach (var jpeg in jpegs) await stdin.WriteAsync(jpeg, ct).ConfigureAwait(false);
            });

    /// <summary>Runs <paramref name="make"/> at full size, then once smaller when the result is too big; null when both are.</summary>
    internal static async Task<byte[]?> FitAsync(Func<int, int, Task<byte[]>> make, long maxBytes = MaxBytes)
    {
        foreach (var (frames, width) in new[] { (Frames, Width), (24, 320) })
        {
            var gif = await make(frames, width).ConfigureAwait(false);
            if (IsGif(gif) && gif.LongLength <= maxBytes) return gif;
            if (!IsGif(gif)) return null;
        }
        return null;
    }

    internal static bool IsGif(byte[] data) =>
        data.Length > 6 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F' && data[3] == '8';
}
