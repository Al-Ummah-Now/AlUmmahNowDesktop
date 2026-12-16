using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using AlUmmahNow.CrashReporting;
using AlUmmahNow.CoreBridge.Logging;

namespace AlUmmahNow.App.Services;

/// <summary>Persists new crashes synchronously and hands off delivery to the packaged reporter.</summary>
public sealed class DesktopCrashReports
{
    private static DesktopCrashReports? _current;
    private readonly ConditionalWeakTable<Exception, object> _captured = new();
    private readonly object _gate = new();
    private readonly string _folder;
    private readonly string _settings;
    private readonly string _app;
    private readonly string _version;
    private readonly Uri _endpoint;
    private readonly string _defaultLocale;
    private readonly bool _active;

    private DesktopCrashReports(string app, string version, string state, string settings, string locale, Uri endpoint, bool active)
    {
        _app = app;
        _version = version;
        _folder = Path.Combine(state, "logs", "pending-crashes");
        _settings = settings;
        _defaultLocale = locale;
        _endpoint = endpoint;
        _active = active;
    }

    public static DesktopCrashReports Start(string app, string version, string state, string settings, string defaultLocale)
    {
        var environment = AppEnvironment.Resolve(Environment.GetEnvironmentVariable("AUN_ENV"), AppEnvironment.BuildDefault);
        var endpoint = new Uri(environment.VideosApi, "/api/v1/telemetry/batches");
        var active = !Demo.DemoHooks.Demo;
#if DEMO_HOOKS
        if (Demo.DemoHooks.Demo && OperatingSystem.IsWindows() &&
            Environment.GetEnvironmentVariable("AUN_TEST_CRASH_PROFILE") is { Length: > 0 } profile)
        {
            state = profile;
            settings = Path.Combine(profile, "settings.json");
        }
        if (Uri.TryCreate(Environment.GetEnvironmentVariable("AUN_TEST_CRASH_ENDPOINT"), UriKind.Absolute, out var mock)
            && mock.IsLoopback && mock.Scheme == "http")
        {
            endpoint = mock;
            active = true;
        }
#endif
        var reports = new DesktopCrashReports(app, version, state, settings, defaultLocale, endpoint, active);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) reports.Capture(ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            // Keep the aggregate here so Describe can find the originating stack across its children.
            reports.Capture(args.Exception);
            Log.For("crash").Error("unobserved task exception", args.Exception);
        };
        _current = reports;
        reports.Spawn();
        return reports;
    }

    public void Capture(Exception exception)
    {
        lock (_gate)
        {
            if (_captured.TryGetValue(exception, out _)) return;
            _captured.Add(exception, new object());
        }
        if (!IsWindows)
        {
            try
            {
                var log = Path.GetDirectoryName(_folder)!;
                Directory.CreateDirectory(log);
                File.AppendAllText(Path.Combine(log, "crash.log"),
                    $"{DateTimeOffset.UtcNow:O} {_version}{Environment.NewLine}{LogScrubber.Scrub(exception.ToString())}{Environment.NewLine}");
            }
            catch (Exception)
            {
                // A broken log must not interfere with capturing a report.
            }
        }
        if (!_active) return;
        try
        {
            var (enabled, locale) = PendingCrash.Settings(_settings, _defaultLocale);
            if (enabled != true) return;
            var os = Environment.OSVersion.Version;
            var (kind, message, stack) = Describe(exception);
            var report = new PendingCrash(_app, IsWindows ? "windows" : "linux", _version,
                os.ToString(os.Build < 0 ? 2 : 3), locale, kind, message, stack, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Scrub();
            Directory.CreateDirectory(_folder);
            var path = Path.Combine(_folder, Guid.NewGuid().ToString("N"));
            using (var file = new FileStream(path + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, report, CrashJson.Default.PendingCrash);
                file.Flush(flushToDisk: true);
            }
            lock (_gate)
            {
                if (PendingCrash.Settings(_settings, _defaultLocale).Enabled != true)
                {
                    File.Delete(path + ".tmp");
                    return;
                }
                File.Move(path + ".tmp", path + ".json");
            }
            Spawn();
        }
        catch (Exception)
        {
            // A failure recording diagnostics must not replace the original exception.
        }
    }

    /// <summary>Returns the fault's type, message and stack without source file paths.</summary>
    public static (string Kind, string Message, string Stack) Describe(Exception exception)
    {
        var shown = exception;
        while (shown is AggregateException { InnerExceptions.Count: > 0 } aggregate) shown = aggregate.InnerExceptions[0];

        if (exception is AggregateException)
        {
            // A task can carry several exceptions. Search past stackless exceptions and wrappers.
            foreach (var fault in TaskFaults(exception))
            {
                var faultStack = new StackTrace(fault, false);
                if (faultStack.FrameCount > 0)
                    return (fault.GetType().FullName ?? "Exception", fault.Message, faultStack.ToString());
            }
        }

        return (shown.GetType().FullName ?? "Exception", shown.Message, new StackTrace(exception, false).ToString());
    }

    private static IEnumerable<Exception> TaskFaults(Exception exception)
    {
        if (exception is AggregateException aggregate)
        {
            foreach (var child in aggregate.InnerExceptions)
                foreach (var fault in TaskFaults(child))
                    yield return fault;
        }
        else
        {
            yield return exception;
            if (exception.InnerException is { } inner)
                foreach (var fault in TaskFaults(inner))
                    yield return fault;
        }
    }

    /// <summary>Discard unsent crash reports after saving the disabled setting.</summary>
    public static void DiscardPending()
    {
        if (_current is not { _active: true } reports) return;
        try
        {
            lock (reports._gate)
                PendingCrash.DeleteReports(reports._folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.For("crash").Warn("Pending crash reports could not all be removed locally", ex);
            reports.Spawn();
        }
    }

    private static bool IsWindows => System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows);

    private void Spawn()
    {
        if (!_active || !Directory.Exists(_folder)) return;
        try
        {
            var binary = Path.Combine(AppContext.BaseDirectory, "AlUmmahNowCrashReporter" + (IsWindows ? ".exe" : ""));
            var process = new ProcessStartInfo(binary)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in new[] { _app, _folder, _settings, _defaultLocale, _endpoint.AbsoluteUri })
                process.ArgumentList.Add(argument);
            using var child = Process.Start(process);
        }
        catch (Exception)
        {
            // Pending reports remain available on the next launch.
        }
    }
}
