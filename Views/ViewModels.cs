using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using EverLoader.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace EverLoader.Views
{
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Raise([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (Equals(field, value)) return false;
            field = value; Raise(name); return true;
        }
    }

    /// <summary>Sidebar entry: a library filter, a platform, or a section header.</summary>
    /// <summary>Console icons by KyleBing (CC BY 4.0), one per EverLoader platform id, in Assets/Consoles.</summary>
    public static class ConsoleIcons
    {
        private static readonly Dictionary<int, Bitmap> _cache = new Dictionary<int, Bitmap>();

        public static Bitmap For(int platformId)
        {
            if (platformId <= 0) return null;
            lock (_cache)
            {
                if (_cache.TryGetValue(platformId, out var cached)) return cached;
                Bitmap bmp = null;
                try
                {
                    var uri = new Uri($"avares://RetroShelf/Assets/Consoles/{platformId}.png");
                    if (AssetLoader.Exists(uri)) { using var s = AssetLoader.Open(uri); bmp = new Bitmap(s); }
                }
                catch { /* no icon */ }
                _cache[platformId] = bmp;
                return bmp;
            }
        }
    }

    public class NavItem : Observable
    {
        private int _count;
        public string Key { get; set; }
        public string Icon { get; set; }
        public Bitmap IconImage { get; set; }
        public bool HasIconImage => IconImage != null;
        public string Text { get; set; }
        public string Tip { get; set; }
        public bool IsHeader { get; set; }
        public int Count { get => _count; set => Set(ref _count, value); }
    }

    /// <summary>A game cover in the library grid.</summary>
    public class GameCard : Observable
    {
        private static readonly Color[][] Palettes =
        {
            new[] { Color.Parse("#5B3CC4"), Color.Parse("#E0559B") },
            new[] { Color.Parse("#1E6FD9"), Color.Parse("#30C9B0") },
            new[] { Color.Parse("#D9480F"), Color.Parse("#F5B700") },
            new[] { Color.Parse("#2B8A3E"), Color.Parse("#94D82D") },
            new[] { Color.Parse("#862E9C"), Color.Parse("#4263EB") },
            new[] { Color.Parse("#C92A2A"), Color.Parse("#7048E8") },
            new[] { Color.Parse("#0B7285"), Color.Parse("#5C7CFA") },
        };

        private Bitmap _thumb;
        private int _thumbVersion;

        public GameCard(GameInfo game, Func<GameInfo, Platform> platformOf)
        {
            Game = game;
            PlatformOf = platformOf;
            var pal = Palettes[(game.Id ?? "").Aggregate(7, (h, ch) => unchecked(h * 31 + ch)) is var hash ? (hash & 0x7fffffff) % Palettes.Length : 0];
            PlaceholderBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(pal[0], 0), new GradientStop(pal[1], 1) }
            };
        }

        public GameInfo Game { get; }
        private Func<GameInfo, Platform> PlatformOf { get; }
        public string Id => Game.Id;
        public IBrush PlaceholderBrush { get; }

        public string Title => Game.romTitle;
        public string Initials
        {
            get
            {
                var words = (Game.romTitle ?? "?").Split(new[] { ' ', '-', ':', '_' }, StringSplitOptions.RemoveEmptyEntries)
                    .Where(w => char.IsLetterOrDigit(w[0])).Take(2).Select(w => char.ToUpperInvariant(w[0]));
                var s = string.Concat(words);
                return s.Length == 0 ? "?" : s;
            }
        }

        public string PlatformShort
        {
            get
            {
                var p = PlatformOf(Game);
                if (p == null) return "Unknown";
                var name = p.Name ?? p.Alias;
                var i = name.IndexOf(" (", StringComparison.Ordinal);
                return i > 0 ? name.Substring(0, i) : name;
            }
        }

        public string Year => Game.romReleaseDate?.Length >= 4 ? Game.romReleaseDate.Substring(0, 4) : null;

        public string Subtitle
        {
            get
            {
                var parts = new[] { Year, string.IsNullOrWhiteSpace(Game.romGenre) ? null : Game.romGenre }.Where(p => p != null);
                var s = string.Join(" · ", parts);
                return s.Length == 0 ? PlatformShort : s;
            }
        }

        public bool IsNew => Game.IsRecentlyAdded;

        public bool IsChecked
        {
            get => Game.IsSelected;
            set
            {
                if (Game.IsSelected == value) return;
                Game.IsSelected = value;
                Raise();
                SelectionToggled?.Invoke(this, EventArgs.Empty);
            }
        }
        public static event EventHandler SelectionToggled;

        public Bitmap Thumb { get => _thumb; private set { if (Set(ref _thumb, value)) Raise(nameof(HasThumb)); } }
        public bool HasThumb => _thumb != null;

        public Bitmap PlatformIcon => ConsoleIcons.For(Game.romPlatformId);
        public bool HasPlatformIcon => PlatformIcon != null;

        private bool _isFetching;
        /// <summary>True while game info is being fetched for this game (shows the fetching animation).</summary>
        public bool IsFetching { get => _isFetching; set { _isFetching = value; Raise(nameof(IsFetching)); } }

        public void Refresh()
        {
            Raise(nameof(Title)); Raise(nameof(Initials)); Raise(nameof(Subtitle));
            Raise(nameof(PlatformShort)); Raise(nameof(IsChecked)); Raise(nameof(IsNew));
            Raise(nameof(PlatformIcon)); Raise(nameof(HasPlatformIcon));
        }

        /// <summary>Loads (or reloads) the cover thumbnail in the background.</summary>
        public void LoadThumb()
        {
            var version = ++_thumbVersion;
            var path = new[] { Game.ImageHD, Game.Image1080, Game.Image }.FirstOrDefault(p => p != null && File.Exists(p));
            if (path == null) { Thumb = null; return; }
            Task.Run(() =>
            {
                try
                {
                    using var ms = new MemoryStream(File.ReadAllBytes(path));
                    return Bitmap.DecodeToWidth(ms, 328, BitmapInterpolationMode.HighQuality);
                }
                catch { return null; }
            }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                if (version == _thumbVersion) Thumb = t.Result;
            }));
        }
    }

    public class PlatformItem
    {
        public string Text { get; set; }
        public int Id { get; set; }
        public bool IsHeader { get; set; }
        public FontWeight Weight => IsHeader ? FontWeight.Bold : FontWeight.Normal;
        public double Opacity => IsHeader ? 0.6 : 1;
        public Thickness Indent => IsHeader ? new Thickness(0) : new Thickness(10, 0, 0, 0);
        public override string ToString() => Text;
    }

    public class CoreItem
    {
        public CoreItem(string text, string value) { Text = text; Value = value; }
        public string Text { get; }
        public string Value { get; }
        public override string ToString() => Text;
    }
}
