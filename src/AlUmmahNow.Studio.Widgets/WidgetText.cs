using System.Text;
using HarfBuzzSharp;
using SkiaSharp;

namespace AlUmmahNow.Studio.Widgets.Drawing;

public enum TextWeight
{
    Regular,
    Medium,
    SemiBold,
}

/// <summary>
/// Shapes and draws one line of text in IBM Plex Sans Arabic, which carries Latin and Arabic alike: HarfBuzz joins the Arabic
/// letters, <see cref="BidiRuns"/> orders the line. A title may have letters it has not (Chinese, an emoji): those come from a
/// font of the computer. Used from the widgets' own thread and from the app's.
/// </summary>
public static class WidgetText
{
    private const string Cut = "…";

    private sealed record Face(SKTypeface Typeface, Font Font, int UnitsPerEm);

    /// <summary>One shaped line, ready to draw at any place.</summary>
    public sealed class Line
    {
        private readonly List<(object Face, List<ushort> Glyphs, List<SKPoint> At)> _parts;
        private readonly float _size;

        internal Line(List<(object Face, List<ushort> Glyphs, List<SKPoint> At)> parts, float width, float size) => (_parts, Width, _size) = (parts, width, size);

        public float Width { get; }

        public void Draw(SKCanvas canvas, float left, float baseline, SKPaint paint)
        {
            foreach (var (face, glyphs, at) in _parts)
            {
                // Greyscale edges: the coloured ones of ClearType need an opaque background, which these windows do not have
                using var font = new SKFont(((Face)face).Typeface, _size) { Edging = SKFontEdging.Antialias, Subpixel = true, Hinting = SKFontHinting.None };
                using var builder = new SKTextBlobBuilder();
                builder.AddPositionedRun(glyphs.ToArray(), font, at.ToArray());
                using var blob = builder.Build();
                if (blob is not null) canvas.DrawText(blob, left, baseline, paint);
            }
        }
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<TextWeight, Face> Own = [];
    private static readonly Dictionary<string, Face> Others = [];
    private static readonly Dictionary<(int Letter, TextWeight Weight), Face> Found = [];

    public static Line Shape(string text, float size, TextWeight weight, bool rightToLeft)
    {
        lock (Gate)
        {
            var parts = new List<(object Face, List<ushort> Glyphs, List<SKPoint> At)>();
            var x = 0f;
            foreach (var run in BidiRuns.Order(text, rightToLeft))
            {
                foreach (var (face, start, length) in ByFace(text, run, weight))
                {
                    using var buffer = new HarfBuzzSharp.Buffer();
                    buffer.AddUtf16(text, start, length);
                    buffer.GuessSegmentProperties();
                    buffer.Direction = run.RightToLeft ? Direction.RightToLeft : Direction.LeftToRight;
                    face.Font.Shape(buffer);
                    var scale = size / face.UnitsPerEm;
                    var infos = buffer.GlyphInfos;
                    var positions = buffer.GlyphPositions;
                    if (parts.Count == 0 || !ReferenceEquals(parts[^1].Face, face)) parts.Add((face, [], []));
                    for (var i = 0; i < infos.Length; i++)
                    {
                        parts[^1].Glyphs.Add((ushort)infos[i].Codepoint);
                        parts[^1].At.Add(new SKPoint(x + positions[i].XOffset * scale, -positions[i].YOffset * scale));
                        x += positions[i].XAdvance * scale;
                    }
                }
            }

            return new Line(parts, x, size);
        }
    }

    public static float Width(string text, float size, TextWeight weight) => Shape(text, size, weight, false).Width;

    /// <summary>A name as its own isolate, so it reads in its own direction whatever the line around it does.</summary>
    public static string Alone(string text) => (BidiRuns.ReadsRightToLeft(text) ? '\u2067' : '\u2066') + text + '\u2069';

    /// <summary>The text on one line, cut with "…" where it is too long.</summary>
    public static string Fit(string text, float size, TextWeight weight, float width)
    {
        if (Width(text, size, weight) <= width) return text;
        var plain = Plain(text);
        var ends = StringInfoEnds(plain);
        var (low, high) = (0, ends.Count - 1);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (Width(Alone(plain[..ends[middle]].TrimEnd() + Cut), size, weight) <= width) low = middle;
            else high = middle - 1;
        }

        return Alone(plain[..ends[low]].TrimEnd() + Cut);
    }

    /// <summary>
    /// The text on as few lines as it needs, up to <paramref name="most"/>, of about the same length: no word is left alone on the
    /// last. What does not fit even so ends in "…".
    /// </summary>
    public static List<string> Wrap(string text, float size, TextWeight weight, float width, int most)
    {
        var plain = Plain(text);
        var rightToLeft = BidiRuns.ReadsRightToLeft(plain);
        var lines = Fill(plain, size, weight, width, most);
        for (var narrower = width - 6; lines.Count > 1 && narrower > width / 2; narrower -= 6)
        {
            var tried = Fill(plain, size, weight, narrower, most);
            if (tried.Count > lines.Count || tried.Any(l => Width(l, size, weight) > narrower)) break;
            lines = tried;
        }

        // Each line reads as the whole text does, whatever word it begins with
        return lines.ConvertAll(l => (rightToLeft ? '\u2067' : '\u2066') + Plain(Fit(l, size, weight, width)) + '\u2069');
    }

    private static List<string> Fill(string text, float size, TextWeight weight, float width, int most)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var longer = line.Length == 0 ? word : line + " " + word;
            if (line.Length == 0 || lines.Count == most - 1 || Width(longer, size, weight) <= width) line = longer;
            else
            {
                lines.Add(line);
                line = word;
            }
        }

        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    private static string Plain(string text) => text.Any(IsIsolate) ? string.Concat(text.Where(c => !IsIsolate(c))) : text;

    private static bool IsIsolate(char c) => c is >= '\u2066' and <= '\u2069';

    /// <summary>Where the text may be cut: never inside a letter with its marks, or an emoji.</summary>
    private static List<int> StringInfoEnds(string text)
    {
        var ends = new List<int> { 0 };
        while (ends[^1] < text.Length) ends.Add(ends[^1] + System.Globalization.StringInfo.GetNextTextElementLength(text, ends[^1]));
        return ends;
    }

    // ---- Fonts ----

    /// <summary>A run cut where another font takes over; the pieces are in the order they are drawn, left to right.</summary>
    private static List<(Face Face, int Start, int Length)> ByFace(string text, TextRun run, TextWeight weight)
    {
        var own = FaceOf(weight);
        var pieces = new List<(Face Face, int Start, int Length)>();
        for (var i = run.Start; i < run.Start + run.Length;)
        {
            var rune = Rune.TryGetRuneAt(text, i, out var read) ? read : Rune.ReplacementChar;
            var length = rune == Rune.ReplacementChar ? 1 : rune.Utf16SequenceLength;
            var follows = pieces.Count > 0 && (Rune.IsWhiteSpace(rune) || Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.EnclosingMark or System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.ModifierSymbol);
            var face = follows ? pieces[^1].Face : own.Typeface.ContainsGlyph(rune.Value) ? own : Other(rune.Value, weight) ?? own;
            if (pieces.Count > 0 && ReferenceEquals(pieces[^1].Face, face)) pieces[^1] = (face, pieces[^1].Start, pieces[^1].Length + length);
            else pieces.Add((face, i, length));
            i += length;
        }

        if (run.RightToLeft) pieces.Reverse();
        return pieces;
    }

    private static Face? Other(int letter, TextWeight weight)
    {
        if (Found.TryGetValue((letter, weight), out var known)) return known;
        var style = new SKFontStyle(weight == TextWeight.SemiBold ? SKFontStyleWeight.SemiBold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        if (SKFontManager.Default.MatchCharacter(null, style, null, letter) is not { } typeface) return null;
        var name = typeface.FamilyName + "/" + typeface.FontWeight;
        if (!Others.TryGetValue(name, out var face))
        {
            using var stream = typeface.OpenStream(out var index);
            if (stream is null || stream.Length <= 0) return null;
            var bytes = new byte[stream.Length];
            stream.Read(bytes, bytes.Length);
            Others[name] = face = Load(typeface, bytes, index);
        }

        return Found[(letter, weight)] = face;
    }

    private static Face FaceOf(TextWeight weight)
    {
        if (Own.TryGetValue(weight, out var known)) return known;
        var name = $"widgets/IBMPlexSansArabic-{weight}.ttf";
        using var stream = typeof(WidgetText).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("missing resource " + name);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var bytes = copy.ToArray();
        return Own[weight] = Load(SKTypeface.FromData(SKData.CreateCopy(bytes)), bytes, 0);
    }

    private static Face Load(SKTypeface typeface, byte[] bytes, int index)
    {
        // HarfBuzz reads the file for as long as the program runs: it gets a copy that no garbage collection moves
        var copy = System.Runtime.InteropServices.Marshal.AllocHGlobal(bytes.Length);
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, copy, bytes.Length);
        using var blob = new Blob(copy, bytes.Length, MemoryMode.ReadOnly);
        var font = new Font(new HarfBuzzSharp.Face(blob, index));
        font.SetScale(typeface.UnitsPerEm, typeface.UnitsPerEm);
        font.SetFunctionsOpenType();
        return new Face(typeface, font, typeface.UnitsPerEm);
    }
}
