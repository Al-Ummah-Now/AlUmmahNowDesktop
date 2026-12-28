using System.Globalization;
using System.Text.RegularExpressions;
using AlUmmahNow.App.I18n;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>
/// Owner decision 2026-11-15: Arabic shows Eastern Arabic (Hindi) numerals ٠–٩ everywhere, whatever the
/// machine's region settings; English keeps Arabic numerals 0–9.
/// </summary>
public class DisplayDigitsTests
{
    private static readonly DateTimeOffset Day = new(2026, 11, 15, 14, 30, 0, TimeSpan.Zero);

    private static IEnumerable<string> All(Localizer l) => new[]
    {
        l.Number(1_234_567), l.Number(-42), l.Decimal(12.5), l.Percent(0.25), l.Percent(0.125, 1), l.Compact(1200),
        l.Compact(3_400_000), l.ShortDate(new DateTime(2026, 11, 11)), l.Date(Day), l.DateTime(Day), l.Duration(3725),
        l.Duration(TimeSpan.FromMilliseconds(15_000)), l.Speed(1.5), l.Quality(1080, 0), l.Quality(0, 800_000),
        l.Bytes(12_900_000), l.Bytes(512), l.Money(12.69m, "USD"), l.Money(1500m, "EUR"),
        l.Views(1234), l.SignedPercent(0.12), l.SignedPercent(-0.05), l.WatchTime(54000), l.WatchTime(1800),
        l.CountNoun(1234, "likes"), l.CountNoun(42, "comments"), l.RelativeTime(Day.AddMinutes(-5), Day),
        l.ShortDateTime(Day), l.Plural("studio.analytics.days", 28), l.Format("studio.upload.row.up", l.Percent(0.42), l.Plural("studio.upload.left.hours", 3)), l.MonthDay(Day.DateTime),
        l.Format("studio.videos.deleteBody", 30), l.Format("admin.stepup.body", 15), l.Format("passkey.error.limit", 10),
    };

    [Theory]
    [InlineData("en-US")]
    [InlineData("ar-SA")]
    [InlineData("ar-MA")]
    [InlineData("fr-FR")]
    public void Arabic_has_no_ascii_digits_whatever_the_machine_culture(string machine)
    {
        var saved = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(machine);
            foreach (var text in All(new Localizer("ar")))
            {
                Assert.DoesNotMatch("[0-9]", text);
                Assert.Matches("[٠-٩]", text);
                Assert.DoesNotContain("US$", text);
                Assert.DoesNotContain("$", text);
            }
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = saved;
        }
    }

    [Fact]
    public void Arabic_uses_arabic_separators_and_currency_names()
    {
        var ar = new Localizer("ar");
        Assert.Equal("١٢٣٤٥٦٧", ar.Number(1_234_567));
        Assert.Equal("١٢٫٥", ar.Decimal(12.5));
        Assert.Equal("٢٥٪", ar.Percent(0.25));
        Assert.Equal("١٢٫٦٩ دولار أمريكي", ar.Money(12.69m, "USD"));
        Assert.Equal("١٢٫٣\u00A0ميغابايت", ar.Bytes(12_900_000));
        Assert.Equal("٥١٢\u00A0بايت", ar.Bytes(512));
        Assert.Equal("١٫٥\u00A0كيلوبايت", ar.Bytes(1536));
        Assert.Equal("٣\u00A0غيغابايت", ar.Bytes(3L * 1024 * 1024 * 1024));
        Assert.Equal("٢\u00A0تيرابايت", ar.Bytes(2L * 1024 * 1024 * 1024 * 1024));
        Assert.Equal("⁨١:٠٢:٠٥⁩", ar.Duration(3725));
        // The web player's menu
        Assert.Equal(new[] { "٠٫٥×", "٠٫٧٥×", "عادي", "١٫٢٥×", "١٫٥×", "٢×" }, new[] { 0.5, 0.75, 1, 1.25, 1.5, 2 }.Select(ar.Speed));
        Assert.Equal("١٫٢ ألف مشاهدة", ar.Views(1234));
    }

    /// <summary>The same text as the web's Intl (medium date, short time) and Android's, in the zone of the device.</summary>
    [Theory]
    [InlineData("en", "2026-11-25T04:30:00Z", "Nov 25, 2026", "Nov 25, 2026, 4:30 AM")]
    [InlineData("en", "2026-03-05T16:05:00Z", "Mar 5, 2026", "Mar 5, 2026, 4:05 PM")]
    [InlineData("en", "2026-01-01T00:00:00Z", "Jan 1, 2026", "Jan 1, 2026, 12:00 AM")]
    [InlineData("en", "2026-01-01T12:09:00Z", "Jan 1, 2026", "Jan 1, 2026, 12:09 PM")]
    [InlineData("ar", "2026-11-25T04:30:00Z", "٢٥\u200F/١١\u200F/٢٠٢٦", "٢٥\u200F/١١\u200F/٢٠٢٦، ٤:٣٠ ص")]
    [InlineData("ar", "2026-03-05T16:05:00Z", "٠٥\u200F/٠٣\u200F/٢٠٢٦", "٠٥\u200F/٠٣\u200F/٢٠٢٦، ٤:٠٥ م")]
    [InlineData("ar", "2026-01-01T00:00:00Z", "٠١\u200F/٠١\u200F/٢٠٢٦", "٠١\u200F/٠١\u200F/٢٠٢٦، ١٢:٠٠ ص")]
    [InlineData("ar", "2026-01-01T12:09:00Z", "٠١\u200F/٠١\u200F/٢٠٢٦", "٠١\u200F/٠١\u200F/٢٠٢٦، ١٢:٠٩ م")]
    public void Days_and_times_read_as_on_the_web(string language, string at, string day, string dayAndTime)
    {
        var value = DateTimeOffset.Parse(at, CultureInfo.InvariantCulture);
        var l = new Localizer(language, TimeZoneInfo.Utc);
        Assert.Equal(Localizer.Isolate(day), l.Date(value));
        Assert.Equal(Localizer.Isolate(dayAndTime), l.DateTime(value));
    }

    [Fact]
    public void Days_and_times_are_in_the_time_zone_of_the_device()
    {
        var at = new DateTimeOffset(2026, 11, 25, 4, 30, 0, TimeSpan.Zero);
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-5), "test", "test");
        Assert.Equal(Localizer.Isolate("Nov 24, 2026, 11:30 PM"), new Localizer("en", zone).DateTime(at));
        Assert.Equal(Localizer.Isolate("Nov 24, 2026"), new Localizer("en", zone).Date(at));
        Assert.Equal(new Localizer("en", TimeZoneInfo.Local).DateTime(at), new Localizer("en").DateTime(at));
        // The offset of the day itself: summer time and winter time
        var newYork = new Localizer("en", TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));
        Assert.Equal(Localizer.Isolate("Jul 1, 2026, 8:00 AM"), newYork.DateTime(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero)));
        Assert.Equal(Localizer.Isolate("Dec 1, 2026, 7:00 AM"), newYork.DateTime(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero)));
    }

    /// <summary>
    /// GTK turns a directional icon in a right-to-left page by itself, so one that is chosen by the language is turned
    /// twice and points the wrong way: it is drawn left to right, as it is named.
    /// </summary>
    [Fact]
    public void An_arrow_that_is_chosen_by_the_language_is_not_turned_again()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var arrow = new Regex(@"IsRtl \? ""aun-(go-(next|previous)|pan-(start|end))-symbolic""", RegexOptions.Compiled);
        var found = 0;
        foreach (var project in new[] { "AlUmmahNow.Linux", "AlUmmahNow.Studio.Linux" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root!.FullName, "src", project), "*.cs"))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                // The expander's own arrow is not turned at all
                Assert.False(lines[i].Contains("Gtk.Expander.New", StringComparison.Ordinal), file + ":" + (i + 1));
                if (!arrow.IsMatch(lines[i])) continue;
                found++;
                Assert.True(lines.Skip(i).Take(5).Any(x => x.Contains("SetDirection(Gtk.TextDirection.Ltr)", StringComparison.Ordinal)), file + ":" + (i + 1));
            }
        }

        Assert.Equal(2, found);
    }

    [Fact]
    public void A_line_of_wrapped_parts_never_begins_with_the_separator()
    {
        Assert.Equal("\u2068a.webm\u2069\u00A0· \u206813.95 MB\u2069", new Localizer("en").JoinWrapped("a.webm", null, "", "13.95 MB"));
        Assert.Equal("\u2068أ\u2069، \u2068ب\u2069", new Localizer("ar").JoinWrapped("أ", "ب"));
        // The same parts as Join, the space before the separator apart
        Assert.Equal(new Localizer("en").Join("a", "b", "c"), new Localizer("en").JoinWrapped("a", "b", "c").Replace('\u00A0', ' '));
    }

    [Fact]
    public void English_is_unchanged()
    {
        var en = new Localizer("en");
        Assert.Equal("1,234,567", en.Number(1_234_567));
        Assert.Equal("12.5", en.Decimal(12.5));
        Assert.Equal("25%", en.Percent(0.25));
        Assert.Equal("$12.69", en.Money(12.69m, "USD"));
        Assert.Equal("EUR 1,500.00", en.Money(1500m, "EUR"));
        Assert.Equal("12.3\u00A0MB", en.Bytes(12_900_000));
        Assert.Equal("512\u00A0bytes", en.Bytes(512));
        Assert.Equal("⁨1:02:05⁩", en.Duration(3725));
        Assert.Equal(new[] { "0.5×", "Normal", "1.5×", "2×" }, new[] { 0.5, 1, 1.5, 2 }.Select(en.Speed));
        Assert.Equal("1080p", en.Quality(1080, 0));
        Assert.Equal("800 kbps", en.Quality(0, 800_000));
        Assert.Equal("1.2K views", en.Views(1234));
        Assert.Equal("Last 28 days", en.Plural("studio.analytics.days", 28));
        foreach (var text in All(en)) Assert.DoesNotMatch("[٠-٩۰-۹]", text);
    }

    [Fact]
    public void Text_arguments_are_left_as_given()
    {
        var ar = new Localizer("ar");
        Assert.Equal("عنوان clip-2026.mp4", ar.Format("studio.upload.titleFor", "clip-2026.mp4"));
    }

    [Fact]
    public void Arabic_joins_with_a_bullet_because_the_middle_dot_reads_as_zero()
    {
        Assert.Equal("\u2068عام\u2069، \u2068١٫٢ ألف مشاهدة\u2069", new Localizer("ar").Join("عام", null, "", new Localizer("ar").Views(1200)));
        Assert.Equal("\u2068Public\u2069 · \u20681.2K views\u2069", new Localizer("en").Join("Public", null, "", new Localizer("en").Views(1200)));
    }

    [Fact]
    public void MixedDirectionPartsStayIsolated()
    {
        // An Arabic channel name in an English line keeps its order and does not pull the number after it into its run.
        // The mark in front keeps the line itself in the interface's order.
        Assert.Equal("\u200E\u2068الأمة الآن\u2069 · \u20681.5K views\u2069", new Localizer("en").Join("الأمة الآن", "1.5K views"));
        // And an English name in an Arabic line.
        Assert.Equal("\u200F\u2068Al Ummah Now\u2069، \u2068١٫٥ ألف مشاهدة\u2069", new Localizer("ar").Join("Al Ummah Now", "١٫٥ ألف مشاهدة"));
    }

    [Fact]
    public void Zero_stats_read_as_a_word_in_arabic()
    {
        Assert.Equal("لا يوجد", new Localizer("ar").Stat(0));
        Assert.Equal("٣١٣٫٥", new Localizer("ar").Stat(313.5, decimals: true));
        Assert.Equal("0", new Localizer("en").Stat(0));
        // Counts from 1,000 are compact (owner 2026-11-21); Arabic numbers are never grouped.
        Assert.Equal("15K", new Localizer("en").Stat(15046));
        Assert.Equal("4.8K", new Localizer("en").Stat(4887));
        Assert.Equal("٤٫٨ ألف", new Localizer("ar").Stat(4887));
        Assert.Equal("٨٨٧", new Localizer("ar").Stat(887));
        Assert.Equal("١٫٢ م", new Localizer("ar").Stat(1_234_567));
        Assert.Equal("١٢٣٤٫٥", new Localizer("ar").Decimal(1234.5));
        Assert.Equal("4,887", new Localizer("en").Number(4887));
        Assert.Equal("٤٨٨٧", new Localizer("ar").Number(4887));
    }

    [Fact]
    public void Title_pattern_examples_use_the_ui_digits()
    {
        Assert.Equal("استخدم {filename} و{n} (١، ٢، ٣…) و{date} لتكوين كل عنوان.", new Localizer("ar").Format("studio.upload.titlePatternHint", 1, 2, 3));
        Assert.Equal("Use {filename}, {n} (1, 2, 3…) and {date} to build each title.", new Localizer("en").Format("studio.upload.titlePatternHint", 1, 2, 3));
    }

    [Fact]
    public void Arabic_strings_have_no_ascii_digits_or_middle_dots()
    {
        foreach (var (key, value) in new Localizer().Bundle("ar"))
        {
            var text = Regex.Replace(value, @"\{\d+\}", "");
            Assert.False(Regex.IsMatch(text, "[0-9]"), key + ": " + value);
            Assert.False(text.Contains('·'), key + ": " + value);
        }
    }

    [Theory]
    [InlineData("٢٠٢٦-١١-١٥ ١٤:٣٠", "2026-11-15 14:30")]
    [InlineData("۱۲۳", "123")]
    [InlineData("١٢٫٥", "12.5")]
    [InlineData("abc 42", "abc 42")]
    [InlineData("", "")]
    public void Typed_digits_are_normalised(string typed, string expected) =>
        Assert.Equal(expected, Localizer.NormalizeDigits(typed));

    [Theory]
    [InlineData("ar", "1.0.0", "\u2066\u202Av1.0.0\u202C\u2069")]
    [InlineData("en", "1.0.0", "\u2066\u202Av1.0.0\u202C\u2069")]
    [InlineData("ar", "1.4.2-preview.3", "\u2066\u202Av1.4.2-preview.3\u202C\u2069")]
    public void A_version_keeps_its_dots(string language, string version, string shown) => Assert.Equal(shown, new Localizer(language).Version(version));

    /// <summary>Allowed outside the Localizer: wire, file, log and media-pipeline formats, never shown to people.</summary>
    private static readonly Dictionary<string, string> NotDisplay = new()
    {
        ["src/AlUmmahNow.App/I18n/Localizer.cs"] = "the shared display formatter",
        ["src/AlUmmahNow.CoreBridge/Logging/Log.cs"] = "log timestamps",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioSources.cs"] = "Markdown character entities of a quotation (as the web writes them)",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioPosts.cs"] = "the posts API's wire format (dates, page and limit)",
        ["src/AlUmmahNow.Studio/Demo/DemoStudioPosts.cs"] = "demo post ids",
        ["src/AlUmmahNow.Studio/Posts/PostComposerViewModel.cs"] = "option and card ids sent to the server",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioApiClient.cs"] = "API query values and ISO dates",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioPlaylists.cs"] = "API query values",
        ["src/AlUmmahNow.CoreBridge/Duplicates/IDuplicatesApi.cs"] = "API query limit on the wire",
        ["src/AlUmmahNow.CoreBridge.Native/Duplicates/CoreDuplicatesApi.cs"] = "ISO-8601 dates passed across Core FFI",
        ["src/AlUmmahNow.CoreBridge.Native/PlaylistSuggest/CorePlaylistSuggestApi.cs"] = "action keys and ISO-8601 dates passed across Core FFI",
        ["src/AlUmmahNow.Studio/Demo/DemoStudioPlaylists.cs"] = "demo paging cursors",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioHttpClient.cs"] = "log message",
        ["src/AlUmmahNow.CoreBridge/Studio/ImportUploads.cs"] = "TUS upload headers",
        ["src/AlUmmahNow.Studio/YoutubeImport/Takeout.cs"] = "the file fingerprint's hash input",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioLive.cs"] = "API ISO dates",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioServices.cs"] = "ISO dates on the wire",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioDashboard.cs"] = "API query values and ISO dates on the wire",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioComments.cs"] = "API query values",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioAnalytics.cs"] = "API query values and ISO dates on the wire",
        ["src/AlUmmahNow.Studio/Demo/DemoStudioAnalytics.cs"] = "demo API pagination cursor",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioProfile.cs"] = "Quran edition id in the request body",
        ["src/AlUmmahNow.CoreBridge/Studio/StudioLayout.cs"] = "search limit and offset on the wire",
        ["src/AlUmmahNow.Studio/Customization/PickerViewModel.cs"] = "the channel list's offset cursor, never shown",
        ["src/AlUmmahNow.CoreBridge/Temporary/HttpViewerSearchClient.cs"] = "the public Search API limit on the wire",
        ["src/AlUmmahNow.CoreBridge/ShortLinks.cs"] = "short-link URL query values on the wire",
        ["src/AlUmmahNow.CoreBridge/Temporary/HttpCatalogClient.cs"] = "API query values",
        ["src/AlUmmahNow.CoreBridge/Temporary/HttpLiveClient.cs"] = "API query values",
        ["src/AlUmmahNow.CoreBridge/Temporary/HttpNotificationsAndEventsClient.cs"] = "API query values",
        ["src/AlUmmahNow.Linux/MprisSession.cs"] = "D-Bus introspection XML",
        ["src/AlUmmahNow.Linux/Program.cs"] = "automation log line",
        ["src/AlUmmahNow.Windows/Program.cs"] = "automation log line",
        ["src/AlUmmahNow.Studio/Demo/DemoBackend.cs"] = "demo API JSON",
        ["src/AlUmmahNow.Studio/Demo/DemoOwnerChannel.cs"] = "demo API JSON (the owner's channel: ids, dates and titles as the API sends them)",
        ["src/AlUmmahNow.Studio/Demo/DemoStudioComments.cs"] = "demo paging cursor",
        ["src/AlUmmahNow.App/Theme/fanous/native/FanousThemes.cs"] = "generated by the shared native theme registry (colour hex, not display)",
        ["src/AlUmmahNow.Studio/Encode/Encoding.cs"] = "GStreamer pipeline",
        ["src/AlUmmahNow.Studio/Encode/RenditionEncoding.cs"] = "GStreamer pipeline",
        ["src/AlUmmahNow.Studio/Live/LivePlaylist.cs"] = "HLS playlists sent to the live server",
        ["src/AlUmmahNow.Studio/Live/LiveSender.cs"] = "segment counters in the resume file",
        ["src/AlUmmahNow.Studio.Linux/GesTimelineRenderer.cs"] = "GStreamer caps",
        ["src/AlUmmahNow.Studio/Engines/CsvWriter.cs"] = "CSV export",
        ["src/AlUmmahNow.Studio/Upload/UploadPlanner.cs"] = "video titles people edit and the server stores",
        ["src/AlUmmahNow.Studio/Upload/UploadedFiles.cs"] = "the upload fingerprint's claim key, written as the server's JSON.stringify writes it",
        ["src/AlUmmahNow.Studio/Upload/Sidecars/DubMedia.cs"] = "canonical BCP-47 tags for the audio tracks API",
        ["src/AlUmmahNow.Studio/Upload/Sidecars/ChapterFile.cs"] = "chapter times in the text the chapters parser reads (as the Tools importer writes it)",
        ["src/AlUmmahNow.Studio/Upload/Sidecars/ImportMetadata.cs"] = "ISO publish dates read from metadata files",
        ["src/AlUmmahNow.Studio/Upload/UploadTemplateFill.cs"] = "upload template variables filled into titles the server stores, as the web fills them ({{date}}, {{hijri_year}} …)",
        ["src/AlUmmahNow.Studio/Videos/BulkRename.cs"] = "bulk-renamed video titles the server stores (web's {n} and {date}, digits as the creator chose)",
        ["src/AlUmmahNow.Studio/Customization/Design/ThemeEngine.cs"] = "theme colour codes (#rrggbb), as the web's theme packages write them",
        ["src/AlUmmahNow.Studio/Customization/Design/PageBlocks.cs"] = "layout entry ids (s-1, s-2 …) as the API stores them",
        ["src/AlUmmahNow.Studio.Linux/DesignView.cs"] = "colour codes (#rrggbb) as the API stores them",
        ["src/AlUmmahNow.Studio.Windows/DesignView.cs"] = "colour codes (#rrggbb) as the API stores them, and the draft's field keys",
    };

    private static readonly Regex Bypass = new(
        @"ToString\((?!""N""\)|""X8""\))\s*""|ToString\(\s*(System\.Globalization\.)?CultureInfo|(?i:string)\.Format\(|new (System\.Globalization\.)?CultureInfo\(|CultureInfo\.(GetCultureInfo|CurrentCulture|CurrentUICulture)|To(Short|Long)(Date|Time)String|StringFormat=|\{[A-Za-z_.]+:(N|P|C|F|D|0|#)|""[^""]*·",
        RegexOptions.Compiled);

    [Fact]
    public void Display_formatting_goes_through_the_localizer()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.*", SearchOption.AllDirectories))
        {
            if (!(file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".xaml", StringComparison.Ordinal))) continue;
            var relative = Path.GetRelativePath(root.FullName, file).Replace('\\', '/');
            if (relative.Contains("/bin/") || relative.Contains("/obj/") || NotDisplay.ContainsKey(relative)) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (Bypass.IsMatch(lines[i])) offenders.Add(relative + ":" + (i + 1) + ": " + lines[i].Trim());
            }
        }

        Assert.True(offenders.Count == 0,
            "Format numbers, dates and times for display with Localizer (Number, Decimal, Percent, Date, DateTime, Duration, Bytes, Money, Format), and join values with Localizer.Join, not \" · \":\n"
            + string.Join("\n", offenders));
    }
}
