#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// The demo's caption versions. The first video has them in every state people meet daily, the third has runs under way
/// and failed ones, and the fifth is on a server without versions, with its one draft per language.
/// </summary>
internal sealed class DemoCaptions
{
    public const string Versions = "demo-v1", Runs = "demo-v3", OldServer = "demo-v5";

    private readonly object _gate = new();
    private readonly Dictionary<string, List<CaptionVersionText>> _versions = new();
    private readonly Dictionary<string, List<CaptionJob>> _jobs = new();
    private readonly Dictionary<Guid, IReadOnlyList<CaptionJob>> _requests = new();
    private readonly Dictionary<Guid, TranscriptReceipt> _transcripts = new();

    public DemoCaptions()
    {
        var ar = new[]
        {
            Cue("c1", 0, 2600, "السلام عليكم ورحمة الله وبركاته"),
            Cue("c2", 2600, 6100, "نبدأ اليوم مع أول آية من سورة الكهف"),
            new CaptionCue("c3", 6100, 9800, new[] { CaptionSegment.Quran("{\"type\":\"quran\",\"range\":\"18:1\",\"status\":\"accepted\"}") }),
            Cue("c4", 9800, 13400, "وفيها حمد الله على إنزال الكتاب"),
            Cue("c5", 13400, 17000, "ثم نتأمل معنى الآية"),
            Cue("c6", 17000, 20500, "شاركونا أسئلتكم في التعليقات"),
        };
        var en = new[]
        {
            Cue("e1", 0, 2600, "Peace be upon you all."),
            Cue("e2", 2600, 6100, "Today we start with the first verse of Surat al-Kahf."),
        };
        _versions[Versions] = new List<CaptionVersionText>
        {
            Of("ar", 4, CaptionKind.Transcribe, At(13, 18, 0), ar, v => v with { CueCount = 214, PendingQuran = 2 }),
            Of("en", 2, CaptionKind.Translate, At(13, 9, 30), en, v => v with { CueCount = 214, LinesNeedingReview = 3, SourceVersionId = Id("ar", 3), SourceLanguage = "ar", SourceNumber = 3 }),
            Of("ar", 3, CaptionKind.Device, At(12, 17, 40), ar, v => v with { Edited = true, Revision = 5, Published = true, PublishedRevision = 5, PublishedAt = At(12, 19, 0), CueCount = 208 }),
            Of("en", 1, CaptionKind.Translate, At(11, 20, 5), en, v => v with { Edited = true, Revision = 3, Published = true, PublishedRevision = 2, PublishedAt = At(11, 21, 0), CueCount = 196, SourceVersionId = Id("ar", 2), SourceLanguage = "ar", SourceNumber = 2 }),
            Of("ar", 2, CaptionKind.Upload, At(11, 15, 20), ar, v => v with { CueCount = 196 }),
            Of("ar", 1, CaptionKind.Review, At(10, 8, 15), ar, v => v with { CueCount = 201 }),
        };
        // Waiting for the site's caption budget: Studio only says "Waiting to start"
        _jobs[Versions] = new List<CaptionJob>
        {
            new() { Id = "job-2", Language = "ur", Kind = "translate", SourceLanguage = "ar", SourceVersionId = Id("ar", 3), Status = CaptionJobStatus.WaitingBudget, MinutesReserved = 11, CreatedAt = At(13, 18, 5) },
        };

        _versions[Runs] = new List<CaptionVersionText>
        {
            Run("ar", 3, CaptionKind.Transcribe, At(13, 18, 0), "run-1"),
            Failed("ar", 2, CaptionKind.Transcribe, At(13, 12, 0), "audio_unavailable"),
            Of("ar", 1, CaptionKind.Upload, At(12, 10, 0), ar, v => v with { Published = true, PublishedRevision = 1, PublishedAt = At(12, 10, 5), CueCount = 96 }),
            Run("en", 1, CaptionKind.Translate, At(13, 18, 2), "run-2"),
            Failed("tr", 1, CaptionKind.Translate, At(13, 11, 0), "source_changed"),
        };
        _jobs[Runs] = new List<CaptionJob>
        {
            new() { Id = "run-2", Language = "en", Kind = "translate", SourceLanguage = "ar", SourceVersionId = Id("ar", 1), VersionId = Id("en", 1), Status = CaptionJobStatus.Translating, ProgressDone = 3, ProgressTotal = 10, MinutesReserved = 11, CreatedAt = At(13, 18, 2) },
            new() { Id = "run-1", Language = "ar", VersionId = Id("ar", 3), Status = CaptionJobStatus.Transcribing, ProgressDone = 7, ProgressTotal = 12, MinutesReserved = 11, CreatedAt = At(13, 18, 0) },
        };

        _versions[OldServer] = new List<CaptionVersionText>
        {
            Draft(new CaptionDraftSummary { Language = "ar", Version = 3, Origin = CaptionOrigin.OnDevice, Edited = true, CueCount = 118, PublishedVersion = 2, UpdatedAt = At(13, 18, 0) }, ar),
            Draft(new CaptionDraftSummary { Language = "en", Version = 1, Origin = CaptionOrigin.Translation, CueCount = 118, UpdatedAt = At(12, 18, 0) }, en),
        };
    }

    private static DateTimeOffset At(int day, int hour, int minute) => new(2026, 11, day, hour, minute, 0, TimeSpan.Zero);

    private static string Id(string language, int number) => "cv_01KA1DEMO" + language.ToUpperInvariant() + $"{number}".PadLeft(12, '0');

    private static CaptionCue Cue(string id, int start, int end, string text) => new(id, start, end, new[] { CaptionSegment.Text(text) });

    private static CaptionVersionText Of(string language, int number, CaptionKind kind, DateTimeOffset at, IReadOnlyList<CaptionCue> cues, Func<CaptionVersion, CaptionVersion> more) =>
        new(more(new CaptionVersion { Id = Id(language, number), Number = number, Language = language, Kind = kind, CueCount = cues.Count, CreatedAt = at, UpdatedAt = at }), cues);

    private static CaptionVersionText Run(string language, int number, CaptionKind kind, DateTimeOffset at, string job) =>
        Of(language, number, kind, at, Array.Empty<CaptionCue>(), v => Sourced(v with { State = CaptionVersionState.InProgress, Revision = 0, JobId = job }));

    private static CaptionVersionText Failed(string language, int number, CaptionKind kind, DateTimeOffset at, string error) =>
        Of(language, number, kind, at, Array.Empty<CaptionCue>(), v => Sourced(v with { State = CaptionVersionState.Failed, Revision = 0, Error = error }));

    private static CaptionVersion Sourced(CaptionVersion v) =>
        v.Kind == CaptionKind.Translate ? v with { SourceVersionId = Id("ar", 1), SourceLanguage = "ar", SourceNumber = 1 } : v;

    private static CaptionVersionText Draft(CaptionDraftSummary summary, IReadOnlyList<CaptionCue> cues) => new(CaptionVersion.FromDraft(summary), cues);

    private List<CaptionVersionText> All(string videoId)
    {
        if (!_versions.TryGetValue(videoId, out var list)) _versions[videoId] = list = new List<CaptionVersionText>();
        return list;
    }

    private List<CaptionJob> JobsOf(string videoId)
    {
        if (!_jobs.TryGetValue(videoId, out var list)) _jobs[videoId] = list = new List<CaptionJob>();
        return list;
    }

    private int At(string videoId, string id)
    {
        var at = All(videoId).FindIndex(v => v.Version.Id == id);
        return at >= 0 ? at : throw StudioApiException.FromServer("version_not_found", 404, "version_not_found");
    }

    private int Next(string videoId, string language) =>
        All(videoId).Where(v => v.Version.Language == language).Select(v => v.Version.Number).DefaultIfEmpty(0).Max() + 1;

    public CaptionVersionList List(string videoId)
    {
        lock (_gate) return new CaptionVersionList(All(videoId).Select(v => v.Version).ToList());
    }

    public CaptionVersionText One(string videoId, string id)
    {
        lock (_gate) return All(videoId)[At(videoId, id)];
    }

    public CaptionVersion Save(string videoId, string id, int baseRevision, IReadOnlyList<CaptionCue> cues)
    {
        lock (_gate)
        {
            var at = At(videoId, id);
            var old = All(videoId)[at].Version;
            if (old.Revision != baseRevision) throw StudioApiException.FromServer("draft_conflict", 409, "draft_conflict");
            var saved = old with { Revision = old.Revision + 1, Edited = true, CueCount = cues.Count, UpdatedAt = DateTimeOffset.UtcNow };
            All(videoId)[at] = new CaptionVersionText(saved, CueEditing.ForSaving(cues));
            return saved;
        }
    }

    public void Delete(string videoId, string id)
    {
        lock (_gate)
        {
            var at = At(videoId, id);
            var version = All(videoId)[at].Version;
            if (version.Published && !version.IsDraft) throw StudioApiException.FromServer("version_published", 409, "version_published");
            All(videoId).RemoveAt(at);
        }
    }

    /// <summary>One version per language is published: the others of the language stop being.</summary>
    public CaptionVersion Publish(string videoId, string id, bool publish)
    {
        lock (_gate)
        {
            var list = All(videoId);
            var at = At(videoId, id);
            var version = list[at].Version;
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i].Version.Language != version.Language || (i != at && !publish)) continue;
                var on = publish && i == at;
                list[i] = new CaptionVersionText(list[i].Version with
                {
                    Published = on, PublishedAt = on ? DateTimeOffset.UtcNow : null, PublishedRevision = on ? version.Revision : null,
                }, list[i].Cues);
            }

            return list[at].Version;
        }
    }

    public IReadOnlyList<CaptionJob> Jobs(string videoId)
    {
        lock (_gate) return JobsOf(videoId).ToList();
    }

    /// <summary>A new run in each language, whatever is there already; the same press asked twice starts it once.</summary>
    public IReadOnlyList<CaptionJob> Start(string videoId, IReadOnlyList<string> languages, Guid requestId, CaptionVersion? source = null)
    {
        lock (_gate)
        {
            if (_requests.TryGetValue(requestId, out var before)) return before;
            var started = new List<CaptionJob>();
            foreach (var language in languages)
            {
                var number = Next(videoId, language);
                var job = new CaptionJob
                {
                    Id = "job-" + requestId.ToString("N").Substring(0, 6) + language, Language = language, Kind = source == null ? "transcribe" : "translate",
                    Status = CaptionJobStatus.Queued, MinutesReserved = 11, CreatedAt = DateTimeOffset.UtcNow, VersionId = Id(language, number),
                    SourceVersionId = source?.Id, SourceLanguage = source?.Language,
                };
                All(videoId).Insert(0, new CaptionVersionText(new CaptionVersion
                {
                    Id = job.VersionId, Number = number, Language = language, Kind = source == null ? CaptionKind.Transcribe : CaptionKind.Translate, Revision = 0,
                    State = CaptionVersionState.InProgress, JobId = job.Id, CreatedAt = job.CreatedAt, SourceVersionId = source?.Id, SourceLanguage = source?.Language, SourceNumber = source?.Number,
                }, Array.Empty<CaptionCue>()));
                JobsOf(videoId).Insert(0, job);
                started.Add(job);
            }

            return _requests[requestId] = started;
        }
    }

    public CaptionVersion? Source(string videoId, string? id, string language)
    {
        lock (_gate)
        {
            var own = All(videoId).Select(v => v.Version).Where(v => v.Language == language && v.State == CaptionVersionState.Ready).ToList();
            return own.FirstOrDefault(v => v.Id == id) ?? own.FirstOrDefault(v => v.Published) ?? own.FirstOrDefault();
        }
    }

    /// <summary>A cancelled run leaves no version.</summary>
    public CaptionJob Cancel(string videoId, string jobId)
    {
        lock (_gate)
        {
            var jobs = JobsOf(videoId);
            var at = jobs.FindIndex(j => j.Id == jobId);
            if (at < 0) throw StudioApiException.FromServer("job_not_found", 404, "job_not_found");
            jobs[at] = jobs[at] with { Status = CaptionJobStatus.Cancelled };
            All(videoId).RemoveAll(v => v.Version.JobId == jobId);
            return jobs[at];
        }
    }

    public TranscriptReceipt Transcript(string videoId, string language, OnDeviceTranscript transcript)
    {
        lock (_gate)
        {
            if (_transcripts.TryGetValue(transcript.RequestId, out var before)) return before;
            var number = Next(videoId, language);
            var cues = transcript.Segments.Select((s, i) => Cue("d" + (i + 1), s.StartMs, s.EndMs, s.Text)).ToList();
            All(videoId).Insert(0, Of(language, number, CaptionKind.Device, DateTimeOffset.UtcNow, cues, v => v));
            return _transcripts[transcript.RequestId] = new TranscriptReceipt { Segments = cues.Count, VersionId = Id(language, number), Number = number };
        }
    }
}
#endif
