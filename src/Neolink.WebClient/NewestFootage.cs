// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
namespace Neolink.WebClient;

/// <summary>Where the timeline's "next event" goes on today once no event is left. Times are seconds into the day.</summary>
public static class NewestFootage
{
    /// <summary>Kept behind the newest frame: a file still being written reaches the browser up to about 12 s late.</summary>
    public const double Margin = 20;

    /// <summary>The cursor's new position, or null when there is no newer footage. It moves back only from a spot past now.</summary>
    public static double? Target(IReadOnlyCollection<(double Start, double End)> footage, double now, double cursor)
    {
        var past = footage.Where(f => f.Start < now).ToList();
        if (past.Count == 0) return null;
        var newest = past.MaxBy(f => Math.Min(f.End, now));
        double end = Math.Min(newest.End, now);
        bool ahead = cursor >= now || (cursor >= now - 1 && end >= now - 1);
        if (!ahead && cursor >= end - 1) return null; // recording stopped before the cursor
        double target = Math.Max(0, end - Margin);
        if (!ahead) target = Math.Max(target, cursor);
        // A camera that just came back: its first seconds, not the gap before them.
        return past.Any(f => target >= f.Start && target < f.End) ? target : newest.Start;
    }
}
