using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AlUmmahNow.CoreBridge.Studio
{
    public enum TagProblem
    {
        None,

        /// <summary>A tag in the box is over <see cref="TagRules.MaxLength"/>.</summary>
        TooLong,

        /// <summary>There is no room for the tags in the box (<see cref="TagRules.MaxCount"/>).</summary>
        TooMany,
    }

    /// <summary>
    /// The one place that knows what a tag is, for every way in: typed, pasted, picked, read from a file or sent to the API.
    /// The website, the server and the other apps follow the same rules (AUN-939).
    /// </summary>
    public static class TagRules
    {
        /// <summary>Longest tag, in UTF-16 units, as the server counts it.</summary>
        public const int MaxLength = 50;

        /// <summary>Most tags on one video.</summary>
        public const int MaxCount = 30;

        /// <summary>A stretch of the text that may be a tag: where it starts, and the tag it makes ("" for none).</summary>
        private readonly struct Piece
        {
            public Piece(int start, string tag)
            {
                Start = start;
                Tag = tag;
            }

            public int Start { get; }
            public string Tag { get; }
        }

        /// <summary>
        /// The tags of a typed or pasted text, each trimmed, the first of repeats kept. A tag that is too long is among them:
        /// <see cref="Add"/> decides what happens to it.
        /// </summary>
        public static IReadOnlyList<string> Split(string? text) => Distinct(Pieces(text ?? "").Select(p => p.Tag));

        /// <summary>The same for a list from a file, where one entry may hold several tags or a hash.</summary>
        public static IReadOnlyList<string> Split(IEnumerable<string?> entries) => Distinct(entries.SelectMany(e => Pieces(e ?? "").Select(p => p.Tag)));

        /// <summary>Tags as stored or picked, one per entry: trimmed, no empties, the first of repeats kept. Nothing is cut.</summary>
        public static IReadOnlyList<string> Clean(IEnumerable<string?> tags) => Distinct(tags.Select(Trim));

        /// <summary>
        /// Without the spaces and invisible marks at both ends, and with one space for every run inside. What the creator wrote
        /// otherwise stays: vowel marks, letter case, a joiner inside a word.
        /// </summary>
        public static string Trim(string? text)
        {
            if (text == null) return "";
            int start = 0, end = text.Length;
            while (start < end && IsBlank(text[start])) start++;
            while (end > start && IsBlank(text[end - 1])) end--;
            var tag = new StringBuilder(end - start);
            for (var i = start; i < end; i++)
            {
                if (!IsSpace(text[i])) tag.Append(text[i]);
                else if (!IsSpace(text[i - 1])) tag.Append(' ');
            }

            return tag.ToString();
        }

        /// <summary>What two spellings of one tag have in common: no letter case, vowel marks, tatweel or invisible marks.</summary>
        public static string Key(string? tag)
        {
            var text = Trim(tag);
            try
            {
                text = text.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                // Half a surrogate pair has no normal form; it is compared as it is
            }

            var key = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (!IsVowelMark(c) && !IsInvisible(c)) key.Append(char.ToLowerInvariant(c));
            }

            return key.ToString();
        }

        public static bool Has(IEnumerable<string> tags, string tag)
        {
            var key = Key(tag);
            return tags.Any(t => Key(t) == key);
        }

        /// <summary>
        /// Adds the tags of <paramref name="text"/> to <paramref name="tags"/>. The ones that can't be added are never cut or
        /// dropped: they come back in <see cref="TagAdd.Left"/>, for the box, with the reason.
        /// </summary>
        public static TagAdd Add(IReadOnlyList<string> tags, string? text) => Take(tags, Split(text));

        /// <summary>The same for whole tags, such as picked suggestions.</summary>
        public static TagAdd Take(IReadOnlyList<string> tags, IEnumerable<string> incoming)
        {
            var all = tags.ToList();
            var keys = new HashSet<string>(tags.Select(Key), StringComparer.Ordinal);
            var added = new List<string>();
            var left = new List<string>();
            var problem = TagProblem.None;
            foreach (var tag in incoming)
            {
                if (keys.Contains(Key(tag))) continue;
                if (tag.Length > MaxLength)
                {
                    left.Add(tag);
                    problem = TagProblem.TooLong;
                }
                else if (all.Count >= MaxCount)
                {
                    left.Add(tag);
                    if (problem == TagProblem.None) problem = TagProblem.TooMany;
                }
                else
                {
                    keys.Add(Key(tag));
                    all.Add(tag);
                    added.Add(tag);
                }
            }

            return new TagAdd(all, added, left, problem);
        }

        /// <summary>
        /// Where the tag being typed starts: what is before it is finished (a separator or the next hash ended it). 0 while the
        /// text is one unfinished tag.
        /// </summary>
        public static int UnfinishedFrom(string? text)
        {
            var pieces = Pieces(text ?? "");
            return pieces.Count > 1 ? pieces[pieces.Count - 1].Start : 0;
        }

        /// <summary>The text has a separator or a hash in it: what ends one tag or starts the next.</summary>
        public static bool HasEnd(string text) => text.Any(c => IsSeparator(c) || IsHash(c));

        /// <summary>The tags as one text that <see cref="Split(string)"/> reads back the same.</summary>
        public static string Join(IEnumerable<string> tags)
        {
            var text = new StringBuilder();
            foreach (var tag in tags)
            {
                if (text.Length > 0) text.Append(tag.Any(IsArabicLetter) ? "، " : ", ");
                text.Append(tag);
            }

            return text.ToString();
        }

        /// <summary>
        /// For a list nobody can correct on screen (a CSV row, a file from yt-dlp): a tag that is too long is shortened at its
        /// last whole word and the ones over the limit are left out, and the answer names each so the item's log can say so.
        /// </summary>
        public static TagFit Fit(IEnumerable<string?> entries)
        {
            var tags = new List<string>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var shortened = new List<KeyValuePair<string, string>>();
            var leftOut = new List<string>();
            foreach (var tag in Split(entries))
            {
                var fits = Shorten(tag);
                if (keys.Contains(Key(fits))) continue;
                if (tags.Count >= MaxCount)
                {
                    leftOut.Add(tag);
                    continue;
                }

                keys.Add(Key(fits));
                tags.Add(fits);
                if (fits != tag) shortened.Add(new KeyValuePair<string, string>(tag, fits));
            }

            return new TagFit(tags, shortened, leftOut);
        }

        /// <summary>At most <see cref="MaxLength"/> long, ended at a whole word (inside one only when it has no other end).</summary>
        public static string Shorten(string tag)
        {
            if (tag.Length <= MaxLength) return tag;
            var space = tag.LastIndexOf(' ', MaxLength);
            var end = space > 0 ? space : MaxLength;
            if (space <= 0)
            {
                // Never between the halves of one character, nor between a letter and its marks
                while (end > 1 && (char.IsLowSurrogate(tag[end]) || IsVowelMark(tag[end]) || char.GetUnicodeCategory(tag[end]) == System.Globalization.UnicodeCategory.NonSpacingMark)) end--;
            }

            return Trim(tag.Substring(0, end));
        }

        /// <summary>The tag reads right to left: its first letter does.</summary>
        public static bool IsRightToLeft(string tag)
        {
            foreach (var c in tag)
            {
                if (IsArabicLetter(c)) return true;
                if (char.IsLetter(c)) return c >= '\u0590' && c <= '\u08FF';
            }

            return false;
        }

        private static IReadOnlyList<string> Distinct(IEnumerable<string> tags)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return tags.Where(t => t.Length > 0 && seen.Add(Key(t))).ToList();
        }

        /// <summary>
        /// The text cut at its separators and at each hash that starts a tag: one at the start, or after a space or a
        /// separator. A space alone separates nothing, and a hash inside a word stays ("C#").
        /// </summary>
        private static List<Piece> Pieces(string text)
        {
            var pieces = new List<Piece>();
            int start = 0, from = 0;
            var hashed = false;
            var boundary = true;

            void End(int at)
            {
                var tag = text.Substring(from, at - from);
                if (hashed) tag = tag.Replace('_', ' ');
                pieces.Add(new Piece(start, Trim(tag)));
            }

            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (IsSeparator(c))
                {
                    End(i);
                    start = from = i + 1;
                    hashed = false;
                    boundary = true;
                }
                else if (boundary && IsHash(c))
                {
                    // The first hash of a tag, or another right after it: only one with something before it ends that
                    if (Trim(text.Substring(from, i - from)).Length > 0)
                    {
                        End(i);
                        start = i;
                    }

                    from = i + 1;
                    hashed = true;
                }
                else if (!IsInvisible(c))
                {
                    // In a hashtag an underscore is a space
                    boundary = IsSpace(c) || (hashed && c == '_');
                }
            }

            End(text.Length);
            return pieces;
        }

        private static bool IsSeparator(char c) => c is ',' or '،' or ';' or '؛' or '\t' or '\n' or '\r' or '\u2028' or '\u2029';

        private static bool IsHash(char c) => c is '#' or '＃';

        private static bool IsBlank(char c) => IsSpace(c) || IsInvisible(c);

        /// <summary>Control characters count as spaces, as on the server.</summary>
        private static bool IsSpace(char c) => char.IsWhiteSpace(c) || c < ' ' || c == '\u007F';

        /// <summary>Direction marks, zero-width characters, the soft hyphen and the byte order mark.</summary>
        private static bool IsInvisible(char c) =>
            c is '\u00AD' or '\u061C' or '\u180E' or '\uFEFF' || (c >= '\u200B' && c <= '\u200F') || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2060' && c <= '\u206F');

        /// <summary>Tashkeel, the Quran's small marks, and tatweel.</summary>
        private static bool IsVowelMark(char c) =>
            c is '\u0640' or '\u0670' || (c >= '\u0610' && c <= '\u061A') || (c >= '\u064B' && c <= '\u0652') || (c >= '\u0656' && c <= '\u065F')
            || (c >= '\u06D6' && c <= '\u06DC') || (c >= '\u06DF' && c <= '\u06E8') || (c >= '\u06EA' && c <= '\u06ED');

        private static bool IsArabicLetter(char c) =>
            char.IsLetter(c) && ((c >= '\u0600' && c <= '\u06FF') || (c >= '\u0750' && c <= '\u077F') || (c >= '\u08A0' && c <= '\u08FF') || (c >= '\uFB50' && c <= '\uFEFC'));
    }

    /// <summary>What <see cref="TagRules.Add"/> did.</summary>
    public sealed class TagAdd
    {
        internal TagAdd(IReadOnlyList<string> tags, IReadOnlyList<string> added, IReadOnlyList<string> left, TagProblem problem)
        {
            Tags = tags;
            Added = added;
            Left = left;
            Problem = problem;
        }

        public IReadOnlyList<string> Tags { get; }
        public IReadOnlyList<string> Added { get; }

        /// <summary>Whole, for the box.</summary>
        public IReadOnlyList<string> Left { get; }

        public TagProblem Problem { get; }
    }

    /// <summary>What <see cref="TagRules.Fit"/> made of a file's tags.</summary>
    public sealed class TagFit
    {
        internal TagFit(IReadOnlyList<string> tags, IReadOnlyList<KeyValuePair<string, string>> shortened, IReadOnlyList<string> leftOut)
        {
            Tags = tags;
            Shortened = shortened;
            LeftOut = leftOut;
        }

        public IReadOnlyList<string> Tags { get; }

        /// <summary>The tag as the file has it, and as it is used.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> Shortened { get; }

        public IReadOnlyList<string> LeftOut { get; }
    }
}
