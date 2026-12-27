using System;
using System.Collections.Generic;
using System.Linq;

namespace AlUmmahNow.App.Media
{
    /// <summary>Part of a cue's text, as offsets into it.</summary>
    public readonly struct TextRun
    {
        public TextRun(int start, int end)
        {
            Start = start;
            End = end;
        }

        public int Start { get; }
        public int End { get; }
    }

    /// <summary>A piece of the caption on screen, and whether the vowel marks font draws it.</summary>
    public sealed record CaptionPart(string Text, bool HasVowelMarks);

    /// <summary>
    /// Where the caption font "With vowel marks" may draw.
    /// <para>
    /// The font (Tashkeel Captions) adds vowel marks to plain Arabic as it draws it, and sometimes gets one wrong. In Quran
    /// text a wrong mark is serious, so Quran text never reaches the font: these runs say which parts of a cue it draws, and
    /// everything else keeps the usual caption font, with exactly the marks in the text.
    /// </para>
    /// <para>
    /// Quran text in a cue is what stands between the Quran brackets ﴿ ﴾, as recognized verses are served, with the reference
    /// that follows. A bracket left open runs on into the next cues until it closes; one that never closes runs to the end of
    /// its cue. It is the whole cue when the cue is credited to Quran Foundation or written with the Quran's own signs but has
    /// no brackets, or when its first bracket closes text that was never opened.
    /// </para>
    /// The same rule and the same test lines are in the website (caption-vowel-marks.ts) and the other apps.
    /// </summary>
    public static class CaptionVowelMarks
    {
        private const char Open = '\uFD3F';
        private const char Close = '\uFD3E';

        public static bool IsArabic(string? language) =>
            string.Equals(language?.Split('-', '_')[0], "ar", StringComparison.OrdinalIgnoreCase);

        /// <summary>The cues of a track with the runs the font may draw; none in a track that is not Arabic.</summary>
        public static IReadOnlyList<Cue> Mark(IReadOnlyList<Cue> cues, string? language)
        {
            if (!IsArabic(language)) return cues;
            var reader = new Reader(cues.Count - 1 - cues.Reverse().TakeWhile(c => c.Text.IndexOf(Close) < 0).Count());
            return cues.Select((cue, index) =>
            {
                var credit = QuranCaptionCredit.SplitQuranCredit(cue.Text);
                return new Cue(cue.Start, cue.End, cue.Text, reader.Read(index, credit.Text, credit.Credited));
            }).ToList();
        }

        /// <summary>The caption cut into the parts the font draws and those it does not.</summary>
        public static IReadOnlyList<CaptionPart> Parts(string caption, IReadOnlyList<TextRun> runs)
        {
            var parts = new List<CaptionPart>();
            void Add(int start, int end, bool marked)
            {
                if (end > start) parts.Add(new CaptionPart(caption.Substring(start, end - start), marked));
            }

            var at = 0;
            foreach (var run in runs)
            {
                Add(at, run.Start, false);
                Add(run.Start, run.End, true);
                at = run.End;
            }

            Add(at, caption.Length, false);
            return parts;
        }

        /// <summary>Reads the cues in order.</summary>
        private sealed class Reader
        {
            // The last cue that closes a bracket: one left open after it never closes
            private readonly int _lastClose;
            private bool _open;

            public Reader(int lastClose) => _lastClose = lastClose;

            public IReadOnlyList<TextRun> Read(int index, string text, bool credited)
            {
                var first = text.IndexOfAny(new[] { Open, Close });
                if (first < 0 && !_open && (credited || text.Any(IsQuranSign))) return Array.Empty<TextRun>();
                var isReversed = !_open && first >= 0 && text[first] == Close;
                var runs = new List<TextRun>();
                var at = 0;
                while (at < text.Length)
                {
                    var next = text.IndexOf(_open ? Close : Open, at);
                    var end = next < 0 ? text.Length : next;
                    if (!_open) AddArabic(runs, text, at, end);
                    if (next < 0) break;
                    at = _open ? EndOfReference(text, next + 1) : next + 1;
                    _open = !_open;
                }

                if (index >= _lastClose) _open = false;
                // Signs of the Quran outside the brackets too: which words they belong to is not known
                var isUnsure = isReversed || runs.Any(run => text.Substring(run.Start, run.End - run.Start).Any(IsQuranSign));
                return isUnsure ? Array.Empty<TextRun>() : runs;
            }
        }

        /// <summary>Signs only the Quran's own spelling has: pause marks, small letters, alef wasla, open tanween.</summary>
        private static bool IsQuranSign(char c) => c is (>= '\u06D6' and <= '\u06ED') or '\u0671' or (>= '\u08F0' and <= '\u08F3');

        private static bool IsArabicLetter(char c) =>
            c is (>= '\u0620' and <= '\u063F') or (>= '\u0641' and <= '\u064A') or (>= '\u066E' and <= '\u0670') or (>= '\u0672' and <= '\u06D3');

        /// <summary>Other scripts and digits keep the caption's own font.</summary>
        private static bool IsOther(char c) =>
            c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or (>= '\u00C0' and <= '\u024F') or '<' or '>' or '&';

        private static void AddArabic(List<TextRun> runs, string text, int from, int to)
        {
            var start = from;
            for (var i = from; i <= to; i++)
            {
                if (i < to && !IsOther(text[i])) continue;
                var end = i;
                while (start < end && char.IsWhiteSpace(text[start])) start++;
                while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
                if (text.Substring(start, end - start).Any(IsArabicLetter)) runs.Add(new TextRun(start, end));
                start = i + 1;
            }
        }

        /// <summary>The end of the <c>(…)</c> or <c>[…]</c> that follows a verse, or <paramref name="from"/> when there is none.</summary>
        private static int EndOfReference(string text, int from)
        {
            var start = from;
            while (start < text.Length && (text[start] == ' ' || text[start] == '\t')) start++;
            if (start >= text.Length || text[start] is not ('(' or '[')) return from;
            var close = text[start] == '(' ? ')' : ']';
            var end = text.IndexOfAny(new[] { text[start], close, '\n' }, start + 1);
            return end >= 0 && text[end] == close ? end + 1 : from;
        }
    }
}
