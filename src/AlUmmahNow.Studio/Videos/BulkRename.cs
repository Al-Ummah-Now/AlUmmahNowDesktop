using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AlUmmahNow.Studio.Videos;

/// <summary>
/// Web Studio's bulk rename (shared-types bulk-rename.ts): each title language ("en", "ar") renamed on its own by its own
/// rule, numbered in one shared order so a video gets the same {n} in both. Nothing is normalized: no trimming, no
/// digit conversion unless asked.
/// </summary>
public static class BulkRename
{
    public const int TitleMax = 100;
    public static readonly IReadOnlyList<string> Languages = new[] { "en", "ar" };

    public enum Mode { Pattern, Replace, Affix, Case }

    public enum CaseMode { Upper, Lower, Title, Sentence }

    public enum Problem { Empty, TooLong, Duplicate }

    /// <summary>One language's rule.</summary>
    public sealed class Rule
    {
        public Mode Mode { get; set; } = Mode.Pattern;
        public string Pattern { get; set; } = "{title}";
        public string Find { get; set; } = "";
        public string Replace { get; set; } = "";
        public bool IgnoreCase { get; set; }
        public string Prefix { get; set; } = "";
        public string Suffix { get; set; } = "";
        public CaseMode Case { get; set; } = CaseMode.Title;

        /// <summary>The rule says nothing yet (web's ruleIsEmpty).</summary>
        public bool IsEmpty => Mode switch
        {
            Mode.Pattern => Pattern.Length == 0,
            Mode.Replace => Find.Length == 0,
            Mode.Affix => Prefix.Length == 0 && Suffix.Length == 0,
            _ => false,
        };

        public bool NeedsTitle => Mode == Mode.Pattern && Pattern.Contains("{title}", StringComparison.Ordinal);
    }

    /// <summary>One video to rename.</summary>
    public sealed record Subject(string Id, IReadOnlyDictionary<string, string> Title, string? Filename = null, DateTimeOffset? Date = null,
        IReadOnlyDictionary<string, string>? Channel = null)
    {
        public string TitleIn(string language) => Title.TryGetValue(language, out var t) ? t : "";
    }

    public sealed class Row
    {
        public required string Id { get; init; }
        public required string Language { get; init; }
        public required string Before { get; init; }
        public required string After { get; init; }
        public bool Excluded { get; init; }
        public bool Changed { get; init; }

        /// <summary>A {title} pattern and no title in this language: left as it is (it still takes its number).</summary>
        public bool SkippedNoTitle { get; init; }

        public List<Problem> Problems { get; } = new();

        public bool Blocked => Problems.Contains(Problem.Empty) || Problems.Contains(Problem.TooLong);

        /// <summary>Written by the edit.</summary>
        public bool Applies => !Excluded && Changed && !Blocked;
    }

    /// <summary>The whole rename: a rule per language, the numbering both share, and which languages change.</summary>
    public sealed class Settings
    {
        public Dictionary<string, Rule> Rules { get; } = new() { ["en"] = new Rule(), ["ar"] = new Rule() };
        public int Start { get; set; } = 1;
        public int Step { get; set; } = 1;
        public int Pad { get; set; } = 1;
        public List<string> Languages { get; set; } = new() { "en" };
        public bool ArabicIndicDigits { get; set; }
        public HashSet<string> Excluded { get; } = new();

        public bool IsEmpty => Languages.Count == 0 || Languages.Any(l => Rules[l].IsEmpty);
    }

    /// <summary>"7" → "٧" (Eastern Arabic numerals); other characters kept.</summary>
    public static string ToArabicIndic(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text) sb.Append(c is >= '0' and <= '9' ? (char)('٠' + (c - '0')) : c);
        return sb.ToString();
    }

    /// <summary>{n} for the row at <paramref name="index"/> among the included rows.</summary>
    public static string Number(int index, int start, int step, int pad, bool arabicIndic = false)
    {
        var value = (long)start + (long)index * step;
        var text = (value < 0 ? "-" : "") + Math.Abs(value).ToString(CultureInfo.InvariantCulture).PadLeft(Math.Clamp(pad, 1, 9), '0');
        return arabicIndic ? ToArabicIndic(text) : text;
    }

    public static string StripExtension(string filename)
    {
        var dot = filename.LastIndexOf('.');
        return dot > 0 ? filename[..dot] : filename;
    }

    public static string FormatDate(DateTimeOffset? date, string language, bool arabicIndic)
    {
        if (date is not { } d) return "";
        if (language != "ar") return d.UtcDateTime.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("en-GB"));
        // Gregorian, as web's {date} (some Arabic cultures default to the Hijri calendar)
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("ar").Clone();
        culture.DateTimeFormat.Calendar = new GregorianCalendar();
        var text = LatinDigits(d.UtcDateTime.ToString("d MMMM yyyy", culture));
        return arabicIndic ? ToArabicIndic(text) : text;
    }

    private static string LatinDigits(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text) sb.Append(c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠')) : c);
        return sb.ToString();
    }

    private static readonly Regex Token = new(@"\{(n|filename|title|date|channel)\}", RegexOptions.CultureInvariant);
    private const char Empty = '\u0000';
    private const string Sep = @"[\s\-\u2013\u2014:|\u00b7\u2022,\u060c/_.]*";
    private static readonly Regex AroundEmpty = new("(" + Sep + ")\u0000(" + Sep + ")", RegexOptions.CultureInvariant);
    private static readonly Regex EmptyBrackets = new("\\(\\s*\\)|\\[\\s*\\]|\\{\\s*\\}|«\\s*»|\"\\s*\"", RegexOptions.CultureInvariant);

    /// <summary>Removes tokens that came out empty, with the separators around them ("Lesson 1 – {filename}" → "Lesson 1").</summary>
    public static string TidyEmptyTokens(string text)
    {
        if (!text.Contains(Empty)) return text;
        var whole = text;
        var output = AroundEmpty.Replace(text, m =>
        {
            var atStart = m.Index == 0;
            var atEnd = m.Index + m.Length == whole.Length;
            if (atStart || atEnd) return "";
            var left = m.Groups[1].Value;
            var right = m.Groups[2].Value;
            var keep = right.Trim().Length > 0 ? right : left.Trim().Length > 0 ? left : left.Length > 0 ? left : right;
            return keep.Length > 0 ? keep : " ";
        });
        output = EmptyBrackets.Replace(output, "");
        while (output.Contains("  ", StringComparison.Ordinal)) output = output.Replace("  ", " ", StringComparison.Ordinal);
        return output.Replace(Empty.ToString(), "", StringComparison.Ordinal).Trim();
    }

    public static string ChangeCase(string text, CaseMode mode, string language)
    {
        var culture = CultureInfo.GetCultureInfo(language == "ar" ? "ar" : "en");
        switch (mode)
        {
            case CaseMode.Upper: return text.ToUpper(culture);
            case CaseMode.Lower: return text.ToLower(culture);
            case CaseMode.Title:
                return Regex.Replace(text, @"(^|\s)(\p{L})(\S*)", m => m.Groups[1].Value + m.Groups[2].Value.ToUpper(culture) + m.Groups[3].Value.ToLower(culture));
            default:
            {
                var lower = text.ToLower(culture);
                var at = lower.Select((c, i) => (c, i)).FirstOrDefault(x => char.IsLetter(x.c));
                if (lower.Length == 0 || !char.IsLetter(lower[at.i])) return lower;
                return lower[..at.i] + lower[at.i].ToString().ToUpper(culture) + lower[(at.i + 1)..];
            }
        }
    }

    /// <summary>Plain find and replace, every occurrence.</summary>
    public static string ReplaceText(string text, string find, string replacement, bool ignoreCase) =>
        find.Length == 0 ? text : text.Replace(find, replacement, ignoreCase ? StringComparison.CurrentCultureIgnoreCase : StringComparison.Ordinal);

    public static string RenameOne(Subject s, string language, Rule rule, int index, Settings settings)
    {
        var current = s.TitleIn(language);
        var arabicIndic = language == "ar" && settings.ArabicIndicDigits;
        switch (rule.Mode)
        {
            case Mode.Pattern:
            {
                var filled = Token.Replace(rule.Pattern, m =>
                {
                    var value = m.Groups[1].Value switch
                    {
                        "n" => Number(index, settings.Start, settings.Step, settings.Pad, arabicIndic),
                        "filename" => s.Filename is { Length: > 0 } f ? StripExtension(f) : "",
                        "title" => current,
                        "date" => FormatDate(s.Date, language, arabicIndic),
                        "channel" => s.Channel != null && s.Channel.TryGetValue(language, out var c) ? c : "",
                        _ => "",
                    };
                    return value.Length == 0 ? Empty.ToString() : value;
                });
                return TidyEmptyTokens(filled);
            }

            case Mode.Replace: return ReplaceText(current, rule.Find, rule.Replace, rule.IgnoreCase);
            case Mode.Affix: return rule.Prefix + current + rule.Suffix;
            default: return ChangeCase(current, rule.Case, language);
        }
    }

    /// <summary>The preview: a row per video and chosen language, in the order given.</summary>
    public static IReadOnlyList<Row> Preview(IReadOnlyList<Subject> subjects, Settings settings, int max = TitleMax)
    {
        var rows = new List<Row>();
        foreach (var language in Languages)
        {
            if (!settings.Languages.Contains(language)) continue;
            var rule = settings.Rules[language];
            var index = 0;
            foreach (var s in subjects)
            {
                var before = s.TitleIn(language);
                if (settings.Excluded.Contains(s.Id))
                {
                    rows.Add(new Row { Id = s.Id, Language = language, Before = before, After = before, Excluded = true });
                    continue;
                }

                if (rule.NeedsTitle && before.Trim().Length == 0)
                {
                    index++;
                    rows.Add(new Row { Id = s.Id, Language = language, Before = before, After = before, SkippedNoTitle = true });
                    continue;
                }

                var after = RenameOne(s, language, rule, index++, settings);
                rows.Add(new Row { Id = s.Id, Language = language, Before = before, After = after, Changed = after != before });
            }
        }

        var seen = new Dictionary<string, int>();
        string Key(Row r) => r.Language + "\u0000" + r.After.Trim().ToLower(CultureInfo.GetCultureInfo(r.Language));
        foreach (var row in rows.Where(r => !r.Excluded && !r.SkippedNoTitle))
        {
            if (row.After.Trim().Length == 0) row.Problems.Add(Problem.Empty);
            if (new StringInfo(row.After).LengthInTextElements > max) row.Problems.Add(Problem.TooLong);
            if (row.After.Trim().Length > 0) seen[Key(row)] = seen.GetValueOrDefault(Key(row)) + 1;
        }

        foreach (var row in rows.Where(r => !r.Excluded && !r.SkippedNoTitle && r.After.Trim().Length > 0))
        {
            if (seen.GetValueOrDefault(Key(row)) > 1) row.Problems.Add(Problem.Duplicate);
        }

        return rows;
    }

    /// <summary>The new titles to write, per video and language (the rows that apply).</summary>
    public static Dictionary<string, IReadOnlyDictionary<string, string>> Titles(IEnumerable<Row> rows)
    {
        var byId = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var row in rows.Where(r => r.Applies))
        {
            if (!byId.TryGetValue(row.Id, out var t)) byId[row.Id] = t = new Dictionary<string, string>();
            t[row.Language] = row.After;
        }

        return byId.ToDictionary(p => p.Key, p => (IReadOnlyDictionary<string, string>)p.Value, StringComparer.Ordinal);
    }

    /// <summary>"{applies} will change, {skipped} skipped, …" counts.</summary>
    public static (int Applies, int Skipped, int Blocked, int Duplicates, int Unchanged) Summary(IEnumerable<Row> rows)
    {
        int applies = 0, skipped = 0, blocked = 0, duplicates = 0, unchanged = 0;
        foreach (var row in rows)
        {
            if (row.Excluded) { }
            else if (row.SkippedNoTitle) skipped++;
            else if (row.Blocked) blocked++;
            else if (!row.Changed) unchanged++;
            else applies++;
            if (row.Problems.Contains(Problem.Duplicate)) duplicates++;
        }

        return (applies, skipped, blocked, duplicates, unchanged);
    }

    /// <summary>
    /// "Continue numbering after": the highest {n} among <paramref name="titles"/> that match the pattern (the text
    /// around {n} as typed, other tokens as anything). Null when none match.
    /// </summary>
    public static int? HighestNumber(string pattern, IEnumerable<string> titles)
    {
        var at = pattern.IndexOf("{n}", StringComparison.Ordinal);
        if (at < 0) return null;
        string Part(string text) => string.Join(".*?", Token.Split(text).Where((_, i) => i % 2 == 0).Select(Regex.Escape));
        var regex = new Regex("^" + Part(pattern[..at]) + @"([0-9٠-٩]+)" + Part(pattern[(at + 3)..]) + "$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        int? best = null;
        foreach (var title in titles)
        {
            var m = regex.Match(title.Trim());
            if (m.Success && int.TryParse(LatinDigits(m.Groups[1].Value), NumberStyles.None, CultureInfo.InvariantCulture, out var n)) best = Math.Max(best ?? n, n);
        }

        return best;
    }
}
