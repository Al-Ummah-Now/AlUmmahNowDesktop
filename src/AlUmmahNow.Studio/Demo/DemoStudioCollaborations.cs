#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Collaborations in memory for the review frames (the scenes named <c>collab-…</c>, and the Home tab's
/// <c>layout-collaborations</c>); in every other scene the feature is off. It keeps the server's rules: a save goes with the
/// revision it was read at, a channel that can't be invited comes back in <c>refused</c>, and an answered invitation is closed.
/// </summary>
public sealed class DemoStudioCollaborations : ICollaborationsApi
{
    private const string Circle = "demo-circle", Families = "demo-families", Centre = "demo-centre", Seerah = "demo-seerah",
        Community = "demo-community", TurnedAway = "demo-turned-away";

    private const string Captions = """
        WEBVTT

        00:00:00.000 --> 00:30:00.000
        {0}

        """;

    private static readonly (string Id, string En, string Ar, string Handle)[] Known =
    {
        (Circle, "Quran Study Circle", "حلقة تدارس القرآن", "quranstudycircle"),
        (Families, "Hadith for Families", "الحديث للأسرة", "hadithforfamilies"),
        (Centre, "The Centre for Classical Islamic Studies and Quranic Sciences", "مركز الدراسات الإسلامية الكلاسيكية وعلوم القرآن الكريم", "classicalcentre"),
        (Seerah, "Seerah Studio", "استوديو السيرة", "seerah"),
        (Community, "Community Q&A", "أسئلة المجتمع", "community.qa"),
        (TurnedAway, "Daily Reminders", "تذكيرات يومية", "dailyreminders"),
    };

    private readonly Func<int, string?> _thumbnail;
    private readonly string _scene;
    private readonly Dictionary<CreditedItem, CollaboratorList> _lists = new();
    private readonly List<Collaboration> _rows;
    private CollaborationSettings _settings;
    private int _serial;
    private CreditedItem? _failing;

    public DemoStudioCollaborations(Func<int, string?> thumbnail, string scene)
    {
        _thumbnail = thumbnail;
        _scene = scene;
        var empty = scene == CollaborationScenes.Empty;
        _rows = empty ? new() : Rows();
        _settings = new CollaborationSettings { RefusedChannels = empty ? Array.Empty<CollaborationChannel>() : new[] { Channel(TurnedAway) } };
    }

    /// <summary>The feature is on.</summary>
    public static bool On => CollaborationScenes.Is(DemoHooks.Scene);

    public static CollaborationChannel Channel(string id)
    {
        var known = Known.First(c => c.Id == id);
        return new CollaborationChannel(id, Text(known.En, known.Ar), known.Handle);
    }

    private static LocalizedText Text(string en, string ar) => new(en, new Dictionary<string, string> { ["en"] = en, ["ar"] = ar });

    private static CollaborationChannel Mine => new("demo-c1", Text(DemoAccounts.PrimaryName("en"), DemoAccounts.PrimaryName("ar")), "alnoor");

    private static StudioApiException Refused(int status, string code) => StudioApiException.FromServer("demo: " + code, status, code);

    private List<Collaboration> Rows()
    {
        var now = DemoClock.Now;
        CollaborationItem Item(int index, double seconds, bool stream = false, DateTimeOffset? premiere = null) => new()
        {
            Id = "demo-theirs-" + index, IsStream = stream, ScheduledFor = premiere, Duration = seconds, ThumbnailUrl = _thumbnail(index),
            Title = Text(DemoTransport.VideoTitlesIn("en")[index], DemoTransport.VideoTitlesIn("ar")[index]),
        };
        Collaboration Row(string id, string owner, CollaborationItem? item, double? days = null, bool analytics = false) => new()
        {
            Id = id, State = days == null ? CollaborationState.Accepted : CollaborationState.Waiting, Channel = Mine, OwnerChannel = Channel(owner),
            Item = item, CanAnswer = true, Analytics = analytics, ExpiresAt = days is { } d ? now.AddDays(d) : null,
        };
        return new()
        {
            Row("demo-invited-1", Circle, Item(0, 1_468), 9.5),
            Row("demo-invited-2", Centre, Item(5, 252, premiere: now.AddDays(3)), 0.5),
            Row("demo-invited-3", Families, null, 4.5),
            Row("demo-joined-1", Seerah, Item(6, 912), analytics: true),
            Row("demo-joined-2", Circle, Item(7, 3_725, stream: true)),
        };
    }

    private CollaboratorList.Entry Entry(string channel, CollaborationState state, bool analytics = false)
    {
        var id = "demo-collab-" + ++_serial;
        var waits = state == CollaborationState.Waiting;
        return new(id, Channel(channel), state, analytics, waits ? DemoClock.Now.AddDays(9.5) : null, waits ? "https://videos.example/studio/collaborations/" + id : null);
    }

    public Task<CollaboratorList> CollaboratorsAsync(string channelId, CreditedItem item, CancellationToken cancellationToken = default)
    {
        if (!_lists.TryGetValue(item, out var list))
        {
            var named = item.IsStream || item.Id == CollaborationScenes.VideoId;
            _lists[item] = list = new CollaboratorList("r0", 10, !named ? Array.Empty<CollaboratorList.Entry>() : new[]
            {
                Entry(Circle, CollaborationState.Accepted, analytics: true), Entry(Families, CollaborationState.Waiting), Entry(Centre, CollaborationState.Declined),
            });
        }

        return Task.FromResult(list);
    }

    public async Task<CollaboratorList> SaveCollaboratorsAsync(string channelId, CreditedItem item, string revision, IReadOnlyList<CollaboratorChange> channels, CancellationToken cancellationToken = default)
    {
        // The first upload's invitations are not sent, the next one's are, but for a channel that can't be invited
        if (_scene == CollaborationScenes.UploadFailed && (_failing ??= item) == item) throw new StudioApiException("demo: the invitations were not sent", 503);
        var before = await CollaboratorsAsync(channelId, item, cancellationToken);
        if (revision != before.Revision) throw Refused(409, "changed_elsewhere");
        if (channels.Count > before.Limit) throw Refused(409, "collaborator_limit");
        static bool Open(CollaboratorList.Entry e) => e.State is CollaborationState.Waiting or CollaborationState.Accepted;
        var open = new List<CollaboratorList.Entry>();
        var refused = new List<string>();
        foreach (var change in channels)
        {
            if (before.Collaborators.FirstOrDefault(e => Open(e) && e.Channel.Id == change.ChannelId) is { } kept) open.Add(kept with { Analytics = change.Analytics });
            else if (change.ChannelId == Community) refused.Add(change.ChannelId);
            else open.Add(Entry(change.ChannelId, CollaborationState.Waiting, change.Analytics));
        }

        var rows = open.Concat(before.Collaborators.Where(e => !Open(e) && open.All(o => o.Channel.Id != e.Channel.Id))).ToList();
        _lists[item] = new CollaboratorList("r" + ++_serial, before.Limit, rows);
        return new CollaboratorList(_lists[item].Revision, before.Limit, rows, refused);
    }

    public Task<IReadOnlyList<CollaborationChannel>> ChannelsToInviteAsync(string query, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CollaborationChannel>>(Known
            .Where(c => new[] { c.En, c.Ar, c.Handle }.Any(text => text.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Select(c => Channel(c.Id)).ToList());

    public Task<CollaborationPage> CollaborationsAsync(string channelId, bool joined, string? cursor = null, CancellationToken cancellationToken = default)
    {
        var waiting = _rows.Where(r => r.State == CollaborationState.Waiting).ToList();
        return Task.FromResult(new CollaborationPage(joined ? _rows.Where(r => r.State == CollaborationState.Accepted).ToList() : waiting, null, waiting.Count));
    }

    public Task<Collaboration> CollaborationAsync(string id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_rows.FirstOrDefault(r => r.Id == id) ?? throw Refused(404, "not_found"));

    public async Task<Collaboration> AnswerCollaborationAsync(string id, CollaborationAnswer answer, CancellationToken cancellationToken = default)
    {
        var row = await CollaborationAsync(id, cancellationToken);
        if (row.State != (answer == CollaborationAnswer.Withdraw ? CollaborationState.Accepted : CollaborationState.Waiting)) throw Refused(409, "invitation_closed");
        if (answer == CollaborationAnswer.Accept && row.Item == null) throw Refused(409, "item_not_ready");
        if (answer == CollaborationAnswer.DeclineAndRefuse) _settings.RefusedChannels = _settings.RefusedChannels.Prepend(row.OwnerChannel).ToList();
        row.State = answer switch
        {
            CollaborationAnswer.Accept => CollaborationState.Accepted,
            CollaborationAnswer.Withdraw => CollaborationState.Withdrawn,
            _ => CollaborationState.Declined,
        };
        row.ExpiresAt = null;
        if (!row.IsOpen) row.Item = null;
        return row;
    }

    public async Task<CollaborationPreview> CollaborationPreviewAsync(string id, CancellationToken cancellationToken = default)
    {
        var item = (await CollaborationAsync(id, cancellationToken)).Item ?? throw Refused(404, "not_found");
        return new CollaborationPreview
        {
            // The clip CI's watch frames play; without it, and for the premiere, the video is not ready
            PlayUrl = item.ScheduledFor == null && DemoHooks.FixtureMedia is { Length: > 0 } folder ? new Uri(Path.Combine(Path.GetFullPath(folder), "watch.mp4")).AbsoluteUri : null,
            ThumbnailUrl = item.ThumbnailUrl,
            Duration = item.Duration,
            Captions = new[]
            {
                new CollaborationPreview.Caption("en", Text("English", "الإنجليزية"), DemoHooks.Language != "ar", "/api/collaborations/" + id + "/preview/captions/en"),
                new CollaborationPreview.Caption("ar", Text("Arabic", "العربية"), DemoHooks.Language == "ar", "/api/collaborations/" + id + "/preview/captions/ar"),
            },
        };
    }

    public Task<string> CollaborationCaptionAsync(CollaborationPreview.Caption caption, CancellationToken cancellationToken = default) =>
        Task.FromResult(Captions.Replace("{0}", caption.Language == "ar" ? "نبدأ معًا من أول السورة." : "We begin together from the start of the surah."));

    public Task<CollaborationSettings> CollaborationSettingsAsync(string channelId, string? refusedCursor = null, CancellationToken cancellationToken = default) => Task.FromResult(_settings);

    public Task<CollaborationSettings> SaveCollaborationSettingsAsync(string channelId, CollaborationSettingsChange change, CancellationToken cancellationToken = default)
    {
        _settings = new CollaborationSettings
        {
            ShowInTabs = change.ShowInTabs ?? _settings.ShowInTabs,
            WhoCanInvite = change.WhoCanInvite ?? _settings.WhoCanInvite,
            RefusedChannels = _settings.RefusedChannels.Where(c => change.AllowChannels?.Contains(c.Id) != true).ToList(),
        };
        return Task.FromResult(_settings);
    }
}
#endif
