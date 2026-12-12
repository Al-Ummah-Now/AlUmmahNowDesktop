using System.Text.RegularExpressions;

namespace AlUmmahNow.Studio.Upload;

/// <summary>(Ported from the Tools importer.) Compare the cues across WebVTT, SubRip and SubViewer without changing the uploaded file.</summary>
internal static class CaptionComparison
{
    private const string Timestamp = @"(?:[0-9]+:)?[0-5][0-9]:[0-5][0-9][.,][0-9]{3}";
    private static readonly Regex Timing = new(
        $@"^(?<start>{Timestamp})(?:[ \t]*-->[ \t]*|[ \t]*,[ \t]*)(?<end>{Timestamp})(?:[ \t]+(?<settings>.+))?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Spaces = new(@"[ \t]+");
    private static readonly Regex Blocks = new(@"\n{2,}");

    // A positive signal for competing candidates. The server performs full cue validation.
    private const string Clock = @"(?:[0-9]{1,2}:)?[0-5][0-9]:[0-5][0-9](?:[.,][0-9]{1,3})?";
    private static readonly Regex Cue = new($@"(?m)^[ \t]*{Clock}[ \t]*(?:-->|,)[ \t]*{Clock}[^\n]*\n[ \t]*\S",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static bool HasTimedCue(string text) => Cue.IsMatch(text.ReplaceLineEndings("\n")
        .Replace("\uFEFF", "").Replace("\u200E", "").Replace("\u200F", ""));

    public static string Normalize(string path, string content)
    {
        var text = string.Join('\n', content.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim())).Trim();
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var vtt = extension == ".vtt";
        var blocks = Blocks.Split(text);
        var cues = new List<string>();
        if (vtt)
        {
            var header = blocks[0].Split('\n');
            if (!IsKind(header[0], "WEBVTT")) return extension + "\n" + text;
            // Keep header directives such as X-TIMESTAMP-MAP, which change playback.
            if (header.Length > 1) cues.Add(string.Join('\n', header.Skip(1)));
            blocks = blocks[1..];
        }
        foreach (var block in blocks)
        {
            var lines = block.Split('\n');
            if (vtt && IsKind(lines[0], "NOTE")) continue;
            if (vtt && lines[0] is "STYLE" or "REGION")
            {
                cues.Add(block);
                continue;
            }

            var timingLine = 0;
            if (lines.Length > 1 && (vtt && !lines[0].Contains("-->") ||
                extension == ".srt" && lines[0].All(char.IsAsciiDigit))) timingLine = 1;
            var timing = Timing.Match(lines[timingLine]);
            if (!timing.Success || timingLine + 1 >= lines.Length) return extension + "\n" + text;

            var settings = Spaces.Replace(timing.Groups["settings"].Value, " ");
            cues.Add($"{NormalizeTime(timing.Groups["start"].Value)} --> {NormalizeTime(timing.Groups["end"].Value)} {settings}\n{string.Join('\n', lines.Skip(timingLine + 1))}");
        }
        return string.Join("\n\n", cues);
    }

    private static bool IsKind(string line, string kind) => line == kind || line.StartsWith(kind + " ", StringComparison.Ordinal);

    private static string NormalizeTime(string value)
    {
        var parts = value.Replace(',', '.').Split(':');
        var hours = parts.Length == 3 ? parts[0].TrimStart('0') : "";
        return string.Concat(hours.Length == 0 ? "0" : hours, ":", parts[^2], ":", parts[^1]);
    }
}
