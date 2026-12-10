using EverLoader.Helpers;
using EverLoader.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace EverLoader.Services
{
    /// <summary>A game as returned by ScreenScraper, reduced to what an Evercade game needs.</summary>
    public class SsGame
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string ReleaseDate { get; set; } // yyyy-MM-dd
        public int? Players { get; set; }
        public string[] Genres { get; set; } = Array.Empty<string>(); // English genre names, main genre first
        public int SystemId { get; set; }
        public string SystemName { get; set; }
        public string BoxArtUrl { get; set; }
        public string[] BannerUrls { get; set; } = Array.Empty<string>(); // screenshots first, then title screens and fan art
        public bool HasFanart { get; set; }
        public bool IsExactRomMatch { get; set; }
    }

    /// <summary>Find Info result row for a ScreenScraper game.</summary>
    public class SsScrapeResult
    {
        public SsGame Game { get; set; }
        public string GameName { get; set; }
        public int UIBannerIndex { get; set; }
    }

    public class ScreenScraperException : Exception
    {
        public ScreenScraperException(string message) : base(message) { }
    }

    /// <summary>
    /// Client for the ScreenScraper.fr API v2 (https://www.screenscraper.fr/webapi2.php).
    /// Needs a developer ID and password (requested from ScreenScraper); a user account is optional but gives a bigger quota.
    /// </summary>
    public class ScreenScraperClient
    {
        public const string KeychainService = "RetroShelf ScreenScraper";
        private const string SoftName = "RetroShelf";

        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private readonly AppSettings _appSettings;
        private bool _loaded;
        private string _devId, _devPassword, _user, _password;

        /// <summary>API base URL; overridable for testing.</summary>
        public string BaseUrl { get; set; } = Environment.GetEnvironmentVariable("RETROSHELF_SS_BASEURL") ?? "https://api.screenscraper.fr/api2/";

        public ScreenScraperClient(AppSettings appSettings)
        {
            _appSettings = appSettings;
        }

        #region credentials

        private void EnsureLoaded()
        {
            if (_loaded) return;
            _devId = KeychainHelper.Get(KeychainService, "devid") ?? _appSettings.Secrets?.ScreenScraper_DevId;
            _devPassword = KeychainHelper.Get(KeychainService, "devpassword") ?? _appSettings.Secrets?.ScreenScraper_DevPassword;
            _user = KeychainHelper.Get(KeychainService, "ssid");
            _password = KeychainHelper.Get(KeychainService, "sspassword");
            _loaded = true;
        }

        public bool IsConfigured { get { EnsureLoaded(); return !string.IsNullOrWhiteSpace(_devId) && !string.IsNullOrWhiteSpace(_devPassword); } }

        public (string devId, string devPassword, string user, string password) Credentials
        {
            get { EnsureLoaded(); return (_devId, _devPassword, _user, _password); }
        }

        public void SaveCredentials(string devId, string devPassword, string user, string password)
        {
            KeychainHelper.Set(KeychainService, "devid", devId?.Trim());
            KeychainHelper.Set(KeychainService, "devpassword", devPassword);
            KeychainHelper.Set(KeychainService, "ssid", user?.Trim());
            KeychainHelper.Set(KeychainService, "sspassword", password);
            _loaded = false;
        }

        /// <summary>Uses the given credentials for this session only (testing).</summary>
        public void UseCredentials(string devId, string devPassword, string user, string password)
        {
            (_devId, _devPassword, _user, _password, _loaded) = (devId, devPassword, user, password, true);
        }

        #endregion

        #region platforms

        // ScreenScraper "systemeid" per EverLoader platform alias
        private static readonly Dictionary<string, int> SystemIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["arcade"] = 75, ["nes"] = 3, ["snes"] = 4, ["genesis"] = 1, ["megacd"] = 20, ["sega32x"] = 19,
            ["mastersystem"] = 2, ["gamegear"] = 21, ["gb"] = 9, ["gbc"] = 10, ["gba"] = 12, ["vb"] = 11, ["n64"] = 14,
            ["pokemini"] = 211, ["atari2600"] = 26, ["atari5200"] = 40, ["atari7800"] = 41, ["atari800"] = 43,
            ["atarilynx"] = 28, ["psx"] = 57, ["Dreamcast"] = 23, ["pcengine"] = 31, ["supergrafx"] = 105,
            ["wonderswan"] = 45, ["neogeo"] = 25, ["supervision"] = 207, ["intellivision"] = 115, ["colecovision"] = 48,
            ["vectrex"] = 102, ["c64"] = 66, ["amiga"] = 64, ["amiga-cd32"] = 130, ["spectrum"] = 76,
            ["DOS"] = 135, ["doom"] = 135, ["quake"] = 135,
        };

        public static int? SystemIdFor(Platform platform, string romExtension)
        {
            if (platform == null || !SystemIds.TryGetValue(platform.Alias ?? "", out var id)) return null;
            var ext = romExtension?.ToLowerInvariant();
            return (platform.Alias, ext) switch
            {
                ("wonderswan", ".wsc") => 46,              // WonderSwan Color
                ("neogeo", ".ngc") => 82,                  // Neo Geo Pocket Color
                ("pcengine", ".cue" or ".chd" or ".m3u") => 114, // PC Engine CD
                _ => id
            };
        }

        #endregion

        #region API calls

        /// <summary>Looks a ROM up by its checksums, file name and size. Returns null when ScreenScraper doesn't know it.</summary>
        public async Task<SsGame> LookupByRom(string romFileName, long romSize, string crc32, string md5, int? systemId, string[] regionPreference)
        {
            var query = new Dictionary<string, string>
            {
                ["romtype"] = "rom",
                ["romnom"] = romFileName,
                ["romtaille"] = romSize.ToString(),
                ["crc"] = crc32,
                ["md5"] = md5,
            };
            if (systemId.HasValue) query["systemeid"] = systemId.Value.ToString();
            var json = await Call("jeuInfos.php", query);
            var jeu = json?["response"]?["jeu"];
            if (jeu == null || jeu.Type != JTokenType.Object || jeu["id"] == null) return null;
            var game = Parse(jeu, regionPreference);
            game.IsExactRomMatch = true;
            return game;
        }

        /// <summary>Searches by name (up to 30 results, best match first).</summary>
        public async Task<List<SsGame>> Search(string name, int? systemId, string[] regionPreference)
        {
            var query = new Dictionary<string, string> { ["recherche"] = name };
            if (systemId.HasValue) query["systemeid"] = systemId.Value.ToString();
            var json = await Call("jeuRecherche.php", query);
            var jeux = json?["response"]?["jeux"] as JArray;
            return jeux == null
                ? new List<SsGame>()
                : jeux.OfType<JObject>().Where(j => j["id"] != null && j["id"].ToString() != "").Select(j => Parse(j, regionPreference)).ToList();
        }

        /// <summary>Checks the login and returns a short status text (requests used today).</summary>
        public async Task<string> CheckLogin()
        {
            EnsureLoaded();
            if (!string.IsNullOrWhiteSpace(_user))
            {
                var json = await Call("ssuserInfos.php", new Dictionary<string, string>());
                var u = json?["response"]?["ssuser"];
                if (u == null) throw new ScreenScraperException("ScreenScraper didn't return your account details.");
                return $"Signed in as {u["id"]}. Requests today: {u["requeststoday"]} of {u["maxrequestsperday"]}.";
            }
            await Search("sonic", 1, new[] { "wor" });
            return "Developer login works. Add your ScreenScraper username for a bigger daily quota.";
        }

        private async Task<JObject> Call(string endpoint, Dictionary<string, string> query)
        {
            EnsureLoaded();
            if (!IsConfigured) throw new ScreenScraperException("Add your ScreenScraper developer ID and password first (Settings → ScreenScraper Account…).");

            var all = new Dictionary<string, string>
            {
                ["devid"] = _devId,
                ["devpassword"] = _devPassword,
                ["softname"] = SoftName,
                ["output"] = "json",
            };
            if (!string.IsNullOrWhiteSpace(_user))
            {
                all["ssid"] = _user;
                all["sspassword"] = _password ?? "";
            }
            foreach (var kv in query) if (!string.IsNullOrEmpty(kv.Value)) all[kv.Key] = kv.Value;
            var url = BaseUrl + endpoint + "?" + string.Join("&", all.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));

            for (int attempt = 1; ; attempt++)
            {
                using var resp = await _http.GetAsync(url);
                var body = await resp.Content.ReadAsStringAsync();
                var status = (int)resp.StatusCode;

                if (status == 404 || (!body.TrimStart().StartsWith("{") && body.Contains("non trouv", StringComparison.OrdinalIgnoreCase))) return null; // game / rom not found
                if (status == 429 && attempt < 4)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2 * attempt)); // too many requests: wait and retry
                    continue;
                }
                if (status >= 200 && status < 300)
                {
                    try { return JObject.Parse(body); }
                    catch { throw new ScreenScraperException($"ScreenScraper sent an unexpected reply: {Clean(body)}"); }
                }
                throw new ScreenScraperException(status switch
                {
                    400 => $"ScreenScraper didn't accept the request: {Clean(body)}",
                    401 => "ScreenScraper is only open to registered members right now because it's busy. Add your ScreenScraper username in Settings, or try later.",
                    403 => "ScreenScraper rejected the login. Check the developer ID and password, and your username and password, in Settings → ScreenScraper Account….",
                    423 => "ScreenScraper's API is closed at the moment. Try again later.",
                    426 => "ScreenScraper no longer accepts this version of RetroShelf.",
                    429 => "ScreenScraper is limiting requests for your account. Wait a minute and try again.",
                    430 => "You've used today's ScreenScraper quota. It resets tomorrow.",
                    431 => "ScreenScraper has seen too many unknown ROMs from you today. Try again tomorrow.",
                    _ => $"ScreenScraper error {status}: {Clean(body)}"
                });
            }
        }

        private static string Clean(string body)
        {
            var text = Regex.Replace(body ?? "", "<[^>]+>", " ");
            text = Regex.Replace(WebUtility.HtmlDecode(text), @"\s+", " ").Trim();
            return text.Length > 200 ? text.Substring(0, 200) + "…" : text;
        }

        #endregion

        #region parsing

        /// <summary>
        /// Reads (key, text) pairs from either the array form [{"region":"us","text":"…"}]
        /// or the object form {"nom_us":"…"} that ScreenScraper uses for localized fields.
        /// </summary>
        private static List<(string key, string text)> Texts(JToken token, string keyField)
        {
            var list = new List<(string, string)>();
            if (token == null) return list;
            switch (token)
            {
                case JArray arr:
                    foreach (var item in arr)
                    {
                        if (item is JObject o && o["text"] != null) list.Add((o[keyField]?.ToString() ?? "", o["text"].ToString()));
                        else if (item is JObject o2) list.AddRange(Texts(o2, keyField));
                        else if (item is JValue v) list.Add(("", v.ToString()));
                    }
                    break;
                case JObject obj:
                    if (obj["text"] != null) { list.Add((obj[keyField]?.ToString() ?? "", obj["text"].ToString())); break; }
                    foreach (var prop in obj.Properties())
                    {
                        if (prop.Value is JValue pv)
                        {
                            var i = prop.Name.LastIndexOf('_');
                            list.Add((i >= 0 ? prop.Name.Substring(i + 1) : "", pv.ToString()));
                        }
                        else list.AddRange(Texts(prop.Value, keyField));
                    }
                    break;
                case JValue val:
                    list.Add(("", val.ToString()));
                    break;
            }
            return list.Where(t => !string.IsNullOrWhiteSpace(t.Item2)).ToList();
        }

        private static string Pick(List<(string key, string text)> texts, IEnumerable<string> preference)
        {
            foreach (var p in preference)
            {
                var hit = texts.FirstOrDefault(t => string.Equals(t.key, p, StringComparison.OrdinalIgnoreCase));
                if (hit.text != null) return hit.text;
            }
            return texts.FirstOrDefault().text;
        }

        private static SsGame Parse(JToken jeu, string[] regionPreference)
        {
            var regions = (regionPreference ?? Array.Empty<string>()).Concat(new[] { "wor", "us", "eu", "ss", "uk", "fr", "de", "jp" }).Distinct().ToArray();
            var game = new SsGame
            {
                Id = int.TryParse(jeu["id"]?.ToString(), out var id) ? id : 0,
                Name = Pick(Texts(jeu["noms"], "region"), regions) ?? jeu["nom"]?.ToString(),
                Description = Pick(Texts(jeu["synopsis"], "langue"), new[] { "en" }),
                ReleaseDate = NormalizeDate(Pick(Texts(jeu["dates"], "region"), regions)),
                Players = ParsePlayers(Texts(jeu["joueurs"], "x").FirstOrDefault().text),
                SystemId = int.TryParse(jeu["systeme"]?["id"]?.ToString(), out var sid) ? sid : 0,
                SystemName = jeu["systeme"]?["text"]?.ToString() ?? jeu["systeme"]?["nom"]?.ToString(),
            };
            if (game.Description != null) game.Description = WebUtility.HtmlDecode(game.Description).Trim();

            // genres: main genre first, English names
            if (jeu["genres"] is JArray genres)
            {
                game.Genres = genres.OfType<JObject>()
                    .OrderBy(g => g["principale"]?.ToString() == "1" ? 0 : 1)
                    .Select(g => Pick(Texts(g["noms"], "langue"), new[] { "en" }))
                    .Where(n => n != null).ToArray();
            }

            // media
            var medias = (jeu["medias"] as JArray)?.OfType<JObject>()
                .Select(m => (type: m["type"]?.ToString(), url: m["url"]?.ToString(), region: m["region"]?.ToString() ?? ""))
                .Where(m => !string.IsNullOrEmpty(m.url) && !string.IsNullOrEmpty(m.type))
                .ToList() ?? new List<(string type, string url, string region)>();

            IEnumerable<string> OfType(string type) => medias.Where(m => m.type == type)
                .OrderBy(m => { var i = Array.FindIndex(regions, r => string.Equals(r, m.region, StringComparison.OrdinalIgnoreCase)); return i < 0 ? 99 : i; })
                .Select(m => m.url);

            game.BoxArtUrl = OfType("box-2D").FirstOrDefault();
            // fan art first: it's high resolution (often 1920x1080), while in-game screenshots are tiny
            // (256x224 on NES) and look blurry when stretched to the 1920x551 banner
            game.HasFanart = OfType("fanart").Any();
            game.BannerUrls = OfType("fanart").Concat(OfType("ss")).Concat(OfType("sstitle")).Distinct().ToArray();
            return game;
        }

        private static string NormalizeDate(string date)
        {
            if (string.IsNullOrWhiteSpace(date)) return null;
            var m = Regex.Match(date, @"^(\d{4})(?:-(\d{2}))?(?:-(\d{2}))?");
            if (!m.Success) return null;
            return $"{m.Groups[1].Value}-{(m.Groups[2].Success ? m.Groups[2].Value : "01")}-{(m.Groups[3].Success ? m.Groups[3].Value : "01")}";
        }

        private static int? ParsePlayers(string players)
        {
            if (string.IsNullOrWhiteSpace(players)) return null;
            var numbers = Regex.Matches(players, @"\d+").Select(x => int.Parse(x.Value)).ToList();
            return numbers.Any() ? Math.Clamp(numbers.Max(), 1, 8) : (int?)null;
        }

        #endregion

        #region genres

        // ScreenScraper genre names → EverLoader genres (the list in appsettings.json)
        private static readonly (string keyword, string genre)[] GenreKeywords =
        {
            ("shoot", "Shoot-'em-Up"), ("role", "Role-Playing"), ("rpg", "Role-Playing"), ("fight", "Fighting"), ("beat", "Fighting"),
            ("platform", "Platform"), ("race", "Racing"), ("racing", "Racing"), ("driving", "Racing"), ("puzzle", "Puzzle"),
            ("sport", "Sports"), ("quiz", "Quiz"), ("trivia", "Quiz"), ("board", "Board"), ("casino", "Board"), ("card", "Board"),
            ("educ", "Educational"), ("horror", "Horror"), ("party", "Party"), ("strateg", "Strategy"), ("simul", "Simulation"),
            ("adventure", "Adventure"), ("action", "Action"),
        };

        public string MapToGenre(IEnumerable<string> ssGenres)
        {
            var known = new HashSet<string>(_appSettings.Genres?.Select(g => g.Name) ?? Enumerable.Empty<string>());
            foreach (var ssGenre in ssGenres ?? Enumerable.Empty<string>())
            {
                var lower = ssGenre.ToLowerInvariant();
                foreach (var (keyword, genre) in GenreKeywords)
                    if (lower.Contains(keyword) && known.Contains(genre)) return genre;
            }
            return null;
        }

        /// <summary>Regions to prefer for names and artwork, based on the ROM file name, e.g. "(Europe)".</summary>
        public static string[] RegionPreference(string romFileName)
        {
            var n = (romFileName ?? "").ToLowerInvariant();
            if (n.Contains("(europe") || n.Contains("(uk") || n.Contains("(e)")) return new[] { "eu", "uk", "wor" };
            if (n.Contains("(japan") || n.Contains("(j)")) return new[] { "jp", "wor" };
            if (n.Contains("(usa") || n.Contains("(u)")) return new[] { "us", "wor" };
            return new[] { "wor", "us", "eu" };
        }

        #endregion
    }
}
