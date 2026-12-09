// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Collections.Concurrent;
using Neolink.Recording;

namespace Neolink.Notifications;

/// <summary>
/// Serves an event as an animated GIF over HTTP (GET /media/events/{id}/animation.gif —
/// outside /api on purpose, the session gate owns that prefix and notification-image
/// clients carry no session), so a notification's image field can point at the moving
/// preview instead of its base64 copy. The FIRST request generates it from the best footage available
/// (a few seconds of ffmpeg) and caches it as animation.gif next to the clip;
/// later requests read the file. When a notification goes out, the server prewarms the
/// render in parallel with the send (Notifier.DeliverAsync), so that first request —
/// usually a phone's notification-image fetch — lands on work already running or done. While an event still runs, a cached GIF is only
/// a slice up to the fetch — the record's close drops it (EventStore.Save), so
/// the next view after the end rebuilds from the finished footage (and a better
/// camera copy arriving late for a closed event regenerates the same way).
/// Source selection mirrors <see cref="EventEmailer"/>'s moving image: the
/// camera's own copy when there is one, else Neolink's preview/clip; a RUNNING
/// event in "memory" snapshot mode has no file safe to read yet and reports so.
/// </summary>
public sealed class EventGif
{
    private readonly EventStore _events;
    private readonly Func<NotificationSettings> _settings;

    // One in-flight generation per event: a burst of taps must not run ffmpeg N
    // times for the same id. Entries stay put — they are created only by humans
    // tapping, a handful at most per event over the store's whole life.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _gates =
        new(StringComparer.OrdinalIgnoreCase);

    public EventGif(EventStore events, Func<NotificationSettings> settings)
    {
        _events = events;
        _settings = settings;
    }

    /// <summary>The event's GIF file path (generated on first call), or null with
    /// a short reason suitable for a 404 body. Never throws: this is a public
    /// media route, and a bad event must 404, not 500.</summary>
    public async Task<(string? Path, string? Error)> GetAsync(string id, CancellationToken ct)
    {
        var rec = _events.Find(id);
        if (rec == null) return (null, "unknown event");

        var dir = _events.EventDir(rec);
        var path = System.IO.Path.Combine(dir, "animation.gif");
        if (System.IO.File.Exists(path)) return (path, null);

        // The same source rules as the webhook's moving image (EventEmailer.AnimationAsync):
        // the camera's own copy first — it reaches into the pre-roll — then Neolink's
        // footage; while an event still runs in memory mode the clip is not safe to read.
        bool ongoing = rec.Ongoing;
        var end = ongoing ? DateTime.UtcNow : rec.EndUtc;
        double seconds = Math.Max(1, (end - rec.StartUtc).TotalSeconds);
        string? source = null;
        var camera = System.IO.Path.Combine(dir, "camera.mp4");
        if (rec.HasCameraClip && System.IO.File.Exists(camera))
        {
            source = camera;
            seconds = rec.CameraClipSeconds ?? seconds;
        }
        else if (!(ongoing && string.Equals(_settings().EventSnapshotMode, "memory", StringComparison.OrdinalIgnoreCase)))
        {
            var preview = System.IO.Path.Combine(dir, "preview.mp4");
            var clip = System.IO.Path.Combine(dir, "clip.mp4");
            source = rec.HasPreview && System.IO.File.Exists(preview) ? preview
                : rec.HasClip && System.IO.File.Exists(clip) ? clip : null;
        }
        if (source == null)
            return (null, "this event has no footage to animate" +
                          (ongoing && string.Equals(_settings().EventSnapshotMode, "memory", StringComparison.OrdinalIgnoreCase)
                              ? " while it is still running (in-memory snapshot mode never opens a mid-write clip)"
                              : ""));
        if (Media.Ffmpeg.ExePath is not { } ffmpeg)
            return (null, "ffmpeg is not installed on this server: the GIF cannot be generated " +
                          "(set NEOLINK_FFMPEG or install ffmpeg; the Docker image ships one)");

        var gate = _gates.GetOrAdd(rec.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (System.IO.File.Exists(path)) return (path, null); // a sibling request finished it
            byte[]? gif = null;
            try
            {
                gif = await EventAnimation.FitAsync((frames, width) =>
                    EventAnimation.FromClipAsync(ffmpeg, source, seconds, frames, width)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Warn($"{rec.Camera}: could not build the event's GIF ({Log.Flatten(ex)})");
            }
            if (gif == null)
                return (null, "the footage would not animate (it came out empty or above " +
                              $"{EventAnimation.MaxBytes / (1024 * 1024)} MB even after scaling down once)");

            // Publish atomically: a concurrent reader must never observe a partial GIF.
            var tmp = path + ".tmp";
            await System.IO.File.WriteAllBytesAsync(tmp, gif, ct).ConfigureAwait(false);
            try { System.IO.File.Move(tmp, path, overwrite: true); }
            catch
            {
                try { System.IO.File.Delete(tmp); } catch { }
                throw;
            }
            Log.Info($"{rec.Camera}: event GIF built ({gif.Length / 1024} KB), cached for later views");
            return (path, null);
        }
        finally { gate.Release(); }
    }
}
