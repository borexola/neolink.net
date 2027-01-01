// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Globalization;
using System.Text.Json;
using Neolink.Config;

namespace Neolink.Recording;

public sealed class TimelineScrubSettings
{
    internal const string FileName = "instant-timeline-scrubbing.json";
    private static readonly string[] PriorState =
    {
        Notifications.SecretProtector.KeyFileName, "users.json", "settings.json", "settings.migrated-onvif-events",
        "camera-state.json", "camera-clock.json", "sd-listings.json", "segment-lengths", "storage-trend.json",
        "notifications.json", "emergency.json", "emergency-runtime.json", "ai.json", "detect.json",
        "detect-assets", "push.json", "apps.json",
    };

    private readonly string _file;
    private readonly object _gate = new();
    private volatile bool _enabled;

    public TimelineScrubSettings(string stateDir, string configPath, NeolinkConfig config)
    {
        _file = Path.Combine(stateDir, FileName);
        var configDir = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
        try
        {
            if (Exists(_file))
            {
                _enabled = Read(_file);
                return;
            }

            // Like camera settings and accounts, carry a choice from the default state directory.
            var legacy = Path.Combine(configDir, FileName);
            if (Exists(legacy))
            {
                _enabled = Read(legacy);
                TrySet(_enabled);
                return;
            }

            // Decide before startup creates its own predecessor markers.
            TrySet(config.BootstrapInstantTimelineScrubbing && !HasPriorInstall(stateDir, configDir, configPath, config));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn($"Cannot determine the instant timeline scrubbing setting ({ex.Message}); leaving it off");
        }
    }

    public bool Enabled => _enabled;

    public bool TrySet(bool enabled)
    {
        lock (_gate)
        {
            var temp = $"{_file}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(fs, enabled);
                    fs.Flush(flushToDisk: true);
                }
                File.Move(temp, _file, overwrite: true);
                _enabled = enabled;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Cannot save the instant timeline scrubbing setting: {ex.Message}");
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                return false;
            }
        }
    }

    private static bool Read(string file) => JsonSerializer.Deserialize<bool>(File.ReadAllText(file));

    // File.Exists hides unreadable volumes, which must not count as fresh.
    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool HasPriorInstall(string stateDir, string configDir, string configPath, NeolinkConfig config)
    {
        if (config.HasDisabledRecording || Exists(configPath + ".bak")
            || PriorState.Any(name => Exists(Path.Combine(stateDir, name)))
            || PriorState.Any(name => Exists(Path.Combine(configDir, name))))
            return true;

        var roots = new[] { config.Recording?.Path, config.Recording?.ClipsPath, config.Recording?.ArchivePath,
            Path.Combine(configDir, "recordings") };
        if (configDir == "/config")
            roots = roots.Concat(new[] { "/recordings", "/clips", "/archive" }).ToArray();
        return roots.Where(root => !string.IsNullOrEmpty(root)).Distinct().Any(root => HasPriorFootage(root!));
    }

    private static bool HasPriorFootage(string root)
    {
        if (!Exists(root)) return false;
        if (Exists(Path.Combine(root, "settings.json")) || Exists(Path.Combine(root, "bookmarks.json"))) return true;
        foreach (var camera in Directory.EnumerateDirectories(root))
        {
            if (Exists(Path.Combine(camera, "continuous"))) return true;
            if (Directory.EnumerateDirectories(camera, "????-??-??").Any(day =>
                DateOnly.TryParseExact(Path.GetFileName(day), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _)))
                return true;
        }
        return false;
    }
}
