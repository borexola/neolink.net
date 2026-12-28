// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
namespace Neolink.Config;

/// <summary>Writes settings files that hold secrets.</summary>
internal static class PrivateFile
{
    /// <summary>Replaces <paramref name="path"/> through a new temp file that is owner-only from the start.
    /// A mount without file modes (SMB, some NAS shares) still gets the save.</summary>
    public static void Write(string path, string text)
    {
        // A name of its own: a file left by an interrupted save may be open to others.
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var fs = new FileStream(tmp, options))
            {
                using var w = new StreamWriter(fs);
                w.Write(text);
                w.Flush();
                fs.Flush(flushToDisk: true); // on disk before the rename, so a crash leaves the old file or the new one
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
        try { File.Delete(path + ".tmp"); } catch { } // left by an interrupted save of an older version
    }
}
