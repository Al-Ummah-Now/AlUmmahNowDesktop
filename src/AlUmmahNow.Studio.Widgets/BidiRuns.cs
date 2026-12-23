namespace AlUmmahNow.Studio.Widgets.Drawing;

/// <summary>One stretch of a line in one direction. <see cref="Start"/> and <see cref="Length"/> are into the text as stored.</summary>
internal readonly record struct TextRun(int Start, int Length, bool RightToLeft);

/// <summary>
/// The order a single line of Arabic or English is drawn in, left to right: the Unicode bidirectional algorithm (UAX 9) with the
/// isolates the app's formatters put around numbers, names and titles, and without embeddings. The widgets draw their own text
/// on a transparent window, where Windows does not lay it out.
/// </summary>
internal static class BidiRuns
{
    private enum Kind { L, R, EN, AN, ES, ET, CS, Neutral }

    private const char FirstStrong = '\u2068', LeftToRight = '\u2066', RightToLeft = '\u2067', End = '\u2069';

    /// <summary>What stands for an isolate in the line around it: a neutral character.</summary>
    private const char Object = '\uFFFC';

    /// <summary>The runs of a line from left to right. The isolates' own marks are in none of them.</summary>
    public static List<TextRun> Order(string text, bool rightToLeft)
    {
        var runs = new List<TextRun>();
        Order(text, 0, text.Length, rightToLeft, runs);
        return runs;
    }

    private static void Order(string text, int from, int to, bool rightToLeft, List<TextRun> runs)
    {
        // Each character of this level, or an isolate as one of them with what is inside it
        var units = new List<(int Start, int Length, bool? Inner)>();
        var line = new System.Text.StringBuilder(to - from);
        for (var i = from; i < to; i++)
        {
            if (text[i] == End) continue;
            if (text[i] is not (FirstStrong or LeftToRight or RightToLeft))
            {
                units.Add((i, 1, null));
                line.Append(text[i]);
                continue;
            }

            var (close, depth) = (i + 1, 1);
            for (; close < to; close++)
            {
                if (text[close] is FirstStrong or LeftToRight or RightToLeft) depth++;
                else if (text[close] == End && --depth == 0) break;
            }

            units.Add((i + 1, close - i - 1, text[i] == RightToLeft || (text[i] == FirstStrong && ReadsRightToLeft(text.AsSpan(i + 1, close - i - 1)))));
            line.Append(Object);
            i = close;
        }

        foreach (var run in Level(line.ToString(), rightToLeft))
        {
            var pieces = new List<(int Start, int Length, bool? Inner)>();
            for (var i = run.Start; i < run.Start + run.Length; i++)
            {
                if (units[i].Inner == null && pieces.Count > 0 && pieces[^1] is { Inner: null } last && last.Start + last.Length == units[i].Start) pieces[^1] = last with { Length = last.Length + 1 };
                else pieces.Add(units[i]);
            }

            if (run.RightToLeft) pieces.Reverse();
            foreach (var piece in pieces)
            {
                if (piece.Inner is { } inner) Order(text, piece.Start, piece.Start + piece.Length, inner, runs);
                else runs.Add(new TextRun(piece.Start, piece.Length, run.RightToLeft));
            }
        }
    }

    /// <summary>By the first strong letter; without one, left to right.</summary>
    internal static bool ReadsRightToLeft(ReadOnlySpan<char> text)
    {
        var depth = 0;
        foreach (var c in text)
        {
            if (c is FirstStrong or LeftToRight or RightToLeft) depth++;
            else if (c == End) depth--;
            else if (depth == 0 && Classify(c) is Kind.L or Kind.R) return Classify(c) == Kind.R;
        }

        return false;
    }

    private static List<TextRun> Level(string text, bool rightToLeft)
    {
        var n = text.Length;
        if (n == 0) return [];
        var kinds = new Kind[n];
        var embedding = rightToLeft ? Kind.R : Kind.L;
        var strong = embedding;
        var arabic = false;
        for (var i = 0; i < n; i++)
        {
            var kind = Classify(text[i]);
            // A mark takes the kind of the letter it sits on (W1)
            if (IsMark(text[i])) kind = i > 0 ? kinds[i - 1] : embedding;
            if (kind is Kind.L or Kind.R) { strong = kind; arabic = kind == Kind.R; }
            // W2: a Western digit after Arabic letters counts as an Arabic number; W7: after Latin ones it is part of them
            else if (kind == Kind.EN) kind = arabic ? Kind.AN : strong == Kind.L ? Kind.L : Kind.EN;
            kinds[i] = kind;
        }
        // W4: one separator between two digits of a kind belongs to the number («١٢٫٥», "2:05")
        for (var i = 1; i < n - 1; i++)
        {
            if (kinds[i] == Kind.CS && kinds[i - 1] == kinds[i + 1] && kinds[i - 1] is Kind.EN or Kind.AN) kinds[i] = kinds[i - 1];
            else if (kinds[i] == Kind.ES && kinds[i - 1] == Kind.EN && kinds[i + 1] == Kind.EN) kinds[i] = Kind.EN;
        }
        // W5: a percent or currency sign beside a Western number belongs to it
        for (var i = 0; i < n; i++)
        {
            if (kinds[i] != Kind.ET) continue;
            var end = i;
            while (end < n && kinds[end] == Kind.ET) end++;
            var number = (i > 0 && kinds[i - 1] == Kind.EN) || (end < n && kinds[end] == Kind.EN);
            for (var k = i; k < end; k++) kinds[k] = number ? Kind.EN : Kind.Neutral;
            i = end - 1;
        }
        // N1, N2: what is left takes the direction both its sides agree on, else the line's
        for (var i = 0; i < n; i++)
        {
            if (kinds[i] is not (Kind.CS or Kind.ES or Kind.Neutral)) continue;
            var end = i;
            while (end < n && kinds[end] is Kind.CS or Kind.ES or Kind.Neutral) end++;
            var before = i == 0 ? embedding : Side(kinds[i - 1]);
            var after = end == n ? embedding : Side(kinds[end]);
            for (var k = i; k < end; k++) kinds[k] = before == after ? before : embedding;
            i = end - 1;
        }

        var levels = new int[n];
        for (var i = 0; i < n; i++)
            levels[i] = rightToLeft ? (kinds[i] == Kind.R ? 1 : 2) : kinds[i] switch { Kind.L => 0, Kind.R => 1, _ => 2 };
        var runs = new List<(TextRun Run, int Level)>();
        for (var i = 0; i < n;)
        {
            var end = i;
            while (end < n && levels[end] == levels[i]) end++;
            runs.Add((new TextRun(i, end - i, levels[i] % 2 == 1), levels[i]));
            i = end;
        }
        // L2: from the highest level down, every stretch at that level or above turns round
        for (var level = 2; level >= 1; level--)
            for (var i = 0; i < runs.Count;)
            {
                var end = i;
                while (end < runs.Count && runs[end].Level >= level) end++;
                if (end > i) runs.Reverse(i, end - i);
                i = Math.Max(end, i + 1);
            }
        return runs.ConvertAll(r => r.Run);
    }

    // Numbers count as right to left beside neutral text (N1)
    private static Kind Side(Kind kind) => kind == Kind.L ? Kind.L : Kind.R;

    private static bool IsMark(char c) => char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.EnclosingMark;

    private static Kind Classify(char c) => c switch
    {
        >= '0' and <= '9' => Kind.EN,
        >= '\u0660' and <= '\u0669' or '\u066B' or '\u066C' => Kind.AN,
        '\u200E' => Kind.L,
        '\u200F' => Kind.R,
        '+' or '-' or '\u2212' => Kind.ES,
        '%' or '\u066A' or '$' or '€' or '£' or '°' => Kind.ET,
        ',' or '.' or ':' or '/' or '\u060C' or '\u00A0' => Kind.CS,
        _ when IsArabic(c) => Kind.R,
        _ when char.IsLetter(c) => Kind.L,
        _ => Kind.Neutral,
    };

    private static bool IsArabic(char c) =>
        c is (>= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC') && char.IsLetter(c);
}
