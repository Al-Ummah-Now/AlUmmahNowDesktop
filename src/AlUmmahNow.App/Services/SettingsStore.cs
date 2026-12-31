using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace AlUmmahNow.App.Services
{
    /// <summary>
    /// Light or Dark (owner rule: no "System" choice). <see cref="System"/> only remains so settings saved
    /// by older versions still load; every app reads it as Dark.
    /// </summary>
    public enum ThemePreference { System, Dark, Light }

    public sealed class AppSettings
    {
        public bool SendCrashReports { get; set; } = true;

        public string Language { get; set; } = I18n.AppLanguage.Device;
        public ThemePreference Theme { get; set; } = ThemePreference.Dark;
        public string? WatchFolder { get; set; }

        /// <summary>Viewer: Arabic subtitles in the font that adds vowel marks. Off until the person chooses it.</summary>
        public bool CaptionVowelMarks { get; set; }

        /// <summary>Viewer: All subscriptions as a list instead of a grid.</summary>
        public bool SubscriptionsAsList { get; set; }

        /// <summary>The camera and microphone the person last chose for going live (Studio).</summary>
        public string? LiveCamera { get; set; }
        public string? LiveMicrophone { get; set; }

        /// <summary>Studio: the folder last searched for files to upload again ("Find file", "Scan folder").</summary>
        public string? ReuploadFolder { get; set; }

        public List<string>? ViewerRecentSearches { get; set; }

        /// <summary>TV: the server's last word on whether the video categories are hidden; null when it never answered.</summary>
        public bool? CategoriesHidden { get; set; }

        /// <summary>Studio search history, newest first (local only).</summary>
        public List<string>? RecentSearches { get; set; }

        /// <summary>Studio: each signed-in account's resolved name (user id → name), so the account menu shows names, not emails.</summary>
        public Dictionary<string, string>? AccountNames { get; set; }

        /// <summary>Viewer Act as: the channel each account acts as (user id → channel id). Absent means the person.</summary>
        public Dictionary<string, string>? ActingChannels { get; set; }

        /// <summary>Viewer: the channels and people each account blocked, newest first (user id, or empty for nobody signed in → <c>c</c> or <c>u</c> and an id).</summary>
        public Dictionary<string, List<string>>? ViewerBlocks { get; set; }

        /// <summary>The same person under another id: their acting channel and their blocks go with them.</summary>
        public bool RenameAccount(string oldId, string newId) =>
            oldId != newId && (Rename(ActingChannels, oldId, newId) | Rename(ViewerBlocks, oldId, newId));

        private static bool Rename<T>(Dictionary<string, T>? of, string oldId, string newId)
        {
            if (of == null || !of.TryGetValue(oldId, out var value)) return false;
            of.Remove(oldId);
            of[newId] = value;
            return true;
        }

        /// <summary>Send usage diagnostics. Off until the person turns it on.</summary>
        public bool TelemetryEnabled { get; set; }

        /// <summary>Studio: first-run invite welcome banner dismissed on this device.</summary>
        public bool InviteWelcomeDismissed { get; set; }

        /// <summary>Studio: how many upload jobs run at once (Settings → Upload speed); null keeps the defaults.</summary>
        public UploadSpeedSettings? UploadSpeeds { get; set; }

        /// <summary>Windows Studio: how often the desktop widgets update (Studio's WidgetPace); null is the default.</summary>
        public string? WidgetPace { get; set; }
    }

    /// <summary>Studio's upload speed as saved: a value left null is the default (Studio's UploadSpeeds).</summary>
    public sealed class UploadSpeedSettings
    {
        public int? Hash { get; set; }
        public int? Encode { get; set; }
        public int? Upload { get; set; }
    }

    /// <summary>Stores settings as JSON. A corrupt or missing file yields defaults.</summary>
    public sealed class SettingsStore
    {
        private readonly string _path;

        public SettingsStore(string path) => _path = path;

        public AppSettings Load()
        {
            try
            {
                return File.Exists(_path)
                    ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path)) ?? new AppSettings()
                    : new AppSettings();
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return new AppSettings();
            }
        }

        public void Save(AppSettings settings)
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = _path + "." + System.Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(settings));
#if NETSTANDARD2_0
                if (File.Exists(_path)) File.Replace(temp, _path, null);
                else File.Move(temp, _path);
#else
                File.Move(temp, _path, overwrite: true);
#endif
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
