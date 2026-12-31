using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AlUmmahNow.CoreBridge;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.App.I18n
{
    /// <summary>
    /// Holds the active language and is the one display formatter of the apps: every number, count, date,
    /// time, duration, percentage, file size and amount of money shown to people goes through it.
    /// Arabic always shows Eastern Arabic (Hindi) numerals ٠–٩ with «٫» and «٪» and no grouping, whatever
    /// the operating system's region or digit settings (owner decisions 2026-11-15 and 2026-11-21). Text is formatted with
    /// the invariant culture and the digits are then mapped, so the output is the same on every machine.
    /// English keeps Arabic numerals 0–9. Ids, URLs, version numbers, CSV/ISO wire values and text that
    /// people type stay as typed; <see cref="NormalizeDigits"/> turns typed ٠–٩ back into 0–9.
    /// </summary>
    public sealed class Localizer : ObservableObject
    {
        public static readonly IReadOnlyList<string> SupportedLanguages = new[] { "ar", "en" };

        private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _bundles = new();
        private readonly TimeZoneInfo? _zone;
        private string _language;

        /// <param name="zone">The time zone of days and times; the device's when null.</param>
        /// <param name="brand">Whose name the texts have: the app's own when null. Admin gives the open brand.</param>
        public Localizer(string language = "ar", TimeZoneInfo? zone = null, BrandInfo? brand = null)
        {
            _zone = zone;
            foreach (var code in SupportedLanguages) _bundles[code] = Load(code, brand ?? AppBrand.Current);
            _language = Normalize(language);
        }

        public static string SystemLanguage() => CultureInfo.CurrentUICulture.Name;
        public Func<string?> PrimaryLanguage { get; set; } = SystemLanguage;
        public string ResolveLanguage(string choice) => AppLanguage.Resolve(choice, PrimaryLanguage());
        public string[] LanguageLabels() => new[]
        {
            Format("settings.language.device", this["viewer.explore.language." + ResolveLanguage(AppLanguage.Device)]),
            this["settings.language.en"], this["settings.language.ar"]
        };

        /// <summary>The other of the two languages, and its own name for it ("العربية" in English, "English" in Arabic).</summary>
        public string OtherLanguage => IsRtl ? "en" : "ar";
        public string OtherLanguageName => this["settings.language." + OtherLanguage];

        public event EventHandler? LanguageChanged;

        public string Language
        {
            get => _language;
            set
            {
                if (SetProperty(ref _language, Normalize(value)))
                {
                    OnPropertyChanged(nameof(IsRtl));
                    LanguageChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public bool IsRtl => _language == "ar";

        public IReadOnlyDictionary<string, string> Bundle(string language) => _bundles[language];

        public string this[string key] =>
            _bundles[_language].TryGetValue(key, out var value) ? value
            : _bundles["en"].TryGetValue(key, out var fallback) ? fallback
            : key;

        /// <summary>The words of a key in every language, for a text that is kept and drawn again after a change of language.</summary>
        public LocalizedText Text(string key) => new(this[key], SupportedLanguages
            .Where(language => _bundles[language].ContainsKey(key)).ToDictionary(language => language, language => _bundles[language][key]));

        /// <summary>
        /// The message for <paramref name="key"/> with its {0}… placeholders filled. Number arguments are
        /// formatted with <see cref="Number(long)"/> or <see cref="Decimal"/>; text arguments are used as given.
        /// </summary>
        public string Format(string key, params object[] args)
        {
            var shown = new object[args.Length];
            for (var i = 0; i < args.Length; i++) shown[i] = Shown(args[i]);
            var template = this[key];
            var text = string.Format(CultureInfo.InvariantCulture, template, shown);
            // A template of one word is a value ("+{0}", "{0}/{1}"), not a line
            return template.IndexOf(' ') < 0 ? text : InLineOrder(text);
        }

        private object Shown(object arg) => arg switch
        {
            int v => Number(v),
            long v => Number(v),
            short v => Number(v),
            uint v => Number(v),
            double v => Decimal(v),
            float v => Decimal(v),
            decimal v => Decimal((double)v),
            _ => arg,
        };

        /// <summary>A whole number: grouped in English ("1,234"), never grouped in Arabic ("١٢٣٤").</summary>
        public string Number(long value) => Figure(value.ToString("N0", CultureInfo.InvariantCulture));

        /// <summary>A number with at most one decimal ("1.5", "١٫٥" in Arabic).</summary>
        public string Decimal(double value) => Figure(value.ToString("#,0.#", CultureInfo.InvariantCulture));

        /// <summary>A number with exactly one decimal, ungrouped ("4.0", «٤٫٠» in Arabic): contrast ratios.</summary>
        public string Decimal1(double value) => Figure(value.ToString("0.0", CultureInfo.InvariantCulture));

        /// <summary>
        /// A headline total for a stat tile. Zero is a word in Arabic («لا يوجد»): the Eastern Arabic zero «٠»
        /// is a single dot, which on its own in a tile reads as an empty value. A count of 1,000 or more is compact,
        /// like every large count ("4.8K", «٤٫٨ ألف»; owner 2026-11-21); a measure with decimals (watch hours) stays exact.
        /// </summary>
        public string Stat(double value, bool decimals = false) =>
            value == 0 ? this["stat.zero"]
            : decimals ? Decimal(value)
            : Math.Abs(value) >= 1_000 ? Compact(Math.Round(value))
            : Number((long)Math.Round(value));

        /// <summary>A share of 1 as a percentage: 0.25 → "25%" / "٢٥٪".</summary>
        public string Percent(double fraction, int decimals = 0)
        {
            var format = decimals <= 0 ? "#,0" : "#,0." + new string('#', decimals);
            return Figure((fraction * 100).ToString(format, CultureInfo.InvariantCulture) + "%");
        }

        /// <summary>A signed percentage change with <c>signDisplay: exceptZero</c>: 0.12 → "+12%" / "+١٢٪", -0.05 → "-5%" / "-٥٪", 0 → "0%" / "٠٪".</summary>
        public string SignedPercent(double fraction)
        {
            var rounded = (long)Math.Round(fraction * 100);
            var sign = rounded > 0 ? "+" : rounded < 0 ? "-" : "";
            return Isolate(sign + Figure(Math.Abs(rounded).ToString("#,0", CultureInfo.InvariantCulture) + "%"));
        }

        /// <summary>Hours once the largest value reaches two hours (7200 s), minutes below that (web <c>watchTimeUnit</c>).</summary>
        public static bool WatchTimeUsesHours(double largestSeconds) => largestSeconds >= 2 * 3600;

        /// <summary>Watch time formatted in minutes or hours with a non-breaking space between number and unit.</summary>
        public string WatchTime(double seconds, bool? useHours = null)
        {
            var hours = useHours ?? WatchTimeUsesHours(seconds);
            var value = Math.Max(0, seconds) / (hours ? 3600.0 : 60.0);
            return WatchTimeInUnit(value, hours);
        }

        /// <summary>A value already converted to minutes or hours, with its short localized unit.</summary>
        public string WatchTimeInUnit(double value, bool hours) =>
            Format(hours ? "unit.hr" : "unit.min", Decimal(Math.Max(0, value))).Replace(" ", "\u00A0");

        /// <summary>
        /// A count with its noun ("views", "likes", "comments"), matching web <c>formatCountNoun</c>:
        /// compact from 1,000 when <paramref name="compact"/> is true, with CLDR Arabic plural agreement.
        /// </summary>
        public string CountNoun(long count, string noun, bool compact = true, bool zeroAsNumber = false)
        {
            if (count < 0) count = 0;
            if (count == 0 && zeroAsNumber) return Format(noun + ".other", Number(0)).Replace(" ", "\u00A0");
            if (count < 1_000 || !compact) return Format(noun + "." + PluralCategory(count), Number(count)).Replace(" ", "\u00A0");
            var (key, number) = Scaled(count);
            if (key.EndsWith("_one", StringComparison.Ordinal) || key.EndsWith("_two", StringComparison.Ordinal))
                return Format(noun + "." + key, number).Replace(" ", "\u00A0");
            return Format(noun + ".compact", Format("num." + key.Replace("_tamyiz", ""), number)).Replace(" ", "\u00A0");
        }

        /// <summary>Short relative timestamp for comments: "Just now", "5m ago", "2h ago", "3d ago", or short date.</summary>
        public string RelativeTime(DateTimeOffset at, DateTimeOffset now)
        {
            var diff = now - at;
            if (diff.TotalSeconds < 60) return this["time.justNow"];
            // The website's rule (formatTimeAgo): the largest whole unit, «قبل ٣ أيام», "2 weeks ago", "1 year ago".
            if (diff.TotalMinutes < 60) return Plural("time.minutesAgo", (long)diff.TotalMinutes);
            if (diff.TotalHours < 24) return Plural("time.hoursAgo", (long)diff.TotalHours);
            if (diff.TotalDays < 7) return Plural("time.daysAgo", (long)diff.TotalDays);
            if (diff.TotalDays < 30) return Plural("time.weeksAgo", (long)(diff.TotalDays / 7));
            if (diff.TotalDays < 365) return Plural("time.monthsAgo", (long)(diff.TotalDays / 30));
            return Plural("time.yearsAgo", (long)(diff.TotalDays / 365));
        }

        /// <summary>A country code in the UI language ("EG" → "Egypt" / «مصر»); unknown codes as given.</summary>
        public string CountryName(string code)
        {
            if (string.IsNullOrEmpty(code) || code.Length != 2) return code ?? "";
            var upper = code.ToUpperInvariant();
            var key = "country." + upper;
            var name = this[key];
            return name == key ? upper : name;
        }

        /// <summary>
        /// Axis labels and other compact numbers without a noun: 950, 1.5K, 3M. Truncated to one decimal, never
        /// rounded up, so 1,999 is "1.9K" and never "2K". Arabic thousands and billions: exactly 1 is the bare scale
        /// word («ألف», «مليار»), exactly 2 the dual with no digit («ألفان», «ملياران»), a whole 3–10 the plural
        /// («٣ آلاف»), a whole number ending in 11–99 the accusative («١٢ ألفًا», «١٢٠ ألفًا»), and anything else
        /// (100, any decimal) the singular («١٠٠ ألف», «١٫٥ ألف»). Millions are always «{n} م»
        /// («١ م», «١٫٢ م»; owner 2026-11-21).
        /// </summary>
        public string Compact(double value, bool spellOutMillion = false)
        {
            var abs = Math.Abs(value);
            if (abs < 1_000) return Decimal(value);
            var sign = value < 0 ? "-" : "";
            var (key, number) = Scaled((long)Math.Floor(abs));
            return sign + CompactScale(key, number, spellOutMillion);
        }

        /// <summary>
        /// A view count with its noun. Under 1,000 the noun takes the CLDR plural of the full count: «مشاهدة واحدة»,
        /// «مشاهدتان», «٣ مشاهدات», «١١ مشاهدة» / "1 view", "3 views". From 1,000 the count is compact and the noun
        /// is counted by the scale word, so it stays singular: exactly 1 «ألف مشاهدة», exactly 2 the construct form
        /// with no digit «ألفا مشاهدة», a whole 3–10 «٣ آلاف مشاهدة», anything else the singular before the noun
        /// («١٢ ألف مشاهدة», «١٫٣ ألف مشاهدة»); millions
        /// «١٫٢ م مشاهدة» / "1K views", "1.3K views", "1.2M views".
        /// </summary>
        public string Views(long count, bool spellOutMillion = false)
        {
            if (count < 0) count = 0;
            if (count < 1_000) return Format("views." + PluralCategory(count), Number(count));
            var (key, number) = Scaled(count);
            if (!(spellOutMillion && IsRtl && key.StartsWith("million", StringComparison.Ordinal))
                && (key.EndsWith("_one", StringComparison.Ordinal) || key.EndsWith("_two", StringComparison.Ordinal)))
                return Format("views." + key, number);
            // Before a noun a whole 11–99 is the singular («١٢ ألف مشاهدة»), not the standalone accusative.
            return Format("views.compact", CompactScale(key.Replace("_tamyiz", ""), number, spellOutMillion));
        }

        private string CompactScale(string key, string number, bool spellOutMillion) =>
            Format(spellOutMillion && IsRtl && key.StartsWith("million", StringComparison.Ordinal)
                ? "num.million.spelledOut" : "num." + key, number);

        /// <summary>
        /// A count of 1,000 or more truncated to one decimal: the scale key ("thousand", "million_one",
        /// "billion_two", "thousand_plural", "thousand_tamyiz") and the number shown.
        /// </summary>
        private (string Key, string Number) Scaled(long n)
        {
            string scale;
            long unit;
            if (n >= 1_000_000_000) { scale = "billion"; unit = 1_000_000_000; }
            else if (n >= 1_000_000) { scale = "million"; unit = 1_000_000; }
            else { scale = "thousand"; unit = 1_000; }
            var tenths = n / (unit / 10);
            var shown = tenths % 10 == 0 ? tenths / 10 : -1;
            var form = shown == 1 ? "_one"
                : shown == 2 ? "_two"
                : shown >= 3 && shown <= 10 ? "_plural"
                : shown > 0 && shown % 100 >= 11 && shown % 100 <= 99 && scale != "million" ? "_tamyiz"
                : "";
            return (scale + form, Decimal(tenths / 10.0));
        }

        /// <summary>The message for <paramref name="key"/> in the form the count takes (<c>.one</c>, <c>.few</c>, …).</summary>
        public string Plural(string key, long count) => Format(key + "." + PluralCategory(count), count);

        /// <summary>
        /// The message for <paramref name="key"/> in the form <paramref name="count"/> takes, filled with
        /// <paramref name="args"/> (for messages whose count is not the first placeholder, or that carry more values).
        /// </summary>
        public string PluralWith(string key, long count, params object[] args) => Format(key + "." + PluralCategory(count), args);

        /// <summary>
        /// A count that may have a decimal ("2.5 live hours", «٢٫٥ ساعة بث»): a whole number takes its CLDR form,
        /// a fraction the <c>.other</c> form, as on the web.
        /// </summary>
        public string PluralDecimal(string key, double count) =>
            Format(key + "." + (count == Math.Floor(count) ? PluralCategory((long)count) : "other"), Decimal(count));

        /// <summary>The CLDR plural category of a whole number in the active language.</summary>
        private string PluralCategory(long n)
        {
            if (_language != "ar") return n == 1 ? "one" : "other";
            if (n == 0) return "zero";
            if (n == 1) return "one";
            if (n == 2) return "two";
            var mod = n % 100;
            if (mod >= 3 && mod <= 10) return "few";
            if (mod >= 11 && mod <= 99) return "many";
            return "other";
        }

        /// <summary>A day for chart labels, as on the web: "Nov 11" / «١١ نوفمبر».</summary>
        public string ShortDate(DateTime date)
        {
            var day = Digits(date.Day.ToString(CultureInfo.InvariantCulture));
            return _language == "ar" ? day + " " + date.ToString("MMM", Arabic) : date.ToString("MMM", CultureInfo.InvariantCulture) + " " + day;
        }

        /// <summary>
        /// A calendar day in local time: "Nov 5, 2026" / «٠٥‏/١١‏/٢٠٢٦» (right-to-left marks before each slash). The web's and
        /// Android's medium date, written out here so it is the same on every machine.
        /// </summary>
        public string Date(DateTimeOffset value) => Isolate(Day(Local(value)));

        /// <summary>A day and time in local time: "Nov 5, 2026, 2:30 PM" / «٠٥‏/١١‏/٢٠٢٦، ٢:٣٠ م» (medium date, short time).</summary>
        public string DateTime(DateTimeOffset value)
        {
            var at = Local(value);
            return Isolate(Day(at) + (_language == "ar" ? "، " : ", ") + ShortTime(at.Hour, at.Minute));
        }

        /// <summary>Month, day and short time in local time: "Nov 5, 2:30 PM" / «٥ نوفمبر، ٢:٣٠ م» (web <c>TotalsUpdated</c>).</summary>
        public string ShortDateTime(DateTimeOffset value)
        {
            var at = Local(value);
            return Isolate(ShortDate(at.Date) + (_language == "ar" ? "، " : ", ") + ShortTime(at.Hour, at.Minute));
        }

        public string DateTimeWithZone(DateTimeOffset value)
        {
            var at = Local(value);
            var day = Digits(at.ToString("d MMM", IsRtl ? Arabic : CultureInfo.InvariantCulture));
            var date = Isolate(day + (IsRtl ? "، " : ", ") + ShortTime(at.Hour, at.Minute));
            var zone = _zone ?? TimeZoneInfo.Local;
            var id = zone.Id;
            var utc = id is "UTC" or "Etc/UTC" or "Etc/UCT" or "Etc/Universal" or "Etc/Zulu";
            var name = IsRtl ? "غرينتش" : utc ? "UTC" : ShortEnglishZone(id, zone.IsDaylightSavingTime(at));
            if (at.Offset == TimeSpan.Zero || (!IsRtl && name != "GMT"))
                return date + " " + name;

            var sign = at.Offset < TimeSpan.Zero ? "−" : "+";
            var offset = at.Offset.Duration().ToString(at.Offset.Minutes == 0 ? "%h" : @"h\:mm", CultureInfo.InvariantCulture);
            return date + " " + (IsRtl ? "غرينتش" + Isolate(Digits(offset) + sign) : "GMT" + sign + offset);
        }

        /// <summary>A plain timestamp for use when localized date formatting fails.</summary>
        internal static string InvariantTimestamp(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

        private static string ShortEnglishZone(string id, bool daylight) => id switch
        {
            "Eastern Standard Time" or "America/New_York" or "America/Detroit" or "America/Toronto" or "America/Indiana/Indianapolis" or "America/Kentucky/Louisville" => daylight ? "EDT" : "EST",
            "Central Standard Time" or "America/Chicago" or "America/Winnipeg" or "America/Indiana/Knox" => daylight ? "CDT" : "CST",
            "Mountain Standard Time" or "America/Denver" or "America/Edmonton" or "America/Boise" => daylight ? "MDT" : "MST",
            "US Mountain Standard Time" or "America/Phoenix" => "MST",
            "Pacific Standard Time" or "America/Los_Angeles" or "America/Vancouver" => daylight ? "PDT" : "PST",
            "Alaskan Standard Time" or "America/Anchorage" => daylight ? "AKDT" : "AKST",
            "Hawaiian Standard Time" or "Pacific/Honolulu" => "HST",
            _ => "GMT",
        };

        private string ShortTime(int hour, int minute)
        {
            var time = Digits(((hour + 11) % 12 + 1).ToString(CultureInfo.InvariantCulture) + ":" + minute.ToString("00", CultureInfo.InvariantCulture));
            return time + " " + DayHalf(hour >= 12);
        }

        /// <summary>"AM", "PM" / «ص», «م».</summary>
        public string DayHalf(bool afternoon) => _language == "ar" ? (afternoon ? "م" : "ص") : (afternoon ? "PM" : "AM");

        /// <summary>The minutes of a time: "05" / «٠٥».</summary>
        public string Minute(int minute) => Digits(minute.ToString("00", CultureInfo.InvariantCulture));

        /// <summary>A month of a calendar: "November 2026" / «نوفمبر ٢٠٢٦».</summary>
        public string MonthYear(DateTime month) =>
            month.ToString("MMMM", _language == "ar" ? Arabic : CultureInfo.InvariantCulture) + " " + Digits(month.Year.ToString(CultureInfo.InvariantCulture));

        /// <summary>A day of a calendar: "7" / «٧».</summary>
        public string DayOfMonth(DateTime day) => Digits(day.Day.ToString(CultureInfo.InvariantCulture));

        /// <summary>A day of this year: "December 30" / «٣٠ ديسمبر».</summary>
        public string MonthDay(DateTime day) => _language == "ar"
            ? DayOfMonth(day) + " " + day.ToString("MMMM", Arabic)
            : day.ToString("MMMM", CultureInfo.InvariantCulture) + " " + DayOfMonth(day);

        /// <summary>A day for screen readers: "Saturday, November 7, 2026" / «السبت، ٧ نوفمبر ٢٠٢٦».</summary>
        public string LongDay(DateTime day) => _language == "ar"
            ? Weekday(day.DayOfWeek) + "، " + DayOfMonth(day) + " " + MonthYear(day)
            : Weekday(day.DayOfWeek) + ", " + day.ToString("MMMM", CultureInfo.InvariantCulture) + " " + DayOfMonth(day) + ", " + Digits(day.Year.ToString(CultureInfo.InvariantCulture));

        public string Weekday(DayOfWeek day) => _language == "ar"
            ? new[] { "الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" }[(int)day]
            : day.ToString();

        private static readonly (string En, string Ar)[] HijriMonths =
        {
            ("Muharram", "محرم"), ("Safar", "صفر"), ("Rabi al-Awwal", "ربيع الأول"), ("Rabi al-Thani", "ربيع الثاني"),
            ("Jumada al-Awwal", "جمادى الأولى"), ("Jumada al-Thani", "جمادى الثانية"), ("Rajab", "رجب"), ("Shaban", "شعبان"),
            ("Ramadan", "رمضان"), ("Shawwal", "شوال"), ("Dhul-Qadah", "ذو القعدة"), ("Dhul-Hijjah", "ذو الحجة"),
        };

        /// <summary>A Hijri month's name, 1 to 12, as the website's calendar writes it: "Ramadan" / «رمضان».</summary>
        public string HijriMonth(int month) => _language == "ar" ? HijriMonths[month - 1].Ar : HijriMonths[month - 1].En;

        /// <summary>The head of a calendar's column: "Sat" / «س».</summary>
        public string WeekdayLetter(DayOfWeek day) => _language == "ar" ? "حنثرخجس".Substring((int)day, 1) : day.ToString().Substring(0, 3);

        private DateTimeOffset Local(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, _zone ?? TimeZoneInfo.Local);

        private string Day(DateTimeOffset at) =>
            Digits(at.ToString(_language == "ar" ? "dd'\u200F/'MM'\u200F/'yyyy" : "MMM d, yyyy", CultureInfo.InvariantCulture));

        private static readonly CultureInfo Arabic = ArabicMonths();

        /// <summary>Arabic with Gregorian month names (the default "ar" culture uses the Hijri calendar).</summary>
        private static CultureInfo ArabicMonths()
        {
            var culture = (CultureInfo)CultureInfo.GetCultureInfo("ar-EG").Clone();
            culture.DateTimeFormat.Calendar = new GregorianCalendar();
            return culture;
        }

        /// <summary>Formats seconds as m:ss or h:mm:ss, isolated so it stays intact in RTL text.</summary>
        public string Duration(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) seconds = 0;
            var t = TimeSpan.FromSeconds(Math.Floor(seconds));
            var text = t.TotalHours >= 1
                ? ((int)t.TotalHours).ToString(CultureInfo.InvariantCulture) + ":" + t.ToString("mm\\:ss", CultureInfo.InvariantCulture)
                : ((int)t.TotalMinutes).ToString(CultureInfo.InvariantCulture) + ":" + t.ToString("ss", CultureInfo.InvariantCulture);
            return Isolate(Digits(text));
        }

        /// <summary>
        /// A caption cue time from its invariant form ("0:01.500"): Arabic shows «٠:٠١٫٥٠٠». Left to right in both
        /// languages, as a time axis.
        /// </summary>
        /// <summary>A reference such as a Quran range (18:1-10) in the interface's digits.</summary>
        public string InDigits(string invariant) => _language == "ar" ? Digits(invariant) : invariant;

        /// <summary>0–9 as ٠–٩ and nothing else changed: a date or a number inside an Arabic title.</summary>
        public static string EasternDigits(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (var c in text) sb.Append(c is >= '0' and <= '9' ? (char)('\u0660' + (c - '0')) : c);
            return sb.ToString();
        }

        /// <summary>A theme's version («١.٣.٠»): the interface's digits, and its dots stay dots.</summary>
        public string DottedVersion(string version) => _language == "ar" ? EasternDigits(version) : version;

        /// <summary>Seconds as a person types them, in either kind of digits ("1.5", «١٫٥»), in milliseconds.</summary>
        public static bool TryParseSeconds(string? text, out long ms)
        {
            ms = 0;
            if (!double.TryParse(NormalizeDigits(text).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || double.IsNaN(seconds) || double.IsInfinity(seconds)) return false;
            ms = (long)Math.Round(seconds * 1000.0);
            return true;
        }

        /// <summary>A whole number as a book writes it, never grouped: a page or a Hijri year.</summary>
        public string Plain(long value) => InDigits(value.ToString(CultureInfo.InvariantCulture));

        public string CueTime(string invariant) => _language == "ar" ? Digits(invariant).Replace('.', '\u066B') : invariant;

        /// <summary>A timecode (player position, frame time), same shape as <see cref="Duration"/>.</summary>
        public string Duration(TimeSpan value) => Duration(value.TotalSeconds);

        /// <summary>
        /// A player's clock, «٠:١٥ / ٠:٤٠»: position then duration, left to right in both languages, as on the
        /// website. Each time is isolated, and a left-to-right mark stands after the position: a renderer that
        /// ignores isolates (WinUI did) otherwise reads the slash between two Arabic-Indic numbers as right to left
        /// and shows the duration first.
        /// </summary>
        public string PlayerClock(double position, double duration) => Duration(position) + "\u200E / " + Duration(duration);

        /// <summary>Capped notification badge count: empty when zero, "1".."9" / "١".."٩", or "9+" / "٩+".</summary>
        public string BadgeCap9(int count) =>
            count <= 0 ? ""
            : count > 9 ? Digits("9") + "+"
            : Digits(count.ToString(CultureInfo.InvariantCulture));

        /// <summary>Minutes from midnight (0..1439) as the short time of the dates: "10:00 PM" / «١٠:٠٠ م», isolated.</summary>
        public string MinuteOfDay(int minute)
        {
            var clamped = ((minute % 1440) + 1440) % 1440;
            return Isolate(ShortTime(clamped / 60, clamped % 60));
        }

        /// <summary>A playback speed, as in the web player's menu: "1.5×" / «١٫٥×»; normal speed is the word.</summary>
        public string Speed(double rate) => Math.Abs(rate - 1) < 0.001
            ? this["player.speed.normal"]
            : Digits(rate.ToString("0.##", CultureInfo.InvariantCulture)) + "×";

        /// <summary>A rendition label: "1080p" / «١٠٨٠ بكسل», or the bitrate when the height is unknown.</summary>
        public string Quality(int height, long bandwidth) => height > 0
            ? Format("player.quality.height", Digits(height.ToString(CultureInfo.InvariantCulture)))
            : Format("unit.kbps", bandwidth / 1000);

        /// <summary>
        /// A file size, as the website's <c>formatBytes</c> (shared-types locale-format): 1024 steps, the
        /// localized unit ("1.5 MB" / «١٫٥ ميغابايت»), at most one decimal and none on whole bytes. With
        /// <paramref name="decimals"/>, exactly that many on every unit, as the web upload page's file rows
        /// ("1.43 MB" / «١٫٤٣ ميغابايت»). The same text on every platform, never the OS's own size format.
        /// </summary>
        public string Bytes(long bytes, int? decimals = null) => FormatBytes(bytes, decimals, fixedDecimals: true);

        /// <summary>Joins a size's number and its unit.</summary>
        public const char NoBreakSpace = '\u00A0';

        /// <summary>Whole bytes and up to the given number of decimals for larger units.</summary>
        public string BytesUpTo(long bytes, int decimals) => FormatBytes(bytes, decimals, fixedDecimals: false);

        private string FormatBytes(long bytes, int? decimals, bool fixedDecimals)
        {
            string[] units = { "unit.b", "unit.kb", "unit.mb", "unit.gb", "unit.tb" };
            double v = Math.Max(0, bytes);
            var u = 0;
            while (v >= 1024 && u < units.Length - 1)
            {
                v /= 1024;
                u++;
            }

            var digits = u == 0 && !fixedDecimals ? 0 : decimals ?? (u == 0 ? 0 : 1);
            var format = digits > 0 ? "#,0." + new string(fixedDecimals && decimals != null ? '0' : '#', digits) : "#,0";
            var unit = u == 0 && (v != 1 || digits > 0) ? "unit.b.plural" : units[u];
            // A size never breaks away from its unit: "21.5 MB", «٢١٫٥ ميغابايت» stay on one line (#226)
            return Format(unit, Figure(v.ToString(format, CultureInfo.InvariantCulture))).Replace(' ', NoBreakSpace);
        }

        /// <summary>
        /// An amount of money. Arabic puts the Arabic currency name after the amount ("١٢٫٦٩ دولار أمريكي"),
        /// never «US$»; English uses the symbol ("$12.69") or the code for other currencies ("EUR 12.69").
        /// </summary>
        public string Money(decimal amount, string currency)
        {
            var code = (currency ?? "").ToUpperInvariant();
            var number = Math.Abs(amount).ToString("#,0.00", CultureInfo.InvariantCulture);
            var sign = amount < 0 ? "-" : "";
            if (_language == "ar")
            {
                var name = this["currency." + code];
                return sign + Figure(number) + " " + (name == "currency." + code ? code : name);
            }

            return code == "USD" ? sign + "$" + number : sign + code + " " + number;
        }

        /// <summary>
        /// Joins values on one line. Arabic uses the Arabic comma ("، "): the Eastern Arabic zero «٠» is a dot,
        /// so any dot separator («·» or «•») beside a number reads as one more zero («٤:٠٠ •» as «٤:٠٠٠»).
        /// English keeps " · ". Empty parts are skipped. Each part is a direction isolate,
        /// so an Arabic name in an English line (or the reverse) keeps its own order and cannot pull a
        /// neighbouring number into its run ("1.5 · الأمة الآنK views").
        /// </summary>
        public string Separator => _language == "ar" ? "\u060C " : " \u00B7 ";

        public string Join(IEnumerable<string?> parts) =>
            Joined(Separator, parts);

        public string Join(params string?[] parts) => Join((IEnumerable<string?>)parts);

        /// <summary>The same for text that may take more than one line: a line never begins with the separator.</summary>
        public string JoinWrapped(params string?[] parts) =>
            Joined(WrappedSeparator, parts);

        private string Joined(string separator, IEnumerable<string?> parts)
        {
            var shown = parts.Where(p => !string.IsNullOrEmpty(p)).Select(p => Isolate(p!)).ToList();
            var line = string.Join(separator, shown);
            // One value alone, such as a title, keeps its own direction
            return shown.Count < 2 ? line : InLineOrder(line);
        }

        /// <summary>
        /// Text in the interface's language that begins with a name or another value from data. The toolkits take a label's
        /// direction from its first letter, so «X، المرئيات الجديدة» would run left to right and end with X. Such a line
        /// gets <see cref="LineStart"/> in front; any other text is returned as it is.
        /// </summary>
        public string InLineOrder(string text) => StartsRtl(text) is { } rtl && rtl != IsRtl ? LineStart + text : text;

        private string WrappedSeparator => IsRtl ? Separator : "\u00A0\u00B7 ";

        /// <summary>Wraps text in Unicode first-strong isolates so embedded runs cannot reorder neighbours.</summary>
        public static string Isolate(string text) => "\u2068" + text + "\u2069";

        /// <summary>Whether the text's first letter or direction mark is right-to-left; null when it has neither.</summary>
        private static bool? StartsRtl(string text)
        {
            foreach (var c in text)
            {
                // Arabic digits and punctuation have no direction of their own to give a line
                if ((c >= '\u0600' && c <= '\u060C') || (c >= '\u0660' && c <= '\u066C') || (c >= '\u06F0' && c <= '\u06F9')) continue;
                if (c == '\u200F' || (c >= '\u0590' && c <= '\u08FF') || (c >= '\uFB1D' && c <= '\uFDFF') || (c >= '\uFE70' && c <= '\uFEFE')) return true;
                if (c == '\u200E' || char.IsLetter(c)) return false;
            }

            return null;
        }

        /// <summary>Keeps left-to-right text such as Windows paths together in either language.</summary>
        public static string IsolateLtr(string text) => "\u2066" + text + "\u2069";

        /// <summary>
        /// A folder or file with its path, always left to right, also where Windows ignores the isolate. A folder named in
        /// Arabic keeps its place in the path: without the mark two of them in a row stood in each other's place.
        /// </summary>
        public static string IsolatePath(string path)
        {
            var shown = new StringBuilder(path.Length + 4);
            for (var i = 0; i < path.Length; i++)
            {
                shown.Append(path[i]);
                if (path[i] is '/' or '\\' && StartsRtl(path.Substring(i + 1, Math.Min(1, path.Length - i - 1))) == true) shown.Append('\u200E');
            }

            return IsolateLtr("\u202A" + shown + "\u202C");
        }

        /// <summary>
        /// "@name", whole in either language. Windows' text has no isolates: without a left-to-right mark before it, the "@"
        /// stood after the name in an Arabic line.
        /// </summary>
        public static string Handle(string? name) => IsolateLtr("\u200E@" + (name ?? "").TrimStart('@') + "\u200E");

        /// <summary>
        /// A file name in a line. Each reads in its own direction, as in <see cref="JoinFileName"/>: an Arabic one from the right
        /// with its extension last, a Latin one as LTR data with a mixed-script stem kept apart from its extensions.
        /// </summary>
        public static string IsolateFileName(string name)
        {
            if (StartsRtl(name) == true) return Isolate(name);
            var suffixStart = name.Length;
            while (suffixStart > 0)
            {
                var dot = name.LastIndexOf('.', suffixStart - 1);
                if (dot <= 0 || dot + 1 == suffixStart
                    || !name.Substring(dot + 1, suffixStart - dot - 1).All(c => IsAsciiDigit(c) || c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '-' or '_'))
                    break;
                suffixStart = dot;
            }
            return IsolateLtr("\u202A" + Isolate(name.Substring(0, suffixStart)) + "\u200E" + name.Substring(suffixStart) + "\u202C");
        }

        /// <summary>Joins a filename and wrapped row metadata in the current UI direction.</summary>
        public string JoinFileName(string? fileName, params string?[] details)
        {
            var metadata = JoinWrapped(details);
            // GTK can infer the paragraph direction from its text.
            var direction = IsRtl ? "\u200F" : "\u200E";
            if (fileName == null || string.IsNullOrWhiteSpace(fileName))
                return metadata.Length == 0 ? "" : direction + metadata;

            // Each name reads in its own direction. An Arabic one needs no marks: in its own right-to-left isolate the
            // extension and any number follow it («درس 1.mp4»).
            if (StartsRtl(fileName) == true)
                return direction + Isolate(fileName) + (metadata.Length == 0 ? "" : direction + WrappedSeparator + metadata);

            var extensionStart = fileName.LastIndexOf('.');
            int suffixStart = extensionStart > 0 ? extensionStart : fileName.Length;
            int digitsStart = suffixStart;
            while (digitsStart > 0 && IsAsciiDigit(fileName[digitsStart - 1]))
            {
                digitsStart--;
                // Keep digit groups in dates and versions together, but leave a stem
                // separator such as the first underscore in درس_01_02 outside the suffix.
                if (digitsStart >= 2 && IsAsciiDigit(fileName[digitsStart - 2])
                    && fileName[digitsStart - 1] is '-' or '.' or '_')
                    digitsStart--;
            }

            // A strong LTR mark before a numeric suffix prevents the preceding Arabic letters
            // from turning its digits into an RTL number run. A second mark anchors the dot.
            var displayName = fileName.Insert(suffixStart, "\u200E");
            if (digitsStart < suffixStart)
                displayName = displayName.Insert(digitsStart, "\u200E");

            // A Latin name: an LTR embedding keeps the extension on the right even in Windows text renderers that
            // ignore isolates; the LTR isolate keeps the field independent of its neighbours.
            var name = IsolateLtr("\u202A" + displayName + "\u202C");
            // Anchor the separator to the UI direction even when the renderer ignores isolates.
            return direction + name + (metadata.Length == 0 ? "" : direction + WrappedSeparator + metadata);
        }

        private static bool IsAsciiDigit(char value) => value is >= '0' and <= '9';

        /// <summary>An exact version identifier with an explicit left-to-right direction.</summary>
        public string Version(string version)
        {
            if (string.IsNullOrEmpty(version)) return string.Empty;
            var shown = version.StartsWith("v", StringComparison.Ordinal) ? version : "v" + version;
            // Keep the direction on Windows renderers that ignore isolates.
            return IsolateLtr("\u202A" + shown + "\u202C");
        }

        /// <summary>Typed Eastern Arabic ٠–٩ and Persian ۰–۹ digits become 0–9 (for parsing input).</summary>
        public static string NormalizeDigits(string? text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var sb = new StringBuilder(text!.Length);
            foreach (var c in text)
            {
                // Marks of direction are of the field, not of what was typed
                if (c == '\u200E' || c == '\u200F' || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069')) continue;
                if (c >= '\u0660' && c <= '\u0669') sb.Append((char)('0' + (c - '\u0660')));
                else if (c >= '\u06F0' && c <= '\u06F9') sb.Append((char)('0' + (c - '\u06F0')));
                else if (c == '\u066B') sb.Append('.');
                else if (c == '\u066C') sb.Append(',');
                else sb.Append(c);
            }

            return sb.ToString();
        }

        /// <summary>
        /// A formatted number in the language's digits. Arabic numbers are never grouped (owner decision 2026-11-21, which
        /// replaces 2026-11-15's «٬»): in most Arabic UI fonts «٬» and the decimal mark «٫» look alike, so «٫» is the only
        /// comma-like mark («٤٨٨٧», «١٢٣٤٫٥»). English keeps "4,887".
        /// </summary>
        private string Figure(string invariant) => Digits(_language == "ar" ? invariant.Replace(",", "") : invariant);

        /// <summary>
        /// A mark (RLM or LRM) that starts a line in the interface's direction. Toolkits that pick a label's direction
        /// from its first letter (GTK) would otherwise lay out a line that starts with a Latin file name left to right.
        /// </summary>
        public string LineStart => IsRtl ? "\u200F" : "\u200E";

        /// <summary>Maps invariant-formatted number text to the language's digits and separators.</summary>
        private string Digits(string text)
        {
            if (_language != "ar") return text;
            var sb = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                sb.Append(c switch
                {
                    >= '0' and <= '9' => (char)('\u0660' + (c - '0')),
                    ',' => '\u066C',
                    '.' => '\u066B',
                    '%' => '\u066A',
                    _ => c,
                });
            }

            return sb.ToString();
        }

        private static string Normalize(string language) =>
            language != null && language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "ar";

        private static IReadOnlyDictionary<string, string> Load(string code, BrandInfo brand)
        {
            using var stream = typeof(Localizer).Assembly.GetManifestResourceStream("i18n." + code + ".json")
                ?? throw new InvalidOperationException("Missing bundle " + code);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            using var doc = JsonDocument.Parse(reader.ReadToEnd());
            var map = new Dictionary<string, string>();
            foreach (var entry in doc.RootElement.EnumerateObject()) map[entry.Name] = BrandText.Fill(entry.Value.GetString() ?? "", brand, code);
            return map;
        }
    }
}
