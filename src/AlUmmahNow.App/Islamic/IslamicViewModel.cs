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
        private readonly Func<DateTime, HijriDate?> _hijri;

        /// <param name="nowMinute">The device's local time, in minutes after midnight.</param>
        /// <param name="hijri">The provider's Hijri date of a Gregorian day, or null where its month is not there.</param>
        /// <param name="seasonOn">Whether the Ramadan season is on (provider Hijri month 9 or an admin override).</param>
        public IslamicViewModel(Localizer localizer, IslamicPreferences preferences, IslamicFeatures features, PrayerCity? city, PrayerDay? day, Func<DateTime, HijriDate?> hijri, int nowMinute, bool seasonOn)
        {
            _localizer = localizer;
            Preferences = preferences;
            Features = features;
            City = city;
            Day = day;
            _hijri = hijri;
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

        /// <summary>The strip's line: the next prayer and its time, the countdown, and the city, joined by Localizer.Join.</summary>
        public string StripText => _localizer.Join(PrayerName(Next) + " " + TimeOf(Next), Countdown, CityName);

        public string CityName => City == null ? "" : City.Name(_localizer.Language);

        public IReadOnlyList<PrayerRow> Rows => Day == null
            ? Array.Empty<PrayerRow>()
            : Enum.GetValues(typeof(Prayer)).Cast<Prayer>().Select(p => new PrayerRow(p, PrayerName(p), TimeOf(p), p == Next)).ToList();

        /// <summary>Today's Hijri date, "3 Rajab 1448 AH" / «٣ رجب ١٤٤٨ هـ», after the viewer's shift.</summary>
        public string Hijri => Day == null ? "" : HijriOn(Day.Date) ?? "";

        /// <summary>
        /// The Hijri date of any day: the provider's parts for that day, or for the day the viewer's shift moves it to;
        /// null where no month with that day is there. Never computed on the device (E21-D2).
        /// </summary>
        public string? HijriOn(DateTime day) =>
            _hijri(day.Date.AddDays(Preferences.HijriShiftDays)) is { } h
                ? _localizer.Format("islamic.hijri.date", _localizer.Plain(h.Day), _localizer[MonthKeys[h.Month - 1]], _localizer.Plain(h.Year))
                : null;

        private static readonly string[] MonthKeys = Enumerable.Range(1, 12).Select(m => "islamic.hijri.month." + m).ToArray();

        /// <summary>A full date, and its own Hijri date after it while the viewer shows Hijri dates (Localizer.Join).</summary>
        public string FullDate(DateTime day) => _localizer.Join(_localizer.FullDate(day), ShowHijri ? HijriOn(day) : null);

        /// <summary>A video's date line: the day it was published, in local time, never today's Hijri date.</summary>
        public string? VideoDate(DateTimeOffset? published) => published is { } at ? FullDate(_localizer.LocalDay(at)) : null;

        /// <summary>"136° from true north" / «١٣٦ درجة من الشمال الحقيقي».</summary>
        public string QiblaBearing => City == null ? "" :
            _localizer.Format("islamic.qibla.bearing", _localizer.Plain((long)Math.Round(City.QiblaDegrees)));

        /// <summary>The method's name: the city's default when the choice is Automatic.</summary>
        public string MethodName => _localizer["islamic.method." + ResolvedMethod];

        public string ResolvedMethod => Preferences.CalculationMethod == "auto" ? City?.DefaultMethod ?? "mwl" : Preferences.CalculationMethod;

        /// <summary>The method choices: "Automatic — Egyptian General Authority" first.</summary>
        public IReadOnlyList<(string Id, string Label)> MethodChoices =>
            new[] { ("auto", _localizer.Format("islamic.method.automatic", _localizer["islamic.method." + (City?.DefaultMethod ?? "mwl")])) }
                .Concat(Methods.Select(m => (m, _localizer["islamic.method." + m]))).ToList();

        public static readonly string[] Methods = { "egypt", "mwl", "isna", "umm_al_qura", "karachi", "dubai", "qatar", "kuwait", "turkey", "singapore" };

        /// <summary>A shift choice: "−1 day", "No shift", "+2 days" / «−١ يوم»، «بلا تعديل».</summary>
        public string ShiftLabel(int shift) => shift == 0
            ? _localizer["islamic.hijri.shift.none"]
            : _localizer.Format(Math.Abs(shift) == 1 ? "islamic.hijri.shift.one" : "islamic.hijri.shift.many",
                (shift > 0 ? "+" : "−") + _localizer.Plain(Math.Abs(shift)));

        /// <summary>The Ramadan rail's markers: suhoor ends at Fajr, ifṭar at Maghrib.</summary>
        private string SuhoorLine => _localizer.Format("islamic.ramadan.suhoor", TimeOf(Prayer.Fajr));
        private string IftarLine => _localizer.Format("islamic.ramadan.iftar", TimeOf(Prayer.Maghrib));
        public string RamadanLine => _localizer.Join(IftarLine, SuhoorLine);

        /// <summary>The Time for salah card's title: "Time for Maghrib" / «حان وقت المغرب».</summary>
        public string SalahTitle(Prayer prayer) => _localizer.Format("islamic.salah.title", PrayerName(prayer));

        public string SalahDetail(Prayer prayer) => _localizer.Join(TimeOf(prayer), CityName);
    }
}
