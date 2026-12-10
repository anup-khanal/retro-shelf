using EverLoader.Models;
using Newtonsoft.Json;
using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace EverLoader.Services
{
    public class UpdateCheckResult
    {
        public bool Found { get; set; }
        public bool IsNewer { get; set; }
        public string LatestVersion { get; set; }
        public string ReleaseNotes { get; set; }
        public string ReleaseUrl { get; set; }
    }

    /// <summary>
    /// macOS: the Windows self-updater (cmd.exe copy + restart) can't work here,
    /// so we only check GitHub and let the user open the release page.
    /// </summary>
    public class AppUpdateManager
    {
        private readonly AppSettings _appSettings;

        public AppUpdateManager(AppSettings appSettings)
        {
            _appSettings = appSettings;
        }

        public async Task<UpdateCheckResult> CheckForUpdate()
        {
            GitHubRelease[] releases = null;
            try
            {
                using var client = new HttpClient();
                client.DefaultRequestHeaders.UserAgent.ParseAdd("EverLoader");
                var respString = await client.GetStringAsync(_appSettings.ReleasesEndpoint);
                releases = JsonConvert.DeserializeObject<GitHubRelease[]>(respString);
            }
            catch { /* either call to github or deserializing response failed */ }

            var latestRelease = releases?.FirstOrDefault(p => !p.draft && !p.prerelease);
            if (latestRelease == null) return new UpdateCheckResult { Found = false };

            var currentVersion = Version.Parse(Constants.AppVersion);
            var isNewer = Version.TryParse(latestRelease.tag_name?.TrimStart('v'), out Version latestVersion) && latestVersion > currentVersion;
            return new UpdateCheckResult
            {
                Found = true,
                IsNewer = isNewer,
                LatestVersion = latestRelease.tag_name,
                ReleaseNotes = latestRelease.body,
                ReleaseUrl = $"https://github.com/EverSD-Cart/EverLoader/releases/tag/{latestRelease.tag_name}"
            };
        }
    }
}
