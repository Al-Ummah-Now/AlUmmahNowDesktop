using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Live;

/// <summary>
/// Exports provider-neutral encoder settings (<see cref="StudioLiveIngest"/>) into an OBS Studio profile folder
/// (<c>basic.ini</c> + <c>service.json</c>) or standalone <c>service.json</c>, for both RTMP/SRT and HTTPS-HLS ingest.
/// </summary>
public static class ObsProfileExport
{
    public const string HiddenKeyMask = "••••••••••••••••";
    public const string InlineSecretMask = "••••••••";
    private const string BaseProfilePrefix = "Al Ummah Now";
    private const int MaxProfileFolderChars = 64;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Replaces occurrences of <paramref name="secret"/> in <paramref name="text"/> while the key is hidden.</summary>
    public static string MaskSecret(string? text, string? secret)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (string.IsNullOrEmpty(secret)) return text!;
        return text!.Replace(secret!, InlineSecretMask, StringComparison.Ordinal);
    }

    /// <summary>Safe OBS profile directory &amp; display name for <paramref name="channelName"/>.</summary>
    public static string ProfileName(string? channelName)
    {
        var cleaned = CleanFileComponent(channelName);
        if (cleaned.Length == 0) return BaseProfilePrefix;
        var combined = BaseProfilePrefix + " - " + cleaned;
        return combined.Length <= MaxProfileFolderChars ? combined : combined.Substring(0, MaxProfileFolderChars).TrimEnd();
    }

    /// <summary>Builds OBS <c>service.json</c> (<c>rtmp_custom</c>) for <paramref name="ingest"/>.</summary>
    public static string ServiceJson(StudioLiveIngest ingest)
    {
        ValidateIngest(ingest);
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "rtmp_custom");
            writer.WriteStartObject("settings");
            writer.WriteString("server", ingest.Url);
            writer.WriteString("key", ingest.StreamKey);
            writer.WriteBoolean("use_auth", false);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
    }

    /// <summary>
    /// Builds OBS <c>basic.ini</c> for <paramref name="ingest"/>. RTMP/SRT uses Simple stream output;
    /// HTTPS-HLS uses Advanced Custom Output (FFmpeg) pushing fMP4 HLS segments over HTTP PUT.
    /// </summary>
    public static string BasicIni(StudioLiveIngest ingest, string? profileName = null)
    {
        ValidateIngest(ingest);
        var cleanName = CleanSingleLine(string.IsNullOrWhiteSpace(profileName) ? BaseProfilePrefix : profileName!.Trim());
        var sb = new StringBuilder();
        sb.Append("[General]\n");
        sb.Append("Name=").Append(cleanName).Append("\n\n");

        if (ingest.Protocol == StudioLiveProtocol.HttpsHls)
        {
            var target = ingest.Url.TrimEnd('/') + "/" + ingest.StreamKey + "/720";
            sb.Append("[Output]\n");
            sb.Append("Mode=Advanced\n\n");
            sb.Append("[AdvOut]\n");
            sb.Append("TrackIndex=1\n");
            sb.Append("RecType=FFmpeg\n");
            sb.Append("FFOutputToFile=false\n");
            sb.Append("FFURL=").Append(target).Append("/index.m3u8\n");
            sb.Append("FFFormat=hls\n");
            sb.Append("FFFormatMimeType=application/vnd.apple.mpegurl\n");
            sb.Append("FFMCustom=hls_time=2 hls_list_size=6 hls_segment_type=fmp4 hls_flags=independent_segments+program_date_time hls_start_number_source=epoch method=PUT http_persistent=1 hls_fmp4_init_filename=init.mp4 hls_segment_filename=")
              .Append(target)
              .Append("/seg_%d.m4s\n");
            sb.Append("FFVBitrate=2800\n");
            sb.Append("FFVGOPSize=60\n");
            sb.Append("FFUseRescale=false\n");
            sb.Append("FFVEncoder=libx264\n");
            sb.Append("FFABitrate=128\n");
            sb.Append("FFAudioTrack=1\n");
            sb.Append("FFAEncoder=aac\n");
        }
        else
        {
            sb.Append("[Output]\n");
            sb.Append("Mode=Simple\n\n");
            sb.Append("[SimpleOutput]\n");
            sb.Append("VBitrate=4500\n");
            sb.Append("StreamEncoder=x264\n");
            sb.Append("ABitrate=128\n");
            sb.Append("Preset=veryfast\n");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Locates the local OBS Studio <c>basic/profiles</c> directory if OBS has created its configuration folder on this machine,
    /// or null when OBS is not present (so the UI can ask where to save).
    /// </summary>
    public static string? DetectObsProfilesDirectory(
        Func<string, string?>? getEnv = null,
        string? homeDirectory = null,
        string? appDataDirectory = null,
        bool? isWindows = null,
        bool? isMacOs = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var win = isWindows ?? OperatingSystem.IsWindows();
        var mac = !win && (isMacOs ?? OperatingSystem.IsMacOS());
        var home = homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var candidates = new List<string>();
        if (win)
        {
            var appData = appDataDirectory ?? env("APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(appData)) candidates.Add(Path.Combine(appData, "obs-studio"));
        }
        else if (mac)
        {
            if (!string.IsNullOrEmpty(home)) candidates.Add(Path.Combine(home, "Library", "Application Support", "obs-studio"));
        }
        else
        {
            var xdg = env("XDG_CONFIG_HOME");
            if (!string.IsNullOrEmpty(xdg)) candidates.Add(Path.Combine(xdg!, "obs-studio"));
            if (!string.IsNullOrEmpty(home))
            {
                candidates.Add(Path.Combine(home, ".config", "obs-studio"));
                candidates.Add(Path.Combine(home, ".var", "app", "com.obsproject.Studio", "config", "obs-studio"));
            }
        }

        foreach (var obsRoot in candidates)
        {
            if (Directory.Exists(obsRoot)) return Path.Combine(obsRoot, "basic", "profiles");
        }

        return null;
    }

    /// <summary>Writes <c>basic.ini</c> and <c>service.json</c> into a profile subdirectory under <paramref name="profilesRootDirectory"/>.</summary>
    public static (string ProfileName, string DirectoryPath) WriteProfile(string profilesRootDirectory, StudioLiveIngest ingest, string? channelName)
    {
        if (string.IsNullOrWhiteSpace(profilesRootDirectory)) throw new ArgumentException("Target directory is required.", nameof(profilesRootDirectory));
        ValidateIngest(ingest);
        var profile = ProfileName(channelName);
        var targetDir = Path.Combine(profilesRootDirectory, profile);
        CreateRestrictedDirectory(targetDir);
        WriteSecretFile(Path.Combine(targetDir, "basic.ini"), BasicIni(ingest, profile));
        WriteSecretFile(Path.Combine(targetDir, "service.json"), ServiceJson(ingest));
        return (profile, targetDir);
    }

    /// <summary>Writes a standalone OBS <c>service.json</c> file with owner-only permissions where supported.</summary>
    public static void WriteServiceFile(string filePath, StudioLiveIngest ingest)
    {
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("File path is required.", nameof(filePath));
        ValidateIngest(ingest);
        var parent = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        WriteSecretFile(filePath, ServiceJson(ingest));
    }

    private static void ValidateIngest(StudioLiveIngest ingest)
    {
        if (ingest == null) throw new ArgumentNullException(nameof(ingest));
        if (string.IsNullOrWhiteSpace(ingest.Url) || HasControlChars(ingest.Url))
        {
            throw new ArgumentException("Ingest URL is missing or contains invalid characters.", nameof(ingest));
        }

        if (string.IsNullOrWhiteSpace(ingest.StreamKey) || HasControlChars(ingest.StreamKey))
        {
            throw new ArgumentException("Stream key is missing or contains invalid characters.", nameof(ingest));
        }
    }

    private static bool HasControlChars(string value)
    {
        foreach (var ch in value)
        {
            if (ch < 0x20 || ch == 0x7F) return true;
        }

        return false;
    }

    private static string CleanSingleLine(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch >= 0x20 && ch != 0x7F) sb.Append(ch);
        }

        return sb.ToString();
    }

    private static string CleanFileComponent(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '/', '\\', ':', '*', '?', '"', '<', '>', '|' };
        var sb = new StringBuilder();
        foreach (var ch in raw!.Trim())
        {
            if (ch < 0x20 || ch == 0x7F || invalid.Contains(ch)) continue;
            sb.Append(ch);
        }

        var result = sb.ToString().Trim().Trim('.');
        return result;
    }

    private static void CreateRestrictedDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }

        Directory.CreateDirectory(path);
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
    }

    private static void WriteSecretFile(string path, string content)
    {
        File.WriteAllText(path, content, Utf8NoBom);
        if (OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
    }
}
