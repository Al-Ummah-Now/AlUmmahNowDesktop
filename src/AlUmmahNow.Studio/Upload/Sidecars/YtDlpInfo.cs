using System.Text;
using System.Text.Json;

namespace AlUmmahNow.Studio.Upload;

/// <summary>The fields the importer uses from a yt-dlp <c>name.info.json</c> file.</summary>
internal sealed record YtDlpInfo(ImportMetadata Metadata, string? Chapters)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    public static YtDlpInfo Read(string path)
    {
        using var stream = File.OpenRead(path);
        Info info;
        try
        {
            // Deserialize only these fields so large arrays such as formats are skipped.
            info = JsonSerializer.Deserialize<Info>(stream, Options)
                ?? throw new FormatException("The metadata file is not a JSON object");
        }
        catch (JsonException ex)
        {
            throw new FormatException(ex.Message, ex);
        }

        var language = ImportMetadata.LanguageCode(info.Language);
        var title = ImportMetadata.ByLanguage(info.Title, language);
        var description = ImportMetadata.ByLanguage(info.Description, language);
        var metadata = new ImportMetadata
        {
            TitleEn = title.En,
            TitleAr = title.Ar,
            DescriptionEn = description.En,
            DescriptionAr = description.Ar,
            Tags = (info.Tags ?? []).Select(ImportMetadata.Text).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            Language = language,
            // Not upload_date, unlike Tools: its admin import backdates a video, while an upload here can only be scheduled
            // ahead, so a date that always passed would only be noted as passed.
        };

        var chapters = new List<string>();
        foreach (var chapter in info.Chapters ?? [])
        {
            if (chapter?.StartTime is { } start && start >= 0 && start < TimeSpan.MaxValue.TotalSeconds
                && ImportMetadata.Text(chapter.Title) is { } name)
                chapters.Add($"{ChapterFile.Stamp(start)} {name}");
        }

        return new YtDlpInfo(metadata, chapters.Count == 0 ? null : string.Join('\n', chapters));
    }

    private sealed class Info
    {
        public string? Title { get; init; }
        public string? Description { get; init; }
        public string?[]? Tags { get; init; }
        public string? Language { get; init; }
        public Chapter?[]? Chapters { get; init; }
    }

    private sealed class Chapter
    {
        public double? StartTime { get; init; }
        public string? Title { get; init; }
    }
}

/// <summary>yt-dlp's <c>name.description</c>: the description alone, as plain UTF-8 text.</summary>
internal static class YtDlpDescription
{
    /// <summary>The longest video description the site takes, in characters (AlUmmahNow shared-types VIDEO_DESCRIPTION_MAX).</summary>
    internal const int MaxCharacters = 5000;

    /// <summary>A UTF-8 character has at most 4 bytes, and a byte order mark 3.</summary>
    internal const int MaxBytes = 4 * MaxCharacters + 3;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The text, or null when there is none. At most one byte over <see cref="MaxBytes"/> is read.</summary>
    /// <exception cref="FormatException">Not UTF-8 text, or longer than the site takes.</exception>
    public static string? Read(string path)
    {
        using var stream = File.OpenRead(path);
        var bytes = new byte[MaxBytes + 1];
        var length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (length > MaxBytes) throw TooLong();
        string text;
        try
        {
            text = Utf8.GetString(bytes, 0, length);
        }
        catch (DecoderFallbackException ex)
        {
            throw new FormatException("The description file is not UTF-8 text", ex);
        }
        if (text.Contains('\0')) throw new FormatException("The description file is not UTF-8 text");
        var description = ImportMetadata.Text(text.TrimStart('\uFEFF').ReplaceLineEndings("\n"));
        if (description is not null && description.EnumerateRunes().Count() > MaxCharacters) throw TooLong();
        return description;
    }

    private static FormatException TooLong() =>
        new("The description is longer than the site takes");
}
