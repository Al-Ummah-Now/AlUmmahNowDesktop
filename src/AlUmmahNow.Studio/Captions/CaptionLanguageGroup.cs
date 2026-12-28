using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Captions;

/// <summary>The versions of one language, newest first, and the one viewers see.</summary>
public sealed class CaptionLanguageGroup
{
    public const int Recent = 3;

    public CaptionLanguageGroup(string language, IReadOnlyList<CaptionVersion> versions)
    {
        Language = language;
        Versions = versions;
        var ready = 0;
        Shortlist = versions.Where(v => v.State switch
        {
            CaptionVersionState.InProgress => true,
            CaptionVersionState.Failed => ready == 0,
            _ => ++ready <= Recent,
        }).ToList();
    }

    public string Language { get; }
    public IReadOnlyList<CaptionVersion> Versions { get; }
    public CaptionVersion? Published => Versions.FirstOrDefault(v => v.Published);

    /// <summary>
    /// The newest three with captions in them, every run under way, and a failure nothing came after: a failed run never
    /// pushes a good version out.
    /// </summary>
    public IReadOnlyList<CaptionVersion> Shortlist { get; }

    public bool HasMore => Shortlist.Count < Versions.Count;

    /// <summary>
    /// Every version with the state its run is in now, and a run whose version the list does not have yet. A cancelled
    /// run leaves no version.
    /// </summary>
    public static IReadOnlyList<CaptionVersion> Merge(IReadOnlyList<CaptionVersion> versions, IReadOnlyList<CaptionJob> jobs)
    {
        var merged = jobs
            .Where(j => j.IsActive && !versions.Any(v => Makes(j, v)))
            .Select(j => new CaptionVersion
            {
                Id = j.VersionId ?? "job:" + j.Id, Language = j.Language, Kind = j.Kind == "translate" ? CaptionKind.Translate : CaptionKind.Transcribe,
                State = CaptionVersionState.InProgress, CreatedAt = j.CreatedAt, JobId = j.Id, SourceVersionId = j.SourceVersionId, SourceLanguage = j.SourceLanguage,
            }).ToList();
        foreach (var version in versions)
        {
            var status = version.State == CaptionVersionState.Ready ? null : JobOf(version, jobs)?.Status;
            if (status == CaptionJobStatus.Cancelled) continue;
            merged.Add(status switch
            {
                null or CaptionJobStatus.Ready => version,
                CaptionJobStatus.Failed => version with { State = CaptionVersionState.Failed },
                _ => version with { State = CaptionVersionState.InProgress },
            });
        }

        return merged;
    }

    private static bool Makes(CaptionJob job, CaptionVersion version) => job.VersionId == version.Id || job.Id == version.JobId;

    /// <summary>The run that makes a version, by either side's id.</summary>
    public static CaptionJob? JobOf(CaptionVersion version, IReadOnlyList<CaptionJob> jobs) => jobs.FirstOrDefault(j => Makes(j, version));

    /// <summary>The video's own language first, then the others by code, so a language never moves when a run ends.</summary>
    public static IReadOnlyList<CaptionLanguageGroup> Group(IReadOnlyList<CaptionVersion> versions, string? videoLanguage) => versions
        .GroupBy(v => v.Language)
        .OrderBy(g => g.Key == videoLanguage ? 0 : 1).ThenBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => new CaptionLanguageGroup(g.Key, g.ToList())).ToList();
}
