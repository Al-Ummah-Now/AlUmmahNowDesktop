using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Videos;

/// <summary>The services the video editor calls. <see cref="Edit"/> is required; the others add their sections.</summary>
public sealed class VideoEditServices
{
    public VideoEditServices(IVideoEditApi edit, ICaptionsApi? captions = null, IStudioLiveApi? live = null, ICollaborationsApi? collaborations = null)
    {
        Edit = edit;
        Captions = captions;
        Live = live;
        Collaborations = collaborations;
    }

    public IVideoEditApi Edit { get; }

    /// <summary>Caption drafts, jobs and minutes (Translate).</summary>
    public ICaptionsApi? Captions { get; }

    /// <summary>The premiere's start time.</summary>
    public IStudioLiveApi? Live { get; }

    /// <summary>The channels named on the video.</summary>
    public ICollaborationsApi? Collaborations { get; }
}

/// <summary>What every section of one video's editor shares.</summary>
public sealed class VideoEditContext
{
    internal static readonly Logger Logger = Log.For("video-edit");

    public VideoEditContext(VideoEditServices services, string channelId, string videoId, Func<string, bool> can, Func<string, bool> featureOn,
        Func<string> language, Action? authRequired = null, Func<DateTimeOffset>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        Services = services;
        ChannelId = channelId;
        VideoId = videoId;
        Can = can;
        FeatureOn = featureOn;
        Language = language;
        AuthRequired = authRequired ?? (() => { });
        Now = now ?? (() => DateTimeOffset.UtcNow);
        Delay = delay ?? Task.Delay;
    }

    public VideoEditServices Services { get; }
    public IVideoEditApi Api => Services.Edit;
    public string ChannelId { get; }
    public string VideoId { get; }
    public Func<string, bool> Can { get; }
    public Func<string, bool> FeatureOn { get; }

    /// <summary>The page language ("en" or "ar").</summary>
    public Func<string> Language { get; }

    public Action AuthRequired { get; }
    public Func<DateTimeOffset> Now { get; }
    public Func<TimeSpan, CancellationToken, Task> Delay { get; }

    /// <summary>Stops polling when the editor closes.</summary>
    public CancellationTokenSource Closing { get; } = new();

    /// <summary>The page's confirm dialog; without one, nothing that asks first goes ahead.</summary>
    public Func<ConfirmRequest, Task<bool>>? Confirm { get; set; }

    public Task<bool> AskAsync(ConfirmRequest request) => Confirm == null ? Task.FromResult(false) : Confirm(request);

    /// <summary>Sign-in expired: the shell asks for it; anything else is the section's to say.</summary>
    public bool Expired(Exception ex)
    {
        if (ex is not AuthRequiredException) return false;
        AuthRequired();
        return true;
    }

    /// <summary>Runs <paramref name="tick"/> every <paramref name="every"/> while <paramref name="again"/> holds and the editor is open.</summary>
    public async Task PollAsync(TimeSpan every, Func<bool> again, Func<Task> tick)
    {
        try
        {
            while (!Closing.IsCancellationRequested)
            {
                await Delay(every, Closing.Token);
                if (Closing.IsCancellationRequested || !again()) return;
                await tick();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("video editor refresh failed", ex);
        }
    }
}
