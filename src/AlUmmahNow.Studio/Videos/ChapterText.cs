using System.Text.RegularExpressions;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Videos;

public enum ChapterProblem
{
    /// <summary>Not "MM:SS Title" or "HH:MM:SS Title".</summary>
    Format,

    /// <summary>A start time after the end of the video.</summary>
    PastEnd,

    /// <summary>The first chapter does not start at 0:00.</summary>
    FirstNotZero,

    /// <summary>Shorter than 10 seconds.</summary>
    TooShort,
}

/// <summary>A problem in an imported chapters file; <see cref="Line"/> 0 is the file as a whole.</summary>
public sealed record ChapterError(int Line, ChapterProblem Problem, string Detail = "");

/// <summary>
/// Chapters as text, as web Studio reads them (ChapterUpload, ChapterEditor): "MM:SS Title" or "HH:MM:SS Title"
/// lines, sorted, the first at 0:00, each at least 10 seconds long and ending where the next starts.
/// </summary>
public static partial class ChapterText
{
    public const int MinSeconds = 10;
    public const int MaxTitle = 200;

    /// <summary>The largest chapters file (100 KB).</summary>
    public const int MaxFileBytes = 100 * 1024;

    /// <summary>A chapters file is a .txt or .srt.</summary>
    public static bool IsChapterFile(string fileName) => fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".srt", StringComparison.OrdinalIgnoreCase);

    /// <summary>Seconds from "MM:SS" or "HH:MM:SS" (an empty part counts as 0, as on the web); null otherwise.</summary>
    public static int? ParseTimestamp(string text)
    {
        var parts = Localizer.NormalizeDigits(text).Split(':');
        if (parts.Length is not (2 or 3)) return null;
        var values = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i].Trim();
            if (part.Length == 0)
            {
                values[i] = 0;
                continue;
            }

            if (part.Length > 6 || !part.All(char.IsAsciiDigit)) return null;
            values[i] = int.Parse(part, System.Globalization.NumberStyles.None, System.Globalization.NumberFormatInfo.InvariantInfo);
        }

        return parts.Length == 2 ? values[0] * 60 + values[1] : values[0] * 3600 + values[1] * 60 + values[2];
    }

    /// <summary>"M:SS", or "H:MM:SS" from an hour on, in ASCII digits (a field's text; the page shows its own digits).</summary>
    public static string Clock(int seconds)
    {
        seconds = Math.Max(0, seconds);
        var h = seconds / 3600;
        var m = seconds % 3600 / 60;
        var s = seconds % 60;
        return h > 0 ? Whole(h) + ":" + Whole(m).PadLeft(2, '0') + ":" + Whole(s).PadLeft(2, '0') : Whole(m) + ":" + Whole(s).PadLeft(2, '0');
    }

    private static string Whole(int n)
    {
        if (n == 0) return "0";
        var chars = new Stack<char>();
        while (n > 0)
        {
            chars.Push((char)('0' + n % 10));
            n /= 10;
        }

        return new string(chars.ToArray());
    }

    /// <summary>Reads a chapters file against the video's length.</summary>
    public static (List<VideoChapter> Chapters, List<ChapterError> Errors) Parse(string content, int duration)
    {
        var chapters = new List<VideoChapter>();
        var errors = new List<ChapterError>();
        var lines = content.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var raw = lines[index].Trim();
            if (raw.Length == 0) continue;
            // Timestamps typed with ٠–٩ count like 0–9 (the title keeps its digits as typed)
            var lead = LeadingTime().Match(raw).Value;
            var line = Localizer.NormalizeDigits(lead) + raw.Substring(lead.Length);
            var match = ChapterLine().Match(line);
            if (!match.Success)
            {
                errors.Add(new ChapterError(index + 1, ChapterProblem.Format));
                continue;
            }

            var stamp = match.Groups[1].Value;
            if (ParseTimestamp(stamp) is not int start)
            {
                errors.Add(new ChapterError(index + 1, ChapterProblem.Format, stamp));
                continue;
            }

            if (start > duration)
            {
                errors.Add(new ChapterError(index + 1, ChapterProblem.PastEnd, stamp));
                continue;
            }

            chapters.Add(new VideoChapter { Id = Guid.NewGuid().ToString(), StartTime = start, Title = match.Groups[2].Value.Trim() });
        }

        chapters = chapters.OrderBy(c => c.StartTime).ToList();
        if (chapters.Count > 0 && chapters[0].StartTime != 0) errors.Add(new ChapterError(0, ChapterProblem.FirstNotZero));
        Ends(chapters, duration);
        for (var i = 0; i < chapters.Count; i++)
        {
            if (chapters[i].EndTime - chapters[i].StartTime < MinSeconds) errors.Add(new ChapterError(i + 1, ChapterProblem.TooShort, chapters[i].Title));
        }

        return (chapters, errors);
    }

    /// <summary>Each chapter ends where the next one starts; the last at the end of the video.</summary>
    public static void Ends(IList<VideoChapter> chapters, int duration)
    {
        for (var i = 0; i < chapters.Count; i++) chapters[i].EndTime = i < chapters.Count - 1 ? chapters[i + 1].StartTime : duration;
    }

    [GeneratedRegex("^[0-9٠-٩۰-۹:]+")]
    private static partial Regex LeadingTime();

    [GeneratedRegex(@"^([0-9]{1,2}:[0-9]{2}(?::[0-9]{2})?)\s+(.+)$", RegexOptions.Singleline)]
    private static partial Regex ChapterLine();
}
