using EverLoader.Helpers;
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace EverLoader.Services
{
    /// <summary>
    /// Native C# port of the Windows-only "Build Folders.cmd" / "Make Wallpapers.cmd" scripts
    /// (which relied on cmd.exe, cscript and ImageMagick's magick.exe).
    /// Creates an EverSD sub-folder structure on the MicroSD card.
    /// </summary>
    public static class SdFolderBuilder
    {
        private static byte[] Res(string name) => Properties.Resources.Bytes($"Folders.{name}")
            ?? throw new InvalidOperationException($"Missing embedded resource {name}");

        public static string SanitizeFolderName(string name)
        {
            var fname = name ?? "";
            foreach (var c in new[] { " ", "'", ",", ".", "(", ")", "[", "]", "@", "^", "&", "!" })
                fname = fname.Replace(c, "");
            return fname;
        }

        /// <returns>The folder name (without special chars) that was created under /folders</returns>
        public static string CreateFolder(string sdDrive, string displayName, string iconPngPath, string wallpaperPath)
        {
            var root = SDCardHelper.GetVolumeRoot(sdDrive);
            var name = displayName.Trim();
            var fname = SanitizeFolderName(name);
            if (string.IsNullOrEmpty(fname)) throw new ArgumentException("Please enter a valid folder name");

            var tempDir = Path.Combine(Path.GetTempPath(), "everfolders");
            Directory.CreateDirectory(tempDir);
            File.WriteAllBytes(Path.Combine(tempDir, "0.png"), Res("0.png"));
            File.WriteAllBytes(Path.Combine(tempDir, "0_hd.png"), Res("0_hd.png"));
            File.WriteAllBytes(Path.Combine(tempDir, "0_1080.png"), Res("0_1080.png"));

            string P(params string[] parts) => Path.Combine(new[] { root }.Concat(parts).ToArray());
            void Write(string path, byte[] bytes) { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllBytes(path, bytes); }
            void WriteText(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, text, new UTF8Encoding(false)); }
            string Text(string res) => Encoding.UTF8.GetString(Res(res));

            // root level folders
            foreach (var d in new[] { "folders", "game", "retroarch", "special" }) Directory.CreateDirectory(P(d));

            // root cartridge.json (only if missing, so the existing cart name is kept)
            if (!File.Exists(P("cartridge.json")))
                WriteText(P("cartridge.json"), Text("cartridge.json").Replace("CHANGE_ME", "EverSD"));

            // the sub-folder itself
            foreach (var d in new[] { "game", "retroarch", "special" }) Directory.CreateDirectory(P("folders", fname, d));
            WriteText(P("folders", fname, "cartridge.json"), Text("cartridge.json").Replace("CHANGE_ME", name));
            Write(P("folders", fname, "special", "_HOME.sh"), Res("_HOME.sh"));
            Write(P("folders", fname, "game", "_HOME"), Res("_HOME"));
            Write(P("folders", fname, "game", "_HOME.json"), Res("_HOME.json"));
            Write(P("folders", fname, "game", "_HOME0_1080.png"), Res("_HOME0_1080.png"));
            Write(P("folders", fname, "game", "_HOME0.png"), Res("_HOME0.png"));
            Write(P("folders", fname, "game", "_HOME0_hd.png"), Res("_HOME0_hd.png"));

            // launcher entry in the root menu which opens the folder
            Write(P("game", $"_{fname}"), Res("_HOME"));
            WriteText(P("game", $"_{fname}.json"), Text("open_folder.json").Replace("CHANGE_ME", $"_{fname}").Replace("CHANGE_NAME", name));
            Write(P("special", $"_{fname}.sh"), Res("open_folder.sh"));

            // folder artwork (resize keeping aspect ratio, centered on blank canvas of exact size)
            ImageManager.ResizeToFile(iconPngPath, P("game", $"_{fname}0.png"), 112, 157, stretch: false, Path.Combine(tempDir, "0.png"));
            ImageManager.ResizeToFile(iconPngPath, P("game", $"_{fname}0_hd.png"), 210, 295, stretch: false, Path.Combine(tempDir, "0_hd.png"));
            ImageManager.ResizeToFile(iconPngPath, P("game", $"_{fname}0_1080.png"), 474, 666, stretch: false, Path.Combine(tempDir, "0_1080.png"));

            // optional wallpapers
            if (!string.IsNullOrEmpty(wallpaperPath))
            {
                Write(P("folders", "bottomfade.png"), Res("bottomfade.png"));
                ImageManager.ResizeToFile(wallpaperPath, P("folders", fname, "wallpaper.png"), 1920, 1080, stretch: true);
                ImageManager.ResizeToFile(wallpaperPath, P("folders", fname, "wallpaper720.png"), 1280, 720, stretch: true);
                ImageManager.ResizeToFile(wallpaperPath, P("folders", fname, "wallpaper272.png"), 480, 272, stretch: true);
            }

            SDCardHelper.RemoveAppleDoubleFiles(P("folders", fname));
            SDCardHelper.RemoveAppleDoubleFiles(P("game"));
            SDCardHelper.RemoveAppleDoubleFiles(P("special"));
            return fname;
        }
    }
}
