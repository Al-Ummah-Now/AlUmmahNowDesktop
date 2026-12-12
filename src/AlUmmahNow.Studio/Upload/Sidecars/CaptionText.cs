using System.Text;
using System.Text.RegularExpressions;

namespace AlUmmahNow.Studio.Upload;

/// <summary>Decode the source once and measure the text as it will be sent to the subtitle API.</summary>
internal static class CaptionText
{
    internal const int MaxBytes = 1024 * 1024;
    // UTF-32 with a BOM is the largest possible source for a valid UTF-8 upload.
    internal const int MaxSourceBytes = 4 * MaxBytes + 4;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding[] UnicodeEncodings =
    [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true), new UTF8Encoding(true, true)
    ];
    private static readonly Encoding Arabic = CodePagesEncodingProvider.Instance.GetEncoding(1256)!;
    private static readonly Regex ArabicWord = new(@"(?<![A-Za-z])[\p{IsArabic}]{2,}(?![A-Za-z])");
    private static readonly Regex WesternWord = new(@"[A-Za-z][\u00c0-\u00ff]|[\u00c0-\u00ff][A-Za-z]");

    internal static void CheckSourceSize(long size)
    {
        if (size > MaxSourceBytes)
            throw new FormatException(FormattableString.Invariant($"The caption file is {size:N0} bytes on disk and exceeds the 1 MiB UTF-8 limit"));
    }

    internal static string Read(string path)
    {
        using var stream = File.OpenRead(path);
        var size = stream.Length;
        CheckSourceSize(size);
        var bytes = new byte[size];
        stream.ReadExactly(bytes);
        return Decode(bytes);
    }

    internal static string Decode(ReadOnlySpan<byte> bytes, bool sample = false)
    {
        CheckSourceSize(bytes.Length);
        Encoding? encoding = null;
        foreach (var marked in UnicodeEncodings)
        {
            if (!bytes.StartsWith(marked.Preamble)) continue;
            encoding = marked;
            bytes = bytes[marked.Preamble.Length..];
            break;
        }
        // Timings and line breaks are ASCII. Even in a non-Latin track their UTF-16
        // high bytes contain zeros on the same side of each character pair.
        if (encoding is null && bytes.Contains((byte)0))
        {
            var prefix = bytes[..Math.Min(bytes.Length, 512)];
            int even = 0, odd = 0;
            for (var i = 0; i + 1 < prefix.Length; i += 2)
            {
                if (prefix[i] == 0) even++;
                if (prefix[i + 1] == 0) odd++;
            }
            if (odd >= 4 && odd > even * 4) encoding = UnicodeEncodings[2];
            else if (even >= 4 && even > odd * 4) encoding = UnicodeEncodings[3];
        }
        string text;
        try
        {
            var decoder = (encoding ?? Utf8).GetDecoder();
            var chars = new char[decoder.GetCharCount(bytes, flush: !sample)];
            decoder.GetChars(bytes, chars, flush: !sample);
            text = new string(chars);
        }
        catch (DecoderFallbackException)
        {
            if (encoding is not null) throw UnknownEncoding();
            var western = Encoding.Latin1.GetString(bytes);
            var arabic = Arabic.GetString(bytes);
            if (western == arabic) text = western;
            else if (ArabicWord.IsMatch(arabic)) text = arabic;
            else if (WesternWord.IsMatch(western)) text = western;
            else throw UnknownEncoding();
        }
        if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) throw UnknownEncoding();
        if (!sample)
        {
            var size = Encoding.UTF8.GetByteCount(text);
            if (size > MaxBytes)
                throw new FormatException(FormattableString.Invariant($"The captions are {size:N0} UTF-8 bytes (limit {MaxBytes:N0} bytes)"));
            if (string.IsNullOrWhiteSpace(text)) throw new FormatException("The caption file is empty");
        }
        return text;
    }

    private static FormatException UnknownEncoding() =>
        new("Could not determine the caption encoding. Save the file as UTF-8 and try again.");
}
