using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Videos;

/// <summary>
/// Every filter the Videos bar can add (web Studio's filter-state.ts VIDEO_FILTER_KEYS, plus Has duplicates), in the
/// order its Filter menu and its chips show them. Sort is not a filter: it orders what the filters leave.
/// </summary>
public enum VideoFilterKey { Visibility, Type, Duration, Uploaded, Category, Language, TitleSuggestion, Duplicates }

/// <summary>A text the page shows: an i18n key and the values its placeholders take (a <see cref="UiText"/> value is itself localized).</summary>
public sealed record UiText(string Key, params object[] Args)
{
    public string In(AlUmmahNow.App.I18n.Localizer l) =>
        Args.Length == 0 ? l[Key] : l.Format(Key, Args.Select(a => a is UiText t ? t.In(l) : a).ToArray());

    // By value, arguments included (a record compares an array by reference)
    public bool Equals(UiText? other) => other is not null && Key == other.Key && Args.SequenceEqual(other.Args);

    public override int GetHashCode() => Args.Aggregate(Key.GetHashCode(), (h, a) => HashCode.Combine(h, a));
}

/// <summary>One choice of a filter (a radio item in its menu).</summary>
public sealed record VideoFilterChoice(UiText Text, bool Selected);

/// <summary>One entry of the Status menu: a status, Needs attention, or Recently deleted (<see cref="Status"/> null).</summary>
public sealed record VideoListChoice(StudioContentStatus? Status, string LabelKey, int? Count, bool Selected, bool SeparatorBefore);

/// <summary>Where a Needs attention reason is fixed (web's attention.ts attentionHref).</summary>
public enum AttentionFixKind { ShowList, Edit, Duplicates }

/// <summary>The part of the video's edit page a reason opens at.</summary>
public enum EditSection { Top, Thumbnail, Captions }

public readonly record struct AttentionFix(AttentionFixKind Kind, StudioContentStatus List = StudioContentStatus.Published, EditSection Section = EditSection.Top)
{
    /// <summary>
    /// Failed, Not approved and Stuck open the list that holds their recovery (Upload again / Process again, Appeal and
    /// Resubmit, the transcode step); captions and thumbnails open the edit page at that section; a duplicate opens its
    /// comparison; a placeholder title and a playback problem open the edit page.
    /// </summary>
    public static AttentionFix For(StudioAttentionReason reason) => reason switch
    {
        StudioAttentionReason.Failed => new(AttentionFixKind.ShowList, StudioContentStatus.Failed),
        StudioAttentionReason.NotApproved => new(AttentionFixKind.ShowList, StudioContentStatus.NotApproved),
        StudioAttentionReason.Stuck => new(AttentionFixKind.ShowList, StudioContentStatus.Processing),
        StudioAttentionReason.CaptionFailed => new(AttentionFixKind.Edit, Section: EditSection.Captions),
        StudioAttentionReason.MissingThumbnail or StudioAttentionReason.ThumbnailMismatch => new(AttentionFixKind.Edit, Section: EditSection.Thumbnail),
        StudioAttentionReason.Duplicate => new(AttentionFixKind.Duplicates),
        _ => new(AttentionFixKind.Edit),
    };
}

/// <summary>
/// The one filter bar (owner 2026-12-15, as web Studio's VideosFilterBar): the status first (a menu with each status's
/// count, Needs attention and Recently deleted), a Needs attention chip while anything needs the creator, one Filter
/// menu that adds any filter, a small removable chip per filter that is set, Clear all only while something is set, and
/// the sort apart. The same query parameters as web; an older server that counts no needs_attention is offered neither
/// that list nor the filters of the same release (uploaded, duplicates), never a filter it would ignore.
/// </summary>
public sealed partial class VideosViewModel
{
    /// <summary>"Uploaded": the last 7, 30 or 90 days or the last year.</summary>
    [ObservableProperty] private StudioUploadedFilter _uploaded;

    /// <summary>"Has duplicates": only videos with an open duplicate group.</summary>
    [ObservableProperty] private bool _duplicatesFilter;

    /// <summary>Videos with an open duplicate group (any status), or null when the server does not count them.</summary>
    [ObservableProperty] private int? _duplicatesCount;

    public static readonly IReadOnlyList<VideoFilterKey> FilterKeys = new[]
    {
        VideoFilterKey.Visibility, VideoFilterKey.Type, VideoFilterKey.Duration, VideoFilterKey.Uploaded, VideoFilterKey.Category,
        VideoFilterKey.Language, VideoFilterKey.TitleSuggestion, VideoFilterKey.Duplicates,
    };

    private static readonly StudioVisibilityFilter[] Visibilities = { StudioVisibilityFilter.All, StudioVisibilityFilter.Public, StudioVisibilityFilter.Private };
    private static readonly StudioTypeFilter[] Types = { StudioTypeFilter.All, StudioTypeFilter.Videos, StudioTypeFilter.Shorts };
    private static readonly StudioDurationFilter[] Durations = { StudioDurationFilter.All, StudioDurationFilter.Short, StudioDurationFilter.Medium, StudioDurationFilter.Long };

    private static readonly StudioUploadedFilter[] UploadedChoices =
    {
        StudioUploadedFilter.All, StudioUploadedFilter.Last7Days, StudioUploadedFilter.Last30Days, StudioUploadedFilter.Last90Days, StudioUploadedFilter.LastYear,
    };

    public static readonly IReadOnlyList<StudioSort> Sorts = new[] { StudioSort.Newest, StudioSort.Oldest, StudioSort.Views, StudioSort.Title };

    private static readonly string?[] CategoryChoices = new string?[] { null }.Concat(StudioCatalog.Categories).ToArray();
    private static readonly string?[] LanguageChoices = new string?[] { null }.Concat(StudioCatalog.Languages).ToArray();

    /// <summary>The server takes needs_attention, uploaded and duplicates (its summary counts Needs attention).</summary>
    public bool ServerKnowsAttention => Counts is StudioContentCounts { KnowsAttention: true };

    /// <summary>An older server has no All list (its summary has no "all", or it refused status=all): Published is the default there.</summary>
    private bool _allUnsupported;

    /// <summary>The status the list opens at and Clear all (or choosing it again) returns to: All, else Published.</summary>
    public StudioContentStatus DefaultStatus => _allUnsupported ? StudioContentStatus.Published : StudioContentStatus.All;

    partial void OnUploadedChanged(StudioUploadedFilter value) => FiltersChanged();

    partial void OnDuplicatesFilterChanged(bool value) => FiltersChanged();

    partial void OnCountsChanged(IReadOnlyDictionary<StudioContentStatus, int>? value)
    {
        DuplicatesCount = value is StudioContentCounts c ? c.Duplicates : null;
        OnPropertyChanged(nameof(ServerKnowsAttention));
        if (value is StudioContentCounts { KnowsAll: false }) AllUnsupported();
    }

    /// <summary>The server has no All list: the default becomes Published, and a list showing All moves there.</summary>
    private void AllUnsupported()
    {
        if (_allUnsupported) return;
        Logger.Info("this server has no All list: Published is the default");
        _allUnsupported = true;
        OnPropertyChanged(nameof(DefaultStatus));
        if (Status == StudioContentStatus.All) Status = StudioContentStatus.Published;
    }

    // ---- Status -------------------------------------------------------------------------------------------------------

    /// <summary>How many videos need attention, or null before the counts arrive (or from an older server).</summary>
    public int? AttentionCount => Counts is { } c && c.TryGetValue(StudioContentStatus.NeedsAttention, out var n) ? n : null;

    /// <summary>The count beside a status in the Status menu; null before the counts arrive or for a list the server does not count.</summary>
    public int? ListCount(StudioContentStatus status) => StudioContent.IsView(status)
        ? Counts is { } c && c.TryGetValue(status, out var n) ? n : null
        : CountOf(status);

    /// <summary>The Status menu's entries in web's order: All, the statuses, Needs attention, then Recently deleted apart.</summary>
    public IReadOnlyList<VideoListChoice> ListChoices
    {
        get
        {
            var list = new List<VideoListChoice>();
            void Add(StudioContentStatus s) => list.Add(new VideoListChoice(s, ListLabelKey(s), ListCount(s), !ShowingDeleted && Status == s, false));
            if (!_allUnsupported) Add(StudioContentStatus.All);
            foreach (var s in StudioContent.Statuses) Add(s);
            if (ServerKnowsAttention || Status == StudioContentStatus.NeedsAttention) Add(StudioContentStatus.NeedsAttention);
            if (CanSeeDeleted) list.Add(new VideoListChoice(null, ListLabelKey(null), null, ShowingDeleted, true));
            return list;
        }
    }

    public static string ListLabelKey(StudioContentStatus? status) =>
        "studio.videos.statuses." + (status is { } s ? StudioContent.Wire(s) : "deleted");

    /// <summary>The status is off its default: it shows as a "Status: Drafts" chip.</summary>
    public bool StatusIsSet => ShowingDeleted || Status != DefaultStatus;

    /// <summary>A Status menu entry. Choosing the one already chosen deselects it: back to the default (All).</summary>
    public void ChooseList(VideoListChoice choice)
    {
        if (choice.Selected) ClearStatus();
        else if (choice.Status is { } status) ShowStatus(status);
        else ShowDeleted();
    }

    /// <summary>The status chip's ×: back to the default list.</summary>
    public void ClearStatus() => ShowStatus(DefaultStatus);

    /// <summary>The status chip: "Status: Drafts".</summary>
    public UiText StatusChipText => new("studio.videos.filters.chip", new UiText("studio.videos.filters.status"), new UiText(ListLabelKey(ShowingDeleted ? null : Status)));

    /// <summary>Chips shown on the bar: the status (when set) then each set filter. <see cref="ActiveFilters"/> are the filters alone.</summary>
    public int ChipCount => (StatusIsSet ? 1 : 0) + ActiveFilters.Count;

    /// <summary>Clear all shows while a chip is set or the search has text.</summary>
    public bool CanClearAll => ChipCount > 0 || Query.Length > 0;

    // ---- Filters ------------------------------------------------------------------------------------------------------

    /// <summary>The filters the Filter menu offers this person, against this server.</summary>
    public IReadOnlyList<VideoFilterKey> OfferedFilters => FilterKeys.Where(Offered).ToList();

    private bool Offered(VideoFilterKey key) => key switch
    {
        // Same server release as needs_attention: an older one would ignore them and show an unfiltered list
        VideoFilterKey.Uploaded => ServerKnowsAttention,
        VideoFilterKey.Duplicates => ServerKnowsAttention && DuplicatesCount != null,
        // As web: offered to those who can review the suggestions
        VideoFilterKey.TitleSuggestion => Can("video.edit"),
        _ => true,
    };

    /// <summary>Whether one filter holds a value other than its default.</summary>
    public bool IsSet(VideoFilterKey key) => key switch
    {
        VideoFilterKey.Visibility => Visibility != StudioVisibilityFilter.All,
        VideoFilterKey.Type => Type != StudioTypeFilter.All,
        VideoFilterKey.Duration => Duration != StudioDurationFilter.All,
        VideoFilterKey.Uploaded => Uploaded != StudioUploadedFilter.All,
        VideoFilterKey.Category => CategoryFilter != null,
        VideoFilterKey.Language => LanguageFilter != null,
        VideoFilterKey.TitleSuggestion => TitleSuggestionFilter,
        VideoFilterKey.Duplicates => DuplicatesFilter,
        _ => false,
    };

    /// <summary>The filters that are set, in bar order: one removable chip each. Search and status are not chips.</summary>
    public IReadOnlyList<VideoFilterKey> ActiveFilters => FilterKeys.Where(IsSet).ToList();

    /// <summary>A filter on or off with no values of its own (Has title suggestion, Has duplicates).</summary>
    public static bool IsToggle(VideoFilterKey key) => key is VideoFilterKey.TitleSuggestion or VideoFilterKey.Duplicates;

    /// <summary>The filter's name ("Visibility", "Has duplicates").</summary>
    public static string NameKey(VideoFilterKey key) => key switch
    {
        VideoFilterKey.TitleSuggestion => "studio.captionTitles.filter",
        VideoFilterKey.Duplicates => "studio.videos.filters.duplicates",
        _ => "studio.videos.filters." + char.ToLowerInvariant(key.ToString()[0]) + key.ToString()[1..],
    };

    /// <summary>The Filter menu's line for a filter: its name, with the count of Has duplicates.</summary>
    public UiText MenuText(VideoFilterKey key) =>
        key == VideoFilterKey.Duplicates && DuplicatesCount is { } n ? new UiText("studio.videos.filters.duplicatesCount", n) : new UiText(NameKey(key));

    /// <summary>A filter's choices, All first (its default); none for a toggle.</summary>
    public IReadOnlyList<VideoFilterChoice> Choices(VideoFilterKey key)
    {
        var all = new UiText("studio.videos.filters.all");
        return key switch
        {
            VideoFilterKey.Visibility => Visibilities.Select(v => new VideoFilterChoice(
                v == StudioVisibilityFilter.All ? all : new UiText("studio.videos.filters." + v.ToString().ToLowerInvariant()), v == Visibility)).ToList(),
            VideoFilterKey.Type => Types.Select(t => new VideoFilterChoice(
                t == StudioTypeFilter.All ? all : new UiText("studio.videos.filters." + t.ToString().ToLowerInvariant()), t == Type)).ToList(),
            VideoFilterKey.Duration => Durations.Select(d => new VideoFilterChoice(DurationText(d) ?? all, d == Duration)).ToList(),
            VideoFilterKey.Uploaded => UploadedChoices.Select(u => new VideoFilterChoice(
                u == StudioUploadedFilter.All ? all : new UiText("studio.videos.filters.uploaded" + StudioContent.Wire(u)), u == Uploaded)).ToList(),
            VideoFilterKey.Category => CategoryChoices.Select(c => new VideoFilterChoice(c == null ? all : new UiText("studio.category." + c), c == CategoryFilter)).ToList(),
            VideoFilterKey.Language => LanguageChoices.Select(c => new VideoFilterChoice(c == null ? all : new UiText("studio.language." + c), c == LanguageFilter)).ToList(),
            _ => Array.Empty<VideoFilterChoice>(),
        };
    }

    private static UiText? DurationText(StudioDurationFilter d) => d switch
    {
        StudioDurationFilter.Short => new UiText("studio.videos.filters.short", StudioContent.MediumMinutes),
        StudioDurationFilter.Medium => new UiText("studio.videos.filters.medium", StudioContent.MediumMinutes, StudioContent.LongMinutes),
        StudioDurationFilter.Long => new UiText("studio.videos.filters.long", StudioContent.LongMinutes),
        _ => null,
    };

    /// <summary>
    /// Picks choice <paramref name="index"/> of <see cref="Choices"/>; choosing the chosen one again deselects it (back to
    /// All), and a toggle flips.
    /// </summary>
    public void Choose(VideoFilterKey key, int index)
    {
        if (!IsToggle(key) && Choices(key) is { Count: > 0 } choices && choices[Clamp(index, choices.Count)].Selected) index = 0;
        switch (key)
        {
            case VideoFilterKey.Visibility: Visibility = Visibilities[Clamp(index, Visibilities.Length)]; break;
            case VideoFilterKey.Type: Type = Types[Clamp(index, Types.Length)]; break;
            case VideoFilterKey.Duration: Duration = Durations[Clamp(index, Durations.Length)]; break;
            case VideoFilterKey.Uploaded: Uploaded = UploadedChoices[Clamp(index, UploadedChoices.Length)]; break;
            case VideoFilterKey.Category: CategoryFilter = CategoryChoices[Clamp(index, CategoryChoices.Length)]; break;
            case VideoFilterKey.Language: LanguageFilter = LanguageChoices[Clamp(index, LanguageChoices.Length)]; break;
            case VideoFilterKey.TitleSuggestion: TitleSuggestionFilter = !TitleSuggestionFilter; break;
            case VideoFilterKey.Duplicates: DuplicatesFilter = !DuplicatesFilter; break;
        }
    }

    private static int Clamp(int index, int length) => Math.Max(0, Math.Min(index, length - 1));

    /// <summary>A chip's text: "Visibility: Public", or the name alone for a toggle.</summary>
    public UiText ChipText(VideoFilterKey key) =>
        IsToggle(key) ? new UiText(NameKey(key)) : new UiText("studio.videos.filters.chip", new UiText(NameKey(key)), Choices(key).First(c => c.Selected).Text);

    /// <summary>A chip's ×: that filter back to its default, one reload.</summary>
    public void ClearFilter(VideoFilterKey key)
    {
        switch (key)
        {
            case VideoFilterKey.Visibility: Visibility = StudioVisibilityFilter.All; break;
            case VideoFilterKey.Type: Type = StudioTypeFilter.All; break;
            case VideoFilterKey.Duration: Duration = StudioDurationFilter.All; break;
            case VideoFilterKey.Uploaded: Uploaded = StudioUploadedFilter.All; break;
            case VideoFilterKey.Category: CategoryFilter = null; break;
            case VideoFilterKey.Language: LanguageFilter = null; break;
            case VideoFilterKey.TitleSuggestion: TitleSuggestionFilter = false; break;
            case VideoFilterKey.Duplicates: DuplicatesFilter = false; break;
        }
    }

    /// <summary>The sort control's text: "Sort by: Newest".</summary>
    public UiText SortText => new("studio.videos.filters.sortValue", new UiText(SortKey(Sort)));

    public static string SortKey(StudioSort sort) => "studio.videos.filters." + sort.ToString().ToLowerInvariant();

    /// <summary>The sort menu: choosing one picks it (sort is never deselected: it has no "none").</summary>
    public void ChooseSort(StudioSort sort) => Sort = sort;

    // ---- Needs attention reasons on a row -----------------------------------------------------------------------------

    public static string ReasonKey(StudioAttentionReason reason) => "studio.videos.attention." + StudioAttention.Wire(reason);
}
