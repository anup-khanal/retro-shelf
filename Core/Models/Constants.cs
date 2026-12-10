using System;
using System.IO;
using System.Reflection;

namespace EverLoader.Models
{
    public static class Constants
    {
        /// <summary>
        /// On macOS the app bundle is read-only, so all game data lives in
        /// ~/Library/Application Support/RetroShelf/library/ (always ends with '/').
        /// Set EVERLOADER_DATA to override (e.g. to point at an existing data folder).
        /// </summary>
        public static readonly string APP_ROOT_FOLDER = ResolveDataFolder();

        public static string AppVersion =>
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

        private static string ResolveDataFolder()
        {
            var overridePath = Environment.GetEnvironmentVariable("EVERLOADER_DATA");
            var path = !string.IsNullOrWhiteSpace(overridePath)
                ? overridePath
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RetroShelf", "library");
            path = Path.GetFullPath(path);
            return path.EndsWith("/") ? path : path + "/";
        }
    }
}
