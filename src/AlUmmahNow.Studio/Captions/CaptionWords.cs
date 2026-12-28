using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Captions;

/// <summary>How a version is named and described, in one place for the list, the editor and the translation form.</summary>
public static class CaptionWords
{
    /// <summary>"Version 3". A run the list does not have yet, and a draft of a server without versions, have no number.</summary>
    public static string Title(Localizer l, CaptionVersion v) =>
        v.IsDraft ? l["studio.captions.version.draft"]
        : v.Number < 1 ? l["studio.captions.version.new"]
        : l.Format("studio.captions.version.title", l.Number(v.Number));

    /// <summary><c>Arabic · Version 3</c>.</summary>
    public static string TitleWithLanguage(Localizer l, CaptionVersion v) => l.Join(CaptionsViewModel.LanguageName(l, v.Language), Title(l, v));

    /// <summary><c>Automatic transcription · 12 Nov 2026, 3:20 PM</c>, in local time.</summary>
    public static string Made(Localizer l, CaptionVersion v) => l.Join(
        v.Kind == CaptionKind.Unknown ? null : l["studio.captions.kind." + v.Kind.ToString().ToLowerInvariant()],
        (v.CreatedAt ?? v.UpdatedAt) is { } at ? l.DateTime(at) : null);

    /// <summary><c>From Version 2 · Arabic</c>, which stays after that version is deleted.</summary>
    public static string? Source(Localizer l, CaptionVersion v)
    {
        if (v.Kind != CaptionKind.Translate || v.SourceLanguage is not { } language) return null;
        var name = CaptionsViewModel.LanguageName(l, language);
        return v.SourceNumber is int number
            ? l.Join(l.Format("studio.captions.version.from", l.Number(number)), name)
            : l.Format("studio.captions.version.fromLanguage", name);
    }

    /// <summary>"By Yusuf", where the server says who made it.</summary>
    public static string? Author(Localizer l, CaptionVersion v) =>
        v.CreatedBy is { Length: > 0 } by ? l.Format("studio.captions.version.by", Localizer.Isolate(by)) : null;

    /// <summary>Its state beside the title, and the pill's tone; null when there is nothing to say.</summary>
    public static (string Key, string Tone)? Badge(CaptionVersion v) =>
        v.EditedSincePublishing ? ("studio.captions.state.outdated", "busy")
        : v.Published ? ("studio.captions.state.published", "good")
        : v.Edited ? ("studio.captions.state.edited", "quiet") : null;

    /// <summary><c>412 captions · 3 lines to check · 1 Quran suggestion to review</c>.</summary>
    public static string Contents(Localizer l, CaptionVersion v) => l.Join(
        l.Plural("studio.captions.cues", v.CueCount),
        v.LinesNeedingReview > 0 ? l.Plural("studio.captions.linesToCheck", v.LinesNeedingReview) : null,
        v.PendingQuran > 0 ? l.Plural("studio.captions.pendingQuran", v.PendingQuran) : null);

    /// <summary>"Viewers see Version 3"; an older server's one draft in a language has no number to name.</summary>
    public static string ViewersSee(Localizer l, CaptionLanguageGroup group) => group.Published is { } p
        ? p.IsDraft ? l["studio.captions.viewersSeeSome"] : l.Format("studio.captions.viewersSee", Title(l, p)) : l["studio.captions.viewersSeeNone"];

    /// <summary>What a run is doing now.</summary>
    public static string Step(Localizer l, CaptionJob? job) =>
        job == null ? l["studio.captions.step.preparing"] : CaptionTranslateViewModel.StepText(job).Show(l);

    /// <summary>Why a run failed, in words; the server's codes are never shown.</summary>
    public static string FailedKey(CaptionVersion v, CaptionJob? job) => FailedKey(v.Error ?? job?.Error, v.Kind == CaptionKind.Translate);

    public static string FailedKey(string? code, bool translation) => "studio.captions.failed." + (code is
        "audio_unavailable" or "transcription_failed" or "no_speech" or "language_unsupported" or "video_gone" or "source_missing" or "source_changed" or "translation_failed" or "transcript_gone"
        ? code : translation ? "translation_failed" : "failed");

    /// <summary>The file's name in the save dialog: "captions-ar-v3".</summary>
    public static string FileName(CaptionVersion v) => "captions-" + v.Language + (v.Number > 0 ? "-v" + v.Number : "");

    public static string Extension(CaptionFormat format) => format == CaptionFormat.Srt ? ".srt" : ".vtt";
}
