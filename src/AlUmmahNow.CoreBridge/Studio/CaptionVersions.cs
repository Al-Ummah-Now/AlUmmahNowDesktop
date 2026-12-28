using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>What made a caption version (<c>kind</c> in the versions API).</summary>
    public enum CaptionKind { Unknown, Transcribe, Translate, Upload, Device, Import, Review }

    public enum CaptionVersionState { Ready, InProgress, Failed }

    /// <summary>The file formats a version downloads as.</summary>
    public enum CaptionFormat { Vtt, Srt }

    /// <summary>
    /// One version of a video's captions in one language (<c>GET /api/videos/:id/captions/versions</c>). A video can have
    /// many per language; viewers see at most the published one.
    /// </summary>
    public sealed record CaptionVersion
    {
        private const string DraftPrefix = "draft:";

        public string Id { get; set; } = "";

        /// <summary>The short number people see, counted per video and language ("Version 3"); 0 when it has none.</summary>
        public int Number { get; set; }

        public string Language { get; set; } = "";
        public CaptionKind Kind { get; set; }

        /// <summary>Counts this version's edits; a save or publish names the one it was made from.</summary>
        public int Revision { get; set; } = 1;

        public CaptionVersionState State { get; set; }

        /// <summary>Why a failed run failed, as a code.</summary>
        public string? Error { get; set; }

        public bool Edited { get; set; }
        public int CueCount { get; set; }

        /// <summary>Quran suggestions the creator has not accepted yet.</summary>
        public int PendingQuran { get; set; }

        /// <summary>Lines of a machine translation nobody has checked.</summary>
        public int LinesNeedingReview { get; set; }

        public DateTimeOffset? CreatedAt { get; set; }
        public DateTimeOffset? UpdatedAt { get; set; }
        public string? CreatedBy { get; set; }
        public string? JobId { get; set; }

        /// <summary>What a translation was made from. The language and number stay when that version is deleted.</summary>
        public string? SourceVersionId { get; set; }

        public string? SourceLanguage { get; set; }
        public int? SourceNumber { get; set; }
        public bool Published { get; set; }
        public DateTimeOffset? PublishedAt { get; set; }
        public int? PublishedRevision { get; set; }

        /// <summary>Published, and edited since: viewers still see it as it was.</summary>
        public bool EditedSincePublishing => Published && PublishedRevision is int seen && seen != Revision;

        /// <summary>The only draft of a language on a server without versions. It has no number, no id to copy and no Unpublish.</summary>
        public bool IsDraft => DraftLanguage(Id) != null;

        internal static string? DraftLanguage(string id) =>
            id.StartsWith(DraftPrefix, StringComparison.Ordinal) ? id.Substring(DraftPrefix.Length) : null;

        public static CaptionVersion FromDraft(CaptionDraftSummary draft) => new CaptionVersion
        {
            Id = DraftPrefix + draft.Language,
            Language = draft.Language,
            Kind = draft.Origin switch
            {
                CaptionOrigin.Transcription => CaptionKind.Transcribe,
                CaptionOrigin.Translation => CaptionKind.Translate,
                CaptionOrigin.OnDevice => CaptionKind.Device,
                CaptionOrigin.ReviewTranscript => CaptionKind.Review,
                _ => CaptionKind.Unknown,
            },
            Revision = draft.Version,
            Edited = draft.Edited,
            CueCount = draft.CueCount,
            PendingQuran = draft.PendingQuran,
            UpdatedAt = draft.UpdatedAt,
            Published = draft.IsPublished,
            PublishedAt = draft.PublishedAt,
            PublishedRevision = draft.PublishedVersion,
        };
    }

    /// <summary>Every version of a video's captions, newest first.</summary>
    public sealed class CaptionVersionList
    {
        public CaptionVersionList(IReadOnlyList<CaptionVersion> versions, IReadOnlyList<CaptionClaim>? claims = null)
        {
            Versions = versions;
            Claims = claims ?? Array.Empty<CaptionClaim>();
        }

        public IReadOnlyList<CaptionVersion> Versions { get; }

        /// <summary>Transcripts a server without versions is still turning into drafts; empty elsewhere.</summary>
        public IReadOnlyList<CaptionClaim> Claims { get; }
    }

    /// <summary>One version with its lines (<c>GET …/captions/versions/:id</c>).</summary>
    public sealed class CaptionVersionText
    {
        public CaptionVersionText(CaptionVersion version, IReadOnlyList<CaptionCue> cues)
        {
            Version = version;
            Cues = cues;
        }

        public CaptionVersion Version { get; }
        public IReadOnlyList<CaptionCue> Cues { get; }
    }

    /// <summary>What the server answers to a transcript: how many lines it took and the version it becomes.</summary>
    public sealed class TranscriptReceipt
    {
        public int Segments { get; set; }

        /// <summary>Null from a server without versions.</summary>
        public string? VersionId { get; set; }

        public int? Number { get; set; }
    }

    /// <summary>Reads the versions JSON.</summary>
    public static class CaptionVersionJson
    {
        public static CaptionVersion Version(JsonElement e) => new CaptionVersion
        {
            Id = J.Str(e, "id") ?? "",
            Number = (int)J.Num(e, "number"),
            Language = J.Str(e, "language") ?? "",
            Kind = J.Str(e, "kind") switch
            {
                "transcribe" => CaptionKind.Transcribe,
                "translate" => CaptionKind.Translate,
                "upload" => CaptionKind.Upload,
                "device" => CaptionKind.Device,
                "import" => CaptionKind.Import,
                "review" => CaptionKind.Review,
                _ => CaptionKind.Unknown,
            },
            Revision = (int)(J.NumOrNull(e, "version") ?? 1),
            State = J.Str(e, "state") switch
            {
                "in_progress" => CaptionVersionState.InProgress,
                "failed" => CaptionVersionState.Failed,
                _ => CaptionVersionState.Ready,
            },
            Error = J.Str(e, "error"),
            Edited = J.Bool(e, "edited"),
            // The list sends `cues` as a count; one version sends the cue array and `cueCount`.
            CueCount = (int)(J.NumOrNull(e, "cueCount") ?? J.NumOrNull(e, "cues") ?? 0),
            PendingQuran = (int)J.Num(e, "pendingQuran"),
            LinesNeedingReview = (int)J.Num(e, "linesNeedingReview"),
            CreatedAt = J.Date(e, "createdAt"),
            UpdatedAt = J.Date(e, "updatedAt"),
            CreatedBy = e.TryGetProperty("createdBy", out var by) ? J.Str(by, "name") : null,
            JobId = J.Str(e, "jobId"),
            SourceVersionId = J.Str(e, "sourceVersionId"),
            SourceLanguage = J.Str(e, "sourceLanguage"),
            SourceNumber = J.NumOrNull(e, "sourceNumber") is double n ? (int)n : (int?)null,
            Published = J.Bool(e, "published"),
            PublishedAt = J.Date(e, "publishedAt"),
            PublishedRevision = J.NumOrNull(e, "publishedVersion") is double p ? (int)p : (int?)null,
        };

        public static CaptionVersionList List(JsonElement data) =>
            new CaptionVersionList(J.Array(data, "versions").Select(Version).Where(v => v.Id.Length > 0 && v.Language.Length > 0).ToList());

        public static CaptionVersionText Text(JsonElement data) =>
            new CaptionVersionText(Version(data), J.Array(data, "cues").Select(CaptionJson.Cue).ToList());

        /// <summary><c>{version: {…}}</c>, as publish and unpublish answer.</summary>
        public static CaptionVersion Enveloped(JsonElement data) =>
            data.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Object ? Version(v) : Version(data);

        public static TranscriptReceipt Receipt(JsonElement data) => new TranscriptReceipt
        {
            Segments = (int)J.Num(data, "segments"),
            VersionId = J.Str(data, "versionId"),
            Number = J.NumOrNull(data, "number") is double n ? (int)n : (int?)null,
        };
    }
}
