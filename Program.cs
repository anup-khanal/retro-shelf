using Avalonia;
using EverLoader.Models;
using EverLoader.Services;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using TheGamesDBApiWrapper.Domain;
using TheGamesDBApiWrapper.Models.Config;

namespace EverLoader
{
    public static class Program
    {
        public static IServiceProvider ServiceProvider { get; set; }
        public static AppSettings AppSettings { get; private set; }

        [STAThread]
        public static void Main(string[] args)
        {
            Init();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        public static void Init()
        {
            Directory.CreateDirectory(Constants.APP_ROOT_FOLDER);
            AppSettings = ReadAppsettings();
            ConfigureServices(AppSettings);
        }

        public static AppBuilder BuildAvaloniaApp()
            => AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .WithInterFont()
                .With(new MacOSPlatformOptions { DisableDefaultApplicationMenuItems = false })
                .LogToTrace();

        public static string SecretsPath => $"{Constants.APP_ROOT_FOLDER}secrets.json";

        private static void ConfigureServices(AppSettings appSettings)
        {
            var services = new ServiceCollection();

            services.AddSingleton(appSettings);
            services.AddSingleton<ScrapeManager>();
            services.AddSingleton<ScreenScraperClient>();
            services.AddSingleton<GamesManager>();
            services.AddSingleton<RomManager>();
            services.AddSingleton<ImageManager>();
            services.AddSingleton<AppUpdateManager>();
            services.AddSingleton<DownloadManager>();
            services.AddSingleton<UserSettingsManager>();

            services.AddTheGamesDBApiWrapper(new TheGamesDBApiConfigModel()
            {
                BaseUrl = "https://api.thegamesdb.net/",
                Version = 1,
                ApiKey = appSettings.Secrets?.TheGamesDBApi_ApiKey,
                ForceVersion = false
            });

            ServiceProvider = services.BuildServiceProvider();
        }

        private static AppSettings ReadAppsettings()
        {
            AppSettings appSettings = null;

            // a copy of appsettings.json in the data folder overrides the embedded one
            var localSettings = $"{Constants.APP_ROOT_FOLDER}appsettings.json";
            if (File.Exists(localSettings))
            {
                try { appSettings = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(localSettings)); }
                catch { /* ignore, because we will read embedded appsettings.json */ }
            }
            if (appSettings == null)
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("EverLoader.appsettings.json");
                using var reader = new StreamReader(stream);
                appSettings = JsonConvert.DeserializeObject<AppSettings>(reader.ReadToEnd());
            }

            // secrets.json (TheGamesDB API key): data folder first, then embedded (if it was present at build time)
            if (File.Exists(SecretsPath))
            {
                try { JsonConvert.PopulateObject(File.ReadAllText(SecretsPath), appSettings); }
                catch { }
            }
            if (string.IsNullOrWhiteSpace(appSettings.Secrets?.TheGamesDBApi_ApiKey))
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("EverLoader.secrets.json");
                if (stream != null)
                {
                    using var reader = new StreamReader(stream);
                    JsonConvert.PopulateObject(reader.ReadToEnd(), appSettings);
                }
            }

            // if a Core doesn't have SupportedExtensions specified, copy them from platform
            foreach (var platform in appSettings.Platforms)
            {
                foreach (var core in platform.RetroArchCores.Append(platform.InternalEmulator).Where(_ => _ != null))
                {
                    if (core.SupportedExtensions.Length == 0)
                    {
                        core.SupportedExtensions = platform.SupportedExtensions;
                    }
                }
            }

            return appSettings;
        }

        public static void SaveApiKey(string apiKey)
        {
            var json = JsonConvert.SerializeObject(new { Secrets = new { TheGamesDBApi_ApiKey = apiKey?.Trim() } }, Formatting.Indented);
            File.WriteAllText(SecretsPath, json);
        }
    }
}
