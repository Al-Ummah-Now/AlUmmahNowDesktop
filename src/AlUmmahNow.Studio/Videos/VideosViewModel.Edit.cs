using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Videos;

/// <summary>The Videos page opens web Studio's full editor for one video.</summary>
public sealed partial class VideosViewModel
{
    /// <summary>The editor's services; without them Edit keeps the quick edit dialog.</summary>
    public VideoEditServices? EditServices { get; set; }

    public bool FullEditorOn => EditServices != null;

    /// <summary>The editor for one listed video, or null without a channel or services.</summary>
    public VideoEditViewModel? CreateEdit(StudioVideo video, Func<DateTimeOffset>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (EditServices is not { } services || _shell.ActiveChannel is not { } channel) return null;
        var context = new VideoEditContext(services, channel.Id, video.Id, Can, FeatureOn, _language, _shell.ReportAuthRequired, now, delay);
        return new VideoEditViewModel(context, _api, video);
    }

    /// <summary>The quick edit dialog's values.</summary>
    public VideoEdit CreateQuickEdit(StudioVideo video) => new(video, TagsApi, _shell.ActiveChannel?.Id);

    private ITagsApi? TagsApi => EditServices?.Edit as ITagsApi;

    /// <summary>The editor saved: the row shows the new details and the page says so.</summary>
    public async Task EditSavedAsync(string videoId)
    {
        Notify(new NoticePart("studio.videos.saved"));
        await RefreshOneAsync(videoId);
    }
}
