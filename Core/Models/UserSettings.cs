using EverLoader.Enums;
using EverLoader.Services;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace EverLoader.Models
{
    public class UserSettings
    {
        #region private properties
        private bool _optimizeImageSizes = true;
        private string _scrapeSource = ScrapeSources.TheGamesDB;
        private DateTime? _lastUpdateCheck;
        private int _artworkVersion;
        #endregion

        #region public properties
        public bool OptimizeImageSizes { get => _optimizeImageSizes; set => NotifyChange(ref _optimizeImageSizes, value); }
        /// <summary>Where game info and artwork come from: TheGamesDB or ScreenScraper.</summary>
        public string ScrapeSource { get => _scrapeSource; set => NotifyChange(ref _scrapeSource, value); }
        /// <summary>When RetroShelf last checked GitHub for a new version (UTC).</summary>
        public DateTime? LastUpdateCheck { get => _lastUpdateCheck; set => NotifyChange(ref _lastUpdateCheck, value); }
        /// <summary>Which artwork drawing method the library's images were last made with (see GamesManager.ArtworkVersion).</summary>
        public int ArtworkVersion { get => _artworkVersion; set => NotifyChange(ref _artworkVersion, value); }
        #endregion

        public event EventHandler UserSettingsChanged;
        internal void NotifyChange<T>(ref T backVar, T value)
        {
            backVar = value;
            if (UserSettingsChanged != null) UserSettingsChanged(this, EventArgs.Empty);
        }
    }

    public static class ScrapeSources
    {
        public const string TheGamesDB = "TheGamesDB";
        public const string ScreenScraper = "ScreenScraper";
    }
}
