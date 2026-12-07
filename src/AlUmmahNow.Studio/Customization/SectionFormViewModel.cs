using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;
using T = AlUmmahNow.CoreBridge.Studio.ChannelSectionTypes;

namespace AlUmmahNow.Studio.Customization;

/// <summary>
/// The settings of a new or edited section (web SectionForm): the title, then the pickers and options its type needs
/// (docs/specs/CHANNEL-SECTIONS.md §9), checked as the web checks them before anything is sent.
/// </summary>
public sealed partial class SectionFormViewModel : ObservableObject
{
    private readonly ChannelSection? _initial;

    public SectionFormViewModel(IStudioLayoutApi api, string channelId, Func<string> language, SectionCard card, ChannelSection? initial,
        bool canGrantConsent, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _initial = initial;
        Type = card.Type;
        Sort = initial?.Sort ?? card.Sort;
        LiveFilter = initial?.LiveFilter ?? card.LiveFilter;
        CanGrantConsent = canGrantConsent;
        _title = initial == null ? "" : SectionRules.ResolveTitle(initial.TitleIn(language()), "");
        _shortsSort = Sort ?? "latest";
        _postMode = initial?.PostMode ?? "latest";
        _itemCount = initial?.ItemCount ?? (Type == T.CommunityPosts ? SectionRules.DefaultPostCount : SectionRules.DefaultItemCount);
        _consent = initial?.Consented ?? false;

        PickerViewModel Picker(PickerKind kind, int max, bool anyChannel, IEnumerable<SectionItem> picked)
        {
            var picker = new PickerViewModel(api, channelId, language, kind, max, anyChannel, picked, delay);
            picker.SelectionChanged += (_, _) => Recheck();
            return picker;
        }

        if (Type == T.FeaturedVideos) Videos = Picker(PickerKind.Video, SectionRules.MaxVideos, true, initial?.Videos ?? Array.Empty<SectionItem>());
        if (IsSpotlight)
        {
            Trailer = Picker(PickerKind.Video, 1, false, initial?.Trailer is { } t ? new[] { t } : Array.Empty<SectionItem>());
            Returning = Picker(PickerKind.Video, 1, false, initial?.Returning is { } r ? new[] { r } : Array.Empty<SectionItem>());
        }

        if (Type is T.SinglePlaylist or T.MultiplePlaylists)
        {
            Playlists = Picker(PickerKind.Playlist, Type == T.SinglePlaylist ? 1 : SectionRules.MaxPlaylists, false, initial?.Playlists ?? Array.Empty<SectionItem>());
        }

        if (Type == T.FeaturedChannels) Channels = Picker(PickerKind.Channel, SectionRules.MaxChannels, false, initial?.Channels ?? Array.Empty<SectionItem>());
    }

    public string Type { get; }
    public string? Sort { get; }
    public string? LiveFilter { get; }
    public bool IsEdit => _initial != null;
    public string? SectionId => _initial?.Id;
    public bool CanGrantConsent { get; }

    /// <summary>The section's label key: the dialog's heading, and the title's placeholder.</summary>
    public string LabelKey => SectionRules.LabelKey(Type, Type == T.Shorts ? ShortsSort : Sort, LiveFilter);

    public bool IsSpotlight => Type == T.Spotlight;
    public bool ShowsTitle => !IsSpotlight;
    public bool NeedsTitle => SectionRules.TitleRequired.Contains(Type);
    public bool NeedsConsent => SectionRules.ConsentRequired.Contains(Type);
    public bool ShowsShortsSort => Type == T.Shorts;

    /// <summary>A Shorts section keeps its order once made.</summary>
    public bool ShortsSortEnabled => !IsEdit;

    public bool ShowsPostMode => Type == T.CommunityPosts;
    public bool ShowsCount => SectionRules.CountTypes.Contains(Type) || (Type == T.CommunityPosts && PostMode == "latest");
    public string CountLabelKey => Type == T.CommunityPosts ? "studio.sections.form.postCount" : "studio.sections.form.itemCount";

    /// <summary>The choices, with the stored count when it's none of them.</summary>
    public IReadOnlyList<int> CountChoices => (Type == T.CommunityPosts ? SectionRules.PostCountChoices : SectionRules.CountChoices)
        .Append(ItemCount).Distinct().OrderBy(n => n).ToList();

    public string ConsentTextKey => !CanGrantConsent ? "studio.sections.form.ownerOnlyConsent"
        : Type == T.SubscribedChannels ? "studio.sections.form.consentSubscriptions" : "studio.sections.form.consentLikes";

    public PickerViewModel? Videos { get; }
    public PickerViewModel? Trailer { get; }
    public PickerViewModel? Returning { get; }
    public PickerViewModel? Playlists { get; }
    public PickerViewModel? Channels { get; }

    public IEnumerable<PickerViewModel> Pickers => new[] { Videos, Trailer, Returning, Playlists, Channels }.OfType<PickerViewModel>();

    [ObservableProperty]
    private string _title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LabelKey))]
    private string _shortsSort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsCount))]
    private string _postMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountChoices))]
    private int _itemCount;

    [ObservableProperty]
    private bool _consent;

    /// <summary>Keys of what's wrong, by field: title, videos, spotlight, playlists, channels, consent.</summary>
    [ObservableProperty]
    private IReadOnlyDictionary<string, string> _errors = new Dictionary<string, string>();

    /// <summary>A rejected save, in the viewer's language.</summary>
    [ObservableProperty]
    private string? _serverErrorKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubmitKey))]
    private bool _isSaving;

    public string SubmitKey => IsEdit
        ? (IsSaving ? "studio.sections.form.saving" : "studio.sections.form.saveSection")
        : (IsSaving ? "studio.sections.form.creating" : "studio.sections.form.createSection");

    public string? ErrorOf(string field) => Errors.TryGetValue(field, out var key) ? key : null;

    private bool _checked;

    /// <summary>Once Save has found problems, they follow the edits.</summary>
    private void Recheck()
    {
        if (_checked) Validate();
    }

    partial void OnTitleChanged(string value) => Recheck();

    partial void OnConsentChanged(bool value) => Recheck();

    /// <summary>The web's checks; true when it can be sent.</summary>
    public bool Validate()
    {
        _checked = true;
        var next = new Dictionary<string, string>(StringComparer.Ordinal);
        var title = Title.Trim();
        if (NeedsTitle && title.Length == 0) next["title"] = "studio.sections.form.titleRequiredHint";
        else if (title.Length > SectionRules.MaxTitle) next["title"] = "studio.sections.form.titleTooLong";
        else if (title.IndexOfAny(new[] { '<', '>' }) >= 0) next["title"] = "studio.sections.form.titleInvalidChars";

        if (Videos is { } v && v.Selected.Count == 0) next["videos"] = "studio.sections.form.pickRequired";
        if (IsSpotlight && Trailer!.Selected.Count == 0 && Returning!.Selected.Count == 0) next["spotlight"] = "studio.sections.form.spotlightNeedsOne";
        if (Playlists is { } p && p.Selected.Count == 0) next["playlists"] = "studio.sections.form.pickRequired";
        if (Channels is { } c && c.Selected.Count == 0) next["channels"] = "studio.sections.form.pickRequired";
        if (NeedsConsent && !IsEdit && !Consent) next["consent"] = "studio.sections.form.consentRequired";
        Errors = next;
        return next.Count == 0;
    }

    /// <summary>What is sent: the API needs a title, and "&lt;type&gt; section" shows as the default one.</summary>
    public SectionInput Build()
    {
        var input = new SectionInput { Type = Type, Title = Title.Trim() is { Length: > 0 } t ? t : Type + " section" };
        if (Videos != null) input.VideoIds = Videos.Selected.Select(i => i.Id).ToList();
        if (IsSpotlight)
        {
            input.SendSpotlight = true;
            input.TrailerVideoId = Trailer!.Selected.FirstOrDefault()?.Id;
            input.ReturningVideoId = Returning!.Selected.FirstOrDefault()?.Id;
        }

        if (Type == T.SinglePlaylist) input.PlaylistId = Playlists!.Selected.FirstOrDefault()?.Id;
        if (Type == T.MultiplePlaylists) input.PlaylistIds = Playlists!.Selected.Select(i => i.Id).ToList();
        if (Channels != null) input.ChannelIds = Channels.Selected.Select(i => i.Id).ToList();
        if (Type == T.Shorts) input.Sort = ShortsSort;
        if (Type == T.LiveStreams) input.LiveFilter = LiveFilter ?? "live_and_upcoming";
        if (Type == T.CommunityPosts) input.PostMode = PostMode;
        if (ShowsCount) input.ItemCount = ItemCount;
        if (NeedsConsent && CanGrantConsent && (!IsEdit || Consent != (_initial?.Consented ?? false))) input.Consent = Consent;
        return input;
    }
}
