using AlUmmahNow.Studio.Widgets;
using AlUmmahNow.Studio.Widgets.Drawing;
using SkiaSharp;
using Xunit;

namespace AlUmmahNow.Studio.Tests.Widgets;

/// <summary>The stars and bands behind a widget. Their pictures, close-ups too, are among those of <see cref="WidgetFrames"/>.</summary>
public sealed class WidgetPatternTests
{
    public static TheoryData<WidgetSize, bool> Panels()
    {
        var panels = new TheoryData<WidgetSize, bool>();
        foreach (var size in Enum.GetValues<WidgetSize>())
        {
            panels.Add(size, false);
            panels.Add(size, true);
        }

        return panels;
    }

    private static SKBitmap Draw(WidgetSize size, bool mirrored, float scale = 2, params SKRect[] words)
    {
        var (width, height) = WidgetPlacer.SizeOf(size);
        var picture = new SKBitmap((int)(width * scale), (int)(height * scale), SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(picture);
        canvas.Clear();
        canvas.Scale(scale);
        WidgetPattern.Paint(canvas, width, height, mirrored, SKColors.Black, words);
        return picture;
    }

    private static double Ink(SKBitmap picture, SKRectI area)
    {
        var sum = 0d;
        for (var y = area.Top; y < area.Bottom; y++)
            for (var x = area.Left; x < area.Right; x++) sum += picture.GetPixel(x, y).Alpha;
        return sum / 255 / area.Width / area.Height;
    }

    [Theory]
    [MemberData(nameof(Panels))]
    public void The_shapes_are_made_once_for_a_size(WidgetSize size, bool mirrored)
    {
        var (width, height) = WidgetPlacer.SizeOf(size);
        var first = WidgetPattern.Of(width, height, mirrored);
        Draw(size, mirrored).Dispose();
        Assert.Same(first, WidgetPattern.Of(width, height, mirrored));
        Assert.False(first.Bands.IsEmpty);
        Assert.False(first.Gaps.IsEmpty);
        Assert.False(first.Stars.IsEmpty);
    }

    /// <summary>
    /// The bands are what is left of a wide pen when a narrower one has gone over the same lines: nothing is drawn along the
    /// middle of a line, crossings included, and both edges are there.
    /// </summary>
    [Theory]
    [MemberData(nameof(Panels))]
    public void Bands_are_two_lines_that_open_into_each_other(WidgetSize size, bool mirrored)
    {
        var (width, height) = WidgetPlacer.SizeOf(size);
        var shapes = WidgetPattern.Of(width, height, mirrored);
        bool Drawn(float x, float y) => shapes.Bands.Contains(x, y) && !shapes.Gaps.Contains(x, y);
        var (edges, middles) = (0, 0);
        // Every fifth line: over the periods that is each of the 24 kinds
        foreach (var (from, to) in WidgetPattern.LinesOf(width, height, mirrored).Where((_, i) => i % 5 == 0))
        {
            var length = SKPoint.Distance(from, to);
            var (dx, dy) = ((to.X - from.X) / length, (to.Y - from.Y) / length);
            for (var part = 0; part <= 8; part++)
            {
                var at = new SKPoint(from.X + (to.X - from.X) * part / 8, from.Y + (to.Y - from.Y) * part / 8);
                Assert.False(Drawn(at.X, at.Y), $"a line's own middle is drawn at {at}");
                middles++;
                if (Drawn(at.X - dy * 1.85f, at.Y + dx * 1.85f)) edges++;
                if (Drawn(at.X + dy * 1.85f, at.Y - dx * 1.85f)) edges++;
            }
        }

        // Where bands meet an edge gives way to the other band's gap
        Assert.InRange(edges / (2d * middles), 0.6, 0.99);
    }

    [Theory]
    [MemberData(nameof(Panels))]
    public void It_is_strongest_in_the_far_corner_and_gone_before_the_name(WidgetSize size, bool mirrored)
    {
        using var picture = Draw(size, mirrored);
        SKRectI Column(int fromFar, int wide) => SKRectI.Create(mirrored ? fromFar : picture.Width - fromFar - wide, 0, wide, 208);
        var (corner, half) = (Ink(picture, Column(0, 104)), Ink(picture, Column(size == WidgetSize.Small ? 208 : 312, 104)));
        Assert.True(corner > 0.08, $"{corner}");
        Assert.True(half < corner && half > 0.01, $"{half} against {corner}");
        Assert.Equal(0, Ink(picture, Column(picture.Width - 20, 20)));
    }

    [Theory]
    [MemberData(nameof(Panels))]
    public void In_a_language_read_from_the_right_it_is_the_mirror_image(WidgetSize size, bool mirrored)
    {
        using var one = Draw(size, mirrored);
        using var other = Draw(size, !mirrored);
        for (var y = 0; y < one.Height; y += 7)
            for (var x = 0; x < one.Width; x += 5)
                Assert.InRange(one.GetPixel(x, y).Alpha - other.GetPixel(one.Width - 1 - x, y).Alpha, -16, 16);
    }

    [Fact]
    public void It_is_quieter_behind_words_and_only_there()
    {
        var word = new SKRect(340, 20, 442, 36);
        var inside = new SKRectI(690, 44, 880, 70);
        var outside = new SKRectI(690, 110, 880, 200);
        using var plain = Draw(WidgetSize.Medium, false);
        using var written = Draw(WidgetSize.Medium, false, 2, word);
        // Two pieces of a line that touch are no quieter than one
        using var twice = Draw(WidgetSize.Medium, false, 2, word, word);
        Assert.InRange(Ink(written, inside) / Ink(plain, inside), 0.15, 0.3);
        Assert.Equal(Ink(written, inside), Ink(twice, inside), 3);
        Assert.Equal(Ink(plain, outside), Ink(written, outside), 6);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Words_are_readable_over_its_lines_on_any_wallpaper(bool dark)
    {
        for (var opacity = WidgetBoard.LeastOpacity; opacity <= 100; opacity += 5)
        {
            var palette = WidgetPalette.Of(dark, opacity / 100f);
            // The hardest there are, as in WidgetDrawingTests, and a letter as if all of it lay on a line. The lines are hardly a
            // pixel wide, so what is around them, which WidgetDrawingTests holds to 4.5, is most of what a letter stands on
            var panel = WidgetPalette.Mix(dark ? SKColors.White : SKColors.Black, palette.Surface, opacity / 100f);
            var line = WidgetPalette.Mix(panel, palette.Motif, WidgetPattern.InkBehindWords);
            foreach (var ink in new[] { palette.Text, palette.TextSecondary, palette.TextMuted, palette.Success, palette.Error })
                Assert.True(WidgetDrawingTests.Contrast(ink, line) >= (opacity == 100 ? 4.5 : 3.5), $"{ink} on a line at {opacity}%: {WidgetDrawingTests.Contrast(ink, line):0.00}");
        }
    }
}
