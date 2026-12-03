using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AlUmmahNow.CoreBridge.Logging;

namespace AlUmmahNow.CrashReporting;

internal sealed record PendingCrash(
    string App, string Platform, string Version, string OsVersion, string Locale,
    string Kind, string Message, string Stack, long Timestamp)
{
    public PendingCrash Scrub() => this with
    {
        App = Clean(App, 64),
        Platform = Clean(Platform, 64),
        Version = Clean(Version, 64),
        OsVersion = Clean(OsVersion, 64),
        Locale = Clean(Locale, 32),
        Kind = Clean(Kind, 120),
        Message = Clean(Message, 1024),
        Stack = Clean(Stack, 4096),
    };

    private static string Clean(string? value, int limit)
    {
        var scrubbed = LogScrubber.Scrub(value);
        return scrubbed.Length <= limit ? scrubbed : scrubbed.Substring(0, limit);
    }

    public static void DeleteReports(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            if (Path.GetExtension(path) is not (".json" or ".tmp") ||
                !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)) continue;
            try { File.Delete(path); }
            catch (FileNotFoundException) { }
        }
    }

    public static (bool? Enabled, string Locale) Settings(string path, string defaultLocale)
    {
        try
        {
            using var input = File.OpenRead(path);
            using var json = JsonDocument.Parse(input);
            var root = json.RootElement;
            var enabled = !root.TryGetProperty("SendCrashReports", out var consent) || consent.ValueKind == JsonValueKind.True;
            var language = root.TryGetProperty("Language", out var locale) && locale.ValueKind == JsonValueKind.String
                ? locale.GetString() : null;
            return (enabled, language is "ar" or "en" ? language : defaultLocale);
        }
        catch (FileNotFoundException) { return (true, defaultLocale); }
        catch (DirectoryNotFoundException) { return (true, defaultLocale); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return (null, defaultLocale);
        }
    }
}

[JsonSerializable(typeof(PendingCrash))]
internal sealed partial class CrashJson : JsonSerializerContext { }
