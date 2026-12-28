using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Live;

/// <summary>Where on the Live page a message belongs: beside the field, button or list that caused it.</summary>
public enum LiveSpot
{
    /// <summary>The channel's streams did not load.</summary>
    List,
    /// <summary>The next page of streams did not load: beside "Load more".</summary>
    More,
    /// <summary>One stream's row, or the place in the list where it was.</summary>
    Row,
    Title,
    Start,
    /// <summary>A tag can't be added: the tag field says why.</summary>
    Tags,
    /// <summary>The button that creates a stream or takes it on air from this device.</summary>
    Create,
    PremiereVideo,
    PremiereTitle,
    PremiereStart,
    Premiere,
    /// <summary>"Go live" and "End stream" of the open stream.</summary>
    Control,
    SettingsStart,
    StreamKey,
    Ffmpeg,
    ObsExport,
    ObsService,
}

/// <param name="StreamId">The stream a <see cref="LiveSpot.Row"/> message is about.</param>
/// <param name="Index">Where its row is, or was.</param>
public sealed record LiveMessage(string Key, bool IsError, IReadOnlyList<object> Args, string? StreamId = null, int Index = -1)
{
    /// <summary>Lines that follow, such as what to do next.</summary>
    public IReadOnlyList<LiveMessage> Then { get; init; } = [];

    /// <summary>The message and the lines that follow it, in the app's language.</summary>
    public string Text(Localizer l)
    {
        return string.Join("\n", Then.Prepend(this).Select(Line));

        // Names keep their own direction inside the sentence, also where Windows ignores the isolate; paths come isolated
        string Line(LiveMessage m) => m.Args.Count == 0 ? VideoTitleText.Show(l, m.Key) : l.Format(m.Key, m.Args.Select(Apart).ToArray());
        object Apart(object arg) => arg is not string text || text.StartsWith('\u2066') || text.StartsWith('\u2068') ? arg
            : text.FirstOrDefault(char.IsLetter) < '\u0590' ? Localizer.IsolateLtr("\u202A" + text + "\u202C") : Localizer.Isolate(text);
    }
}

/// <summary>How clearing a copied secret went.</summary>
public enum ClipboardClear
{
    Cleared,
    /// <summary>Something else was copied since: there is nothing of ours to clear.</summary>
    NotOurs,
    /// <summary>Another app holds the clipboard: try again.</summary>
    Busy,
}

/// <summary>The page's messages, each beside what caused it. Nothing is written at the top of the page.</summary>
public sealed partial class StudioLiveViewModel
{
    private static readonly LiveSpot[] FormSpots =
        [LiveSpot.Title, LiveSpot.Start, LiveSpot.Tags, LiveSpot.Create, LiveSpot.PremiereVideo, LiveSpot.PremiereTitle, LiveSpot.PremiereStart, LiveSpot.Premiere];

    private static readonly LiveSpot[] StreamSpots =
        [LiveSpot.Control, LiveSpot.SettingsStart, LiveSpot.StreamKey, LiveSpot.Ffmpeg, LiveSpot.ObsExport, LiveSpot.ObsService];

    private readonly Dictionary<LiveSpot, LiveMessage> messages = [];

    public LiveMessage? Message(LiveSpot spot) => messages.GetValueOrDefault(spot);

    public string? MessageText(Localizer l, LiveSpot spot) => Message(spot)?.Text(l);

    private void Tell(LiveSpot spot, string key, bool error = true, params object[] args) => Tell(spot, new(key, error, args));

    private void Tell(LiveSpot spot, LiveMessage message)
    {
        messages[spot] = message;
        OnPropertyChanged(nameof(Message));
    }

    /// <summary>The person tries again, edits the field or moves on: what was said there no longer holds.</summary>
    private void Forget(params LiveSpot[] spots)
    {
        var any = false;
        foreach (var spot in spots) any |= messages.Remove(spot);
        if (any) OnPropertyChanged(nameof(Message));
    }

    private static LiveSpot SpotOf(string key, LiveSpot title, LiveSpot otherwise) => key == VideoTitleText.TooLongKey ? title : otherwise;

    partial void OnDraftTitleChanged(string value)
    {
        Forget(LiveSpot.Title);
        TellTagField();
    }

    partial void OnDraftDescriptionChanged(string value) => TellTagField();

    partial void OnDraftStartChanged(DateTimeOffset? value)
    {
        Forget(LiveSpot.Start, LiveSpot.PremiereStart);
        if (value is { } at && LivePlan.IsPast(at, _now())) Tell(DraftIsPremiere ? LiveSpot.PremiereStart : LiveSpot.Start, "studio.live.timeTooSoon");
    }

    partial void OnPremiereTitleChanged(string value) => Forget(LiveSpot.PremiereTitle);

    partial void OnSettingsStartChanged(DateTimeOffset? value)
    {
        Forget(LiveSpot.SettingsStart);
        SettingsNoticeKey = null;
        // The planned time of a stream that is late is not something the person just chose
        if (value is { } at && at != SelectedStream?.ScheduledStartTime && LivePlan.IsPast(at, _now())) Tell(LiveSpot.SettingsStart, "studio.live.timeTooSoon");
    }

    partial void OnSettingsEventTypeChanged(string? value) => SettingsNoticeKey = null;
}
