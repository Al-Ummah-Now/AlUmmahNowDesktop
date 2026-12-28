using System.Text.RegularExpressions;
using AlUmmahNow.App.I18n;
using Xunit;

namespace AlUmmahNow.App.Tests;

public class LocalizerTests
{
    [Fact]
    public void Bundles_have_identical_keys_and_no_blanks()
    {
        var l = new Localizer();
        Assert.Equal(l.Bundle("en").Keys.OrderBy(k => k), l.Bundle("ar").Keys.OrderBy(k => k));
        Assert.All(l.Bundle("ar").Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
    }

    /// <summary>A label takes its direction from its first letter: "OBS أو برنامج" would read left to right, with OBS
    /// last. A right-to-left mark in front keeps the words in order.</summary>
    [Fact]
    public void Arabic_texts_that_start_with_a_latin_word_keep_the_arabic_order()
    {
        var turned = new Localizer().Bundle("ar")
            .Where(e => Regex.IsMatch(e.Value, @"^[^\p{L}\u200F{]*[A-Za-z]") && Regex.IsMatch(e.Value, "[\u0621-\u064A]"))
            .Select(e => e.Key + ": " + e.Value);
        Assert.Empty(turned);
    }

    [Fact]
    public void Lines_start_with_the_interface_direction()
    {
        Assert.Equal("\u200F", new Localizer("ar").LineStart);
        Assert.Equal("\u200E", new Localizer("en").LineStart);
    }

    /// <summary>A label takes its direction from its first letter, so a line that begins with data needs a mark.</summary>
    [Fact]
    public void A_line_built_from_data_keeps_the_interface_order()
    {
        var ar = new Localizer("ar");
        Assert.Equal("\u200F\u2068X\u2069، \u2068المرئيات الجديدة\u2069", ar.Join("X", "المرئيات الجديدة"));
        Assert.Equal("\u200F\u20681080p\u2069، \u2068الأصل\u2069", ar.JoinWrapped("1080p", null, "الأصل"));
        Assert.Equal("\u200F@noor، المالك", ar.Format("studio.channels.line", "@noor", "المالك"));
        Assert.Equal("\u200F٥ GB، \u2068Noor\u2069", ar.InLineOrder("٥ GB، \u2068Noor\u2069"));

        var en = new Localizer("en");
        Assert.Equal("\u200E\u2068قناة النور\u2069 · \u20683 views\u2069", en.Join("قناة النور", "3 views"));
        Assert.Equal("\u200Eقناة النور is live: X", en.Format("notifications.msg.liveStarted", "قناة النور", "X"));
    }

    [Fact]
    public void Other_text_gets_no_mark()
    {
        var ar = new Localizer("ar");
        Assert.Equal("\u2068تيليجرام\u2069، \u2068X\u2069", ar.Join("تيليجرام", "X"));
        Assert.Equal("\u2068٣\u2069، \u2068٤\u2069", ar.Join("٣", "٤"));
        Assert.Equal("\u2068Noor Channel\u2069", ar.Join("Noor Channel", null));
        Assert.Equal("+٣", ar.Format("studio.uploadDefaults.moreTags.few", 3));
        Assert.Equal("\u2068X\u2069 · \u2068New videos\u2069", new Localizer("en").Join("X", "New videos"));
    }

    [Fact]
    public void References_take_the_interface_digits()
    {
        Assert.Equal("١٨:١-١٠", new Localizer("ar").InDigits("18:1-10"));
        Assert.Equal("18:1-10", new Localizer("en").InDigits("18:1-10"));
    }

    [Fact]
    public void A_themes_version_has_the_interface_digits_and_keeps_its_dots()
    {
        Assert.Equal("١.٣.٠", new Localizer("ar").DottedVersion("1.3.0"));
        Assert.Equal("1.3.0", new Localizer("en").DottedVersion("1.3.0"));
    }

    [Theory]
    [InlineData("1.5", 1500)]
    [InlineData("١٫٥", 1500)]
    [InlineData(" ١.٥ ", 1500)]
    [InlineData("12", 12000)]
    [InlineData("٠٫٠", 0)]
    public void Seconds_are_read_in_either_kind_of_digits(string typed, long expected)
    {
        Assert.True(Localizer.TryParseSeconds(typed, out var ms));
        Assert.Equal(expected, ms);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("abc")]
    [InlineData("NaN")]
    public void What_is_no_number_of_seconds_is_refused(string? typed) => Assert.False(Localizer.TryParseSeconds(typed, out _));

    [Fact]
    public void Arabic_is_default_and_rtl()
    {
        var l = new Localizer();
        Assert.Equal("ar", l.Language);
        Assert.True(l.IsRtl);
        l.Language = "en-GB";
        Assert.False(l.IsRtl);
    }

    [Fact]
    public void Language_change_raises_event_once()
    {
        var l = new Localizer("en");
        var count = 0;
        l.LanguageChanged += (_, _) => count++;
        l.Language = "ar";
        l.Language = "ar";
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData(65, "1:05")]
    [InlineData(3725, "1:02:05")]
    [InlineData(-3, "0:00")]
    public void Duration_is_isolated(double seconds, string expected) =>
        Assert.Equal("⁨" + expected + "⁩", new Localizer("en").Duration(seconds));

    [Fact]
    public void Arabic_always_uses_eastern_arabic_numerals()
    {
        var l = new Localizer("ar");
        Assert.Equal("١٢٣", l.Number(123));
        l.Language = "en";
        Assert.Equal("123", l.Number(123));
    }

    [Fact]
    public void Arabic_uses_eastern_digits_by_default()
    {
        Assert.Equal("١٢٣٤", new Localizer("ar").Number(1234));
        Assert.Equal("1,234", new Localizer("en").Number(1234));
    }

    [Fact]
    public void Missing_key_returns_the_key() => Assert.Equal("nope", new Localizer()["nope"]);

    [Fact]
    public void Chart_numbers_are_compact_and_localized()
    {
        var en = new Localizer("en");
        Assert.Equal("950", en.Compact(950));
        Assert.Equal("1.2K", en.Compact(1200));
        Assert.Equal("2M", en.Compact(2_000_000));
        Assert.Equal("0.1", en.Decimal(0.05));
        var ar = new Localizer("ar");
        Assert.Equal("١٫٢ ألف", ar.Compact(1200));
        Assert.Equal("١٫٢ مليون", ar.Compact(1_200_000, spellOutMillion: true));
        Assert.Equal("١٫٢ مليون مشاهدة", ar.Views(1_200_000, spellOutMillion: true));
    }

    [Fact]
    public void Chart_dates_use_gregorian_month_names()
    {
        Assert.Equal("Nov 11", new Localizer("en").ShortDate(new DateTime(2026, 11, 11)));
        Assert.Equal("١١ نوفمبر", new Localizer("ar").ShortDate(new DateTime(2026, 11, 11)));
    }

    [Theory]
    [InlineData("UTC", 1, "\u206815 Jan, 12:00 PM\u2069 UTC", "\u2068١٥ يناير، ١٢:٠٠ م\u2069 غرينتش")]
    [InlineData("UTC", 7, "\u206815 Jul, 12:00 PM\u2069 UTC", "\u2068١٥ يوليو، ١٢:٠٠ م\u2069 غرينتش")]
    [InlineData("America/New_York", 1, "\u206815 Jan, 7:00 AM\u2069 EST", "\u2068١٥ يناير، ٧:٠٠ ص\u2069 غرينتش\u2068٥−\u2069")]
    [InlineData("America/New_York", 7, "\u206815 Jul, 8:00 AM\u2069 EDT", "\u2068١٥ يوليو، ٨:٠٠ ص\u2069 غرينتش\u2068٤−\u2069")]
    [InlineData("Eastern Standard Time", 1, "\u206815 Jan, 7:00 AM\u2069 EST", "\u2068١٥ يناير، ٧:٠٠ ص\u2069 غرينتش\u2068٥−\u2069")]
    [InlineData("Eastern Standard Time", 7, "\u206815 Jul, 8:00 AM\u2069 EDT", "\u2068١٥ يوليو، ٨:٠٠ ص\u2069 غرينتش\u2068٤−\u2069")]
    [InlineData("Asia/Amman", 1, "\u206815 Jan, 3:00 PM\u2069 GMT+3", "\u2068١٥ يناير، ٣:٠٠ م\u2069 غرينتش\u2068٣+\u2069")]
    [InlineData("Asia/Amman", 7, "\u206815 Jul, 3:00 PM\u2069 GMT+3", "\u2068١٥ يوليو، ٣:٠٠ م\u2069 غرينتش\u2068٣+\u2069")]
    [InlineData("Asia/Kolkata", 1, "\u206815 Jan, 5:30 PM\u2069 GMT+5:30", "\u2068١٥ يناير، ٥:٣٠ م\u2069 غرينتش\u2068٥:٣٠+\u2069")]
    [InlineData("Asia/Kolkata", 7, "\u206815 Jul, 5:30 PM\u2069 GMT+5:30", "\u2068١٥ يوليو، ٥:٣٠ م\u2069 غرينتش\u2068٥:٣٠+\u2069")]
    [InlineData("Asia/Kathmandu", 1, "\u206815 Jan, 5:45 PM\u2069 GMT+5:45", "\u2068١٥ يناير، ٥:٤٥ م\u2069 غرينتش\u2068٥:٤٥+\u2069")]
    [InlineData("Asia/Kathmandu", 7, "\u206815 Jul, 5:45 PM\u2069 GMT+5:45", "\u2068١٥ يوليو، ٥:٤٥ م\u2069 غرينتش\u2068٥:٤٥+\u2069")]
    [InlineData("America/St_Johns", 1, "\u206815 Jan, 8:30 AM\u2069 GMT−3:30", "\u2068١٥ يناير، ٨:٣٠ ص\u2069 غرينتش\u2068٣:٣٠−\u2069")]
    [InlineData("America/St_Johns", 7, "\u206815 Jul, 9:30 AM\u2069 GMT−2:30", "\u2068١٥ يوليو، ٩:٣٠ ص\u2069 غرينتش\u2068٢:٣٠−\u2069")]
    [InlineData("America/Puerto_Rico", 1, "\u206815 Jan, 8:00 AM\u2069 GMT−4", "\u2068١٥ يناير، ٨:٠٠ ص\u2069 غرينتش\u2068٤−\u2069")]
    [InlineData("America/Puerto_Rico", 7, "\u206815 Jul, 8:00 AM\u2069 GMT−4", "\u2068١٥ يوليو، ٨:٠٠ ص\u2069 غرينتش\u2068٤−\u2069")]
    public void Date_time_with_zone_uses_local_time_and_offset(string id, int month, string en, string ar)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(id);
        var at = new DateTimeOffset(2026, month, 15, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(en, new Localizer("en", zone).DateTimeWithZone(at));
        Assert.Equal(ar, new Localizer("ar", zone).DateTimeWithZone(at));
    }


    public static TheoryData<string, string, string> FileNames
    {
        get
        {
            var cases = new TheoryData<string, string, string>();
            foreach (var language in new[] { "en", "ar" })
            {
                // An Arabic name sits in its own right-to-left isolate, unmarked; a Latin one keeps its digits and extension together.
                cases.Add(language, "حديث الأسبوع، الرفق في دقيقة.webm", "حديث الأسبوع، الرفق في دقيقة.webm");
                cases.Add(language, "درس 1.mp4", "درس 1.mp4");
                cases.Add(language, "درس.mp4", "درس.mp4");
                cases.Add(language, "lecture_01.mp4", "lecture_\u200E01\u200E.mp4");
                cases.Add(language, "clip درس 12.MP4", "clip درس \u200E12\u200E.MP4");
                cases.Add(language, "درس 2026-11-26.mp4", "درس 2026-11-26.mp4");
                cases.Add(language, "درس 1.2.mp4", "درس 1.2.mp4");
                cases.Add(language, "درس_01_02.mp4", "درس_01_02.mp4");
                cases.Add(language, "archive.v2.درس.tar.gz", "archive.v2.درس.tar\u200E.gz");
                cases.Add(language, "درس 1", "درس 1");
            }
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(FileNames))]
    public void File_names_keep_the_numeric_suffix_and_extension_together_before_metadata(
        string language, string fileName, string displayName)
    {
        var l = new Localizer(language);
        var (direction, separator, size, status) = l.IsRtl
            ? ("\u200F", "، ", "١٫٤٣\u00A0ميغابايت", "قيد الانتظار")
            : ("\u200E", "\u00A0· ", "1.43\u00A0MB", "Queued");

        // An Arabic name in a first-strong isolate (right to left); a Latin one in an LTR isolate and embedding.
        var expected = direction + (displayName.StartsWith("clip", StringComparison.Ordinal) || displayName.StartsWith("lecture", StringComparison.Ordinal) || displayName.StartsWith("archive", StringComparison.Ordinal)
            ? "\u2066\u202A" + displayName + "\u202C\u2069"
            : "\u2068" + displayName + "\u2069");
        Assert.Equal(expected, l.JoinFileName(fileName));
        Assert.Equal(expected + direction + separator + "\u2068" + size + "\u2069" + separator + "\u2068" + status + "\u2069",
            l.JoinFileName(fileName, l.Bytes(1_500_000, 2), null, status));
        Assert.Equal(expected + direction + separator + "\u20681080p\u2069", l.JoinFileName(fileName, "1080p"));
    }

    [Theory]
    [InlineData("en", "\u200E", null)]
    [InlineData("en", "\u200E", "")]
    [InlineData("en", "\u200E", " \t")]
    [InlineData("ar", "\u200F", null)]
    [InlineData("ar", "\u200F", "")]
    [InlineData("ar", "\u200F", " \t")]
    public void Missing_file_names_leave_only_direction_and_metadata(string language, string direction, string? fileName)
    {
        var l = new Localizer(language);

        Assert.Equal(direction + "\u20681080p\u2069", l.JoinFileName(fileName, "1080p"));
        Assert.Equal("", l.JoinFileName(fileName));
        Assert.Equal("", l.JoinFileName(fileName, "", null));
    }

    // The website's formatBytes (Intl short units, 1024 steps); the expected text is what the web shows.
    [Theory]
    [InlineData("en", 0, null, "0\u00A0bytes")]
    [InlineData("en", 1, null, "1\u00A0byte")]
    [InlineData("en", 1, 2, "1.00\u00A0bytes")]
    [InlineData("en", 2, null, "2\u00A0bytes")]
    [InlineData("en", 512, null, "512\u00A0bytes")]
    [InlineData("ar", 0, null, "٠\u00A0بايت")]
    [InlineData("ar", 1, null, "١\u00A0بايت")]
    [InlineData("ar", 2, null, "٢\u00A0بايت")]
    [InlineData("ar", 512, null, "٥١٢\u00A0بايت")]
    [InlineData("en", 1536, null, "1.5\u00A0kB")]
    [InlineData("en", 2 * 1024 * 1024, null, "2\u00A0MB")]
    [InlineData("en", 1_500_000, 2, "1.43\u00A0MB")]
    [InlineData("en", 1_536_000, 2, "1.46\u00A0MB")]
    [InlineData("ar", 1_500_000, 2, "١٫٤٣\u00A0ميغابايت")]
    [InlineData("ar", 1536, null, "١٫٥\u00A0كيلوبايت")]
    [InlineData("ar", 3L * 1024 * 1024 * 1024, null, "٣\u00A0غيغابايت")]
    [InlineData("ar", 2L * 1024 * 1024 * 1024 * 1024, null, "٢\u00A0تيرابايت")]
    public void File_sizes_read_as_the_website(string language, long bytes, int? decimals, string expected) =>
        Assert.Equal(expected, new Localizer(language).Bytes(bytes, decimals));
}

public sealed class FanousThemeTests
{
    [Theory]
    [InlineData("en", "4\u00A0bytes", "1.5\u00A0kB", "1.43\u00A0MB")]
    [InlineData("ar", "٤\u00A0بايت", "١٫٥\u00A0كيلوبايت", "١٫٤٣\u00A0ميغابايت")]
    public void Upload_sizes_keep_whole_bytes_and_trim_extra_decimals(string locale, string bytes, string kb, string mb)
    {
        var l = new Localizer(locale);
        Assert.Equal(bytes, l.BytesUpTo(4, 2));
        Assert.Equal(kb, l.BytesUpTo(1536, 2));
        Assert.Equal(mb, l.BytesUpTo(1_500_000, 2));
    }

    [Theory]
    [InlineData("lecture درس", ".json")]
    [InlineData("clip ذكريات", ".en-US.mp4")]
    public void Upload_file_suffix_stays_in_an_ltr_run(string stem, string suffix)
    {
        Assert.Equal("\u2066\u202A\u2068" + stem + "\u2069\u200E" + suffix + "\u202C\u2069", Localizer.IsolateFileName(stem + suffix));
    }

    /// <summary>Two Arabic folders in a row stood in each other's place: the slash between them took their direction.</summary>
    [Theory]
    [InlineData("/media/backup", "/media/backup")]
    [InlineData(@"D:\مرئيات\دروس\new", "D:\\\u200Eمرئيات\\\u200Eدروس\\new")]
    [InlineData("/", "/")]
    public void A_path_reads_from_the_left(string path, string shown) =>
        Assert.Equal("\u2066\u202A" + shown + "\u202C\u2069", Localizer.IsolatePath(path));

    /// <summary>In a run of its own direction the extension follows the Arabic name instead of standing before it.</summary>
    [Theory]
    [InlineData("خطبة الجمعة.mp4")]
    [InlineData("ذكريات من الحي.en-US.mp4")]
    public void An_arabic_file_name_reads_in_its_own_direction(string name) =>
        Assert.Equal("\u2068" + name + "\u2069", Localizer.IsolateFileName(name));

    /// <summary>Each code sample is whole: the address is one left-to-right run, and the sentence goes on from the right.</summary>
    [Fact]
    public void The_arabic_markdown_help_keeps_its_samples_whole() =>
        Assert.Equal("\u200FMarkdown: \u200F## للعناوين، و**عريض**، و[نص الرابط](\u200Ehttps://…\u200E)\u200F. لا يُعرض HTML.\u200F",
            new Localizer("ar")["studio.posts.articleBodyHint"]);

    /// <summary>The "@" stands before the name, not after it.</summary>
    [Fact]
    public void A_handle_is_whole_with_and_without_isolates() => Assert.Equal("\u2066\u200E@noor.videos\u200E\u2069", Localizer.Handle("@noor.videos"));

    [Fact]
    public void A_free_handle_is_whole_in_arabic() =>
        Assert.Equal("\u200F" + Localizer.Handle("noor.videos") + " متاح", new Localizer("ar").Format("studio.profile.handleAvailable", "noor.videos"));

    [Fact]
    public void RegistryColoursShipInTheAppLayerForStudioAndTheViewer()
    {
        var themes = AlUmmahNow.App.Theme.Fanous.ReadXamlColors(AlUmmahNow.App.Theme.Fanous.File("Fanous.Colors.xaml"));
        Assert.Equal(0xFFF4AE3Au, themes["Default"]["FanousPrimaryColor"]);
        Assert.Equal(0xFFF4AE3Au, themes["Light"]["FanousPrimaryColor"]);
        Assert.Contains("@define-color fanous_primary", AlUmmahNow.App.Theme.Fanous.File("style-dark.css"));
    }

    [Fact]
    public void ThereIsNoSystemThemeChoice()
    {
        Assert.DoesNotContain("settings.theme.system", new AlUmmahNow.App.I18n.Localizer("en").Bundle("en").Keys);
        Assert.DoesNotContain("settings.theme.system", new AlUmmahNow.App.I18n.Localizer("ar").Bundle("ar").Keys);
    }
    [Theory]
    [InlineData("ar", 1, "قبل يوم واحد")]
    [InlineData("ar", 2, "قبل يومين")]
    [InlineData("ar", 3, "قبل ٣ أيام")]
    [InlineData("ar", 12, "قبل أسبوع واحد")]
    [InlineData("ar", 21, "قبل ٣ أسابيع")]
    [InlineData("ar", 65, "قبل شهرين")]
    [InlineData("ar", 340, "قبل ١١ شهرًا")]
    [InlineData("ar", 400, "قبل سنة واحدة")]
    [InlineData("en", 1, "1 day ago")]
    [InlineData("en", 5, "5 days ago")]
    [InlineData("en", 14, "2 weeks ago")]
    [InlineData("en", 30, "1 month ago")]
    [InlineData("en", 800, "2 years ago")]
    public void Relative_dates_read_like_the_website(string lang, int days, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, new Localizer(lang).RelativeTime(now.AddDays(-days), now));
    }

    [Theory]
    [InlineData(-1, 0, "قبل ساعة واحدة")]
    [InlineData(-2, 0, "قبل ساعتين")]
    [InlineData(-20, 0, "قبل ٢٠ ساعة")]
    [InlineData(0, -5, "قبل ٥ دقائق")]
    [InlineData(0, -45, "قبل ٤٥ دقيقة")]
    public void Relative_hours_and_minutes_read_as_words_in_arabic(int hours, int minutes, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, new Localizer("ar").RelativeTime(now.AddHours(hours).AddMinutes(minutes), now));
    }

    [Theory]
    [InlineData("ar", "\u2068٠:١٥\u2069\u200E / \u2068٠:٤٠\u2069")]
    [InlineData("en", "\u20680:15\u2069\u200E / \u20680:40\u2069")]
    public void The_player_clock_reads_position_then_duration_even_where_isolates_are_ignored(string language, string expected)
    {
        // The left-to-right mark after the position keeps the slash left to right between two Arabic-Indic
        // numbers; without it WinUI showed «٠:٤٠ / ٠:١٥».
        Assert.Equal(expected, new Localizer(language).PlayerClock(15, 40));
    }
}
