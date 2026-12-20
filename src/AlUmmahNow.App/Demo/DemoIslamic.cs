using System;
using System.Collections.Generic;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Islamic;
using AlUmmahNow.App.ViewModels;

namespace AlUmmahNow.App.Demo
{
    /// <summary>
    /// The Islamic features design frames (AUN_AUTOMATION=islamic-…): Cairo, the Egyptian General Authority's times for
    /// one fixed day (12 December 2026, 3 Rajab 1448) and a fixed clock of 2:00 PM, so Asr is next in 47 minutes.
    /// No network: the real views read the city proxy (E21 §3).
    /// </summary>
    public static class DemoIslamic
    {
        public static readonly PrayerCity Cairo = new PrayerCity("eg-cairo", "Cairo", "القاهرة", 136.0, "egypt");

        public static readonly PrayerDay Day = new PrayerDay(new DateTime(2026, 12, 12),
            new Dictionary<Prayer, int>
            {
                [Prayer.Fajr] = 5 * 60 + 12,
                [Prayer.Sunrise] = 6 * 60 + 42,
                [Prayer.Dhuhr] = 11 * 60 + 58,
                [Prayer.Asr] = 14 * 60 + 47,
                [Prayer.Maghrib] = 17 * 60 + 1,
                [Prayer.Isha] = 18 * 60 + 25,
            });

        /// <summary>The provider's two months the frames need: Umm al-Qura's Jumada II 1448 (29 days from 11 November 2026), then Rajab.</summary>
        public static HijriDate? Hijri(DateTime day)
        {
            var index = (day.Date - new DateTime(2026, 11, 11)).Days;
            return index switch
            {
                >= 0 and < 29 => new HijriDate(index + 1, 6, 1448),
                >= 29 and < 59 => new HijriDate(index - 28, 7, 1448),
                _ => (HijriDate?)null,
            };
        }

        /// <summary>The demo clock: 2:00 PM.</summary>
        public const int NowMinute = 14 * 60;

        /// <summary>The design scene, from AUN_AUTOMATION ("islamic-home" → "home"), or "" when none.</summary>
        public static string Scene
        {
            get
            {
                var automation = DemoHooks.Demo ? DemoHooks.Automation : "";
                return automation.StartsWith("islamic-", StringComparison.Ordinal) ? automation.Substring(8) : "";
            }
        }

        /// <summary>The scene's preferences: everything chosen but in the "settings-off" scene, where the master switch is off.</summary>
        public static IslamicPreferences Preferences(string scene)
        {
            var on = scene.Length > 0 && scene != "settings-off";
            var preferences = new IslamicPreferences
            {
                Enabled = on,
                CityId = on ? Cairo.Id : null,
                PauseAtPrayer = on,
                RamadanMode = on,
            };
            if (on)
            {
                preferences.Reminders.Add(Prayer.Fajr);
                preferences.Reminders.Add(Prayer.Maghrib);
            }

            return preferences;
        }

        /// <summary>The view model of a scene, or null when no Islamic scene runs (a normal launch shows nothing new).</summary>
        public static IslamicViewModel? ViewModel(Localizer localizer, IslamicPreferences preferences)
        {
            var scene = Scene;
            if (scene.Length == 0) return null;
            return new IslamicViewModel(localizer, preferences, new IslamicFeatures(), preferences.CityId == null ? null : Cairo, Day, Hijri, NowMinute,
                seasonOn: SeasonOn);
        }

        /// <summary>The Ramadan scene has the season on.</summary>
        public static bool SeasonOn => Scene == "ramadan";

        /// <summary>The salah scenes' prayer comes this many seconds into the video.</summary>
        public static double? SalahAfterSeconds => Scene.StartsWith("salah", StringComparison.Ordinal) ? 2.5 : (double?)null;

        /// <summary>The prayer of the salah scenes.</summary>
        public const Prayer SalahPrayer = Prayer.Maghrib;

        /// <summary>The card's answer a scene gives by itself: true for Resume later, false for Keep watching, null for none.</summary>
        public static bool? SalahAnswer => Scene switch { "salah-resume" => true, "salah-keep" => false, _ => (bool?)null };

        /// <summary>What is wrong with a player scene's end state, or "" (CI's gate).</summary>
        public static string Wrong(SalahPause pause, WatchViewModel? watch)
        {
            var isPlayer = Scene.StartsWith("salah", StringComparison.Ordinal) || Scene == "hijri";
            if (!isPlayer) return "";
            if (watch == null) return "no player";
            var (step, playing) = Scene switch
            {
                "salah" => (SalahStep.Card, false),
                "salah-resume" => (SalahStep.Resume, false),
                _ => (SalahStep.None, true),
            };
            if (pause.HasPaused != (Scene != "hijri")) return "paused=" + pause.HasPaused;
            if (pause.Step != step) return "step=" + pause.Step;
            if (watch.IsPlaying != playing) return "playing=" + watch.IsPlaying;
            return playing && watch.Position < 4 ? "playback did not go on" : "";
        }
    }
}
