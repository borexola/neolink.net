// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
namespace Neolink.Config;

/// <summary>Writes settings files that hold secrets.</summary>
internal static class PrivateFile
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Replaces <paramref name="path"/> through a temp file that is owner-only before any content goes in.
    /// A mount that refuses modes (SMB, some NAS shares) still gets the save.</summary>
    public static void Write(string path, string text)
    {
        var tmp = path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnly;
        using (var fs = new FileStream(tmp, options))
        {
            // A temp file left by an interrupted save keeps its old mode, so set it here too.
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(tmp, OwnerOnly); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            using var w = new StreamWriter(fs);
            w.Write(text);
            w.Flush();
            fs.Flush(flushToDisk: true); // on disk before the rename, so a crash leaves the old file or the new one
        }
        File.Move(tmp, path, overwrite: true);
    }
}
