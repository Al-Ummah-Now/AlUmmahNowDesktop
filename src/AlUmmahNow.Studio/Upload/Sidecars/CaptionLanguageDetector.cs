using System.Text;
using System.Text.RegularExpressions;

namespace AlUmmahNow.Studio.Upload;

/// <summary>
/// Tells Arabic and English caption files apart by their text, for files named without a language
/// (<c>lesson.srt</c>). Offline and deterministic: letter scripts and common English words, nothing else.
/// Anything it is not sure of (too little text, mixed scripts, Urdu or Persian, French, Malay, Turkish and other
/// Latin-script languages) comes back as <c>null</c>, and the scan asks the person instead.
/// </summary>
public static class CaptionLanguageDetector
{
    /// <summary>Only the start of a file is read.</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>Fewer letters than this say too little.</summary>
    internal const int MinLetters = 20;

    /// <summary>The share of letters one script needs.</summary>
    internal const double ScriptShare = 0.8;

    /// <summary>Fewer Latin words than this say too little to call it English.</summary>
    internal const int MinWords = 5;

    /// <summary>
    /// The share of words that must be common English words. English captions run at 35–55 %; French, Malay, Turkish,
    /// Indonesian, Spanish and German samples stay under 5 % with this list (CaptionLanguageTests).
    /// </summary>
    internal const double EnglishWordShare = 0.2;

    /// <summary>
    /// Letters Urdu or Persian write and Arabic does not: پ چ ژ گ ٹ ڈ ڑ ں ھ ہ ۀ ۂ ۃ ے ۓ.
    /// </summary>
    private static readonly HashSet<char> UrduPersianLetters = new(
        "\u067E\u0686\u0698\u06AF\u0679\u0688\u0691\u06BA\u06BE\u06C1\u06C0\u06C2\u06C3\u06D2\u06D3");

    /// <summary>
    /// Common English words. Left out on purpose: words other Latin-script languages also use often, such as
    /// "a" and "on" (French), "in" and "an" (German, Dutch), "me", "no" and "do" (Spanish, Portuguese), and "was", "will" and "so" (German).
    /// </summary>
    private static readonly HashSet<string> EnglishWords = new(StringComparer.Ordinal)
    {
        "the", "and", "of", "to", "is", "that", "you", "it", "for", "with", "this", "are", "have", "from", "they",
        "what", "be", "at", "by", "not", "but", "we", "he", "his", "she", "her", "your", "our", "their", "there",
        "which", "who", "would", "can", "if", "or", "when", "all", "my", "been", "were", "has", "had", "them",
        "these", "those", "into", "about", "then", "than", "also", "because", "said", "its", "i", "does", "did",
        "don't", "it's", "i'm", "that's", "there's", "we're", "you're", "they're", "can't", "how", "why", "where",
        "one", "just", "know", "very", "some", "should", "could", "more", "say", "upon", "him",
    };

    private static readonly Regex Tags = new(@"<[^>\n]*>|\{[^}\n]*\}|&[a-zA-Z]+;|&#[0-9]+;", RegexOptions.CultureInvariant);
    private static readonly Regex SbvTiming = new(@"^[0-9]+:[0-9]{2}:[0-9]{2}\.[0-9]+,[0-9]+:[0-9]{2}:[0-9]{2}\.[0-9]+$", RegexOptions.CultureInvariant);

    /// <summary>"ar", "en", or null when unsure. Reads at most <see cref="MaxBytes"/>.</summary>
    /// <exception cref="IOException">The file could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be opened.</exception>
    public static string? Detect(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
        var buffer = new byte[MaxBytes];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = file.Read(buffer, length, buffer.Length - length)) > 0) length += read;
        if (length == 0) return null;
        try
        {
            return DetectText(CaptionText.Decode(buffer.AsSpan(0, length), sample: file.Length > length));
        }
        catch (FormatException) { return null; }
    }

    /// <summary>"ar", "en", or null when unsure, from a caption file's text (SubRip, WebVTT or SubViewer).</summary>
    public static string? DetectText(string content)
    {
        var text = SpokenText(content);
        var count = Letters.In(text);
        var letters = count.Arabic + count.Latin + count.Other;
        if (letters < MinLetters) return null;

        if (count.Arabic >= letters * ScriptShare) return count.IsUrduOrPersian ? null : "ar";

        if (count.Latin >= letters * ScriptShare)
        {
            var words = LatinWords(text);
            if (words.Count < MinWords) return null;
            var common = words.Count(EnglishWords.Contains);
            return common >= words.Count * EnglishWordShare ? "en" : null;
        }

        return null;
    }

    /// <summary>
    /// The language field ("ar" or "en") a title or description given without one goes into. Only its letters decide:
    /// mostly Arabic is "ar". <paramref name="language"/>, the metadata's own, is for a tie or a text without letters.
    /// Links and addresses are not counted. Any other language, Urdu and Persian too, stays in the English field, which
    /// is where a text without a language always went.
    /// </summary>
    internal static string FieldLanguage(string text, string? language)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !w.Contains("://", StringComparison.Ordinal) && !w.Contains('@') && !w.StartsWith("www.", StringComparison.OrdinalIgnoreCase));
        var count = Letters.In(string.Join(' ', words));
        var others = count.Latin + count.Other;
        if (count.Arabic == others) return language is not null && ImportMetadata.BaseLanguage(language) == "ar" ? "ar" : "en";
        return count.Arabic > others && !count.IsUrduOrPersian ? "ar" : "en";
    }

    private readonly record struct Letters(int Arabic, int Latin, int Other, bool IsUrduOrPersian)
    {
        public static Letters In(string text)
        {
            int arabic = 0, latin = 0, other = 0, urduPersian = 0, persianForms = 0, arabicForms = 0;
            foreach (var c in text)
            {
                if (!char.IsLetter(c)) continue;
                if (IsArabicScript(c))
                {
                    arabic++;
                    if (UrduPersianLetters.Contains(c)) urduPersian++;
                    // Persian and Urdu write yeh and kaf as ی and ک; Arabic as ي ى and ك.
                    if (c is '\u06CC' or '\u06A9') persianForms++;
                    if (c is '\u064A' or '\u0649' or '\u0643') arabicForms++;
                }
                else if (IsLatin(c)) latin++;
                else other++;
            }

            // One stray letter in a long Arabic file (a borrowed name) is not enough to doubt it; a few in every
            // two hundred letters is how Urdu and Persian read.
            return new Letters(arabic, latin, other, (urduPersian > 0 && urduPersian * 200 >= arabic) || persianForms > arabicForms);
        }
    }

    /// <summary>What is said: the header, notes, styles, cue numbers, timings, and tags taken out.</summary>
    internal static string SpokenText(string content)
    {
        var lines = content.TrimStart('﻿').ReplaceLineEndings("\n").Split('\n');
        var spoken = new StringBuilder();
        var skipBlock = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
            {
                skipBlock = false;
                continue;
            }
            if (skipBlock) continue;
            // WebVTT: the header block, and NOTE, STYLE and REGION blocks, run to the next empty line.
            if (StartsBlock(line, "WEBVTT") || StartsBlock(line, "NOTE") || line is "STYLE" or "REGION")
            {
                skipBlock = true;
                continue;
            }
            if (line.Contains("-->", StringComparison.Ordinal) || SbvTiming.IsMatch(line)) continue;
            if (line.All(char.IsAsciiDigit)) continue;
            // A WebVTT cue's name sits on the line before its timing.
            if (i + 1 < lines.Length && lines[i + 1].Contains("-->", StringComparison.Ordinal)) continue;
            spoken.Append(Tags.Replace(line, " ")).Append('\n');
        }
        return spoken.ToString();
    }

    private static bool StartsBlock(string line, string kind) =>
        line == kind || (line.StartsWith(kind, StringComparison.Ordinal) && line.Length > kind.Length && line[kind.Length] is ' ' or '\t');

    internal static bool IsArabicScript(char c) =>
        c is >= '؀' and <= 'ۿ' or >= 'ݐ' and <= 'ݿ' or >= 'ࢠ' and <= 'ࣿ'
            or >= 'ﭐ' and <= '﷿' or >= 'ﹰ' and <= '﻿';

    private static bool IsLatin(char c) =>
        char.IsAsciiLetter(c) || c is >= 'À' and <= 'ɏ' and not '×' and not '÷' or >= 'Ḁ' and <= 'ỿ';

    private static List<string> LatinWords(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        void Flush()
        {
            if (word.Length > 0) words.Add(word.ToString().Trim('\''));
            word.Clear();
        }
        foreach (var c in text)
        {
            if (IsLatin(c) && char.IsLetter(c)) word.Append(char.ToLowerInvariant(c));
            else if (c is '\'' or '’' && word.Length > 0) word.Append('\'');
            else Flush();
        }
        Flush();
        words.RemoveAll(w => w.Length == 0);
        return words;
    }
}
