using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using EverLoader.Models;
using EverLoader.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace EverLoader.Views
{
    public enum MsgIcon { Info, Warning, Error, Question }

    /// <summary>Small code-built dialogs replacing the WinForms MessageBox and secondary forms.</summary>
    public static class Dialogs
    {
        private static Window MakeWindow(string title, double width)
        {
            return new Window
            {
                Title = title,
                Width = width,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
            };
        }

        private static StackPanel ButtonRow(params Button[] buttons)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
            foreach (var b in buttons) row.Children.Add(b);
            return row;
        }

        public static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo("open", $"\"{url}\"") { UseShellExecute = false }); } catch { }
        }

        /// <summary>Shows a message. Returns true when the OK/Yes button was clicked.</summary>
        public static async Task<bool> Message(Window owner, string message, string title, MsgIcon icon = MsgIcon.Info, bool yesNo = false, string okText = null, string cancelText = null, bool dangerous = false)
        {
            // dangerous: Return/Enter picks Cancel, so the risky choice needs a deliberate click
            var w = MakeWindow(title, 460);
            bool result = false;
            var glyph = icon switch { MsgIcon.Warning => "⚠️", MsgIcon.Error => "⛔️", MsgIcon.Question => "❓", _ => "ℹ️" };

            var ok = new Button { Content = okText ?? (yesNo ? "Yes" : "OK"), IsDefault = !dangerous, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (!dangerous) ok.Classes.Add("accent");
            ok.Click += (_, _) => { result = true; w.Close(); };
            var buttons = new List<Button>();
            if (yesNo || cancelText != null)
            {
                var no = new Button { Content = cancelText ?? "No", IsCancel = true, IsDefault = dangerous, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
                no.Click += (_, _) => { result = false; w.Close(); };
                buttons.Add(no);
            }
            buttons.Add(ok);

            var text = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxHeight = 500 };
            w.Content = new StackPanel
            {
                Margin = new Thickness(20),
                Children =
                {
                    new DockPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = glyph, FontSize = 28, Margin = new Thickness(0, 0, 14, 0), [DockPanel.DockProperty] = Dock.Left, VerticalAlignment = VerticalAlignment.Top },
                            new ScrollViewer { Content = text, MaxHeight = 500 }
                        }
                    },
                    ButtonRow(buttons.ToArray())
                }
            };
            if (owner != null && owner.IsVisible) await w.ShowDialog(owner);
            else
            {
                var tcs = new TaskCompletionSource();
                w.Closed += (_, _) => tcs.TrySetResult();
                w.Show();
                await tcs.Task;
            }
            return result;
        }

        public static async Task<(Platform platform, bool useAsDefault)> SelectPlatform(Window owner, IList<Platform> possiblePlatforms, GameInfo game)
        {
            var w = MakeWindow("Select Game Platform", 420);
            var combo = new ComboBox
            {
                ItemsSource = possiblePlatforms.Select(p => p.GroupAndName).ToList(),
                SelectedIndex = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var useDefault = new CheckBox { Content = $"Use this platform for all other '{Path.GetExtension(game.romFileName)}' files in this import" };
            var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            ok.Classes.Add("accent");
            ok.Click += (_, _) => w.Close();
            w.Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "Could not autodetect platform for" },
                    new TextBlock { Text = game.OriginalRomFileName, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = "Please select platform:", Margin = new Thickness(0, 8, 0, 0) },
                    combo,
                    useDefault,
                    ButtonRow(ok)
                }
            };
            await w.ShowDialog(owner);
            var idx = Math.Max(0, combo.SelectedIndex);
            return (possiblePlatforms[idx], useDefault.IsChecked == true);
        }

        public static async Task ShowAbout(Window owner)
        {
            var w = MakeWindow("About RetroShelf", 480);
            Image logo = null;
            try
            {
                logo = new Image { Source = new Bitmap(AssetLoader.Open(new Uri("avares://RetroShelf/Assets/AppIcon.png"))), Height = 96, Margin = new Thickness(0, 0, 0, 10) };
            }
            catch { }
            var link = new Button { Content = "EverSD.com", Classes = { "link" }, Foreground = Brushes.DodgerBlue, HorizontalAlignment = HorizontalAlignment.Center };
            link.Click += (_, _) => OpenUrl("https://eversd.com");
            var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            ok.Click += (_, _) => w.Close();
            var panel = new StackPanel { Margin = new Thickness(24), Spacing = 6 };
            if (logo != null) panel.Children.Add(logo);
            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"RetroShelf for macOS, version {Constants.AppVersion}.\n\n" +
                       "A game library for loading games onto a MicroSD card to play on your Evercade™ with an EverSD cartridge.\n\nBased on the open-source EverLoader (GPL-3.0) by the EverSD team.\n\n" +
                       "External components used:\n- TheGamesDBApiWrapper by Malte Peters\n- Crc32.NET by force\n- Avalonia UI\n- SkiaSharp\n- Retro game console icons by KyleBing (github.com/KyleBing/retro-game-console-icons), CC BY 4.0, resized\n\n" +
                       $"Game data folder:\n{Constants.APP_ROOT_FOLDER}"
            });
            panel.Children.Add(new TextBlock { Text = "For news and updates visit", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) });
            panel.Children.Add(link);
            panel.Children.Add(new TextBlock
            {
                Text = "Disclaimer: EverSD, EverLoader and RetroShelf are not affiliated in any way with EVERCADE™.\nEverSD does not support or condone piracy.",
                FontSize = 11, Opacity = 0.7, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(ButtonRow(ok));
            w.Content = panel;
            await w.ShowDialog(owner);
        }

        public static async Task<string> AskApiKey(Window owner, string current)
        {
            var w = MakeWindow("TheGamesDB API key", 480);
            string result = null;
            var tb = new TextBox { Text = current ?? "", Watermark = "Paste your TheGamesDB API key" };
            var ok = new Button { Content = "Save", IsDefault = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            ok.Classes.Add("accent");
            ok.Click += (_, _) => { result = tb.Text; w.Close(); };
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            cancel.Click += (_, _) => w.Close();
            var link = new Button { Content = "Request a key at forums.thegamesdb.net", Classes = { "link" }, Foreground = Brushes.DodgerBlue };
            link.Click += (_, _) => OpenUrl("https://forums.thegamesdb.net/viewforum.php?f=10");
            w.Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 6,
                Children =
                {
                    new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                        "RetroShelf fetches game descriptions, box art and banners from TheGamesDB.net. " +
                        "The EverSD team does not publish their API key, so enter your own key (or ask for one on the EverSD Discord). " +
                        "RetroShelf needs a restart after changing the key." },
                    link,
                    tb,
                    ButtonRow(cancel, ok)
                }
            };
            await w.ShowDialog(owner);
            return result;
        }

        /// <summary>
        /// Asks for ScreenScraper logins. Returns null when cancelled. <paramref name="test"/> is called with the entered
        /// values and returns a status text (or throws) so the user can check them before saving.
        /// </summary>
        public static async Task<(string devId, string devPassword, string user, string password)?> AskScreenScraperAccount(
            Window owner, (string devId, string devPassword, string user, string password) current,
            Func<string, string, string, string, Task<string>> test)
        {
            var w = MakeWindow("ScreenScraper account", 500);
            (string, string, string, string)? result = null;
            var tbDevId = new TextBox { Text = current.devId ?? "", Watermark = "Developer ID" };
            var tbDevPw = new TextBox { Text = current.devPassword ?? "", Watermark = "Developer password", PasswordChar = '•' };
            var tbUser = new TextBox { Text = current.user ?? "", Watermark = "Username (optional)" };
            var tbPw = new TextBox { Text = current.password ?? "", Watermark = "Password (optional)", PasswordChar = '•' };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };

            var testBtn = new Button { Content = "Test", MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            testBtn.Click += async (_, _) =>
            {
                testBtn.IsEnabled = false;
                status.Foreground = Brushes.Gray;
                status.Text = "Checking…";
                try
                {
                    status.Text = await test(tbDevId.Text, tbDevPw.Text, tbUser.Text, tbPw.Text);
                    status.Foreground = Brushes.MediumSeaGreen;
                }
                catch (Exception ex)
                {
                    status.Text = ex.Message;
                    status.Foreground = Brushes.OrangeRed;
                }
                finally { testBtn.IsEnabled = true; }
            };
            var ok = new Button { Content = "Save", IsDefault = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            ok.Classes.Add("accent");
            ok.Click += (_, _) => { result = (tbDevId.Text, tbDevPw.Text, tbUser.Text, tbPw.Text); w.Close(); };
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            cancel.Click += (_, _) => w.Close();
            var link = new Button { Content = "Open screenscraper.fr", Classes = { "link" }, Foreground = Brushes.DodgerBlue };
            link.Click += (_, _) => OpenUrl("https://www.screenscraper.fr/");

            TextBlock Label(string text) => new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) };
            w.Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 6,
                Children =
                {
                    new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                        "ScreenScraper.fr has descriptions, box art and screenshots for most retro games, matched by the exact ROM file. " +
                        "Apps need a developer ID and password, which you request on the ScreenScraper forum. " +
                        "A free ScreenScraper account is optional and raises your daily limit. Everything is kept in your macOS Keychain." },
                    link,
                    Label("Developer login"),
                    tbDevId, tbDevPw,
                    Label("Your ScreenScraper account"),
                    tbUser, tbPw,
                    status,
                    ButtonRow(testBtn, cancel, ok)
                }
            };
            await w.ShowDialog(owner);
            return result;
        }

        public static async Task<string> CreateNewFolder(Window owner, string sdDrive)
        {
            var w = MakeWindow("Create New Games Folder on MicroSD", 520);
            string created = null;

            var tbName = new TextBox { Watermark = "e.g. Shooters" };
            var tbIcon = new TextBox { IsReadOnly = true };
            var tbWall = new TextBox { IsReadOnly = true };
            var status = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
            var ok = new Button { Content = "Create New Folder", IsDefault = true, IsEnabled = false };
            ok.Classes.Add("accent");
            var cancel = new Button { Content = "Cancel", IsCancel = true };
            cancel.Click += (_, _) => w.Close();

            void Validate() => ok.IsEnabled = !string.IsNullOrWhiteSpace(tbName.Text) && !string.IsNullOrEmpty(tbIcon.Text);
            tbName.TextChanged += (_, _) => Validate();

            async Task<string> PickImage()
            {
                var files = await w.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Select image",
                    AllowMultiple = false,
                    FileTypeFilter = new[] { new FilePickerFileType("Images") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp" } } }
                });
                return files.FirstOrDefault()?.TryGetLocalPath();
            }

            var browseIcon = new Button { Content = "Browse…" };
            browseIcon.Click += async (_, _) => { var p = await PickImage(); if (p != null) { tbIcon.Text = p; Validate(); } };
            var browseWall = new Button { Content = "Browse…" };
            browseWall.Click += async (_, _) => { var p = await PickImage(); if (p != null) tbWall.Text = p; };

            DockPanel Row(TextBox tb, Button b)
            {
                b.Margin = new Thickness(6, 0, 0, 0);
                DockPanel.SetDock(b, Dock.Right);
                return new DockPanel { Children = { b, tb } };
            }

            ok.Click += async (_, _) =>
            {
                var name = Path.GetInvalidFileNameChars().Aggregate(tbName.Text ?? "", (f, c) => f.Replace(c, ' ')).Trim();
                if (string.IsNullOrEmpty(SdFolderBuilder.SanitizeFolderName(name)))
                {
                    status.Text = "Please enter a valid folder name";
                    return;
                }
                ok.IsEnabled = cancel.IsEnabled = false;
                status.Text = "Creating folder…";
                try
                {
                    var icon = tbIcon.Text; var wall = tbWall.Text;
                    created = await Task.Run(() => SdFolderBuilder.CreateFolder(sdDrive, name, icon, wall));
                    w.Close();
                }
                catch (Exception ex)
                {
                    status.Text = $"Problem found when creating folder: {ex.Message}";
                    ok.IsEnabled = cancel.IsEnabled = true;
                }
            };

            w.Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = "New folder name:", Classes = { "label" } },
                    tbName,
                    new TextBlock { Text = "Select image for folder icon:", Classes = { "label" } },
                    Row(tbIcon, browseIcon),
                    new TextBlock { Text = "Select wallpaper (optional, needs the \"Custom\" theme on your Evercade):", Classes = { "label" }, TextWrapping = TextWrapping.Wrap },
                    Row(tbWall, browseWall),
                    status,
                    ButtonRow(cancel, ok)
                }
            };
            w.Opened += (_, _) => tbName.Focus();
            await w.ShowDialog(owner);
            return created;
        }
    }
}
