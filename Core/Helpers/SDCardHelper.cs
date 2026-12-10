using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EverLoader.Helpers
{
    public class SdVolume
    {
        public string Name { get; set; }
        public string Path { get; set; } // always ends with '/'
        public long TotalSize { get; set; }
        public string Format { get; set; }
    }

    public static class SDCardHelper
    {
        /// <summary>
        /// macOS: every mounted external volume shows up under /Volumes.
        /// We list them all (except the boot volume), because macOS does not reliably
        /// report SD-card readers as "removable".
        /// </summary>
        public static SdVolume[] FindRemovableDrives()
        {
            var result = new List<SdVolume>();
            if (!Directory.Exists("/Volumes")) return result.ToArray();

            foreach (var dir in new DirectoryInfo("/Volumes").GetDirectories())
            {
                try
                {
                    // the boot volume is a symlink to "/"
                    if (dir.LinkTarget != null) continue;
                    if (dir.Name.StartsWith(".")) continue;
                    var drive = new DriveInfo(dir.FullName);
                    if (!drive.IsReady) continue;
                    if (drive.RootDirectory.FullName.TrimEnd('/') != dir.FullName.TrimEnd('/')) continue; // not a mount point
                    var format = drive.DriveFormat ?? "";
                    // skip disk images of apps, network shares, time machine etc.
                    if (format.Equals("hfs", StringComparison.OrdinalIgnoreCase) && dir.Name.StartsWith("com.apple")) continue;
                    if (format.Equals("autofs", StringComparison.OrdinalIgnoreCase)) continue;
                    result.Add(new SdVolume
                    {
                        Name = dir.Name,
                        Path = EnsureTrailingSlash(dir.FullName),
                        TotalSize = drive.TotalSize,
                        Format = format
                    });
                }
                catch { /* ignore volumes we cannot inspect */ }
            }
            return result.ToArray();
        }

        public static string EnsureTrailingSlash(string path)
            => path == null ? null : (path.EndsWith("/") ? path : path + "/");

        /// <summary>
        /// Replacement for Windows' Path.GetPathRoot(sdDrive): returns the root of the
        /// mounted volume (e.g. "/Volumes/EVERSD/") for any path on that volume,
        /// such as "/Volumes/EVERSD/folders/Shooters/".
        /// </summary>
        public static string GetVolumeRoot(string path)
        {
            if (path == null) return null;
            var full = System.IO.Path.GetFullPath(path);
            if (full.StartsWith("/Volumes/"))
            {
                var parts = full.Substring("/Volumes/".Length).Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0) return $"/Volumes/{parts[0]}/";
            }
            // not on an external volume (e.g. a test folder): if it is a sub folder of an
            // EverSD "folders" directory, use the parent of "folders" as the root.
            var idx = full.IndexOf("/folders/", StringComparison.Ordinal);
            if (idx > 0) return EnsureTrailingSlash(full.Substring(0, idx));
            return EnsureTrailingSlash(full);
        }

        /// <summary>
        /// macOS writes "._*" AppleDouble files when copying onto FAT/exFAT cards.
        /// The Evercade doesn't need them, and they confuse its game scanner, so remove them.
        /// </summary>
        public static void RemoveAppleDoubleFiles(string root, bool recursive = true)
        {
            try
            {
                if (!Directory.Exists(root)) return;
                foreach (var f in Directory.EnumerateFiles(root, "._*", new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true, AttributesToSkip = 0 }))
                {
                    try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }
    }
}
