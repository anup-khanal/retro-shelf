using EverLoader.Extensions;
using EverLoader.Models;
using Newtonsoft.Json;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace EverLoader.Services
{
    public class UpdateCheckResult
    {
        public bool Found { get; set; }
        public bool IsNewer { get; set; }
        public string LatestVersion { get; set; }   // e.g. "1.2.0"
        public string ReleaseNotes { get; set; }
        public string ReleaseUrl { get; set; }
        public string DmgUrl { get; set; }          // DMG for this Mac's chip, if the release has one
        public long DmgSize { get; set; }
        public string DmgSha256 { get; set; }       // from GitHub's asset digest, when available
        public string Error { get; set; }
    }

    /// <summary>
    /// Checks RetroShelf's GitHub releases and installs updates: downloads the DMG for this Mac's chip, verifies it,
    /// copies the new app next to the current one, and swaps them after RetroShelf quits.
    /// </summary>
    public class AppUpdateManager
    {
        public const string ReleasesPage = "https://github.com/anup-khanal/retro-shelf/releases";
        private static readonly string LatestReleaseApi =
            Environment.GetEnvironmentVariable("RETROSHELF_UPDATE_URL") ?? "https://api.github.com/repos/anup-khanal/retro-shelf/releases/latest";

        private static readonly HttpClient _http = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"RetroShelf/{Constants.AppVersion}");
            return client;
        }

        public static string Arch => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";

        public async Task<UpdateCheckResult> CheckForUpdate()
        {
            GitHubRelease release;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var resp = await _http.SendAsync(req);
                if (resp.StatusCode == HttpStatusCode.NotFound)
                    return new UpdateCheckResult { Error = "GitHub didn't return a RetroShelf release. If the repository is private, updates only work once it's public." };
                if (!resp.IsSuccessStatusCode)
                    return new UpdateCheckResult { Error = $"GitHub answered with error {(int)resp.StatusCode}. Try again later." };
                release = JsonConvert.DeserializeObject<GitHubRelease>(await resp.Content.ReadAsStringAsync());
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult { Error = $"Couldn't reach GitHub: {ex.Message}" };
            }
            if (release == null || release.draft || release.prerelease || string.IsNullOrEmpty(release.tag_name))
                return new UpdateCheckResult { Error = "No published RetroShelf release was found." };

            var latest = release.tag_name.TrimStart('v', 'V');
            var isNewer = Version.TryParse(latest, out var latestVersion)
                          && Version.TryParse(Constants.AppVersion, out var current)
                          && latestVersion > current;
            var dmg = release.assets?.FirstOrDefault(a => a.name?.EndsWith($"-{Arch}.dmg", StringComparison.OrdinalIgnoreCase) == true);
            var sha = dmg?.digest?.StartsWith("sha256:") == true ? dmg.digest.Substring(7) : null;

            return new UpdateCheckResult
            {
                Found = true,
                IsNewer = isNewer,
                LatestVersion = latest,
                ReleaseNotes = release.body,
                ReleaseUrl = release.html_url ?? $"{ReleasesPage}/tag/{release.tag_name}",
                DmgUrl = dmg?.browser_download_url,
                DmgSize = dmg?.size ?? 0,
                DmgSha256 = sha,
            };
        }

        /// <summary>The .app bundle RetroShelf is running from, or null (e.g. when run from a build folder).</summary>
        public static string CurrentAppBundle
        {
            get
            {
                // …/RetroShelf.app/Contents/MacOS/RetroShelf
                var exe = Environment.ProcessPath;
                var macOsDir = exe == null ? null : Path.GetDirectoryName(exe);
                var contents = macOsDir == null ? null : Path.GetDirectoryName(macOsDir);
                var bundle = contents == null ? null : Path.GetDirectoryName(contents);
                return bundle != null && bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
                       && Path.GetFileName(macOsDir) == "MacOS" && Path.GetFileName(contents) == "Contents"
                    ? bundle : null;
            }
        }

        /// <summary>
        /// Downloads and checks the update, then copies the new app next to <paramref name="targetBundle"/>.
        /// Returns the path of the copied app; the swap happens in <see cref="InstallOnQuit"/>.
        /// </summary>
        public async Task<string> DownloadAndStage(UpdateCheckResult update, string targetBundle, IProgress<(string, int, int)> progress)
        {
            if (update.DmgUrl == null) throw new InvalidOperationException($"This release has no download for {(Arch == "arm64" ? "Apple Silicon" : "Intel")} Macs.");
            var parent = Path.GetDirectoryName(targetBundle);
            var staged = Path.Combine(parent, $".RetroShelf-{update.LatestVersion}-update.app");
            if (!IsWritable(parent)) throw new InvalidOperationException($"RetroShelf can't write to {parent}. Download the update from the release page and install it by hand.");

            var work = Path.Combine(Path.GetTempPath(), $"retroshelf-update-{Guid.NewGuid():N}");
            Directory.CreateDirectory(work);
            var dmgPath = Path.Combine(work, "update.dmg");
            var mount = Path.Combine(work, "mnt");
            var mounted = false;
            try
            {
                // 1. download with progress
                var label = $"Downloading RetroShelf {update.LatestVersion}";
                using (var resp = await _http.GetAsync(update.DmgUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    resp.EnsureSuccessStatusCode();
                    var total = resp.Content.Headers.ContentLength ?? update.DmgSize;
                    await using var src = await resp.Content.ReadAsStreamAsync();
                    await using var dst = File.Create(dmgPath);
                    var buffer = new byte[1 << 16];
                    long done = 0; int read, lastPct = -1;
                    while ((read = await src.ReadAsync(buffer)) > 0)
                    {
                        await dst.WriteAsync(buffer.AsMemory(0, read));
                        done += read;
                        var pct = total > 0 ? (int)(done * 100 / total) : 0;
                        if (pct != lastPct) { progress.Show((label, pct, 100)); lastPct = pct; }
                    }
                }

                // 2. verify the download against GitHub's checksum
                progress.Show(("Checking the update", 1, 1));
                if (update.DmgSha256 != null)
                {
                    await using var fs = File.OpenRead(dmgPath);
                    var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
                    if (!string.Equals(hash, update.DmgSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The downloaded update is damaged (checksum mismatch). Try again.");
                }

                // 3. mount and check the app inside
                Directory.CreateDirectory(mount);
                await Run("/usr/bin/hdiutil", "attach", "-nobrowse", "-readonly", "-noautoopen", "-mountpoint", mount, dmgPath);
                mounted = true;
                var newApp = Directory.GetDirectories(mount, "*.app").FirstOrDefault()
                             ?? throw new InvalidOperationException("The update doesn't contain RetroShelf.app.");

                var currentId = ReadPlist(targetBundle, "CFBundleIdentifier");
                var newId = ReadPlist(newApp, "CFBundleIdentifier");
                if (currentId != null && newId != currentId)
                    throw new InvalidOperationException($"The update is a different app ({newId}).");
                var newVersion = ReadPlist(newApp, "CFBundleShortVersionString");
                if (newVersion != update.LatestVersion)
                    throw new InvalidOperationException($"The update contains version {newVersion} instead of {update.LatestVersion}.");
                await Run("/usr/bin/codesign", "--verify", "--deep", newApp);

                // 4. copy next to the installed app (same volume, so the swap is a rename)
                progress.Show(("Preparing the update", 1, 1));
                if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true);
                await Run("/usr/bin/ditto", newApp, staged);
                try { await Run("/usr/bin/xattr", "-dr", "com.apple.quarantine", staged); } catch { /* not quarantined */ }
                return staged;
            }
            catch
            {
                if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true);
                throw;
            }
            finally
            {
                if (mounted) { try { await Run("/usr/bin/hdiutil", "detach", "-force", mount); } catch { } }
                try { Directory.Delete(work, recursive: true); } catch { }
            }
        }

        /// <summary>
        /// Starts a helper that waits for this process to exit, replaces <paramref name="targetBundle"/> with the staged app
        /// (putting the old one back if anything fails) and, if asked, opens the new version.
        /// </summary>
        public void InstallOnQuit(string stagedBundle, string targetBundle, int pid, bool relaunch)
        {
            var script = Path.Combine(Path.GetTempPath(), $"retroshelf-update-{Guid.NewGuid():N}.sh");
            File.WriteAllText(script, string.Join("\n",
                "#!/bin/sh",
                "PID=\"$1\"; TARGET=\"$2\"; STAGED=\"$3\"; RELAUNCH=\"$4\"",
                "while kill -0 \"$PID\" 2>/dev/null; do sleep 0.2; done",
                "OLD=\"$TARGET.old-$$\"",
                "if mv \"$TARGET\" \"$OLD\"; then",
                "  if mv \"$STAGED\" \"$TARGET\"; then rm -rf \"$OLD\"; else mv \"$OLD\" \"$TARGET\"; fi",
                "fi",
                "[ \"$RELAUNCH\" = \"1\" ] && /usr/bin/open \"$TARGET\"",
                "rm -f \"$0\"",
                ""));
            var psi = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { script, pid.ToString(), targetBundle, stagedBundle, relaunch ? "1" : "0" }) psi.ArgumentList.Add(a);
            Process.Start(psi);
        }

        /// <summary>Plain-text version of the release notes for a dialog.</summary>
        public static string NotesForDialog(string markdown, int maxLength = 700)
        {
            if (string.IsNullOrWhiteSpace(markdown)) return "";
            var text = Regex.Replace(markdown, @"^#+\s*", "", RegexOptions.Multiline);
            text = Regex.Replace(text, @"\*\*(.+?)\*\*", "$1");
            text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1");
            text = Regex.Replace(text, @"`([^`]+)`", "$1");
            text = Regex.Replace(text, @"\r", "");
            text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
            return text.Length > maxLength ? text.Substring(0, maxLength).TrimEnd() + "…" : text;
        }

        private static bool IsWritable(string dir)
        {
            try
            {
                var probe = Path.Combine(dir, $".retroshelf-write-test-{Guid.NewGuid():N}");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        private static string ReadPlist(string bundle, string key)
        {
            try
            {
                var psi = new ProcessStartInfo("/usr/libexec/PlistBuddy") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add($"Print :{key}");
                psi.ArgumentList.Add(Path.Combine(bundle, "Contents", "Info.plist"));
                using var p = Process.Start(psi);
                var output = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                return p.ExitCode == 0 ? output : null;
            }
            catch { return null; }
        }

        private static async Task Run(string tool, params string[] args)
        {
            var psi = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            if (p.ExitCode != 0)
                throw new InvalidOperationException($"{Path.GetFileName(tool)} failed: {(await stderr).Trim()} {(await stdout).Trim()}".Trim());
        }
    }
}
