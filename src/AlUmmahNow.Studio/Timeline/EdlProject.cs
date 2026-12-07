using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Timeline;

/// <summary>The export size and rate (the project's <c>settings</c>).</summary>
public sealed record ProjectSettings(int Width, int Height, double Fps, int SampleRate, int Channels);

/// <summary>Renders a flattened edit list to an MP4 (H.264 + AAC) on the platform's media stack (GES, MediaComposition).</summary>
public interface ITimelineRenderer
{
    /// <summary>Progress 0…1. Throws on failure; a cancelled render throws <see cref="OperationCanceledException"/>.</summary>
    /// <remarks><paramref name="titles"/> are picture-sized transparent PNGs laid over the video at their times.</remarks>
    Task RenderAsync(FlattenedTimeline timeline, ProjectSettings settings, IReadOnlyList<TitleOverlay> titles, string output, IProgress<double> progress, CancellationToken cancellationToken);
}

/// <summary>
/// The parts of Core's project format (schema v1) the editor writes itself: a new project and its sources. Every
/// timeline edit goes through Core (<see cref="IEdlEditing"/>), never through these helpers.
/// </summary>
public static class EdlProject
{
    public const string VideoTrack = "v1";

    public static string New(string id, string title, DateTimeOffset now)
    {
        var ms = now.ToUnixTimeMilliseconds();
        var project = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["id"] = id,
            ["metadata"] = new JsonObject { ["title"] = title, ["createdAtMs"] = ms, ["updatedAtMs"] = ms },
            ["settings"] = new JsonObject { ["width"] = 1280, ["height"] = 720, ["fps"] = 30.0, ["sampleRate"] = 48000, ["channels"] = 2 },
            ["sources"] = new JsonArray(),
            ["tracks"] = new JsonArray { new JsonObject { ["id"] = VideoTrack, ["kind"] = "video" } },
        };
        return project.ToJsonString();
    }

    /// <summary>
    /// Adds a probed file as a source. The first video source sets the export size and rate (even dimensions, the rate
    /// capped at 60), so an export matches what was shot.
    /// </summary>
    public static string AddSource(string json, string sourceId, string path, MediaSourceInfo info)
    {
        var project = Parse(json);
        var sources = project["sources"] as JsonArray ?? new JsonArray();
        project["sources"] = sources;
        var first = !sources.Any(s => s?["video"] != null);
        var source = new JsonObject
        {
            ["id"] = sourceId,
            ["path"] = path,
            ["durationMs"] = Math.Max(0, info.DurationMs ?? 0),
        };
        if (info.HasVideo)
        {
            source["video"] = new JsonObject { ["codec"] = Or(info.VideoCodec, "h264"), ["width"] = info.Width, ["height"] = info.Height, ["fps"] = info.Fps > 0 ? info.Fps : 30.0 };
        }

        if (info.HasAudio)
        {
            source["audio"] = new JsonObject { ["codec"] = Or(info.AudioCodec, "aac"), ["sampleRate"] = info.SampleRate > 0 ? info.SampleRate : 48000, ["channels"] = info.Channels > 0 ? info.Channels : 2 };
        }

        sources.Add(source);
        if (first && info.HasVideo && info.Width > 0 && info.Height > 0)
        {
            var portrait = info.Rotation % 180 != 0;
            var settings = project["settings"] as JsonObject ?? new JsonObject();
            settings["width"] = Even(portrait ? info.Height : info.Width);
            settings["height"] = Even(portrait ? info.Width : info.Height);
            settings["fps"] = Math.Min(60, info.Fps > 0 ? info.Fps : 30.0);
            project["settings"] = settings;
        }

        return project.ToJsonString();
    }

    /// <summary>
    /// The first unlocked title track (a project from another app may already have one), adding
    /// <see cref="TitleTemplates.TrackId"/> when there is none, so new titles have a place.
    /// </summary>
    public static (string Json, string TrackId) EnsureTitleTrack(string json)
    {
        var project = Parse(json);
        var tracks = project["tracks"] as JsonArray ?? new JsonArray();
        project["tracks"] = tracks;
        foreach (var t in tracks.OfType<JsonObject>())
        {
            if (t["kind"]?.GetValue<string>() == "title" && t["locked"]?.GetValue<bool>() != true && t["muted"]?.GetValue<bool>() != true && t["id"]?.GetValue<string>() is { Length: > 0 } id) return (json, id);
        }

        var trackId = TitleTemplates.TrackId;
        while (tracks.Any(t => t?["id"]?.GetValue<string>() == trackId)) trackId += "_";
        tracks.Add(new JsonObject { ["id"] = trackId, ["kind"] = "title" });
        return (project.ToJsonString(), trackId);
    }

    public static ProjectSettings Settings(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var s = doc.RootElement.TryGetProperty("settings", out var v) ? v : default;
        int I(string name, int fallback) => s.ValueKind == JsonValueKind.Object && s.TryGetProperty(name, out var p) && p.TryGetInt32(out var x) ? x : fallback;
        var fps = s.ValueKind == JsonValueKind.Object && s.TryGetProperty("fps", out var f) && f.TryGetDouble(out var d) ? d : 30;
        return new ProjectSettings(I("width", 1280), I("height", 720), fps, I("sampleRate", 48000), I("channels", 2));
    }

    public static int SourceCount(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("sources", out var s) && s.ValueKind == JsonValueKind.Array ? s.GetArrayLength() : 0;
    }

    /// <summary>The source's display name (a server video title override, else file name), for clip labels.</summary>
    public static IReadOnlyDictionary<string, string> SourceNames(string json, IReadOnlyDictionary<string, string>? overrides = null)
    {
        using var doc = JsonDocument.Parse(json);
        var names = new Dictionary<string, string>();
        if (doc.RootElement.TryGetProperty("sources", out var s) && s.ValueKind == JsonValueKind.Array)
        {
            foreach (var src in s.EnumerateArray())
            {
                if (src.TryGetProperty("id", out var idEl) && src.TryGetProperty("path", out var pEl))
                {
                    var id = idEl.GetString() ?? "";
                    var path = pEl.GetString() ?? "";
                    if (overrides != null && overrides.TryGetValue(id, out var custom) && !string.IsNullOrWhiteSpace(custom))
                    {
                        names[id] = custom;
                    }
                    else if (overrides != null && StudioProjectsRules.SourceVideoId(path) is { } vid && overrides.TryGetValue(vid, out var byVideo) && !string.IsNullOrWhiteSpace(byVideo))
                    {
                        names[id] = byVideo;
                    }
                    else if (StudioProjectsRules.SourceVideoId(path) is { } serverVideoId)
                    {
                        names[id] = serverVideoId;
                    }
                    else
                    {
                        names[id] = Path.GetFileNameWithoutExtension(path);
                    }
                }
            }
        }

        return names;
    }

    /// <summary>True when a source path references a server video (<c>aun:video:&lt;id&gt;</c>).</summary>
    public static bool IsServerSource(string? path) => StudioProjectsRules.SourceVideoId(path) != null;

    /// <summary>
    /// Replaces an existing source with the same id or appends <paramref name="sourceJson"/> to <c>sources</c>,
    /// keeping <c>sources[0]</c> and <c>settings</c> untouched (web <c>StudioTimeline.tsx</c>).
    /// </summary>
    public static string UpsertSourceJson(string projectJson, string sourceJson)
    {
        var project = Parse(projectJson);
        var source = Parse(sourceJson);
        var id = source["id"]?.GetValue<string>();
        if (string.IsNullOrEmpty(id)) throw new JsonException("Source has no id");
        var sources = project["sources"] as JsonArray ?? new JsonArray();
        project["sources"] = sources;
        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i]?["id"]?.GetValue<string>() == id)
            {
                sources[i] = source;
                return project.ToJsonString();
            }
        }

        sources.Add(source);
        return project.ToJsonString();
    }

    /// <summary>Reads the project's primary source (<c>sources[0]</c>): id, durationMs, and raw JSON.</summary>
    public static (string Id, long DurationMs, string Json)? PrimarySource(string projectJson)
    {
        using var doc = JsonDocument.Parse(projectJson);
        if (!doc.RootElement.TryGetProperty("sources", out var sources) || sources.ValueKind != JsonValueKind.Array || sources.GetArrayLength() == 0)
        {
            return null;
        }

        var first = sources[0];
        var id = first.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
        var duration = first.TryGetProperty("durationMs", out var durEl) && durEl.TryGetInt64(out var d) ? d : 0;
        if (string.IsNullOrEmpty(id) || duration <= 0) return null;
        return (id!, duration, first.GetRawText());
    }

    /// <summary>
    /// Drops secondary sources no clip references while keeping <c>sources[0]</c>, matching shared-types
    /// <c>pruneStudioTimelineSources</c>.
    /// </summary>
    public static string PruneUnusedSources(string projectJson)
    {
        var project = Parse(projectJson);
        if (project["sources"] is not JsonArray sources || sources.Count <= 1) return projectJson;
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        if (project["tracks"] is JsonArray tracks)
        {
            foreach (var track in tracks.OfType<JsonObject>())
            {
                if (track["clips"] is not JsonArray clips) continue;
                foreach (var clip in clips.OfType<JsonObject>())
                {
                    if (clip["sourceId"]?.GetValue<string>() is { Length: > 0 } sid) referenced.Add(sid);
                }
            }
        }

        var changed = false;
        for (var i = sources.Count - 1; i >= 1; i--)
        {
            var sid = sources[i]?["id"]?.GetValue<string>();
            if (sid == null || !referenced.Contains(sid))
            {
                sources.RemoveAt(i);
                changed = true;
            }
        }

        return changed ? project.ToJsonString() : projectJson;
    }

    /// <summary>
    /// True for an existing, fully qualified local file. Project files can come from anyone, so a source on a UNC or
    /// device path (which would make Windows authenticate to that host), a URI, or a missing file is never opened.
    /// </summary>
    public static bool IsLocalMediaPath(string? path)
    {
        // The shape is checked before any file system call: even asking whether a UNC file exists contacts its host.
        if (path == null || !HasLocalShape(path)) return false;
        try
        {
            var info = new FileInfo(path);
            return info.Exists && (info.Attributes & (FileAttributes.Directory | FileAttributes.Device)) == 0;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Windows: drive-rooted (<c>C:\…</c>) and still not UNC once normalised. Elsewhere: rooted at a single
    /// <c>/</c>. Never two leading separators in any mix (<c>\\</c>, <c>//</c>, <c>\/</c>, <c>/\</c>), never a URI.
    /// </summary>
    public static bool HasLocalShape(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 2 || path.Contains("://", StringComparison.Ordinal) || path.IndexOf('\0') >= 0) return false;
        static bool Sep(char c) => c == '\\' || c == '/';
        if (Sep(path[0]) && Sep(path[1])) return false;
        if (OperatingSystem.IsWindows())
        {
            if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || !Sep(path[2])) return false;
            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return false;
            }

            return full.Length >= 3 && char.IsAsciiLetter(full[0]) && full[1] == ':' && !(Sep(full[0]) && Sep(full[1]));
        }

        return path[0] == '/' && Path.IsPathFullyQualified(path);
    }

    /// <summary>Every source path in the project.</summary>
    public static IReadOnlyList<string> SourcePaths(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var paths = new List<string>();
        if (doc.RootElement.TryGetProperty("sources", out var s) && s.ValueKind == JsonValueKind.Array)
        {
            foreach (var src in s.EnumerateArray()) paths.Add(src.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "");
        }

        return paths;
    }

    /// <summary>Stamps <c>metadata.updatedAtMs</c>.</summary>
    public static string Touch(string json, DateTimeOffset now)
    {
        var project = Parse(json);
        if (project["metadata"] is JsonObject m) m["updatedAtMs"] = now.ToUnixTimeMilliseconds();
        return project.ToJsonString();
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json) as JsonObject ?? throw new JsonException("Project is not an object");

    private static int Even(int v) => Math.Max(2, v & ~1);

    private static string Or(string value, string fallback) => string.IsNullOrEmpty(value) ? fallback : value;
}

/// <summary>Editor times and file names, the same on every platform.</summary>
public static class EditorTime
{
    /// <summary>
    /// The time axis is never mirrored: 0:00 sits on the left in Arabic too, as on the Mac editor and in video editors
    /// generally. Only the toolbars, the clip list and labels follow the interface direction.
    /// </summary>
    public const bool TimeIsRtl = false;

    /// <summary>Saved projects are Core's EDL JSON.</summary>
    public const string ProjectExtension = ".aunedit";

    /// <summary>m:ss.t (or h:mm:ss.t) in Latin digits; pages show it through <c>Localizer.CueTime</c>.</summary>
    public static string Format(long ms)
    {
        ms = Math.Max(0, ms);
        var tenths = ms / 100 % 10;
        var seconds = ms / 1000;
        var h = seconds / 3600;
        var m = seconds / 60 % 60;
        var s = seconds % 60;
        static string Two(long v) => v.ToString(NumberFormatInfo.InvariantInfo).PadLeft(2, '0');
        var tail = Two(s) + "." + tenths.ToString(NumberFormatInfo.InvariantInfo);
        return h > 0
            ? h.ToString(NumberFormatInfo.InvariantInfo) + ":" + Two(m) + ":" + tail
            : m.ToString(NumberFormatInfo.InvariantInfo) + ":" + tail;
    }
}

/// <summary>Maps timeline milliseconds to pixels, mirrored in RTL. Pure, shared by each platform's timeline.</summary>
public sealed record TimelineViewport(double PixelsPerMs, double Width, bool IsRtl, double Inset = 0)
{
    /// <summary>Fits <paramref name="durationMs"/> into <paramref name="width"/> with an inset at both ends.</summary>
    public static TimelineViewport Fit(long durationMs, double width, bool isRtl, double inset = 12) =>
        new(Math.Max(1e-6, (width - (2 * inset)) / Math.Max(1000, durationMs)), width, isRtl, inset);

    public double ToX(long ms)
    {
        var x = Inset + (ms * PixelsPerMs);
        return IsRtl ? Width - x : x;
    }

    public long ToMs(double x) => (long)Math.Round(((IsRtl ? Width - x : x) - Inset) / PixelsPerMs);
}
