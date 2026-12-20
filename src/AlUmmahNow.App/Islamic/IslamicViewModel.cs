using System;
using System.Collections.Generic;
using System.Linq;
using AlUmmahNow.App.I18n;

namespace AlUmmahNow.App.Islamic
{
    /// <summary>One row of the prayer card.</summary>
    public sealed class PrayerRow
    {
        public PrayerRow(Prayer prayer, string name, string time, bool isNext)
        {
            Prayer = prayer;
            Name = name;
            Time = time;
            IsNext = isNext;
        }

        public Prayer Prayer { get; }
        public string Name { get; }
        public string Time { get; }
        public bool IsNext { get; }
        public bool IsSunrise => Prayer == Prayer.Sunrise;
    }

    /// <summary>
    /// What every Islamic surface shows (E21 21.1 and 21.2): the Home strip, the prayer card, the Time for salah card, the
    /// Hijri secondary date and the Ramadan rail's markers. Each surface asks its own <c>Show…</c>, which follows the
    /// viewer's master switch and the admin's feature switches. Digits and separators come from the shared
    /// <see cref="Localizer"/>: ٠–٩ in Arabic, «، » between parts, never grouped.
    /// </summary>
    public sealed class IslamicViewModel
    {
        private readonly Localizer _localizer;

        /// <param name="nowMinute">The device's local time, in minutes after midnight.</param>
        /// <param name="seasonOn">Whether the Ramadan season is on (provider Hijri month 9 or an admin override).</param>
        public IslamicViewModel(Localizer localizer, IslamicPreferences preferences, IslamicFeatures features, PrayerCity? city, PrayerDay? day, int nowMinute, bool seasonOn)
        {
            _localizer = localizer;
            Preferences = preferences;
            Features = features;
            City = city;
            Day = day;
            NowMinute = nowMinute;
            SeasonOn = seasonOn;
        }

        public IslamicPreferences Preferences { get; }
        public IslamicFeatures Features { get; }
        public PrayerCity? City { get; }
        public PrayerDay? Day { get; }
        public int NowMinute { get; }
        public bool SeasonOn { get; }

        private bool HasTimes => Preferences.Enabled && Features.PrayerTimes && City != null && Day != null;

        /// <summary>The Settings section: there while any Islamic feature is on for the app.</summary>
        public bool ShowSettings => Features.Any;

        /// <summary>The sub-rows of Settings: only with the master switch on, each only while its own feature is on.</summary>
        public bool ShowPrayerRows => Preferences.Enabled && Features.PrayerTimes;
        public bool ShowQiblaRow => Preferences.Enabled && Features.Qibla;
        public bool ShowHijriRow => Preferences.Enabled && Features.HijriCalendar;
        public bool ShowRamadanRow => Preferences.Enabled && Features.RamadanMode && Features.PrayerTimes && Features.HijriCalendar;

        /// <summary>Home's strip: master on and a city chosen.</summary>
        public bool ShowStrip => HasTimes;

        public bool ShowQibla => Preferences.Enabled && Features.Qibla && Preferences.Qibla && City != null;

        public bool ShowHijri => Preferences.Enabled && Features.HijriCalendar && Preferences.HijriDate && Day != null;

        public bool ShowRamadan => HasTimes && ShowRamadanRow && Preferences.RamadanMode && SeasonOn;

        public string PrayerName(Prayer prayer) => _localizer["islamic.prayer." + prayer.ToString().ToLowerInvariant()];

        /// <summary>A time of the day: "2:47 PM" / «٢:٤٧ م», isolated.</summary>
        public string TimeOf(Prayer prayer) => Day == null ? "" : _localizer.MinuteOfDay(Day.Minutes[prayer]);

        /// <summary>The next of the five prayers after now (sunrise is no prayer); Fajr after Isha.</summary>
        public Prayer Next
        {
            get
            {
                if (Day == null) return Prayer.Fajr;
                foreach (var p in IslamicPreferences.FivePrayers)
                    if (Day.Minutes[p] > NowMinute) return p;
                return Prayer.Fajr;
            }
        }

        public int MinutesToNext
        {
            get
            {
                if (Day == null) return 0;
                var at = Day.Minutes[Next];
                return at > NowMinute ? at - NowMinute : at + 1440 - NowMinute;
            }
        }

        /// <summary>"in 47 min" / «بعد ٤٧ دقيقة»; "in 1 h 12 min" / «بعد ١ س ١٢ د».</summary>
        public string Countdown
        {
            get
            {
                var minutes = MinutesToNext;
                return minutes < 60
                    ? _localizer.Format("islamic.countdown.minutes", _localizer.Plain(minutes))
                    : _localizer.Format("islamic.countdown.hours", _localizer.Plain(minutes / 60), _localizer.Plain(minutes % 60));
            }
        }

        /// <summary>The strip's line: "Asr 2:47 PM", "in 47 min" joined by Localizer.Join / «العصر ٢:٤٧ م، بعد ٤٧ دقيقة».</summary>
        public string StripText => _localizer.Join(PrayerName(Next) + " " + TimeOf(Next), Countdown);

        public string CityName => City == null ? "" : City.Name(_localizer.Language);

        public IReadOnlyList<PrayerRow> Rows => Day == null
            ? Array.Empty<PrayerRow>()
            : Enum.GetValues(typeof(Prayer)).Cast<Prayer>().Select(p => new PrayerRow(p, PrayerName(p), TimeOf(p), p == Next)).ToList();

        /// <summary>"22 Jumada II 1448 AH" / «٢٢ جمادى الآخرة ١٤٤٨ هـ», after the viewer's shift.</summary>
        public string Hijri
        {
            get
            {
                if (Day == null) return "";
                var h = Day.Hijri;
                // The design shows the provider's day with the shift added; the real view takes the shifted day from the
                // month the proxy returned (and its neighbour), never by arithmetic across a month's end.
                var day = Math.Max(1, Math.Min(30, h.Day + Preferences.HijriShiftDays));
                return _localizer.Format("islamic.hijri.date", _localizer.Plain(day),
                    _localizer[MonthKeys[Math.Max(1, Math.Min(12, h.Month)) - 1]], _localizer.Plain(h.Year));
            }
        }

        private static readonly string[] MonthKeys = Enumerable.Range(1, 12).Select(m => "islamic.hijri.month." + m).ToArray();

        /// <summary>A full date with the Hijri date after it when the viewer shows it: "12 December 2026" and "22 Jumada II 1448 AH" joined by Localizer.Join.</summary>
        public string FullDate(DateTime gregorian) =>
            ShowHijri ? _localizer.Join(_localizer.FullDate(gregorian), Hijri) : _localizer.FullDate(gregorian);

        /// <summary>"136° from true north" / «١٣٦° من الشمال الحقيقي».</summary>
        public string QiblaBearing => City == null ? "" :
            _localizer.Format("islamic.qibla.bearing", _localizer.Plain((long)Math.Round(City.QiblaDegrees)));

        /// <summary>The method's name: the city's default when the choice is Automatic.</summary>
        public string MethodName => _localizer["islamic.method." + ResolvedMethod];

        public string ResolvedMethod => Preferences.CalculationMethod == "auto" ? City?.DefaultMethod ?? "mwl" : Preferences.CalculationMethod;

        /// <summary>The method choices: "Automatic — Egyptian General Authority of Survey" first.</summary>
        public IReadOnlyList<(string Id, string Label)> MethodChoices =>
            new[] { ("auto", _localizer.Format("islamic.method.automatic", _localizer["islamic.method." + (City?.DefaultMethod ?? "mwl")])) }
                .Concat(Methods.Select(m => (m, _localizer["islamic.method." + m]))).ToList();

        public static readonly string[] Methods = { "egypt", "mwl", "isna", "umm_al_qura", "karachi", "dubai", "qatar", "kuwait", "turkey", "singapore" };

        /// <summary>The method line of the card: the method and "Asr: Standard" joined by Localizer.Join.</summary>
        public string MethodLine => _localizer.Join(MethodName, _localizer.Format("islamic.asr.line", _localizer["islamic.asr." + Preferences.AsrMethod]));

        /// <summary>A shift choice: "−1 day", "No shift", "+2 days" / «−١ يوم»، «بلا تعديل».</summary>
        public string ShiftLabel(int shift) => shift == 0
            ? _localizer["islamic.hijri.shift.none"]
            : _localizer.Format(Math.Abs(shift) == 1 ? "islamic.hijri.shift.one" : "islamic.hijri.shift.many",
                (shift > 0 ? "+" : "−") + _localizer.Plain(Math.Abs(shift)));

        /// <summary>The Ramadan rail's markers: suhoor ends at Fajr, ifṭar at Maghrib.</summary>
        public string SuhoorLine => _localizer.Format("islamic.ramadan.suhoor", TimeOf(Prayer.Fajr));
        public string IftarLine => _localizer.Format("islamic.ramadan.iftar", TimeOf(Prayer.Maghrib));

        /// <summary>The Time for salah card's title: "Time for Maghrib" / «حان وقت المغرب».</summary>
        public string SalahTitle(Prayer prayer) => _localizer.Format("islamic.salah.title", PrayerName(prayer));

        public string SalahDetail(Prayer prayer) => _localizer.Join(TimeOf(prayer), CityName);
    }
}
