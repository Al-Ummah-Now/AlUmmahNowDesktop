using System;
using System.Collections.Generic;

namespace AlUmmahNow.App.Islamic
{
    /// <summary>The five prayers and sunrise, in the order of the day.</summary>
    public enum Prayer { Fajr, Sunrise, Dhuhr, Asr, Maghrib, Isha }

    /// <summary>
    /// The viewer's own Islamic features switch and its choices (E21 §5.1 <c>profile.islamic</c>, plus the device-local
    /// reminder and pause choices). Everything is off until the viewer turns the master switch on.
    /// </summary>
    public sealed class IslamicPreferences
    {
        /// <summary>The master switch: off by default. Off hides the strip, the card, the salah card, Hijri dates and the season rail.</summary>
        public bool Enabled { get; set; }

        /// <summary>The chosen catalogue city, or null when none is chosen yet.</summary>
        public string? CityId { get; set; }

        /// <summary>"auto" (the city's country default) or a method id.</summary>
        public string CalculationMethod { get; set; } = "auto";

        /// <summary>"standard" or "hanafi".</summary>
        public string AsrMethod { get; set; } = "standard";

        /// <summary>Device-local: a reminder before each prayer that has one (sunrise has none).</summary>
        public HashSet<Prayer> Reminders { get; } = new HashSet<Prayer>();

        /// <summary>Device-local: pause a playing video once at each prayer time and show the Time for salah card.</summary>
        public bool PauseAtPrayer { get; set; }

        public bool Qibla { get; set; } = true;
        public bool HijriDate { get; set; } = true;

        /// <summary>The viewer's own Hijri shift, −2 to +2 days.</summary>
        public int HijriShiftDays { get; set; }

        /// <summary>Ramadan mode: opt-in, and seen only while the season is on.</summary>
        public bool RamadanMode { get; set; }

        public static readonly int[] HijriShifts = { -2, -1, 0, 1, 2 };

        public static readonly Prayer[] FivePrayers = { Prayer.Fajr, Prayer.Dhuhr, Prayer.Asr, Prayer.Maghrib, Prayer.Isha };
    }

    /// <summary>The admin kill switches of the feature registry's <c>islamic</c> group: a sub-row is hidden while its feature is off.</summary>
    public sealed class IslamicFeatures
    {
        public bool PrayerTimes { get; set; } = true;
        public bool Qibla { get; set; } = true;
        public bool HijriCalendar { get; set; } = true;
        public bool RamadanMode { get; set; } = true;

        /// <summary>Whether the Settings section is there at all: any of the four is on.</summary>
        public bool Any => PrayerTimes || Qibla || HijriCalendar || RamadanMode;
    }

    /// <summary>A Hijri date as numeric parts from the provider (E21-D2): never computed on the device.</summary>
    public readonly struct HijriDate
    {
        public HijriDate(int day, int month, int year)
        {
            Day = day;
            Month = month;
            Year = year;
        }

        public int Day { get; }
        public int Month { get; }
        public int Year { get; }
    }

    /// <summary>One day of the proxy's month for a city: minutes after local midnight for each time, and the provider's Hijri parts.</summary>
    public sealed class PrayerDay
    {
        public PrayerDay(DateTime date, IReadOnlyDictionary<Prayer, int> minutes, HijriDate hijri)
        {
            Date = date;
            Minutes = minutes;
            Hijri = hijri;
        }

        public DateTime Date { get; }
        public IReadOnlyDictionary<Prayer, int> Minutes { get; }
        public HijriDate Hijri { get; }
    }

    /// <summary>A catalogue city: its public names and its Qibla bearing (computed on the device from the catalogue's coordinates).</summary>
    public sealed class PrayerCity
    {
        public PrayerCity(string id, string nameEn, string nameAr, double qiblaDegrees, string defaultMethod)
        {
            Id = id;
            NameEn = nameEn;
            NameAr = nameAr;
            QiblaDegrees = qiblaDegrees;
            DefaultMethod = defaultMethod;
        }

        public string Id { get; }
        public string NameEn { get; }
        public string NameAr { get; }
        public double QiblaDegrees { get; }

        /// <summary>The method "auto" resolves to for this city's country.</summary>
        public string DefaultMethod { get; }

        public string Name(string language) => language == "ar" ? NameAr : NameEn;
    }
}
