#if DEMO_HOOKS
using System.Text.Json;
using System.Text.Json.Nodes;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Timeline;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Server Studio Projects for CI frames (AUN_DEMO=1): realistic server Core EDL v1 projects for the demo channel's
/// videos, with a completed server export ready for Download / Replace / Save as new / Restore original and an active
/// caption timing review banner on <c>demo-v1</c>. Nothing is sent over the network.
/// </summary>
public sealed class DemoStudioProjects : IStudioProjectsApi
{
    public const string PrimaryVideoId = "demo-v1";
    public const string SeededRevision = "11111111-1111-4111-8111-111111111111";

    private readonly object _gate = new();
    private readonly string _language;
    private readonly Dictionary<string, DemoProjectEntry> _projects = new(StringComparer.Ordinal);
    private readonly Dictionary<(string VideoId, string ExportId), StudioExportState> _exports = new();
    private readonly Dictionary<(string VideoId, string ExportId, StudioPublishMode Mode), StudioPublication> _publications = new();

    private sealed class DemoProjectEntry
    {
        public string ProjectJson = "";
        public string? Revision;
        public bool CaptionTimingReview;
        public string? ActiveExportId;
    }

    public DemoStudioProjects(string language = "en")
    {
        _language = language;
        var titles = DemoTransport.VideoTitlesIn(language);
        var durations = new[] { 120_000L, 95_000L, 65_000L, 80_000L, 110_000L, 48_000L, 74_000L, 52_000L };

        for (var i = 0; i < titles.Count; i++)
        {
            var id = "demo-v" + (i + 1);
            var isPrimary = id == PrimaryVideoId;
            var projectJson = isPrimary
                ? BuildPrimaryProjectJson(titles[0], durations[0], titles[2], durations[2])
                : BuildSingleClipProjectJson(id, titles[i], durations[i]);
            _projects[id] = new DemoProjectEntry
            {
                ProjectJson = projectJson,
                Revision = isPrimary ? SeededRevision : null,
                CaptionTimingReview = isPrimary,
                ActiveExportId = isPrimary ? SeededRevision : null,
            };
        }

        _exports[(PrimaryVideoId, SeededRevision)] = new StudioExportState(SeededRevision, StudioExportStatus.Ready);
    }

    private static string BuildSingleClipProjectJson(string videoId, string title, long durationMs)
    {
        var now = 1_733_500_000_000L;
        var project = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["id"] = "project-" + videoId,
            ["metadata"] = new JsonObject { ["title"] = title, ["createdAtMs"] = now, ["updatedAtMs"] = now },
            ["settings"] = new JsonObject { ["width"] = 1280, ["height"] = 720, ["fps"] = 30.0, ["sampleRate"] = 48000, ["channels"] = 2 },
            ["sources"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "source",
                    ["path"] = StudioProjectsRules.VideoSourcePrefix + videoId,
                    ["durationMs"] = durationMs,
                    ["video"] = new JsonObject { ["codec"] = "h264", ["width"] = 1280, ["height"] = 720, ["fps"] = 30.0 },
                },
            },
            ["tracks"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "video",
                    ["kind"] = "video",
                    ["clips"] = new JsonArray
                    {
                        new JsonObject { ["id"] = "clip", ["sourceId"] = "source", ["inMs"] = 0, ["outMs"] = durationMs, ["timelineStartMs"] = 0 },
                    },
                },
            },
            ["transitions"] = new JsonArray(),
            ["markers"] = new JsonArray(),
        };
        return project.ToJsonString();
    }

    private static string BuildPrimaryProjectJson(string title1, long dur1, string title2, long dur2)
    {
        var now = 1_733_500_000_000L;
        var project = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["id"] = "project-" + PrimaryVideoId,
            ["metadata"] = new JsonObject { ["title"] = title1, ["createdAtMs"] = now, ["updatedAtMs"] = now },
            ["settings"] = new JsonObject { ["width"] = 1280, ["height"] = 720, ["fps"] = 30.0, ["sampleRate"] = 48000, ["channels"] = 2 },
            ["sources"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "source",
                    ["path"] = StudioProjectsRules.VideoSourcePrefix + PrimaryVideoId,
                    ["durationMs"] = dur1,
                    ["video"] = new JsonObject { ["codec"] = "h264", ["width"] = 1280, ["height"] = 720, ["fps"] = 30.0 },
                },
                new JsonObject
                {
                    ["id"] = "source-demo-v3",
                    ["path"] = StudioProjectsRules.VideoSourcePrefix + "demo-v3",
                    ["durationMs"] = dur2,
                    ["video"] = new JsonObject { ["codec"] = "h264", ["width"] = 1280, ["height"] = 720, ["fps"] = 30.0 },
                },
            },
            ["tracks"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "video",
                    ["kind"] = "video",
                    ["clips"] = new JsonArray
                    {
                        new JsonObject { ["id"] = "clip-1", ["sourceId"] = "source", ["inMs"] = 0, ["outMs"] = 60_000, ["timelineStartMs"] = 0 },
                        new JsonObject { ["id"] = "clip-2", ["sourceId"] = "source", ["inMs"] = 75_000, ["outMs"] = dur1, ["timelineStartMs"] = 60_000 },
                        new JsonObject { ["id"] = "clip-3", ["sourceId"] = "source-demo-v3", ["inMs"] = 0, ["outMs"] = 30_000, ["timelineStartMs"] = 105_000 },
                    },
                },
                new JsonObject
                {
                    ["id"] = "titles",
                    ["kind"] = "title",
                    ["titles"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["id"] = "title-1",
                            ["startMs"] = 5_000,
                            ["durationMs"] = 6_000,
                            ["text"] = new JsonObject { ["ar"] = "قناة النور", ["en"] = "Noor Channel" },
                            ["style"] = new JsonObject
                            {
                                ["fontFamily"] = "Noto Sans Arabic",
                                ["sizePt"] = 28,
                                ["color"] = "#ffffff",
                                ["background"] = "#1f4c60",
                                ["position"] = "lowerThird",
                            },
                        },
                    },
                },
            },
            ["transitions"] = new JsonArray(),
            ["markers"] = new JsonArray(),
        };
        return project.ToJsonString();
    }

    public Task<StudioProjectState> GetProjectAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_projects.TryGetValue(videoId, out var entry))
            {
                throw StudioApiException.FromServer("Video not found", 404, "video_not_found");
            }

            return Task.FromResult(new StudioProjectState(entry.ProjectJson, entry.Revision, entry.CaptionTimingReview, entry.ActiveExportId));
        }
    }

    public Task<StudioProjectState> SaveProjectAsync(string channelId, string videoId, string? revision, string projectJson, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_projects.TryGetValue(videoId, out var entry))
            {
                throw StudioApiException.FromServer("Video not found", 404, "video_not_found");
            }

            if (entry.Revision != revision)
            {
                throw StudioApiException.FromServer("Project changed", 409, "project_changed");
            }

            entry.ProjectJson = EdlProject.PruneUnusedSources(projectJson);
            entry.Revision = Guid.NewGuid().ToString();
            return Task.FromResult(new StudioProjectState(entry.ProjectJson, entry.Revision, entry.CaptionTimingReview, entry.ActiveExportId));
        }
    }

    public Task<StudioTimelineSource> GetTimelineSourceAsync(string channelId, string videoId, string sourceVideoId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var titles = DemoTransport.VideoTitlesIn(_language);
            var index = sourceVideoId.StartsWith("demo-v", StringComparison.Ordinal) && int.TryParse(sourceVideoId.Substring(6), out var n) ? n - 1 : -1;
            if (index < 0 || index >= titles.Count)
            {
                throw StudioApiException.FromServer("Video not found", 404, "video_not_found");
            }

            var durationMs = 45_000L + (index * 5_000L);
            var sourceId = sourceVideoId == videoId ? "source" : "source-" + sourceVideoId;
            var path = StudioProjectsRules.VideoSourcePrefix + sourceVideoId;
            var sourceObj = new JsonObject
            {
                ["id"] = sourceId,
                ["path"] = path,
                ["durationMs"] = durationMs,
                ["video"] = new JsonObject { ["codec"] = "h264", ["width"] = 1280, ["height"] = 720, ["fps"] = 30.0 },
            };
            return Task.FromResult(new StudioTimelineSource(sourceObj.ToJsonString(), sourceId, path, durationMs, titles[index], ""));
        }
    }

    public Task<StudioExportState> CreateExportAsync(string channelId, string videoId, string revision, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_projects.TryGetValue(videoId, out var entry))
            {
                throw StudioApiException.FromServer("Video not found", 404, "video_not_found");
            }

            if (entry.Revision != revision)
            {
                throw StudioApiException.FromServer("Project changed", 409, "project_changed");
            }

            var export = new StudioExportState(revision, StudioExportStatus.Ready);
            _exports[(videoId, revision)] = export;
            return Task.FromResult(export);
        }
    }

    public Task<StudioExportState> GetExportAsync(string channelId, string videoId, string exportId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_exports.TryGetValue((videoId, exportId), out var export))
            {
                return Task.FromResult(export);
            }

            throw StudioApiException.FromServer("Export not found", 404, "export_not_found");
        }
    }

    public async Task DownloadExportAsync(string channelId, string videoId, string exportId, Stream destination, CancellationToken cancellationToken = default)
    {
        // Minimal valid ftyp MP4 header bytes for demo downloads.
        var bytes = new byte[] { 0x00, 0x00, 0x00, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m', 0x00, 0x00, 0x02, 0x00, (byte)'i', (byte)'s', (byte)'o', (byte)'m', (byte)'m', (byte)'p', (byte)'4', (byte)'1' };
        await destination.WriteAsync(bytes, 0, bytes.Length, cancellationToken).ConfigureAwait(false);
    }

    public Task<StudioPublication> PublishExportAsync(string channelId, string videoId, string exportId, StudioPublishMode mode, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_projects.TryGetValue(videoId, out var entry))
            {
                throw StudioApiException.FromServer("Video not found", 404, "video_not_found");
            }

            var targetId = mode == StudioPublishMode.Draft ? exportId : videoId;
            var review = mode == StudioPublishMode.Replace;
            if (mode == StudioPublishMode.Replace)
            {
                entry.ActiveExportId = exportId;
                entry.CaptionTimingReview = true;
            }
            else if (mode == StudioPublishMode.Revert)
            {
                entry.ActiveExportId = null;
                entry.CaptionTimingReview = false;
            }

            var pub = new StudioPublication(targetId, StudioPublicationStatus.Ready, review);
            _publications[(videoId, exportId, mode)] = pub;
            return Task.FromResult(pub);
        }
    }

    public Task<StudioPublication> GetPublicationAsync(string channelId, string videoId, string exportId, StudioPublishMode mode, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_publications.TryGetValue((videoId, exportId, mode), out var pub))
            {
                return Task.FromResult(pub);
            }

            throw StudioApiException.FromServer("Publication not found", 404, "publication_not_found");
        }
    }

    public Task DismissCaptionTimingReviewAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_projects.TryGetValue(videoId, out var entry))
            {
                throw StudioApiException.FromServer("Video not found", 404, "video_not_found");
            }

            entry.CaptionTimingReview = false;
            return Task.CompletedTask;
        }
    }
}

/// <summary>CI scenes for Server Studio Projects (§4b) on the Timeline page.</summary>
public static class ServerProjectScenes
{
    public const string ServerProject = "editor-server";

    public static bool Is(string? scene) => scene == ServerProject;

    public static async Task RunAsync(ServerProjectViewModel vm, string scene)
    {
        if (scene != ServerProject) return;
        await vm.LoadVideosAsync();
        await vm.OpenVideoByIdAsync(DemoStudioProjects.PrimaryVideoId);
    }

    public static bool Ok(ServerProjectViewModel vm, EditorViewModel editor, string scene) =>
        scene == ServerProject
        && vm.IsServerMode
        && !vm.IsLoadingProject
        && vm.ActiveVideo?.Id == DemoStudioProjects.PrimaryVideoId
        && vm.CaptionTimingReview
        && vm.Export?.Status == StudioExportStatus.Ready
        && vm.CanDownloadExport
        && vm.CanReplaceMedia
        && vm.CanSaveAsNew
        && vm.CanRestoreOriginal
        && editor.Clips.Count >= 3;
}
#endif
