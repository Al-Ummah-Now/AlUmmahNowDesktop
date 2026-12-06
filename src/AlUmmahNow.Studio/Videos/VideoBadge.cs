using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Videos;

/// <summary>The chip on a video's card: its Studio status, or Public/Private once it is published.</summary>
public static class VideoBadge
{
    public enum Tone { Public, Private, Busy, Bad }

    /// <summary>The chip's i18n key and tone.</summary>
    public static (string Key, Tone Tone) Of(StudioVideo video)
    {
        switch (video.StudioStatus)
        {
            case StudioContentStatus.Scheduled: return ("studio.videos.status.scheduled", Tone.Busy);
            case StudioContentStatus.Drafts: return ("studio.videos.status.draft", Tone.Private);
            case StudioContentStatus.Processing: return ("studio.videos.status.processing", Tone.Busy);
            case StudioContentStatus.InReview: return ("studio.videos.status.in_review", Tone.Busy);
            case StudioContentStatus.NotApproved: return ("studio.videos.status.not_approved", Tone.Bad);
            case StudioContentStatus.Failed: return ("studio.videos.status.failed", Tone.Bad);
            case StudioContentStatus.Published: break;
            default:
                // An answer without a Studio status: its upload status
                if (video.Status is StudioVideoStatus.Failed) return ("studio.videos.status.failed", Tone.Bad);
                if (video.Status is StudioVideoStatus.Processing) return ("studio.videos.status.processing", Tone.Busy);
                if (video.Status is StudioVideoStatus.Uploading) return ("studio.videos.status.uploading", Tone.Busy);
                break;
        }

        return video.IsPublic ? ("studio.upload.visibility.public", Tone.Public) : ("studio.upload.visibility.private", Tone.Private);
    }
}
