using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AlUmmahNow.CrashReporting;

if (args is ["--version"]) return 0;
if (args is not [var app, var folder, var settings, var defaultLocale, var url] ||
    !Uri.TryCreate(url, UriKind.Absolute, out var endpoint) ||
    (endpoint.Scheme != "https" && !(endpoint.IsLoopback && endpoint.Scheme == "http")))
    return 2;

try
{
    using var lease = await LockFolder(folder);
    if (lease is null) return 1;
    if (!MaySend()) return 0;
    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(3) };
    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(12));
    foreach (var path in Directory.EnumerateFiles(folder, "*.json").OrderBy(File.GetCreationTimeUtc).Take(32))
    {
        if (!MaySend()) break;
        var id = Path.GetFileNameWithoutExtension(path);
        if (!Guid.TryParseExact(id, "N", out _) || new FileInfo(path).Length > 64 * 1024) continue;

        PendingCrash? report;
        try
        {
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            report = JsonSerializer.Deserialize(source, CrashJson.Default.PendingCrash)?.Scrub();
        }
        catch (Exception ex) when (ex is JsonException or FileNotFoundException) { continue; }
        if (report is null || report.App != app) continue;

        var fingerprint = "fp_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join("\n", report.App, report.Platform, report.Kind, report.Stack)))).ToLowerInvariant();
        var batch = new
        {
            batch_id = id,
            sent_at_ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            app = new { platform = report.Platform, app_version = report.Version, os_version = report.OsVersion, locale = report.Locale },
            events = new[]
            {
                new
                {
                    id,
                    kind = "crash",
                    name = "desktop_crash",
                    timestamp_ms = report.Timestamp,
                    session_id = id,
                    properties = new { kind = report.Kind, message = report.Message, stack = report.Stack, desktopApp = report.App, fingerprint },
                },
            },
        };

        var accepted = false;
        for (var attempt = 0; attempt < 2 && !budget.IsCancellationRequested; attempt++)
        {
            if (!MaySend()) return 0;
            if (!File.Exists(path)) break;
            try
            {
                using var content = new StringContent(JsonSerializer.Serialize(batch), Encoding.UTF8, "application/json");
                using var response = await http.PostAsync(endpoint, content, budget.Token);
                accepted = response.IsSuccessStatusCode;
                if (accepted || ((int)response.StatusCode < 500 && (int)response.StatusCode != 408)) break;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                // Retry once within the process budget; the same event ID is used on every attempt.
            }
        }
        WriteLog(accepted ? "Delivered pending crash report" : "Delivery deferred");
        if (!accepted) return 1;
        File.Delete(path);
    }
    return 0;
}
catch (IOException) { return 1; }
catch (UnauthorizedAccessException) { return 1; }

static async Task<FileStream?> LockFolder(string folder)
{
    for (var attempt = 0; attempt < 12; attempt++)
    {
        try
        {
            return new FileStream(Path.Combine(folder, ".reporter.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) when (attempt < 11)
        {
            await Task.Delay(250);
        }
    }
    return null;
}

bool MaySend()
{
    var enabled = PendingCrash.Settings(settings, defaultLocale).Enabled;
    if (enabled == false) PendingCrash.DeleteReports(folder);
    return enabled == true;
}

void WriteLog(string message)
{
    try
    {
        var path = Path.Combine(Path.GetDirectoryName(folder)!, "crash-reporter.log");
        if (new FileInfo(path) is { Exists: true, Length: > 32_768 }) File.Delete(path);
        File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}");
    }
    catch (IOException) { }
    catch (UnauthorizedAccessException) { }
}
