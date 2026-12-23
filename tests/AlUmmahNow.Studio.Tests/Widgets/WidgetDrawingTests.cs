using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Widgets;
using AlUmmahNow.Studio.Widgets.Drawing;
using SkiaSharp;
using Xunit;

namespace AlUmmahNow.Studio.Tests.Widgets;

public class WidgetDrawingTests
{
    /// <summary>The line as the eye meets it from left to right, right-to-left stretches turned round.</summary>
    private static string Seen(string text, bool rightToLeft) =>
        string.Concat(BidiRuns.Order(text, rightToLeft).Select(r => r.RightToLeft ? string.Concat(text.Substring(r.Start, r.Length).Reverse()) : text.Substring(r.Start, r.Length)));

    [Theory]
    [InlineData("Today: 43", false, "Today: 43")]
    [InlineData("اليوم: ٤٣", true, "٤٣ :مويلا")]
    [InlineData("٢٨٫٥ ألف في ٧ أيام", true, "مايأ ٧ يف فلأ ٢٨٫٥")]
    [InlineData("آخر 30 يوم", true, "موي 30 رخآ")]
    [InlineData("(قطر)", true, ")رطق(")]
    [InlineData("\u2068+١٢٪\u2069 عن", true, "نع +١٢٪")]
    [InlineData("مدة \u2068٤:٤٩\u2069، \u2068Noor Channel\u2069", true, "Noor Channel ،٤:٤٩ ةدم")]
    [InlineData("\u2068قناة النور\u2069 · 5 days", false, "رونلا ةانق · 5 days")]
    [InlineData("a \u2067اب \u2066cd\u2069 ج\u2069 e", false, "a ج cd با e")]
    public void A_line_is_ordered_as_it_is_read(string text, bool rightToLeft, string seen) => Assert.Equal(seen, Seen(text, rightToLeft));

    [Theory]
    [InlineData("")]
    [InlineData("٪")]
    [InlineData("a١b")]
    [InlineData("\u2068")]
    [InlineData("\u2069x\u2068y")]
    public void Every_letter_is_drawn_once(string text)
    {
        foreach (var rightToLeft in new[] { true, false })
            Assert.Equal(Enumerable.Range(0, text.Length).Where(i => text[i] is < '\u2066' or > '\u2069'), BidiRuns.Order(text, rightToLeft).SelectMany(r => Enumerable.Range(r.Start, r.Length)).Order());
    }

    [Theory]
    [InlineData("1")]
    [InlineData("٢")]
    public void The_number_of_a_screen_is_large_and_in_its_middle(string number)
    {
        var tall = WidgetScreenTests.Monitor("tall", -1080, -300, 1080, 1920, 1.5);
        var box = ScreenNumberPainter.Place(tall);
        Assert.Equal((420, 420, -540, 660), (box.Width, box.Height, box.X + box.Width / 2, box.Y + box.Height / 2));
        using var surface = SKSurface.Create(new SKImageInfo(box.Width, box.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        ScreenNumberPainter.Paint(surface.Canvas, number, box.Width);
        using var image = surface.Snapshot();
        using var pixels = SKBitmap.FromImage(image);
        var ink = WidgetPalette.Night.Text;
        var drawn = Enumerable.Range(0, box.Width * box.Height).Select(i => (X: i % box.Width, Y: i / box.Width)).Where(p => pixels.GetPixel(p.X, p.Y) == ink).ToList();
        Assert.InRange((drawn.Min(p => p.X) + drawn.Max(p => p.X)) / 2, 170, 250);
        Assert.InRange((drawn.Min(p => p.Y) + drawn.Max(p => p.Y)) / 2, 170, 250);
        Assert.InRange(drawn.Max(p => p.Y) - drawn.Min(p => p.Y), 120, 260);
    }

    [Fact]
    public void Arabic_letters_are_joined() =>
        Assert.True(WidgetText.Width("سنسن", 20, TextWeight.Regular) < "سنسن".Sum(c => WidgetText.Width(c.ToString(), 20, TextWeight.Regular)));

    [Fact]
    public void Text_that_is_too_long_ends_in_dots_within_its_room()
    {
        foreach (var text in new[] { "A title that goes on for much longer than there is room", "عنوان طويل جدًا لا يتسع له المكان المتاح في هذه الأداة", new string('x', 90) })
        {
            var cut = WidgetText.Fit(text, 15, TextWeight.Medium, 180);
            Assert.Contains("…", cut);
            Assert.True(WidgetText.Width(cut, 15, TextWeight.Medium) <= 180);
            var lines = WidgetText.Wrap(text, 15, TextWeight.Medium, 120, 2);
            Assert.InRange(lines.Count, 1, 2);
            Assert.All(lines, line => Assert.True(WidgetText.Width(line, 15, TextWeight.Medium) <= 120));
        }

        Assert.Equal("Short", WidgetText.Fit("Short", 15, TextWeight.Medium, 180));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Text_is_readable_over_any_wallpaper_at_every_opacity(bool dark)
    {
        for (var opacity = WidgetBoard.LeastOpacity; opacity <= 100; opacity += 5)
        {
            var palette = WidgetPalette.Of(dark, opacity / 100f);
            // The hardest there are: plain white behind the dark panel, plain black behind the light one
            var panel = WidgetPalette.Mix(dark ? SKColors.White : SKColors.Black, palette.Surface, opacity / 100f);
            foreach (var ink in new[] { palette.Text, palette.TextSecondary, palette.TextMuted, palette.Success, palette.Error })
                Assert.True(Contrast(ink, panel) >= 4.5, $"{ink} on a panel of {opacity}%");
            Assert.True(Contrast(dark ? palette.Glow : palette.Accent, panel) >= 3, $"the chart on a panel of {opacity}%");
        }

        Assert.True(Contrast(WidgetPalette.Of(dark, 1).OnLive, WidgetPalette.Of(dark, 1).Live) >= 4.5);
    }

    internal static double Contrast(SKColor a, SKColor b)
    {
        var (x, y) = (Light(a), Light(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        static double Light(SKColor c) => 0.2126 * Linear(c.Red) + 0.7152 * Linear(c.Green) + 0.0722 * Linear(c.Blue);
        static double Linear(byte v) => v / 255.0 is <= 0.04045 and var low ? low / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void What_can_be_pressed_is_on_the_panel_and_does_not_overlap(string language)
    {
        var l = new Localizer(language);
        var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var snapshots = new[] { WidgetSample.Snapshot(l, CoreBridge.Studio.AnalyticsRangePreset.Days28, now, TimeZoneInfo.Utc) }
            .Concat(Enum.GetValues<WidgetProblem>().Where(p => p != WidgetProblem.None).Select(p => new WidgetSnapshot { Problem = p })).ToList();
        foreach (var (snapshot, several) in snapshots.SelectMany(s => new[] { (s, false), (s, true) }))
            foreach (var kind in Enum.GetValues<WidgetKind>())
                foreach (var size in WidgetBoard.SizesOf(kind))
                {
                    var (width, height) = WidgetPlacer.SizeOf(size);
                    var targets = WidgetPainter.Targets(WidgetFaces.Of(kind, size, snapshot, l, now, several: several), tools: true);
                    Assert.True(targets.Count >= 3);
                    for (var i = 0; i < targets.Count; i++)
                    {
                        Assert.True(new SKRect(0, 0, width, height).Contains(targets[i].Area), $"{kind} {size} {targets[i]}");
                        for (var k = 0; k < i; k++) Assert.False(targets[i].Area.IntersectsWith(targets[k].Area), $"{kind} {size} {targets[i]} {targets[k]}");
                    }
                }
    }
}
