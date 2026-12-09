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
    /// Letters Urdu or Persian write and Arabic does not: پ چ ژ گ ٹ ڈ ڑ ں ہ ۂ ے.
    /// </summary>
    private static readonly HashSet<char> UrduPersianLetters = new("پچژگٹڈڑںہۂے");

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
        return DetectText(Decode(buffer.AsSpan(0, length)));
    }

    /// <summary>The text of the bytes: UTF-8 (with or without its mark) or UTF-16 (with its mark, or plainly so).</summary>
    internal static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) return Utf8(bytes[3..]);
        if (bytes.StartsWith(new byte[] { 0xFF, 0xFE })) return Utf16(bytes[2..], bigEndian: false);
        if (bytes.StartsWith(new byte[] { 0xFE, 0xFF })) return Utf16(bytes[2..], bigEndian: true);
        // No mark: UTF-16 has a zero in most of its odd (little-endian) or even (big-endian) bytes when the text is Latin.
        // Arabic UTF-16 has 0x06 there instead, and is told apart by the same byte at the same place.
        var pairs = bytes.Length / 2;
        if (pairs >= 8)
        {
            int evenZero = 0, oddZero = 0, evenSix = 0, oddSix = 0;
            for (var i = 0; i + 1 < bytes.Length; i += 2)
            {
                if (bytes[i] == 0) evenZero++;
                if (bytes[i + 1] == 0) oddZero++;
                if (bytes[i] == 0x06) evenSix++;
                if (bytes[i + 1] == 0x06) oddSix++;
            }
            if (oddZero + oddSix > pairs * 0.6 && evenZero < pairs * 0.1) return Utf16(bytes, bigEndian: false);
            if (evenZero + evenSix > pairs * 0.6 && oddZero < pairs * 0.1) return Utf16(bytes, bigEndian: true);
        }
        return Utf8(bytes);
    }

    // A cut multi-byte letter at the end becomes U+FFFD, which is not a letter.
    private static string Utf8(ReadOnlySpan<byte> bytes) => new UTF8Encoding(false, false).GetString(bytes);

    private static string Utf16(ReadOnlySpan<byte> bytes, bool bigEndian) =>
        new UnicodeEncoding(bigEndian, false, false).GetString(bytes[..(bytes.Length & ~1)]);

    /// <summary>"ar", "en", or null when unsure, from a caption file's text (SubRip, WebVTT or SubViewer).</summary>
    public static string? DetectText(string content)
    {
        var text = SpokenText(content);
        int arabic = 0, latin = 0, other = 0, urduPersian = 0, persianForms = 0, arabicForms = 0;
        foreach (var c in text)
        {
            if (!char.IsLetter(c)) continue;
            if (IsArabicScript(c))
            {
                arabic++;
                if (UrduPersianLetters.Contains(c)) urduPersian++;
                // Persian and Urdu write yeh and kaf as ی and ک; Arabic as ي ى and ك.
                if (c is 'ی' or 'ک') persianForms++;
                if (c is 'ي' or 'ى' or 'ك') arabicForms++;
            }
            else if (IsLatin(c)) latin++;
            else other++;
        }

        var letters = arabic + latin + other;
        if (letters < MinLetters) return null;

        if (arabic >= letters * ScriptShare)
        {
            // One stray letter in a long Arabic file (a borrowed name) is not enough to doubt it; a few in every
            // two hundred letters is how Urdu and Persian read.
            if (urduPersian > 0 && urduPersian * 200 >= arabic) return null;
            if (persianForms > arabicForms) return null;
            return "ar";
        }

        if (latin >= letters * ScriptShare)
        {
            var words = LatinWords(text);
            if (words.Count < MinWords) return null;
            var common = words.Count(EnglishWords.Contains);
            return common >= words.Count * EnglishWordShare ? "en" : null;
        }

        return null;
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
