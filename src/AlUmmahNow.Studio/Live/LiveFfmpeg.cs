using System.Text.RegularExpressions;

namespace AlUmmahNow.Studio.Live;

/// <summary>The server's ffmpeg command as this computer's shell takes it when it is pasted.</summary>
public static class LiveFfmpeg
{
    /// <summary>What stands for the person's own video file; the page says to put its path here.</summary>
    public const string VideoFile = "video.mp4";

    /// <summary>
    /// The server ends its lines with a backslash: PowerShell and cmd would run each line as a command of its own, so there
    /// the command is one line. The place of the video file is a quoted name, not a bare word.
    /// </summary>
    public static string Command(string example, bool windows)
    {
        var command = Regex.Replace(example, @"-i (INPUT|input\.mp4)(?=\s|$)", $"-i \"{VideoFile}\"");
        return windows ? Regex.Replace(command, @"\s*\\\r?\n\s*", " ").Trim() : command;
    }
}
