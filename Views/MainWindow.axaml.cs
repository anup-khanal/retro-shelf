using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using EverLoader.Enums;
using EverLoader.Extensions;
using EverLoader.Helpers;
using EverLoader.Models;
using EverLoader.Services;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace EverLoader.Views
{
    public partial class MainWindow : Window
    {
        private readonly GamesManager _gamesManager;
        private readonly ScrapeManager _scrapeManager;
        private readonly RomManager _romManager;
        private readonly ImageManager _imageManager;
        private readonly AppUpdateManager _appUpdateManager;
        private readonly AppSettings _appSettings;
        private readonly UserSettingsManager _userSettingsManager;
        private readonly ScreenScraperClient _screenScraper;

        private readonly Dictionary<string, GameCard> _cards = new();
        private readonly ObservableCollection<GameCard> _visible = new();
        private readonly ObservableCollection<NavItem> _nav = new();
        private readonly HashSet<GameInfo> _dirtyGames = new();
        private readonly SemaphoreSlim _saveLock = new(1, 1);
        private DispatcherTimer _saveTimer;
        private DispatcherTimer _sdWatchTimer;
        private DispatcherTimer _toastTimer;

        private GameInfo _game;              // game shown in the detail drawer
        private bool _loading;               // suppresses change handlers while filling the drawer
        private bool _refreshingGrid;
        private bool _refreshingNav;
        private NavItem _currentNav;
        private int _bannerOffset;
        private string _lastAutoDetectedSd;
        private readonly HashSet<string> _sdImportOffered = new HashSet<string>(); // cards already asked about this session

        public string SDDrive { get; private set; }

        private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };

        public MainWindow()
        {
            var sp = Program.ServiceProvider;
            _gamesManager = sp.GetRequiredService<GamesManager>();
            _scrapeManager = sp.GetRequiredService<ScrapeManager>();
            _romManager = sp.GetRequiredService<RomManager>();
            _imageManager = sp.GetRequiredService<ImageManager>();
            _appUpdateManager = sp.GetRequiredService<AppUpdateManager>();
            _appSettings = sp.GetRequiredService<AppSettings>();
            _userSettingsManager = sp.GetRequiredService<UserSettingsManager>();
            _screenScraper = sp.GetRequiredService<ScreenScraperClient>();
            _imageManager.ImagesUpdated += g => Dispatcher.UIThread.Post(() => OnGameImagesUpdated(g));
            _gamesManager.FetchingGame += (g, on) => Dispatcher.UIThread.Post(() =>
            {
                if (_cards.TryGetValue(g.Id, out var c)) c.IsFetching = on;
            });

            InitializeComponent();

            gamesList.ItemsSource = _visible;
            navList.ItemsSource = _nav;
            cbSort.SelectedIndex = 0;
            cbMaxPlayers.ItemsSource = new[] { 1, 2, 3, 4 };
            cbGenre.ItemsSource = _appSettings.Genres.Select(g => g.Name)
                .Concat(new[] { "Action", "Action / Shooting", "Adventure", "Educational", "Fighting", "Puzzle", "Racing", "Racing / Sports", "RPG", "Shoot-'em-Up", "Simulation", "Sports", "Table" })
                .Distinct().OrderBy(g => g).ToList();
            OptimizeMenuItem.IsChecked = _userSettingsManager.UserSettings.OptimizeImageSizes;
            ShowScrapeSource();

            _gamesManager.PlatformSelector = (platforms, game) =>
                Dispatcher.UIThread.InvokeAsync(() => Dialogs.SelectPlatform(this, platforms, game));

            GameCard.SelectionToggled += (_, _) => OnSdSelectionChanged();

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _saveTimer.Tick += async (_, _) => { _saveTimer.Stop(); await FlushSaves(); };
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); toast.IsVisible = false; };

            PopulatePlatformCombobox();
            WireEditors();
            WireDropZones();

            AddHandler(DragDrop.DragOverEvent, Window_DragOver);
            AddHandler(DragDrop.DragLeaveEvent, (_, _) => dropHint.IsVisible = false);
            AddHandler(DragDrop.DropEvent, Window_Drop);

            Opened += MainWindow_Opened;
            Closing += async (_, _) => await FlushSaves();
        }

        // =====================================================================
        //  Startup
        // =====================================================================
        private async void MainWindow_Opened(object sender, EventArgs e)
        {
            await RunWithProgress("Loading your library…", p => Task.Run(() => _gamesManager.ReadGames(p)));

            foreach (var g in _gamesManager.Games) AddCard(g);
            BuildNav(selectKey: nameof(RomFeatureFilter.AllRoms));
            UpdateSelectedCount();

            _ = Task.Run(async () => { try { await _romManager.Init(); } catch { } });

            // watch for MicroSD cards being inserted / removed
            _sdWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _sdWatchTimer.Tick += async (_, _) => await WatchSdCards();
            _sdWatchTimer.Start();
            await WatchSdCards();

            await CheckForUpdates(userAsked: false);

            if (ScrapeSource == ScrapeSources.ScreenScraper ? !_screenScraper.IsConfigured : string.IsNullOrWhiteSpace(_appSettings.Secrets?.TheGamesDBApi_ApiKey))
            {
                ShowToast(ScrapeSource == ScrapeSources.ScreenScraper
                    ? "Tip: add your ScreenScraper login (Settings menu) to fetch box art automatically"
                    : "Tip: add a TheGamesDB API key (Settings menu) to fetch box art automatically", 7);
            }
        }

        // =====================================================================
        //  Progress + toast
        // =====================================================================
        private async Task RunWithProgress(string text, Func<IProgress<(string, int, int)>, Task> work)
        {
            lblProgress.Text = text;
            lblProgressCount.Text = "";
            progressBar.IsIndeterminate = true;
            progressOverlay.IsVisible = true;
            var progress = new Progress<(string action, int item, int total)>(p =>
            {
                lblProgress.Text = p.action;
                if (p.total > 0)
                {
                    progressBar.IsIndeterminate = false;
                    progressBar.Value = 100.0 * p.item / p.total;
                    lblProgressCount.Text = $"{p.item} of {p.total}";
                }
            });
            try { await work(progress); }
            finally { progressOverlay.IsVisible = false; }
        }

        private void ShowToast(string text, double seconds = 3.5)
        {
            toastText.Text = text;
            toast.IsVisible = true;
            _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void TitleBar_PointerPressed(object sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not TextBox)
            {
                if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                else BeginMoveDrag(e);
            }
        }

        // =====================================================================
        //  Library grid + sidebar
        // =====================================================================
        private GameCard AddCard(GameInfo g)
        {
            var card = new GameCard(g, _gamesManager.GetGamePlatform);
            _cards[g.Id] = card;
            card.LoadThumb();
            return card;
        }

        private static readonly (RomFeatureFilter filter, string icon, string text)[] Filters =
        {
            (RomFeatureFilter.AllRoms, "🎮", "All Games"),
            (RomFeatureFilter.RecentlyAdded, "✨", "Recently Added"),
            (RomFeatureFilter.SelectedForSync, "💾", "On MicroSD"),
            (RomFeatureFilter.RomsWithoutBoxart, "🖼", "Missing Box Art"),
            (RomFeatureFilter.RomsWithoutBanner, "🏞", "Missing Banner"),
            (RomFeatureFilter.RomsWithoutDescription, "📝", "Missing Description"),
        };

        private IEnumerable<GameInfo> GamesFor(string key)
        {
            var games = _gamesManager.Games;
            if (key != null && key.StartsWith("p:") && int.TryParse(key.Substring(2), out int pid))
                return games.Where(g => g.romPlatformId == pid);
            if (!Enum.TryParse(key, out RomFeatureFilter f)) return games;
            return f switch
            {
                RomFeatureFilter.SelectedForSync => games.Where(g => g.IsSelected),
                RomFeatureFilter.RecentlyAdded => games.Where(g => g.IsRecentlyAdded),
                RomFeatureFilter.RomsWithoutBanner => games.Where(g => g.ImageBanner == null),
                RomFeatureFilter.RomsWithoutBoxart => games.Where(g => g.Image == null && g.Image1080 == null),
                RomFeatureFilter.RomsWithoutDescription => games.Where(g => string.IsNullOrWhiteSpace(g.romDescription)),
                _ => games
            };
        }

        private void BuildNav(string selectKey = null)
        {
            selectKey ??= _currentNav?.Key ?? nameof(RomFeatureFilter.AllRoms);
            _refreshingNav = true;
            _nav.Clear();
            _nav.Add(new NavItem { IsHeader = true, Text = "LIBRARY" });
            foreach (var f in Filters)
                _nav.Add(new NavItem { Key = f.filter.ToString(), Icon = f.icon, Text = f.text });
            var platforms = _gamesManager.GetExistingGamePlatforms().OrderBy(p => p.GroupAndName).ToList();
            if (platforms.Any())
            {
                _nav.Add(new NavItem { IsHeader = true, Text = "PLATFORMS" });
                foreach (var p in platforms)
                    _nav.Add(new NavItem { Key = $"p:{p.Id}", Icon = "▸", IconImage = ConsoleIcons.For(p.Id), Text = ShortPlatformName(p), Tip = p.GroupAndName });
            }
            UpdateNavCounts();
            var sel = _nav.FirstOrDefault(n => n.Key == selectKey) ?? _nav[1];
            navList.SelectedItem = sel;
            _currentNav = sel;
            _refreshingNav = false;
            RefreshGrid();
        }

        private static string ShortPlatformName(Platform p)
        {
            var name = p.Name ?? p.Alias;
            var i = name.IndexOf(" (", StringComparison.Ordinal);
            return i > 0 ? name.Substring(0, i) : name;
        }

        private void UpdateNavCounts()
        {
            foreach (var n in _nav.Where(n => !n.IsHeader)) n.Count = GamesFor(n.Key).Count();
        }

        private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_refreshingNav) return;
            if (navList.SelectedItem is NavItem { IsHeader: true })
            {
                navList.SelectedItem = _currentNav;
                return;
            }
            _currentNav = navList.SelectedItem as NavItem ?? _currentNav;
            RefreshGrid();
        }

        private void Search_TextChanged(object sender, TextChangedEventArgs e) => RefreshGrid();
        private void Sort_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshGrid();
        private void Find_Click(object sender, EventArgs e) => tbSearch.Focus();

        private void RefreshGrid()
        {
            if (_currentNav == null || gamesList == null) return;
            IEnumerable<GameInfo> games = GamesFor(_currentNav.Key);

            var q = tbSearch.Text?.Trim();
            if (!string.IsNullOrEmpty(q))
            {
                games = games.Where(g => (g.romTitle ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
                    || (g.romPlatform ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
                    || (g.romGenre ?? "").Contains(q, StringComparison.OrdinalIgnoreCase));
            }

            games = cbSort.SelectedIndex switch
            {
                1 => games.OrderBy(g => g.romPlatform).ThenBy(g => g.romTitle, StringComparer.OrdinalIgnoreCase),
                2 => games.OrderBy(g => string.IsNullOrEmpty(g.romReleaseDate) ? "9999" : g.romReleaseDate).ThenBy(g => g.romTitle),
                3 => games.OrderByDescending(g => g.IsRecentlyAdded).ThenBy(g => g.romTitle, StringComparer.OrdinalIgnoreCase),
                _ => games.OrderBy(g => g.romTitle, StringComparer.OrdinalIgnoreCase)
            };

            var selectedIds = gamesList.SelectedItems?.OfType<GameCard>().Select(c => c.Id).ToHashSet() ?? new HashSet<string>();
            _refreshingGrid = true;
            _visible.Clear();
            foreach (var g in games)
            {
                if (_cards.TryGetValue(g.Id, out var card)) _visible.Add(card);
            }
            foreach (var c in _visible.Where(c => selectedIds.Contains(c.Id)).ToList()) gamesList.SelectedItems.Add(c);
            _refreshingGrid = false;

            lblViewTitle.Text = _currentNav.Text;
            var total = _visible.Count;
            var onSd = _visible.Count(c => c.IsChecked);
            lblViewSubtitle.Text = total == 0 ? "" : $"{total} game{(total == 1 ? "" : "s")}" + (onSd > 0 ? $"  ·  {onSd} on MicroSD" : "");
            UpdateCheckAll();
            UpdateFetchInfoButton();

            var libraryEmpty = !_gamesManager.Games.Any();
            emptyState.IsVisible = total == 0;
            btnEmptyAdd.IsVisible = libraryEmpty;
            lblEmptyTitle.Text = libraryEmpty ? "Your shelf is empty" : "Nothing here";
            lblEmptyText.Text = libraryEmpty
                ? "Drop ROM files anywhere on this window, or click Add Games. Box art, descriptions and banners are fetched automatically."
                : "No games match this view. Try another filter or clear the search.";

            if (_game != null && !_visible.Any(c => c.Game == _game) && gamesList.SelectedItems.Count == 0) HideDetail();
        }

        private IEnumerable<GameCard> SelectedCards => gamesList.SelectedItems?.OfType<GameCard>() ?? Enumerable.Empty<GameCard>();

        private void Games_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateFetchInfoButton();
            if (_refreshingGrid) return;
            // details only for a single game: with several selected (e.g. Select all) the panel would
            // show just one of them and look like only that game is selected
            var selected = SelectedCards.Take(2).ToList();
            if (selected.Count != 1) { HideDetail(); return; }
            var card = selected[0];
            if (card.Game != _game) ShowDetail(card.Game);
        }

        private void UpdateFetchInfoButton()
        {
            var n = SelectedCards.Count();
            btnFetchInfo.IsEnabled = n > 0 && _scrapeCts == null;
            lblFetchInfo.Text = n > 1 ? $"✨  Fetch Info ({n})" : "✨  Fetch Info";
            btnRedraw.IsEnabled = n > 0 && _scrapeCts == null;
            lblRedraw.Text = n > 1 ? $"🖌 Redraw art ({n})" : "🖌 Redraw art";
            ToolTip.SetTip(btnRedraw, n == 0
                ? "Select games first (⌘A selects all), then redraw their artwork"
                : $"Redraw box art and banner for {(n == 1 ? "the selected game" : $"the {n} selected games")} from the saved originals with the latest, sharper method. Nothing is downloaded.");
            ToolTip.SetTip(btnFetchInfo, n == 0
                ? "Select games first (⌘A selects all), then fetch their description and artwork"
                : $"Fetch description, box art and banner for {(n == 1 ? "the selected game" : $"the {n} selected games")} from {ScrapeSource}");
        }

        private void FetchInfoButton_Click(object sender, RoutedEventArgs e) => AutoScrape_Click(sender, e);

        // ---------- check / select all ----------
        private void UpdateCheckAll()
        {
            if (cbCheckAll == null) return;
            var total = _visible.Count;
            var on = _visible.Count(c => c.IsChecked);
            cbCheckAll.IsVisible = selectLinks.IsVisible = total > 0;
            cbCheckAll.IsChecked = on == 0 ? false : on == total ? true : (bool?)null;
            lblCheckAll.Text = on == total && total > 0
                ? $"All {total} marked for MicroSD"
                : $"Mark all {total} for MicroSD"; // how many are marked is shown under the title
        }

        private void CheckAll_Click(object sender, RoutedEventArgs e)
        {
            // from none or some → check all; from all → uncheck all
            var check = !_visible.All(c => c.IsChecked);
            foreach (var c in _visible.ToList()) c.IsChecked = check;
            OnSdSelectionChanged();
            if (_currentNav?.Key == nameof(RomFeatureFilter.SelectedForSync)) RefreshGrid();
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e) => gamesList.SelectAll();
        private void SelectNone_Click(object sender, RoutedEventArgs e) { gamesList.SelectedItems.Clear(); HideDetail(); }

        private async void Games_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.A && e.KeyModifiers.HasFlag(KeyModifiers.Meta))
            {
                e.Handled = true;
                gamesList.SelectAll();
                return;
            }
            if (e.Key == Key.Delete || (e.Key == Key.Back && e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
            {
                e.Handled = true;
                await DeleteSelectedGames();
            }
            else if (e.Key == Key.Space && SelectedCards.Any())
            {
                e.Handled = true;
                MarkSelected_Click(null, null);
            }
            else if (e.Key == Key.Escape)
            {
                gamesList.SelectedItems.Clear();
            }
        }

        private void OnSdSelectionChanged()
        {
            UpdateCheckAll();
            UpdateSelectedCount();
            UpdateNavCounts();
            if (_game != null && _cards.TryGetValue(_game.Id, out var c))
            {
                _loading = true;
                heroSdToggle.IsChecked = c.IsChecked;
                heroSdToggleText.Text = c.IsChecked ? "✓ On MicroSD" : "＋ Add to MicroSD";
                _loading = false;
            }
            var total = _visible.Count; var onSd = _visible.Count(x => x.IsChecked);
            lblViewSubtitle.Text = total == 0 ? "" : $"{total} game{(total == 1 ? "" : "s")}" + (onSd > 0 ? $"  ·  {onSd} on MicroSD" : "");
        }

        private void UpdateSelectedCount()
        {
            var n = _gamesManager.Games.Count(g => g.IsSelected);
            lblNumberOfGamesSelected.Text = $"{n} game{(n == 1 ? "" : "s")} marked for MicroSD";
            lblSyncButton.Text = n > 0 ? $"Sync {n} game{(n == 1 ? "" : "s")}" : "Sync to MicroSD";
        }

        private void MarkSelected_Click(object sender, EventArgs e)
        {
            var sel = SelectedCards.ToList();
            if (!sel.Any()) return;
            var newValue = !sel.All(c => c.IsChecked);
            foreach (var c in sel) c.IsChecked = newValue;
        }

        // =====================================================================
        //  Detail drawer
        // =====================================================================
        private void CloseDetail_Click(object sender, RoutedEventArgs e)
        {
            gamesList.SelectedItems.Clear();
            HideDetail();
        }

        private void HideDetail()
        {
            if (_game != null) _game.GameInfoChanged -= Game_GameInfoChanged;
            _game = null;
            detailPane.IsVisible = false;
        }

        private void ShowDetail(GameInfo game)
        {
            if (_game != null) _game.GameInfoChanged -= Game_GameInfoChanged;
            _game = game;
            detailPane.IsVisible = true;
            LoadDetail(full: true);
            _game.GameInfoChanged += Game_GameInfoChanged;
        }

        private static Bitmap LoadBitmap(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try { using var ms = new MemoryStream(File.ReadAllBytes(path)); return new Bitmap(ms); }
            catch { return null; }
        }

        private void LoadDetail(bool full)
        {
            if (_game == null) return;
            _loading = true;
            try
            {
                var platform = _gamesManager.GetGamePlatform(_game);
                _cards.TryGetValue(_game.Id, out var card);

                // hero
                UpdateHero();
                heroSdToggle.IsChecked = _game.IsSelected;
                heroSdToggleText.Text = _game.IsSelected ? "✓ On MicroSD" : "＋ Add to MicroSD";
                heroMultiDisc.IsVisible = _game.IsMultiDisc;
                heroInitials.Text = card?.Initials;
                heroCoverBorder.Background = card?.PlaceholderBrush;
                heroBg.Background = card?.PlaceholderBrush;

                // details
                lblGameId.Text = _game.Id;
                lblGameCRC.Text = _game.romCRC32;
                lblRomFile.Text = _game.OriginalRomFileName;
                ToolTip.SetTip(lblRomFile, _game.OriginalRomFileName);
                tbTitle.Text = _game.romTitle;
                cbPlatform.SelectedItem = (cbPlatform.ItemsSource as IEnumerable<PlatformItem>)?.FirstOrDefault(p => !p.IsHeader && p.Id == _game.romPlatformId);
                cbGenre.Text = _game.romGenre;
                tbReleaseDate.Text = _game.romReleaseDate;
                cbMaxPlayers.SelectedItem = Math.Clamp(_game.romPlayers, 1, 4);
                tbDescription.Text = _game.romDescription;

                foreach (var tb in mappingGrid.Children.OfType<TextBox>())
                {
                    tb.Text = typeof(ButtonMappings).GetProperty((string)tb.Tag).GetValue(_game.romMapping) as string;
                }

                LoadArtwork();

                if (full)
                {
                    // emulator
                    var ext = Path.GetExtension(_game.romFileName);
                    rbInternalCore.IsEnabled = !_game.IsMultiDisc && platform?.InternalEmulator?.SupportedExtensions.Contains(ext) == true;
                    var cores = platform?.RetroArchCores?.Where(r => r.SupportedExtensions.Contains(ext)).Select(c => new CoreItem(c.DisplayName, c.CoreFileName)).ToList() ?? new List<CoreItem>();
                    rbRetroArchCore.IsEnabled = cores.Any();
                    rbRetroArchCore.IsVisible = cbRetroArchCore.IsVisible = cores.Any();
                    rbInternalCore.IsVisible = platform?.InternalEmulator != null;
                    cbRetroArchCore.ItemsSource = cores;
                    cbRetroArchCore.SelectedItem = cores.FirstOrDefault(c => c.Value == _game.RetroArchCore);
                    rbInternalCore.IsChecked = !_game.IsMultiDisc && _game.RetroArchCore == null;
                    rbRetroArchCore.IsChecked = _game.RetroArchCore != null;
                    cbRetroArchCore.IsEnabled = rbRetroArchCore.IsChecked == true;
                    UpdateMissingBiosFilesLabel();

                    // scrape
                    tbScrapeName.Text = _gamesManager.GetCleanedTitle(_game.romTitle);
                    lbScrapeResults.ItemsSource = null;
                    lblScrapeFilter.Text = $"Searching {ScrapeSource} within: {_game.romPlatform}";
                    llBannerNext.IsVisible = llBannerPrev.IsVisible = false;
                    _bannerOffset = _game.ImageBannerVerticalOffset;
                }
            }
            finally { _loading = false; }
        }

        private void UpdateHero()
        {
            if (_game == null) return;
            heroTitle.Text = _game.romTitle;
            var platform = _gamesManager.GetGamePlatform(_game);
            heroPlatform.Text = platform?.GroupAndName ?? "Unknown platform";
            var year = _game.romReleaseDate?.Length >= 4 ? _game.romReleaseDate.Substring(0, 4) : null;
            heroYear.Text = string.Join(" · ", new[] { year, string.IsNullOrWhiteSpace(_game.romGenre) ? null : _game.romGenre }.Where(s => s != null));
            heroYearChip.IsVisible = !string.IsNullOrEmpty(heroYear.Text);
        }

        private void LoadArtwork()
        {
            var cover = LoadBitmap(_game?.Image1080 ?? _game?.ImageHD ?? _game?.Image);
            heroCover.Source = cover;
            heroInitials.IsVisible = cover == null;
            heroBanner.Source = LoadBitmap(_game?.ImageBanner) ?? cover;
            heroBanner.Opacity = _game?.ImageBanner != null ? 1 : 0.35;

            imgLarge.Source = LoadBitmap(_game?.Image1080);
            imgMedium.Source = LoadBitmap(_game?.ImageHD);
            imgSmall.Source = LoadBitmap(_game?.Image);
            imgBanner.Source = LoadBitmap(_game?.ImageBanner);
            bannerEmpty.IsVisible = imgBanner.Source == null;

            btnClearSmall.IsEnabled = _game?.Image != null;
            btnClearMedium.IsEnabled = _game?.ImageHD != null;
            btnClearLarge.IsEnabled = _game?.Image1080 != null;
            btnClearBanner.IsEnabled = _game?.ImageBanner != null;
            llBannerUp.IsEnabled = llBannerDown.IsEnabled = _game?.ImageBanner != null;

            if (_game != null && _cards.TryGetValue(_game.Id, out var card)) card.LoadThumb();
        }

        private void WireEditors()
        {
            tbTitle.TextChanged += (_, _) => { if (!_loading && _game != null) _game.romTitle = tbTitle.Text; };
            tbReleaseDate.TextChanged += (_, _) => { if (!_loading && _game != null) _game.romReleaseDate = tbReleaseDate.Text; };
            tbDescription.TextChanged += (_, _) => { if (!_loading && _game != null) _game.romDescription = tbDescription.Text; };
            cbGenre.TextChanged += (_, _) => { if (!_loading && _game != null) _game.romGenre = cbGenre.Text; };
            cbMaxPlayers.SelectionChanged += (_, _) => { if (!_loading && _game != null && cbMaxPlayers.SelectedItem is int n) _game.romPlayers = n; };
            foreach (var tb in mappingGrid.Children.OfType<TextBox>())
            {
                var prop = typeof(ButtonMappings).GetProperty((string)tb.Tag);
                tb.TextChanged += (_, _) => { if (!_loading && _game != null) prop.SetValue(_game.romMapping, tb.Text ?? ""); };
            }
            heroCoverBorder.Tapped += (_, _) => detailTabs.SelectedIndex = 1;
        }

        private void HeroSdToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading || _game == null) return;
            if (_cards.TryGetValue(_game.Id, out var c)) c.IsChecked = heroSdToggle.IsChecked == true;
        }

        private void Game_GameInfoChanged(object sender, EventArgs e)
        {
            var game = sender as GameInfo;
            Dispatcher.UIThread.Post(() =>
            {
                if (game == null) return;
                MarkDirty(game);
                if (_cards.TryGetValue(game.Id, out var card)) card.Refresh();
                if (game == _game) UpdateHero();
            });
        }

        private void MarkDirty(GameInfo game)
        {
            _dirtyGames.Add(game);
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private async Task FlushSaves()
        {
            await _saveLock.WaitAsync();
            try
            {
                var games = _dirtyGames.ToList();
                _dirtyGames.Clear();
                foreach (var g in games) await _gamesManager.SerializeGame(g);
            }
            catch { }
            finally { _saveLock.Release(); }
        }

        private async Task SaveNow(GameInfo game)
        {
            await _saveLock.WaitAsync();
            try { _dirtyGames.Remove(game); await _gamesManager.SerializeGame(game); }
            finally { _saveLock.Release(); }
        }

        // ---------- platform / core ----------
        private void PopulatePlatformCombobox()
        {
            var items = new List<PlatformItem>();
            foreach (var group in _appSettings.Platforms.GroupBy(p => p.Group ?? "Other").OrderBy(g => g.Key == "Other" ? "ZZZ" : g.Key))
            {
                items.Add(new PlatformItem { Text = group.Key, IsHeader = true, Id = -1 });
                var ordered = group.All(p => p.GroupItemSortOrder != 0)
                    ? group.OrderBy(p => p.GroupItemSortOrder)
                    : group.OrderBy(p => p.Name);
                items.AddRange(ordered.Select(p => new PlatformItem { Text = p.Name, Id = p.Id }));
            }
            cbPlatform.ItemsSource = items;
        }

        private async void Platform_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cbPlatform.SelectedItem is PlatformItem { IsHeader: true })
            {
                cbPlatform.SelectedItem = e.RemovedItems.OfType<PlatformItem>().FirstOrDefault();
                return;
            }
            if (_loading || _game == null || cbPlatform.SelectedItem is not PlatformItem pi) return;
            if (_game.romPlatformId == pi.Id) return;
            _game.romPlatformId = pi.Id;   // clears romPlatform; SerializeGame re-derives it and preselects a core
            await SaveNow(_game);
            LoadDetail(full: true);
            if (_cards.TryGetValue(_game.Id, out var card)) card.Refresh();
            BuildNav();
        }

        private void CoreRadio_Changed(object sender, RoutedEventArgs e)
        {
            cbRetroArchCore.IsEnabled = rbRetroArchCore.IsChecked == true;
            if (_loading || _game == null) return;
            if (rbRetroArchCore.IsChecked == true)
            {
                if (cbRetroArchCore.SelectedItem == null && cbRetroArchCore.ItemCount > 0)
                    cbRetroArchCore.SelectedIndex = 0; // triggers RetroArchCore_SelectionChanged
            }
            else if (rbInternalCore.IsChecked == true)
            {
                _loading = true; cbRetroArchCore.SelectedItem = null; _loading = false;
                _game.RetroArchCore = null;
            }
            UpdateMissingBiosFilesLabel();
        }

        private void RetroArchCore_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || _game == null) return;
            if (cbRetroArchCore.SelectedItem is CoreItem ci) _game.RetroArchCore = ci.Value;
        }

        private void UpdateMissingBiosFilesLabel()
        {
            var missing = _gamesManager.GetMissingBiosFiles(_game, includeOptionalBios: true);
            lblMissingBiosFiles.IsVisible = missing.Length > 0;
            var platform = _gamesManager.GetGamePlatform(_game);
            if (platform == null || missing.Length == 0) return;
            string list, what;
            if (missing.Any(b => b.Required))
            {
                lblMissingBiosText.Text = "⚠ Upload required BIOS files";
                lblMissingBiosText.Foreground = (IBrush)this.FindResource("Bad");
                list = string.Join("\n - ", missing.Where(b => b.Required).Select(b => b.FileName));
                what = "requires these missing";
            }
            else
            {
                lblMissingBiosText.Text = "Upload optional BIOS files";
                lblMissingBiosText.Foreground = Brushes.Orange;
                list = string.Join("\n - ", missing.Select(b => b.FileName));
                what = "supports these optional";
            }
            ToolTip.SetTip(lblMissingBiosFiles, $"The {platform.Name} emulator {what} BIOS files:\n - {list}");
        }

        private async void MissingBios_Click(object sender, RoutedEventArgs e)
        {
            if (_game == null) return;
            var missing = _gamesManager.GetMissingBiosFiles(_game, includeOptionalBios: true);
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select BIOS files: " + string.Join(", ", missing.Select(b => b.FileName)),
                AllowMultiple = true
            });
            if (files.Count == 0) return;

            var platformBiosDir = $"{Constants.APP_ROOT_FOLDER}bios/{_gamesManager.GetGamePlatform(_game).Alias}";
            Directory.CreateDirectory(platformBiosDir);
            foreach (var f in files)
            {
                var path = f.TryGetLocalPath();
                if (path == null) continue;
                var bios = missing.FirstOrDefault(b => b.FileName.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
                if (bios == null)
                {
                    await Dialogs.Message(this, $"'{Path.GetFileName(path)}' is not one of the expected BIOS files:\n - {string.Join("\n - ", missing.Select(b => b.FileName))}", "Unexpected file", MsgIcon.Warning);
                    continue;
                }
                if (bios.MD5.Length > 0 && !bios.MD5.Contains(HashHelper.CalculateHashcodes(path).Md5))
                {
                    if (await Dialogs.Message(this,
                        $"BIOS file '{bios.FileName}' doesn't have the expected MD5 hash {string.Join(" or ", bios.MD5)}.\nPlease try a different file.",
                        "BIOS file MD5 mismatch", MsgIcon.Error, okText: "Copy MD5 hashes", cancelText: "Close"))
                    {
                        await Clipboard.SetTextAsync(string.Join(" ", bios.MD5));
                    }
                    continue;
                }
                File.Copy(path, Path.Combine(platformBiosDir, bios.FileName), overwrite: true);
                ShowToast($"Added BIOS {bios.FileName}");
            }
            UpdateMissingBiosFilesLabel();
        }

        // ---------- artwork ----------
        private void WireDropZones()
        {
            foreach (var zone in new[] { pbBoxArtLarge, pbBoxArtMedium, pbBoxArtSmall, pbBanner, heroCoverBorder })
            {
                zone.AddHandler(DragDrop.DragOverEvent, (s, e) =>
                {
                    e.DragEffects = _game != null && GetDroppedImage(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
                    ((Border)s).Classes.Set("dragover", e.DragEffects != DragDropEffects.None);
                    e.Handled = true;
                });
                zone.AddHandler(DragDrop.DragLeaveEvent, (s, e) => ((Border)s).Classes.Set("dragover", false));
                zone.AddHandler(DragDrop.DropEvent, async (s, e) =>
                {
                    e.Handled = true;
                    ((Border)s).Classes.Set("dragover", false);
                    dropHint.IsVisible = false;
                    var img = GetDroppedImage(e);
                    if (img != null && _game != null) await ImportResizeImages((string)((Border)s).Tag, img);
                });
                if (zone != heroCoverBorder)
                {
                    zone.Tapped += async (s, _) =>
                    {
                        if (_game == null) return;
                        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                        {
                            Title = "Choose an image",
                            FileTypeFilter = new[] { new FilePickerFileType("Images") { Patterns = ImageExtensions.Select(x => "*" + x).ToArray() } }
                        });
                        var path = files.FirstOrDefault()?.TryGetLocalPath();
                        if (path != null) await ImportResizeImages((string)((Border)s).Tag, path);
                    };
                }
            }
        }

        private static string GetDroppedImage(DragEventArgs e)
        {
            var file = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p != null);
            if (file != null) return ImageExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()) ? file : null;
            var text = e.Data.GetText();
            if (text != null && Regex.IsMatch(text.Trim(), @"^https?://\S+$")) return text.Trim();
            return null;
        }

        private async Task ImportResizeImages(string slot, string imagePathOrUrl)
        {
            if (_game == null) return;
            var images = new List<ImageInfo>();
            if (slot == "Small" || (slot == "Large" && _game.Image == null)) images.Add(_gamesManager.GetGameImageInfo(_game.Id, ImageType.Small));
            if (slot == "Medium" || (slot == "Large" && _game.ImageHD == null)) images.Add(_gamesManager.GetGameImageInfo(_game.Id, ImageType.Medium));
            if (slot == "Large") images.Add(_gamesManager.GetGameImageInfo(_game.Id, ImageType.Large));
            if (slot == "Banner") { images.Add(_gamesManager.GetGameImageInfo(_game.Id, ImageType.Banner)); _bannerOffset = 0; }

            try
            {
                await _imageManager.ResizeImage(imagePathOrUrl, _game, images);
            }
            catch (Exception ex)
            {
                await Dialogs.Message(this, $"Could not load that image.\n{ex.Message}", "Image problem", MsgIcon.Error);
                return;
            }
            LoadArtwork();
            await SaveNow(_game);
            UpdateNavCounts();
        }

        private async void ClearImage_Click(object sender, RoutedEventArgs e)
        {
            if (_game == null || !Enum.TryParse((string)((Control)sender).Tag, out ImageType imgType)) return;
            await _gamesManager.ClearImage(_game, imgType);
            if (imgType == ImageType.Banner) _bannerOffset = 0;
            LoadArtwork();
            UpdateNavCounts();
        }

        private async void BannerUpDown_Click(object sender, RoutedEventArgs e)
        {
            if (_game == null || string.IsNullOrEmpty(_game.ImageBanner)) return;
            var sourceImg = GamesManager.GetSourceImagePath(_game.ImageBanner);
            if (!File.Exists(sourceImg)) return;
            _bannerOffset = sender == llBannerUp
                ? Math.Max(-ImageInfo.MaxVerticalOffset, _bannerOffset - 1)
                : Math.Min(ImageInfo.MaxVerticalOffset, _bannerOffset + 1);
            var bannerInfo = _gamesManager.GetGameImageInfo(_game.Id, ImageType.Banner);
            bannerInfo.VerticalOffset = _bannerOffset;
            await _imageManager.ResizeImage(sourceImg, _game, new[] { bannerInfo }, saveOriginal: false);
            await SaveNow(_game);
            LoadArtwork();
        }

        private async void BannerNextPrev_Click(object sender, RoutedEventArgs e)
        {
            if (lbScrapeResults.SelectedItem is SsScrapeResult ssr && _game != null && ssr.Game.BannerUrls.Length > 0)
            {
                _bannerOffset = 0;
                var count = ssr.Game.BannerUrls.Length;
                ssr.UIBannerIndex = (ssr.UIBannerIndex + (sender == llBannerNext ? 1 : count - 1)) % count;
                try
                {
                    await _imageManager.ResizeImage(ssr.Game.BannerUrls[ssr.UIBannerIndex], _game, new[] { _gamesManager.GetGameImageInfo(_game.Id, ImageType.Banner) });
                }
                catch (Exception ex) { ShowToast($"Could not download banner: {ex.Message}"); return; }
                await SaveNow(_game);
                LoadArtwork();
                return;
            }
            if (lbScrapeResults.SelectedItem is not TgdbScrapeResult r || r.Banners == null || _game == null) return;
            _bannerOffset = 0;
            if (sender == llBannerNext) { if (++r.UIBannerIndex >= r.Banners.Length) r.UIBannerIndex = 0; }
            else { if (--r.UIBannerIndex < 0) r.UIBannerIndex = r.Banners.Length - 1; }
            try
            {
                await _imageManager.ResizeImage($"{r.ImageBaseUrl}{r.Banners[r.UIBannerIndex].FileName}", _game, new[] { _gamesManager.GetGameImageInfo(_game.Id, ImageType.Banner) });
            }
            catch (Exception ex) { ShowToast($"Could not download banner: {ex.Message}"); return; }
            await SaveNow(_game);
            LoadArtwork();
        }

        // ---------- scraping ----------
        private void ScrapeName_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Scrape_Click(null, null);
        }

        private async void Scrape_Click(object sender, RoutedEventArgs e)
        {
            if (_game == null) return;
            if (!await EnsureScrapeSourceReady()) return;
            var game = _game;
            var platform = _gamesManager.GetGamePlatform(game);
            btnScrape.IsEnabled = false;
            lblScrapeFilter.Text = "Searching…";
            try
            {
                int count;
                if (ScrapeSource == ScrapeSources.ScreenScraper)
                {
                    var found = await Task.Run(() => _gamesManager.FindOnScreenScraper(game, tbScrapeName.Text));
                    var results = found.Select(g => new SsScrapeResult
                    {
                        Game = g,
                        GameName = $"{g.Name} ({string.Join(" - ", new[] { g.ReleaseDate?.Substring(0, 4), g.SystemName }.Where(x => !string.IsNullOrEmpty(x)))})"
                            + (g.IsExactRomMatch ? "  ✓ exact ROM match" : "")
                    }).ToList();
                    if (game != _game) return;
                    lbScrapeResults.ItemsSource = results;
                    count = results.Count;
                }
                else
                {
                    var results = (await _scrapeManager.ScrapeByGameTitle(tbScrapeName.Text, platform?.TGDB_PlatformIds ?? new IdName[0])).ToList();
                    if (game != _game) return;
                    lbScrapeResults.ItemsSource = results;
                    count = results.Count;
                }
                lblScrapeFilter.Text = count == 0
                    ? "No results — try again using fewer words."
                    : $"{count} result{(count == 1 ? "" : "s")} on {ScrapeSource} for {game.romPlatform}. Pick one to apply it:";
            }
            catch (Exception ex)
            {
                lblScrapeFilter.Text = "";
                ShowScrapingError(ex);
            }
            finally { btnScrape.IsEnabled = true; }
        }

        private string ScrapeSource => _userSettingsManager.UserSettings.ScrapeSource == ScrapeSources.ScreenScraper
            ? ScrapeSources.ScreenScraper : ScrapeSources.TheGamesDB;

        private bool _settingSource;
        private void ShowScrapeSource()
        {
            _settingSource = true;
            var ss = ScrapeSource == ScrapeSources.ScreenScraper;
            cbScrapeSource.SelectedIndex = ss ? 1 : 0;
            lblScrapeSourceNote.Text = $"Picking a result replaces the description, box art and banner. Info comes from {(ss ? "ScreenScraper.fr" : "TheGamesDB.net")}.";
            if (_game != null && lbScrapeResults.ItemsSource == null) lblScrapeFilter.Text = $"Searching {ScrapeSource} within: {_game.romPlatform}";
            foreach (var item in SourceMenuItems) item.IsChecked = (string)item.Header == ScrapeSource;
            _settingSource = false;
        }

        private void SetScrapeSource(string source)
        {
            if (_userSettingsManager.UserSettings.ScrapeSource != source)
            {
                _userSettingsManager.UserSettings.ScrapeSource = source;
                lbScrapeResults.ItemsSource = null;
            }
            ShowScrapeSource();
        }

        private void ScrapeSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_settingSource || cbScrapeSource == null || cbScrapeSource.SelectedIndex < 0) return;
            SetScrapeSource(cbScrapeSource.SelectedIndex == 1 ? ScrapeSources.ScreenScraper : ScrapeSources.TheGamesDB);
        }

        private void SourceTgdb_Click(object sender, EventArgs e) => SetScrapeSource(ScrapeSources.TheGamesDB);
        private void SourceScreenScraper_Click(object sender, EventArgs e) => SetScrapeSource(ScrapeSources.ScreenScraper);

        private IEnumerable<NativeMenuItem> SourceMenuItems =>
            NativeMenu.GetMenu(this).Items.OfType<NativeMenuItem>()
                .SelectMany(i => i.Menu?.Items.OfType<NativeMenuItem>() ?? Enumerable.Empty<NativeMenuItem>())
                .SelectMany(i => i.Menu?.Items.OfType<NativeMenuItem>() ?? Enumerable.Empty<NativeMenuItem>())
                .Where(i => i.ToggleType == NativeMenuItemToggleType.Radio);

        private async void ScreenScraperAccount_Click(object sender, EventArgs e)
        {
            var current = _screenScraper.Credentials;
            var entered = await Dialogs.AskScreenScraperAccount(this, current, async (devId, devPw, user, pw) =>
            {
                var probe = new ScreenScraperClient(_appSettings) { BaseUrl = _screenScraper.BaseUrl };
                probe.UseCredentials(devId?.Trim(), devPw, user?.Trim(), pw);
                return await Task.Run(() => probe.CheckLogin());
            });
            if (entered == null) return;
            try
            {
                var v = entered.Value;
                _screenScraper.SaveCredentials(v.devId, v.devPassword, v.user, v.password);
            }
            catch (Exception ex)
            {
                await Dialogs.Message(this, ex.Message, "Could not save", MsgIcon.Error);
                return;
            }
            if (_screenScraper.IsConfigured && ScrapeSource != ScrapeSources.ScreenScraper &&
                await Dialogs.Message(this, "Saved in your Keychain. Use ScreenScraper as the game info source from now on?", "ScreenScraper account",
                    MsgIcon.Question, okText: "Use ScreenScraper", cancelText: "Keep TheGamesDB"))
                SetScrapeSource(ScrapeSources.ScreenScraper);
            else ShowToast("ScreenScraper login saved");
        }

        private bool _scrapeWarningShown;
        private async void ScrapeResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (lbScrapeResults.SelectedItem is SsScrapeResult ssr && _game != null)
            {
                await ApplyScreenScraperResult(ssr);
                return;
            }
            if (lbScrapeResults.SelectedItem is not TgdbScrapeResult r || _game == null) return;
            if ((_game.romDescription != "" || _game.Image != null || _game.Image1080 != null) && !_scrapeWarningShown)
            {
                if (!await Dialogs.Message(this, "This will overwrite the current description and images with the information from TheGamesDB.\nIs this OK?",
                    "Apply game info", MsgIcon.Question, yesNo: true)) return;
                _scrapeWarningShown = true;
            }

            var game = _game;
            game.GameInfoChanged -= Game_GameInfoChanged;
            try
            {
                game.TgdbId = r.GameId;
                game.romDescription = r.Game.Overview;
                game.romGenre = _romManager.MapToGenre(r.Game.Genres);
                game.romPlayers = r.Game.Players ?? 1;
                game.romReleaseDate = r.Game.ReleaseDate.HasValue ? r.Game.ReleaseDate.Value.ToString("yyyy-MM-dd") : "";

                await RunWithProgress("Downloading artwork…", async _ =>
                {
                    if (r.BoxArt != null)
                        await _imageManager.ResizeImage($"{r.ImageBaseUrl}{r.BoxArt.FileName}", game, _gamesManager.GetGameBoxartImageInfo(game.Id));
                    if (r.Banners?.Length > 0)
                    {
                        _bannerOffset = 0;
                        await _imageManager.ResizeImage($"{r.ImageBaseUrl}{r.Banners[r.UIBannerIndex].FileName}", game, new[] { _gamesManager.GetGameImageInfo(game.Id, ImageType.Banner) });
                    }
                });
            }
            catch (Exception ex) { ShowScrapingError(ex); }
            finally
            {
                await SaveNow(game);
                game.GameInfoChanged += Game_GameInfoChanged;
            }
            if (game != _game) return;
            llBannerNext.IsVisible = llBannerPrev.IsVisible = r.Banners?.Length > 1;
            LoadDetail(full: false);
            if (_cards.TryGetValue(game.Id, out var card)) card.Refresh();
            UpdateNavCounts();
            ShowToast($"Applied info for {r.Game.GameTitle}");
        }

        private async Task ApplyScreenScraperResult(SsScrapeResult r)
        {
            if ((_game.romDescription != "" || _game.Image != null || _game.Image1080 != null) && !_scrapeWarningShown)
            {
                if (!await Dialogs.Message(this, "This will overwrite the current description and images with the information from ScreenScraper.\nIs this OK?",
                    "Apply game info", MsgIcon.Question, yesNo: true)) return;
                _scrapeWarningShown = true;
            }

            var game = _game;
            game.GameInfoChanged -= Game_GameInfoChanged;
            try
            {
                _bannerOffset = 0;
                r.UIBannerIndex = 0;
                await RunWithProgress("Downloading artwork…", _ =>
                    _gamesManager.ApplyScreenScraperGame(game, r.Game, setTitle: false, replaceBanner: true));
            }
            catch (Exception ex) { ShowScrapingError(ex); }
            finally
            {
                await SaveNow(game);
                game.GameInfoChanged += Game_GameInfoChanged;
            }
            if (game != _game) return;
            llBannerNext.IsVisible = llBannerPrev.IsVisible = r.Game.BannerUrls.Length > 1;
            LoadDetail(full: false);
            if (_cards.TryGetValue(game.Id, out var card)) { card.Refresh(); card.LoadThumb(); }
            UpdateNavCounts();
            ShowToast($"Applied info for {r.Game.Name}");
        }

        private async void ShowScrapingError(Exception ex)
        {
            var source = ex is ScreenScraperException || ScrapeSource == ScrapeSources.ScreenScraper ? "ScreenScraper" : "TheGamesDB";
            await Dialogs.Message(this, $"There were problems calling {source}.\n\n{ex.Message}\n{ex.InnerException?.Message}", "Scraping error", MsgIcon.Error);
        }

        private async Task<bool> EnsureScrapeSourceReady()
        {
            if (ScrapeSource == ScrapeSources.TheGamesDB) return await EnsureApiKey();
            if (_screenScraper.IsConfigured) return true;
            if (await Dialogs.Message(this, "Fetching game info from ScreenScraper needs a ScreenScraper developer login. Do you want to enter it now?",
                "ScreenScraper login needed", MsgIcon.Question, yesNo: true))
                ScreenScraperAccount_Click(null, null);
            return false;
        }

        private async Task<bool> EnsureApiKey()
        {
            if (!string.IsNullOrWhiteSpace(_appSettings.Secrets?.TheGamesDBApi_ApiKey)) return true;
            if (await Dialogs.Message(this, "Fetching game info needs a TheGamesDB API key. Do you want to enter one now?", "API key needed", MsgIcon.Question, yesNo: true))
                ApiKey_Click(null, null);
            return false;
        }

        // =====================================================================
        //  Import / delete / scrape many
        // =====================================================================
        private string[] SupportedRomExtensions => _appSettings.Platforms.SelectMany(p => p.SupportedExtensions).Distinct().ToArray();

        private async void AddGames_Click(object sender, EventArgs e)
        {
            var exts = SupportedRomExtensions;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Add games (ROM files)",
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Game ROMs") { Patterns = exts.Select(x => "*" + x).ToArray() },
                    FilePickerFileTypes.All
                }
            });
            var paths = files.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToArray();
            if (paths.Length > 0) await AddGames(paths);
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            var files = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToList();
            var ok = files?.Any(f => Directory.Exists(f) || SupportedRomExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())) == true;
            e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            dropHint.IsVisible = ok;
        }

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            dropHint.IsVisible = false;
            var items = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToList();
            if (items == null) return;
            // folders: add all supported files inside
            var files = items.SelectMany(p => Directory.Exists(p)
                ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories)
                : new[] { p });
            await AddGames(files.ToArray());
        }

        private async Task AddGames(string[] fileNames)
        {
            var exts = SupportedRomExtensions;
            fileNames = fileNames.Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()) && !Path.GetFileName(f).StartsWith("._")).ToArray();
            if (fileNames.Length == 0)
            {
                ShowToast("No supported ROM files found");
                return;
            }

            IEnumerable<GameInfo> newGames = Enumerable.Empty<GameInfo>();
            try
            {
                await RunWithProgress("Importing games…", async p =>
                {
                    newGames = (await Task.Run(() => _gamesManager.ImportGamesByRom(fileNames, p))).ToList();
                });
            }
            catch (Exception ex)
            {
                await Dialogs.Message(this, $"Import failed: {ex.Message}", "Import problem", MsgIcon.Error);
            }
            if (!newGames.Any())
            {
                ShowToast("Those games are already on your shelf");
                return;
            }

            foreach (var g in newGames) AddCard(g);
            BuildNav(selectKey: nameof(RomFeatureFilter.RecentlyAdded));
            var first = _visible.FirstOrDefault(c => newGames.Contains(c.Game));
            if (first != null)
            {
                gamesList.SelectedItems.Clear();
                gamesList.SelectedItem = first;
                gamesList.ScrollIntoView(first);
            }
            var n = newGames.Count();
            var noArt = newGames.Count(g => g.Image == null && g.Image1080 == null);
            ShowToast($"Added {n} game{(n == 1 ? "" : "s")}" + (noArt > 0 ? $" · {noArt} without box art (use Find Info)" : ""), 5);
        }

        private async void DeleteSelected_Click(object sender, EventArgs e) => await DeleteSelectedGames();

        private async Task DeleteSelectedGames()
        {
            var sel = SelectedCards.ToList();
            if (!sel.Any()) return;
            var what = sel.Count == 1 ? $"'{sel[0].Title}'" : $"these {sel.Count} games";
            if (!await Dialogs.Message(this, $"Remove {what} from your library? The imported ROM copies and artwork are deleted (your original files are untouched).",
                "Delete games", MsgIcon.Warning, okText: "Delete", cancelText: "Cancel")) return;

            HideDetail();
            _gamesManager.DeleteGameByIds(sel.Select(c => c.Id).ToList());
            foreach (var c in sel) _cards.Remove(c.Id);
            BuildNav();
            UpdateSelectedCount();
        }

        private CancellationTokenSource _scrapeCts;

        private async void AutoScrape_Click(object sender, EventArgs e)
        {
            if (_scrapeCts != null) return; // already fetching
            var ids = SelectedCards.Select(c => c.Id).ToList();
            if (ids.Count == 0) return;
            if (!await EnsureScrapeSourceReady()) return;
            await FlushSaves();

            string Snapshot(GameInfo g) => $"{g.romDescription}|{g.Image1080}|{g.ImageBanner}|{g.romGenre}|{g.romReleaseDate}|{(g.Image1080 != null && File.Exists(g.Image1080) ? File.GetLastWriteTimeUtc(g.Image1080).Ticks : 0)}";
            var before = ids.Select(i => _gamesManager.GetGameById(i)).Where(g => g != null).ToDictionary(g => g.Id, Snapshot);

            // non-blocking: covers fill in as each game's artwork arrives; the grid stays usable
            _scrapeCts = new CancellationTokenSource();
            var ct = _scrapeCts.Token;
            UpdateFetchInfoButton();
            lblScrapeBar.Text = $"Fetching from {ScrapeSource}…";
            lblScrapeCount.Text = "";
            scrapeProgress.IsIndeterminate = true;
            btnStopScrape.IsEnabled = true;
            btnStopScrape.Content = "Stop";
            scrapeBar.IsVisible = true;
            var progress = new Progress<(string action, int item, int total)>(p =>
            {
                lblScrapeBar.Text = p.action;
                if (p.total > 0)
                {
                    scrapeProgress.IsIndeterminate = false;
                    scrapeProgress.Value = 100.0 * p.item / p.total;
                    lblScrapeCount.Text = $"{p.item} of {p.total}";
                }
            });

            var stopped = false;
            try
            {
                await Task.Run(() => _gamesManager.EnrichGames(ids, progress, ct));
            }
            catch (OperationCanceledException) { stopped = true; }
            catch (Exception ex) { ShowScrapingError(ex); }
            finally
            {
                scrapeBar.IsVisible = false;
                foreach (var c in _cards.Values) c.IsFetching = false;
                _scrapeCts.Dispose();
                _scrapeCts = null;
                UpdateFetchInfoButton();
            }

            foreach (var id in ids) if (_cards.TryGetValue(id, out var c)) { c.Refresh(); c.LoadThumb(); }
            if (_game != null && ids.Contains(_game.Id)) LoadDetail(full: true);
            UpdateNavCounts();
            RefreshGrid();

            var games = ids.Select(i => _gamesManager.GetGameById(i)).Where(g => g != null).ToList();
            var updated = games.Count(g => before.TryGetValue(g.Id, out var b) && b != Snapshot(g));
            var noArt = games.Count(g => g.Image1080 == null && g.Image == null);
            var problems = ScrapeSource == ScrapeSources.ScreenScraper ? _gamesManager.LastFetchProblems.Count : 0;
            ShowToast((stopped ? "Stopped. " : "")
                + (ids.Count == 1 ? (updated == 1 ? "Updated the game's info" : "No match found for this game") : $"Updated {updated} of {ids.Count} games")
                + (problems > 0 ? $" · {problems} failed (see scrape.log in the library folder)" : "")
                + (noArt > 0 && ids.Count > 1 ? $" · {noArt} still without box art (try Find Info)" : ""), 7);
        }

        private void StopScrape_Click(object sender, RoutedEventArgs e)
        {
            _scrapeCts?.Cancel();
            btnStopScrape.IsEnabled = false;
            btnStopScrape.Content = "Stopping…";
        }

        private void OnGameImagesUpdated(GameInfo game)
        {
            if (_cards.TryGetValue(game.Id, out var card)) { card.Refresh(); card.LoadThumb(); }
            if (game == _game) { LoadArtwork(); UpdateHero(); }
        }

        private void GamesContextMenu_Opening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            var menu = gamesContextMenu;
            var items = new List<Control>();
            var sel = SelectedCards.ToList();
            if (!sel.Any()) { e.Cancel = true; return; }

            var allOn = sel.All(c => c.IsChecked);
            var mark = new MenuItem { Header = allOn ? "Remove from MicroSD" : "Add to MicroSD" };
            mark.Click += (_, _) => MarkSelected_Click(null, null);
            items.Add(mark);
            var scrape = new MenuItem { Header = sel.Count == 1 ? "Auto-fetch game info" : $"Auto-fetch info for {sel.Count} games" };
            scrape.Click += (_, _) => AutoScrape_Click(null, null);
            items.Add(scrape);

            var platform = _gamesManager.GetGamePlatform(sel[0].Game);
            if (platform != null && sel.All(c => c.Game.romPlatformId == platform.Id))
            {
                items.Add(new Separator());
                if (platform.InternalEmulator != null) items.Add(CoreMenuItem("Use built-in emulator", null, sel));
                foreach (var core in platform.RetroArchCores) items.Add(CoreMenuItem($"Use RetroArch: {core.DisplayName}", core.CoreFileName, sel));
            }
            items.Add(new Separator());
            var del = new MenuItem { Header = sel.Count == 1 ? "Delete…" : $"Delete {sel.Count} games…" };
            del.Click += async (_, _) => await DeleteSelectedGames();
            items.Add(del);
            menu.ItemsSource = items;
        }

        private MenuItem CoreMenuItem(string header, string coreFile, List<GameCard> sel)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += async (_, _) =>
            {
                foreach (var g in sel.Select(c => c.Game))
                {
                    if (g.RetroArchCore != coreFile) { g.RetroArchCore = coreFile; await SaveNow(g); }
                }
                LoadDetail(full: true);
                ShowToast("Emulator updated");
            };
            return mi;
        }

        // =====================================================================
        //  MicroSD
        // =====================================================================
        private static bool LooksLikeEverSd(string root) =>
            File.Exists(Path.Combine(root, "cartridge.json")) || Directory.Exists(Path.Combine(root, "game")) || Directory.Exists(Path.Combine(root, "retroarch"));

        private async Task WatchSdCards()
        {
            // selected card removed?
            if (SDDrive != null && !Directory.Exists(SDDrive))
            {
                await SelectSDDrive(null);
                ShowToast("MicroSD removed");
            }
            // auto-select a freshly inserted EverSD card
            if (SDDrive == null)
            {
                var card = SDCardHelper.FindRemovableDrives().FirstOrDefault(v => LooksLikeEverSd(v.Path));
                if (card != null && card.Path != _lastAutoDetectedSd)
                {
                    _lastAutoDetectedSd = card.Path;
                    await SelectSDDrive(card.Path);
                    ShowToast($"Found MicroSD card “{card.Name}”");
                }
                else if (card == null) _lastAutoDetectedSd = null;
            }
        }

        private void SelectSdButton_Click(object sender, RoutedEventArgs e)
        {
            var flyout = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };
            flyout.ItemsSource = BuildSdMenuItems();
            flyout.ShowAt(btnSelectSD);
        }

        private List<Control> BuildSdMenuItems()
        {
            var items = new List<Control>();
            var volumes = SDCardHelper.FindRemovableDrives();
            if (volumes.Length == 0)
            {
                items.Add(new MenuItem { Header = "No external drives found", IsEnabled = false });
            }
            foreach (var v in volumes)
            {
                items.Add(SdMenuItem($"{v.Name}   ({v.TotalSize.ToSize()}{(string.IsNullOrEmpty(v.Format) ? "" : ", " + v.Format)})", v.Path));
                var folders = new DirectoryInfo(Path.Combine(v.Path, "folders"));
                if (folders.Exists)
                {
                    foreach (var dir in folders.GetDirectories().Where(d => !d.Name.StartsWith(".")))
                        items.Add(SdMenuItem($"      ↳ {dir.Name}", SDCardHelper.EnsureTrailingSlash(dir.FullName)));
                }
            }
            items.Add(new Separator());
            var choose = new MenuItem { Header = "Choose a folder…" };
            choose.Click += (_, _) => ChooseSdFolder_Click(null, null);
            items.Add(choose);
            if (SDDrive != null && SDDrive.StartsWith("/Volumes/"))
            {
                var eject = new MenuItem { Header = $"Eject {Path.GetFileName(SDCardHelper.GetVolumeRoot(SDDrive).TrimEnd('/'))}" };
                eject.Click += async (_, _) => await EjectSd();
                items.Add(eject);
            }
            return items;
        }

        private MenuItem SdMenuItem(string header, string path)
        {
            var mi = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, IsChecked = path == SDDrive };
            mi.Click += async (_, _) => await SelectSDDrive(path);
            return mi;
        }

        private async void ChooseSdFolder_Click(object sender, EventArgs e)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose the MicroSD card (or a folder to sync to)" });
            var path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (path != null) await SelectSDDrive(SDCardHelper.EnsureTrailingSlash(path));
        }

        private async Task SelectSDDrive(string path)
        {
            SDDrive = path;
            var valid = path != null;
            sdLight.Fill = (IBrush)this.FindResource(valid ? "Good" : "Bad");
            btnSyncToSD.IsEnabled = btnNewSDFolder.IsEnabled = tbCartName.IsEnabled = valid;
            lblSdPath.IsVisible = valid;
            if (!valid)
            {
                lblSdName.Text = "Not connected";
                btnImportFromSD.IsVisible = false;
                return;
            }

            var root = SDCardHelper.GetVolumeRoot(path);
            var volName = Path.GetFileName(root.TrimEnd('/'));
            var sub = path.TrimEnd('/') == root.TrimEnd('/') ? null : Path.GetFileName(path.TrimEnd('/'));
            lblSdName.Text = sub != null ? $"{volName} › {sub}" : volName;
            lblSdPath.Text = path;
            ToolTip.SetTip(lblSdPath, path);

            try
            {
                var cartJsonPath = $"{path}cartridge.json";
                if (File.Exists(cartJsonPath))
                {
                    var cart = JsonConvert.DeserializeObject<Cartridge>(await File.ReadAllTextAsync(cartJsonPath));
                    if (!string.IsNullOrWhiteSpace(cart?.cartridgeName)) tbCartName.Text = cart.cartridgeName;
                }

                // pre-select games that are already on the card
                var cartGamesDir = new DirectoryInfo($"{path}game");
                var onCard = new HashSet<string>((cartGamesDir.Exists ? cartGamesDir.GetFiles("*.json") : new FileInfo[0])
                    .Select(j => Path.GetFileNameWithoutExtension(j.Name)));
                foreach (var g in _gamesManager.Games) g.IsSelected = onCard.Contains(g.Id);
                foreach (var c in _cards.Values) c.Refresh();
                OnSdSelectionChanged();
                if (_currentNav?.Key == nameof(RomFeatureFilter.SelectedForSync)) RefreshGrid();
            }
            catch (Exception ex)
            {
                ShowToast($"Could not read the MicroSD: {ex.Message}");
                return;
            }

            await OfferSdImport(userAsked: false);
        }

        // =====================================================================
        //  Import games that are on the MicroSD but not in the library
        // =====================================================================
        private async void ImportFromSd_Click(object sender, EventArgs e)
        {
            if (SDDrive == null)
            {
                await Dialogs.Message(this, "Insert your MicroSD card or choose a folder in the MicroSD panel first.", "No MicroSD selected");
                return;
            }
            await OfferSdImport(userAsked: true);
        }

        private void ImportFromSdButton_Click(object sender, RoutedEventArgs e) => ImportFromSd_Click(sender, e);

        private async Task<string[]> RefreshSdImportButton()
        {
            var path = SDDrive;
            var ids = path == null ? Array.Empty<string>() : await Task.Run(() => _gamesManager.GetGameIdsOnlyOnSd(path));
            if (path != SDDrive) return Array.Empty<string>(); // card changed meanwhile
            btnImportFromSD.IsVisible = ids.Length > 0;
            lblImportFromSD.Text = $"Import {ids.Length} game{(ids.Length == 1 ? "" : "s")} from card";
            return ids;
        }

        /// <summary>
        /// Checks the card for games the library doesn't have. When the card is first seen this session, asks
        /// whether to import them; when the user asked (menu or button), imports straight away.
        /// </summary>
        private async Task OfferSdImport(bool userAsked)
        {
            string[] ids;
            try { ids = await RefreshSdImportButton(); }
            catch (Exception ex) { ShowToast($"Could not read the MicroSD: {ex.Message}"); return; }

            if (ids.Length == 0)
            {
                if (userAsked) ShowToast("Every game on the card is already in your library");
                return;
            }
            var path = SDDrive;
            if (!userAsked)
            {
                if (!_sdImportOffered.Add(path)) return;
                var name = lblSdName.Text;
                if (!await Dialogs.Message(this,
                    $"{ids.Length} game{(ids.Length == 1 ? " on “" + name + "” isn't" : "s on “" + name + "” aren't")} in your library yet.\n\n" +
                    "Import them to see and manage them here? The ROMs, artwork and game info are copied from the card; nothing on the card changes.",
                    "Games found on MicroSD", MsgIcon.Question, okText: "Import", cancelText: "Not now")) return;
            }
            await ImportFromSd(path, ids);
        }

        private async Task ImportFromSd(string path, string[] ids)
        {
            await FlushSaves();
            GamesManager.SdImportResult result = null;
            try
            {
                await RunWithProgress("Importing from MicroSD…", async p =>
                {
                    result = await Task.Run(() => _gamesManager.ImportGamesFromSd(path, ids, p));
                });
            }
            catch (Exception ex)
            {
                await Dialogs.Message(this, $"Import failed: {ex.Message}", "Import problem", MsgIcon.Error);
            }
            await RefreshSdImportButton();
            if (result == null) return;

            if (result.Imported.Any())
            {
                foreach (var g in result.Imported) AddCard(g);
                foreach (var c in _cards.Values) c.Refresh();
                BuildNav(selectKey: nameof(RomFeatureFilter.RecentlyAdded));
                OnSdSelectionChanged();
            }

            var n = result.Imported.Count;
            var noArt = result.Imported.Count(g => g.Image == null && g.Image1080 == null);
            var summary = n == 0 ? "No games imported" : $"Imported {n} game{(n == 1 ? "" : "s")} from the card"
                + (noArt > 0 ? $" · {noArt} without box art (use Find Info or Auto-scrape)" : "");

            if (result.AlreadyInLibrary.Any() || result.Failed.Any())
            {
                var lines = new List<string> { summary + "." };
                if (result.AlreadyInLibrary.Any())
                    lines.Add($"\nAlready in your library under another name ({result.AlreadyInLibrary.Count}):\n" +
                        string.Join("\n", result.AlreadyInLibrary.Take(12).Select(kv => $" - {kv.Key} → {kv.Value}")) +
                        (result.AlreadyInLibrary.Count > 12 ? "\n - …" : ""));
                if (result.Failed.Any())
                    lines.Add($"\nCould not import ({result.Failed.Count}):\n" +
                        string.Join("\n", result.Failed.Take(12).Select(kv => $" - {kv.Key}: {kv.Value}")) +
                        (result.Failed.Count > 12 ? "\n - …" : ""));
                await Dialogs.Message(this, string.Join("\n", lines), "Import from MicroSD", result.Failed.Any() ? MsgIcon.Warning : MsgIcon.Info);
            }
            else ShowToast(summary, 5);
        }

        private async void Sync_Click(object sender, EventArgs e)
        {
            if (SDDrive == null)
            {
                await Dialogs.Message(this, "Insert your MicroSD card or choose a folder in the MicroSD panel first.", "No MicroSD selected");
                return;
            }
            await FlushSaves();
            if (!_gamesManager.Games.Any(g => g.IsSelected) && !_gamesManager.SdContainsKnownGames(SDDrive))
            {
                await Dialogs.Message(this, "Mark some games for the MicroSD first: click the ✓ badge on a cover, or select games and press Space.", "No games marked");
                return;
            }
            var toRemove = _gamesManager.GamesToRemoveFromSd(SDDrive);
            if (toRemove.Count > 0)
            {
                var n = toRemove.Count;
                var games = $"{n} game{(n == 1 ? "" : "s")}";
                var names = toRemove.Select(g => g.romTitle ?? g.Id).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
                var list = " - " + string.Join("\n - ", names.Take(12)) + (n > 12 ? $"\n …and {n - 12} more" : "");
                var noneMarked = !_gamesManager.Games.Any(g => g.IsSelected);
                var message = noneMarked
                    ? $"No games are marked for the MicroSD, so syncing will remove these {games} from the card:\n\n{list}\n\n" +
                      "To keep games on the card, mark them first: click the ✓ badge on a cover, or select games and press Space."
                    : $"These {games} are on the MicroSD but not marked, so syncing will remove them from the card:\n\n{list}\n\n" +
                      "They stay in your RetroShelf library. To keep them on the card, mark them before syncing.";
                if (!await Dialogs.Message(this, message, $"Remove {games} from the MicroSD?",
                        MsgIcon.Warning, okText: $"Remove {games} and sync", cancelText: "Cancel", dangerous: true))
                    return;
            }
            if (_gamesManager.Games.Any(g => g.IsSelected && g.RetroArchCore != null) && !Directory.Exists($"{SDCardHelper.GetVolumeRoot(SDDrive)}retroarch"))
            {
                if (await Dialogs.Message(this,
                    "Some marked games use RetroArch, but there is no 'retroarch' folder in the root of your MicroSD card.\n\n" +
                    "Download the RetroArch package for your cartridge and extract it to the root of the card. The RetroShelf README says where to get it.",
                    "RetroArch not found", MsgIcon.Warning, okText: "Open README", cancelText: "OK"))
                    Dialogs.OpenUrl("https://github.com/anup-khanal/retro-shelf#retroarch");
                return;
            }
            foreach (var game in _gamesManager.Games.Where(g => g.IsSelected))
            {
                var missing = _gamesManager.GetMissingBiosFiles(game, includeOptionalBios: false).Select(b => b.FileName).ToList();
                if (missing.Any())
                {
                    await Dialogs.Message(this,
                        $"'{game.romTitle}' needs these BIOS files:\n\n - {string.Join("\n - ", missing)}\n\nOpen the game's Emulator tab to add them.",
                        "Required BIOS files missing", MsgIcon.Warning);
                    if (_cards.TryGetValue(game.Id, out var c)) { gamesList.SelectedItem = c; detailTabs.SelectedIndex = 3; }
                    return;
                }
            }

            var count = _gamesManager.Games.Count(g => g.IsSelected);
            var cartName = tbCartName.Text;
            try
            {
                await RunWithProgress("Syncing games…", p => Task.Run(() => _gamesManager.SyncToSd(SDDrive, cartName, p)));
            }
            catch (Exception ex)
            {
                await Dialogs.Message(this, $"Could not sync to the MicroSD.\n\n{ex.Message}", "Sync failed", MsgIcon.Error);
                return;
            }
            await RefreshSdImportButton();
            if (SDDrive.StartsWith("/Volumes/"))
            {
                if (await Dialogs.Message(this, $"{count} game{(count == 1 ? " is" : "s are")} on your MicroSD. Eject the card now so you can put it in your cartridge?",
                    "Sync complete 🎉", MsgIcon.Info, okText: "Eject", cancelText: "Not now"))
                    await EjectSd();
            }
            else ShowToast($"Synced {count} games");
        }

        private async Task EjectSd()
        {
            if (SDDrive == null) return;
            var root = SDCardHelper.GetVolumeRoot(SDDrive);
            try
            {
                var psi = new ProcessStartInfo("/usr/sbin/diskutil", $"eject \"{root.TrimEnd('/')}\"") { RedirectStandardError = true, RedirectStandardOutput = true };
                using var p = Process.Start(psi);
                await p.WaitForExitAsync();
                if (p.ExitCode == 0)
                {
                    _lastAutoDetectedSd = root;
                    await SelectSDDrive(null);
                    ShowToast("MicroSD ejected — safe to remove");
                }
                else ShowToast($"Could not eject: {(await p.StandardError.ReadToEndAsync()).Trim()}", 6);
            }
            catch (Exception ex) { ShowToast($"Could not eject: {ex.Message}", 6); }
        }

        private async void NewSdFolder_Click(object sender, EventArgs e)
        {
            if (SDDrive == null) return;
            var created = await Dialogs.CreateNewFolder(this, SDDrive);
            if (created == null) return;
            var path = Path.Combine(SDCardHelper.GetVolumeRoot(SDDrive), "folders", created);
            if (Directory.Exists(path))
            {
                await SelectSDDrive(SDCardHelper.EnsureTrailingSlash(path));
                ShowToast($"Created folder “{created}” — now syncing into it");
            }
        }

        // =====================================================================
        //  Menus
        // =====================================================================
        private NativeMenuItem OptimizeMenuItem =>
            NativeMenu.GetMenu(this).Items.OfType<NativeMenuItem>()
                .SelectMany(i => i.Menu?.Items.OfType<NativeMenuItem>() ?? Enumerable.Empty<NativeMenuItem>())
                .First(i => i.ToggleType == NativeMenuItemToggleType.CheckBox);

        private void SyncButton_Click(object sender, RoutedEventArgs e) => Sync_Click(sender, e);
        private void NewSdFolderButton_Click(object sender, RoutedEventArgs e) => NewSdFolder_Click(sender, e);
        private void AddGamesButton_Click(object sender, RoutedEventArgs e) => AddGames_Click(sender, e);

        private void Optimize_Click(object sender, EventArgs e)
        {
            var value = !_userSettingsManager.UserSettings.OptimizeImageSizes;
            _userSettingsManager.UserSettings.OptimizeImageSizes = value;
            OptimizeMenuItem.IsChecked = value;
        }

        private async void ApiKey_Click(object sender, EventArgs e)
        {
            var key = await Dialogs.AskApiKey(this, _appSettings.Secrets?.TheGamesDBApi_ApiKey);
            if (key == null) return;
            Program.SaveApiKey(key);
            await Dialogs.Message(this, "Saved. Quit and reopen RetroShelf to start using the new key.", "API key saved");
        }

        private void RedrawButton_Click(object sender, RoutedEventArgs e) => RedrawArtwork_Click(sender, e);

        private async void RedrawArtwork_Click(object sender, EventArgs e)
        {
            var ids = SelectedCards.Select(c => c.Id).ToList();
            if (ids.Count == 0)
            {
                await Dialogs.Message(this, "Select the games to redraw first (⌘A selects all).", "No games selected");
                return;
            }
            int n = 0;
            try { await RunWithProgress("Redrawing artwork…", p => Task.Run(async () => n = await _gamesManager.RedrawArtwork(ids, p))); }
            catch (Exception ex)
            {
                await Dialogs.Message(this, $"Could not redraw the artwork.\n\n{ex.Message}", "Redraw failed", MsgIcon.Error);
                return;
            }
            ShowToast(n == 0 ? "No saved artwork to redraw for the selected games"
                : $"Artwork redrawn for {n} game{(n == 1 ? "" : "s")}. Sync to copy it to the MicroSD", 6);
        }

        private void OpenDataFolder_Click(object sender, EventArgs e) => Dialogs.OpenUrl(Constants.APP_ROOT_FOLDER);

        private void SupportedSystems_Click(object sender, EventArgs e) =>
            Dialogs.OpenUrl("https://github.com/EverSD-Cart/EverLoader/blob/main/Docs/SUPPORTED_SYSTEMS.md");

        // =====================================================================
        //  Updates (GitHub releases)
        // =====================================================================
        private async void CheckUpdates_Click(object sender, EventArgs e) => await CheckForUpdates(userAsked: true);

        private async Task CheckForUpdates(bool userAsked)
        {
            if (!userAsked)
            {
                var last = _userSettingsManager.UserSettings.LastUpdateCheck;
                if (last.HasValue && DateTime.UtcNow - last.Value < TimeSpan.FromDays(1)) return;
            }

            var r = await Task.Run(() => _appUpdateManager.CheckForUpdate());
            if (r.Found) _userSettingsManager.UserSettings.LastUpdateCheck = DateTime.UtcNow;

            if (!r.Found)
            {
                if (userAsked) await Dialogs.Message(this, r.Error ?? "Couldn't check for updates.", "Check for updates", MsgIcon.Warning);
                return;
            }
            if (!r.IsNewer)
            {
                if (userAsked) await Dialogs.Message(this, $"You're up to date. RetroShelf {Constants.AppVersion} is the latest version.", "Check for updates");
                return;
            }

            var notes = AppUpdateManager.NotesForDialog(r.ReleaseNotes);
            if (!await Dialogs.Message(this,
                $"RetroShelf {r.LatestVersion} is available. You have {Constants.AppVersion}.\n\n{notes}\n\nUpdating keeps your library and settings. RetroShelf restarts when it's done.",
                "Update available", MsgIcon.Info, okText: "Update", cancelText: "Later")) return;
            await InstallUpdate(r);
        }

        private async Task InstallUpdate(UpdateCheckResult r)
        {
            var target = AppUpdateManager.CurrentAppBundle;
            if (target == null || r.DmgUrl == null)
            {
                if (await Dialogs.Message(this,
                    target == null
                        ? "This copy of RetroShelf isn't running from an app bundle, so it can't update itself. Download the new version from the release page."
                        : $"This release has no download for this Mac. Open the release page?",
                    "Update", MsgIcon.Info, okText: "Open release page", cancelText: "Close"))
                    Dialogs.OpenUrl(r.ReleaseUrl);
                return;
            }

            await FlushSaves();
            string staged = null;
            try
            {
                await RunWithProgress($"Downloading RetroShelf {r.LatestVersion}…", async p =>
                {
                    staged = await Task.Run(() => _appUpdateManager.DownloadAndStage(r, target, p));
                });
            }
            catch (Exception ex)
            {
                if (await Dialogs.Message(this, $"The update couldn't be installed.\n\n{ex.Message}", "Update failed", MsgIcon.Error,
                    okText: "Open release page", cancelText: "Close"))
                    Dialogs.OpenUrl(r.ReleaseUrl);
                return;
            }

            _appUpdateManager.InstallOnQuit(staged, target, Environment.ProcessId, relaunch: true);
            if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
            else Close();
        }

        private async void About_Click(object sender, EventArgs e) => await Dialogs.ShowAbout(this);
        public async void ShowAbout() => await Dialogs.ShowAbout(this);
    }
}
