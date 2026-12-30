using System.Collections.ObjectModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Posts;

/// <summary>A message key with its arguments; a <see cref="ByteCount"/> argument is shown as a size ("5 MB").</summary>
public sealed record PostProblem(string Key, params object[] Args)
{
    public string Text(Localizer l) =>
        Args.Length == 0 ? l[Key] : l.Format(Key, Args.Select(a => a is ByteCount b ? l.Bytes(b.Bytes) : a).ToArray());
}

/// <summary>A size in bytes, shown with its unit.</summary>
public readonly record struct ByteCount(long Bytes);

/// <summary>An image picked for an image post: the file (uploaded when the post is published) and its caption.</summary>
public sealed partial class ImageDraft : ObservableObject
{
    public const int MaxCaption = 36;

    public ImageDraft(PostFile file) => File = file;

    public PostFile File { get; }

    [ObservableProperty] private string _caption = "";
}

/// <summary>A poll or quiz answer being written.</summary>
public sealed partial class ChoiceDraft : ObservableObject
{
    public ChoiceDraft(string id) => Id = id;

    public string Id { get; }

    [ObservableProperty] private string _text = "";
}

/// <summary>One card of a cards post being edited: its image (with alt text), heading, text and where the text sits.</summary>
public sealed partial class CardDraft : ObservableObject
{
    public static readonly IReadOnlyList<string> Positions = new[] { "top", "middle", "bottom" };

    public CardDraft(string id) => Id = id;

    public string Id { get; }

    [ObservableProperty] private PostMedia? _image;
    [ObservableProperty] private string _heading = "";
    [ObservableProperty] private string _body = "";
    [ObservableProperty] private string _position = "bottom";
    [ObservableProperty] private bool _isUploading;
    [ObservableProperty] private PostProblem? _problem;
}

/// <summary>Where a link's preview stands (web LinkPostForm).</summary>
public enum LinkPreviewState { Idle, Loading, Done, Failed }

/// <summary>Which single image a post's field holds: an article's cover or a link's image.</summary>
public enum PostImageSlot { ArticleCover, LinkImage }

/// <summary>The fields Find a source writes into (web TextPostForm, ArticlePostForm).</summary>
public enum PostSourceField { Text, ArticleBody }

/// <summary>
/// The web's PostForm: New post (a type, its content, then Settings: schedule, language, visibility, allow comments)
/// or a post's Edit page. Image, poll, quiz and GIF posts (and a CMS article) keep their content once published: only
/// the caption and the settings change. Uploads happen when the post is published, as the web's: a file over the
/// limit is refused before it is sent.
/// </summary>
public sealed partial class PostComposerViewModel : ObservableObject
{
    public const int MaxTitle = 200, MaxExcerpt = 300, MaxArticleBody = 100_000, MaxSlides = 40, MaxSlideHeading = 140, MaxSlideBody = 400,
        MaxAlt = 300, MaxLinkTitle = 200, MaxLinkDescription = 300, MaxLinkSiteName = 80, MaxUrl = 2048;

    /// <summary>Image files a post takes (web ALLOWED_TYPES).</summary>
    public static readonly IReadOnlyList<string> ImageTypes = new[] { "image/jpeg", "image/png", "image/gif", "image/webp" };

    /// <summary>How long a poll is open: 1, 3 or 7 days.</summary>
    public static readonly IReadOnlyList<int> PollDurations = new[] { 1, 3, 7 };

    /// <summary>The label of each of <see cref="PollDurations"/>.</summary>
    public static readonly IReadOnlyList<string> PollDurationKeys = new[] { "studio.postForm.days1", "studio.postForm.days3", "studio.postForm.days7" };

    private static readonly Logger Logger = Log.For("studio-posts");
    private readonly StudioShellViewModel _shell;
    private readonly IStudioPostsApi _api;
    private readonly IStudioSourcesApi? _sources;
    private readonly Func<DateTimeOffset> _now;
    private readonly SendPause _pause;
    private int _optionSeq = 2;
    private int _cardSeq;
    private string _lastPreviewed = "";

    [ObservableProperty] private PostKind? _kind;
    [ObservableProperty] private PostAudience _audience = PostAudience.Public;
    [ObservableProperty] private bool _commentsEnabled = true;
    [ObservableProperty] private string _locale;
    [ObservableProperty] private bool _later;
    [ObservableProperty] private DateTimeOffset _scheduleAt;
    [ObservableProperty] private PostProblem? _scheduleProblem;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private PostProblem? _problem;

    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string _caption = "";
    [ObservableProperty] private PostProblem? _imagesProblem;
    [ObservableProperty] private string _pollQuestion = "";
    [ObservableProperty] private int _pollDays = 7;
    [ObservableProperty] private string _quizQuestion = "";
    [ObservableProperty] private string _correctOptionId = "opt-1";
    [ObservableProperty] private string _explanation = "";
    [ObservableProperty] private string _videoId = "";
    [ObservableProperty] private string _videoComment = "";
    [ObservableProperty] private PostFile? _gif;
    [ObservableProperty] private PostProblem? _gifProblem;
    [ObservableProperty] private string _articleTitle = "";
    [ObservableProperty] private string _articleExcerpt = "";
    [ObservableProperty] private string _articleBody = "";
    [ObservableProperty] private PostMedia? _articleCover;
    [ObservableProperty] private string _linkUrl = "";
    [ObservableProperty] private string _linkComment = "";
    [ObservableProperty] private string _linkTitle = "";
    [ObservableProperty] private string _linkSiteName = "";
    [ObservableProperty] private string _linkDescription = "";
    [ObservableProperty] private PostMedia? _linkImage;
    [ObservableProperty] private LinkPreviewState _linkPreview;
    [ObservableProperty] private string _cardsTitle = "";
    [ObservableProperty] private PostImageSlot? _uploadingSlot;
    [ObservableProperty] private PostImageSlot? _slotProblemOf;
    [ObservableProperty] private PostProblem? _slotProblem;
    /// <summary>Find a source shows (web QafSourcePicker): source search is on for this channel.</summary>
    [ObservableProperty] private bool _sourcesEnabled;

    public PostComposerViewModel(StudioShellViewModel shell, IStudioPostsApi api, string channelId, StudioPost? post, Func<DateTimeOffset> now, string language = "en", IStudioSourcesApi? sources = null, SendPause? pause = null)
    {
        _shell = shell;
        _api = api;
        _sources = sources;
        _now = now;
        _pause = pause ?? new SendPause();
        ChannelId = channelId;
        Post = post;
        _locale = post?.Locale is "ar" or "en" ? post.Locale : language == "ar" ? "ar" : "en";
        _scheduleAt = post?.ScheduledAt ?? SchedulePick.TomorrowMorning(now());
        PollOptions.Add(new ChoiceDraft("opt-1"));
        PollOptions.Add(new ChoiceDraft("opt-2"));
        QuizOptions.Add(new ChoiceDraft("opt-1"));
        QuizOptions.Add(new ChoiceDraft("opt-2"));
        if (post == null) return;
        _kind = post.Kind;
        _audience = post.Audience;
        _commentsEnabled = post.CommentsEnabled;
        _later = post.State == PostState.Scheduled;
        if (post.Kind == PostKind.Text) _text = post.Content;
        if (post.Kind == PostKind.Video)
        {
            _videoId = post.VideoId ?? "";
            _videoComment = post.Content;
        }
        if (post.IsContentLocked) _caption = post.Content;
        if (post.Article is { } a)
        {
            _articleTitle = a.Title;
            _articleExcerpt = a.Excerpt ?? "";
            _articleBody = a.Body ?? "";
            _articleCover = a.Cover;
        }
        if (post.Link is { } l)
        {
            _linkUrl = l.Url;
            _linkTitle = l.Title ?? "";
            _linkSiteName = l.SiteName ?? "";
            _linkDescription = l.Description ?? "";
            _linkImage = l.Image;
            _linkComment = post.Content;
            _lastPreviewed = l.Url.Trim();
        }
        if (post.Kind == PostKind.Cards)
        {
            _cardsTitle = post.Title ?? "";
            foreach (var (s, i) in post.Slides.Select((s, i) => (s, i)))
            {
                Cards.Add(new CardDraft(s.Id.Length > 0 ? s.Id : "card-" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))
                {
                    Image = s.Image, Heading = s.Heading ?? "", Body = s.Body ?? "", Position = CardDraft.Positions.Contains(s.Position) ? s.Position : "bottom",
                });
            }
        }
    }

    public event EventHandler? Done;

    /// <summary>The clock the schedule is checked against.</summary>
    public Func<DateTimeOffset> Now => _now;

    /// <summary>Image files the pickers offer.</summary>
    public static readonly IReadOnlyList<string> ImageExtensions = new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp" };

    /// <summary>A file on this computer as an upload: its bytes and its type from its extension.</summary>
    public static PostFile FileAt(string path)
    {
        var type = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => "application/octet-stream",
        };
        // A file over every limit is only measured: it is refused as too large without being read into memory.
        var size = new FileInfo(path).Length;
        return size > Math.Max(StudioPosts.MaxImageBytes, StudioPosts.MaxGifBytes)
            ? new PostFile(Path.GetFileName(path), type, Array.Empty<byte>(), size)
            : new PostFile(Path.GetFileName(path), type, File.ReadAllBytes(path));
    }

    public string ChannelId { get; }

    /// <summary>The post being edited; null for a new post.</summary>
    public StudioPost? Post { get; }

    public bool IsEditing => Post != null;

    /// <summary>Who the post can be for (StudioPosts.Audiences).</summary>
    public IReadOnlyList<PostAudience> Audiences => StudioPosts.Audiences(Post);

    /// <summary>Editing a scheduled post: its time can change, or it can go out now.</summary>
    public bool IsScheduledPost => Post?.State == PostState.Scheduled;

    /// <summary>The schedule shows for a new post, and for a scheduled one (time only).</summary>
    public bool ShowsSchedule => !IsEditing || IsScheduledPost;

    /// <summary>An image, poll, quiz or GIF post (or a CMS article) being edited: only its caption and settings change.</summary>
    public bool IsContentLocked => Post?.IsContentLocked == true;

    public bool IsCmsArticle => Post?.IsCmsArticle == true;

    /// <summary>The types a new post can be, in the web's order. New designed cards are their own form.</summary>
    public static IReadOnlyList<PostKind> NewKinds { get; } = StudioPosts.Kinds.Where(k => k != PostKind.Cards).ToList();

    public ObservableCollection<ImageDraft> Images { get; } = new();

    public ObservableCollection<ChoiceDraft> PollOptions { get; } = new();

    public ObservableCollection<ChoiceDraft> QuizOptions { get; } = new();

    public ObservableCollection<CardDraft> Cards { get; } = new();

    /// <summary>The main button: Save (editing), Schedule or Publish.</summary>
    public string PrimaryKey => IsEditing ? "studio.posts.save" : Later ? "studio.posts.schedule" : "studio.postForm.publish";

    partial void OnKindChanged(PostKind? value) => Problem = null;

    partial void OnLaterChanged(bool value)
    {
        ScheduleProblem = null;
        OnPropertyChanged(nameof(PrimaryKey));
    }

    partial void OnScheduleAtChanged(DateTimeOffset value) => ScheduleProblem = null;

    partial void OnLinkUrlChanged(string value) => LinkPreview = LinkPreviewState.Idle;

    // Images

    /// <summary>Adds picked image files: up to 10, JPEG, PNG, GIF or WebP, each within the size limit.</summary>
    public void AddImages(IEnumerable<PostFile> files)
    {
        var picked = files.ToList();
        ImagesProblem = null;
        if (Images.Count + picked.Count > StudioPosts.MaxImages)
        {
            ImagesProblem = new PostProblem("studio.postForm.imagesMaxCount", StudioPosts.MaxImages);
            return;
        }
        var problems = new List<PostProblem>();
        foreach (var file in picked)
        {
            if (!ImageTypes.Contains(file.MimeType))
            {
                problems.Add(new PostProblem("studio.postForm.unsupportedType"));
                continue;
            }
            if (file.Size > StudioPosts.MaxImageBytes)
            {
                problems.Add(TooLarge(file, gif: false));
                continue;
            }
            Images.Add(new ImageDraft(file));
        }
        ImagesProblem = problems.FirstOrDefault();
    }

    public void RemoveImage(ImageDraft image)
    {
        Images.Remove(image);
        ImagesProblem = null;
    }

    private static PostProblem TooLarge(PostFile file, bool gif) =>
        new(gif ? "studio.posts.gifTooLarge" : "studio.posts.imageTooLarge", file.Name, new ByteCount(file.Size), new ByteCount(gif ? StudioPosts.MaxGifBytes : StudioPosts.MaxImageBytes));

    // GIF

    public void SetGif(PostFile file)
    {
        GifProblem = null;
        if (file.MimeType != "image/gif")
        {
            GifProblem = new PostProblem("studio.postForm.mustBeGif");
            return;
        }
        if (file.Size > StudioPosts.MaxGifBytes)
        {
            GifProblem = TooLarge(file, gif: true);
            return;
        }
        Gif = file;
    }

    public void RemoveGif() => Gif = null;

    // Poll and quiz answers

    public bool CanAddPollOption => PollOptions.Count < StudioPosts.MaxPollOptions;

    public bool CanRemovePollOption => PollOptions.Count > 2;

    public void AddPollOption()
    {
        if (!CanAddPollOption) return;
        PollOptions.Add(new ChoiceDraft(NextOptionId()));
        OnPollOptionsChanged();
    }

    public void RemovePollOption(ChoiceDraft option)
    {
        if (!CanRemovePollOption) return;
        PollOptions.Remove(option);
        OnPollOptionsChanged();
    }

    private void OnPollOptionsChanged()
    {
        OnPropertyChanged(nameof(CanAddPollOption));
        OnPropertyChanged(nameof(CanRemovePollOption));
    }

    public bool CanAddQuizOption => QuizOptions.Count < StudioPosts.MaxQuizOptions;

    public bool CanRemoveQuizOption => QuizOptions.Count > 2;

    public void AddQuizOption()
    {
        if (!CanAddQuizOption) return;
        QuizOptions.Add(new ChoiceDraft(NextOptionId()));
        OnQuizOptionsChanged();
    }

    /// <summary>Removing the correct answer makes the first answer the correct one.</summary>
    public void RemoveQuizOption(ChoiceDraft option)
    {
        if (!CanRemoveQuizOption) return;
        QuizOptions.Remove(option);
        if (CorrectOptionId == option.Id) CorrectOptionId = QuizOptions[0].Id;
        OnQuizOptionsChanged();
    }

    private void OnQuizOptionsChanged()
    {
        OnPropertyChanged(nameof(CanAddQuizOption));
        OnPropertyChanged(nameof(CanRemoveQuizOption));
    }

    private string NextOptionId() => "opt-" + (++_optionSeq).ToString(System.Globalization.CultureInfo.InvariantCulture);

    // Cards (editing a cards post)

    public bool CanAddCard => Cards.Count < MaxSlides;

    public void AddCard()
    {
        if (!CanAddCard) return;
        Cards.Add(new CardDraft("c" + _now().ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture) + (_cardSeq++).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        OnPropertyChanged(nameof(CanAddCard));
    }

    public void RemoveCard(CardDraft card)
    {
        if (Cards.Count <= 1) return;
        Cards.Remove(card);
        OnPropertyChanged(nameof(CanAddCard));
    }

    public void MoveCard(CardDraft card, int by)
    {
        var i = Cards.IndexOf(card);
        var to = i + by;
        if (i < 0 || to < 0 || to >= Cards.Count) return;
        Cards.Move(i, to);
    }

    /// <summary>Uploads a card's image (the alt text is kept).</summary>
    public async Task SetCardImageAsync(CardDraft card, PostFile file)
    {
        card.Problem = null;
        card.IsUploading = true;
        try
        {
            var (media, problem) = await UploadOneAsync(file, card.Image?.Alt);
            if (media != null) card.Image = media;
            card.Problem = problem;
        }
        finally
        {
            card.IsUploading = false;
        }
    }

    // An article's cover and a link's image

    public async Task SetSlotImageAsync(PostImageSlot slot, PostFile file)
    {
        SlotProblem = null;
        SlotProblemOf = null;
        UploadingSlot = slot;
        try
        {
            var alt = slot == PostImageSlot.ArticleCover ? ArticleCover?.Alt : LinkImage?.Alt;
            var (media, problem) = await UploadOneAsync(file, alt);
            if (media != null)
            {
                if (slot == PostImageSlot.ArticleCover) ArticleCover = media;
                else LinkImage = media;
            }
            if (problem != null)
            {
                SlotProblemOf = slot;
                SlotProblem = problem;
            }
        }
        finally
        {
            UploadingSlot = null;
        }
    }

    public void RemoveSlotImage(PostImageSlot slot)
    {
        if (slot == PostImageSlot.ArticleCover) ArticleCover = null;
        else LinkImage = null;
    }

    /// <summary>The alt text of an article's cover or a link's image.</summary>
    public void SetSlotAlt(PostImageSlot slot, string alt)
    {
        var media = slot == PostImageSlot.ArticleCover ? ArticleCover : LinkImage;
        if (media == null) return;
        media.Alt = string.IsNullOrEmpty(alt) ? null : alt;
    }

    private async Task<(PostMedia? Media, PostProblem? Problem)> UploadOneAsync(PostFile file, string? alt)
    {
        if (!ImageTypes.Contains(file.MimeType)) return (null, new PostProblem("studio.posts.errorUpload"));
        if (file.Size > StudioPosts.MaxImageBytes) return (null, TooLarge(file, gif: false));
        try
        {
            var uploaded = await _api.UploadImagesAsync(ChannelId, new[] { file });
            if (uploaded.FirstOrDefault() is not { Url.Length: > 0 } first) return (null, new PostProblem("studio.posts.errorUpload"));
            return (new PostMedia { Url = first.Url, Alt = alt, Width = first.Width > 0 ? first.Width : null, Height = first.Height > 0 ? first.Height : null }, null);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return (null, null);
        }
        catch (StudioApiException ex) when (ex.Status == 413)
        {
            return (null, TooLarge(file, gif: false));
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("post image was not uploaded", ex);
            return (null, new PostProblem("studio.posts.errorUpload"));
        }
    }

    // A link's preview

    public bool CanFetchPreview => StudioPosts.IsWebAddress(LinkUrl) && LinkPreview != LinkPreviewState.Loading;

    /// <summary>
    /// Reads the page once ("Get preview", or leaving the address field: <paramref name="force"/> false skips an
    /// address already read). It fills only the fields that are still empty; every field stays editable.
    /// </summary>
    public async Task FetchPreviewAsync(bool force)
    {
        var url = LinkUrl.Trim();
        // One reading at a time: leaving the field and clicking Get preview fire together
        if (LinkPreview == LinkPreviewState.Loading) return;
        if (!StudioPosts.IsWebAddress(url) || (!force && url == _lastPreviewed)) return;
        _lastPreviewed = url;
        LinkPreview = LinkPreviewState.Loading;
        LinkPreview? preview;
        try
        {
            preview = await _api.LinkPreviewAsync(ChannelId, url);
        }
        catch (AuthRequiredException)
        {
            _lastPreviewed = "";
            LinkPreview = LinkPreviewState.Idle;
            _shell.ReportAuthRequired();
            return;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException or OperationCanceledException)
        {
            Logger.Warn("link preview failed", ex);
            preview = null;
        }
        if (LinkUrl.Trim() != url)
        {
            // The address changed while it was read: that reading is for another page
            LinkPreview = LinkPreviewState.Idle;
            return;
        }
        if (preview == null)
        {
            LinkPreview = LinkPreviewState.Failed;
            return;
        }
        if (LinkTitle.Length == 0) LinkTitle = preview.Title ?? "";
        if (LinkDescription.Length == 0) LinkDescription = preview.Description ?? "";
        if (LinkSiteName.Length == 0) LinkSiteName = preview.SiteName ?? "";
        LinkImage ??= preview.Image;
        LinkPreview = LinkPreviewState.Done;
    }

    // Checking, publishing and saving

    /// <summary>What is missing or wrong (web validatePost), or null.</summary>
    /// <summary>Asks once whether source search is on for the channel (the web asks when the form opens).</summary>
    public async Task CheckSourcesAsync()
    {
        if (_sources == null) return;
        try
        {
            SourcesEnabled = await _sources.IsEnabledAsync(ChannelId);
        }
        catch (Exception ex) when (ex is AuthRequiredException or RateLimitedException or HttpRequestException or OperationCanceledException)
        {
            Logger.Warn("could not ask whether source search is on", ex);
            SourcesEnabled = false;
        }
    }

    /// <summary>
    /// Find a source for the text post or the article body: the topic is the selected text, else the draft. The passage
    /// goes after the draft as a quotation with its citation, when it fits.
    /// </summary>
    public SourcePickerViewModel? FindSources(PostSourceField field, string selected = "")
    {
        if (_sources == null || !SourcesEnabled) return null;
        var value = field == PostSourceField.ArticleBody ? ArticleBody : Text;
        var max = field == PostSourceField.ArticleBody ? MaxArticleBody : StudioPosts.MaxText;
        var topic = selected.Trim().Length > 0 ? selected : value;
        return new SourcePickerViewModel(_sources, ChannelId, Locale, topic, passage =>
        {
            var current = field == PostSourceField.ArticleBody ? ArticleBody : Text;
            var quote = StudioSources.WriteQuote(passage.Text, SourcePickerViewModel.Citation(passage, new AlUmmahNow.App.I18n.Localizer(Locale)), passage.Url);
            var candidate = current.TrimEnd().Length > 0 ? current.TrimEnd() + "\n\n" + quote : quote;
            if (candidate.Length > max) return false;
            if (field == PostSourceField.ArticleBody) ArticleBody = candidate;
            else Text = candidate;
            return true;
        });
    }

    public PostProblem? Validate()
    {
        switch (Kind)
        {
            case null:
                return new PostProblem("studio.postForm.selectType");
            case PostKind.Text:
                if (Text.Trim().Length == 0) return new PostProblem("studio.postForm.contentRequired");
                if (Text.Length > StudioPosts.MaxText) return new PostProblem("studio.postForm.contentTooLong");
                break;
            case PostKind.Image:
                if (Images.Count == 0) return new PostProblem("studio.postForm.imageRequired");
                if (Images.Count > StudioPosts.MaxImages) return new PostProblem("studio.postForm.imagesMax");
                break;
            case PostKind.Poll:
                if (PollQuestion.Trim().Length == 0) return new PostProblem("studio.postForm.questionRequired");
                if (PollOptions.Count < 2) return new PostProblem("studio.postForm.optionsMin");
                if (PollOptions.Any(o => o.Text.Trim().Length == 0)) return new PostProblem("studio.postForm.optionsFilled");
                break;
            case PostKind.Quiz:
                if (QuizQuestion.Trim().Length == 0) return new PostProblem("studio.postForm.questionRequired");
                if (QuizOptions.Count < 2) return new PostProblem("studio.postForm.optionsMin");
                if (QuizOptions.Any(o => o.Text.Trim().Length == 0)) return new PostProblem("studio.postForm.optionsFilled");
                if (QuizOptions.All(o => o.Id != CorrectOptionId)) return new PostProblem("studio.postForm.correctAnswer");
                break;
            case PostKind.Video:
                if (VideoId.Trim().Length == 0) return new PostProblem("studio.postForm.videoIdRequired");
                break;
            case PostKind.Gif:
                if (Gif == null) return new PostProblem("studio.postForm.gifRequired");
                break;
            case PostKind.Article:
                if (ArticleTitle.Trim().Length == 0) return new PostProblem("studio.posts.errorTitle");
                if (ArticleBody.Trim().Length == 0) return new PostProblem("studio.posts.errorBody");
                break;
            case PostKind.Link:
                if (!StudioPosts.IsWebAddress(LinkUrl)) return new PostProblem("studio.posts.errorLink");
                break;
        }
        return null;
    }

    /// <summary>A time that is too soon (5 minutes), too far (a year), or null.</summary>
    private PostProblem? TimingProblem()
    {
        var now = _now();
        if (ScheduleAt < now + StudioPosts.ScheduleLead) return new PostProblem("studio.posts.scheduleTooSoon");
        if (ScheduleAt > now + StudioPosts.ScheduleLongest) return new PostProblem("studio.posts.scheduleTooFar");
        return null;
    }

    /// <summary>New post: uploads its files, then publishes it (or schedules it). True when it was created.</summary>
    public async Task<bool> PublishAsync()
    {
        if (IsEditing || IsBusy) return false;
        if (Validate() is { } invalid)
        {
            Problem = invalid;
            return false;
        }
        if (Later && TimingProblem() is { } timing)
        {
            ScheduleProblem = timing;
            return false;
        }
        if (_pause.IsOn)
        {
            Problem = new PostProblem(SendPause.TextKey);
            return false;
        }
        IsBusy = true;
        Problem = null;
        try
        {
            var draft = new PostDraft
            {
                Kind = Kind!.Value, Audience = Audience, CommentsEnabled = CommentsEnabled, Locale = Locale,
                ScheduledAt = Later ? ScheduleAt : null,
            };
            switch (Kind)
            {
                case PostKind.Text:
                    draft.Content = Text;
                    break;
                case PostKind.Image:
                    // Upload first: the post keeps the uploads' addresses
                    foreach (var image in Images)
                    {
                        PostImage uploaded;
                        try
                        {
                            uploaded = (await _api.UploadImagesAsync(ChannelId, new[] { image.File })).FirstOrDefault() ?? new PostImage();
                        }
                        catch (StudioApiException ex) when (ex.Status == 413)
                        {
                            Problem = TooLarge(image.File, gif: false);
                            return false;
                        }
                        if (uploaded.Url.Length == 0)
                        {
                            Problem = new PostProblem("studio.posts.errorUpload");
                            return false;
                        }
                        uploaded.Caption = image.Caption;
                        uploaded.MimeType = image.File.MimeType;
                        uploaded.Size = image.File.Size;
                        draft.Images.Add(uploaded);
                    }
                    break;
                case PostKind.Poll:
                    draft.Content = PollQuestion;
                    draft.Poll = new PostPoll
                    {
                        Question = PollQuestion,
                        Options = PollOptions.Select(o => new PostChoice { Id = o.Id, Text = o.Text }).ToList(),
                        VotingEndsAt = _now().AddDays(PollDays),
                    };
                    break;
                case PostKind.Quiz:
                    draft.Content = QuizQuestion;
                    draft.Quiz = new PostQuiz
                    {
                        Question = QuizQuestion,
                        Options = QuizOptions.Select(o => new PostChoice { Id = o.Id, Text = o.Text }).ToList(),
                        CorrectOptionId = CorrectOptionId,
                        Explanation = Explanation,
                    };
                    break;
                case PostKind.Video:
                    draft.VideoId = VideoId.Trim();
                    draft.Content = VideoComment;
                    break;
                case PostKind.Gif:
                    PostGif gif;
                    try
                    {
                        gif = await _api.UploadGifAsync(ChannelId, Gif!);
                    }
                    catch (StudioApiException ex) when (ex.Status == 413)
                    {
                        Problem = TooLarge(Gif!, gif: true);
                        return false;
                    }
                    draft.Gif = gif;
                    break;
                case PostKind.Article:
                    WriteArticle(draft);
                    break;
                case PostKind.Link:
                    WriteLink(draft);
                    break;
            }
            await _api.CreateAsync(ChannelId, draft);
            Done?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("post was not published", ex);
            Problem = new PostProblem(_pause.Begins(ex) ? SendPause.TextKey
                : ex is StudioApiException { Status: not null } ? "studio.postForm.publishFailed" : "studio.postForm.genericError");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void WriteArticle(PostDraft draft)
    {
        draft.Content = ArticleExcerpt.Trim().Length > 0 ? ArticleExcerpt.Trim() : null;
        draft.Article = new PostArticle { Title = ArticleTitle, Excerpt = ArticleExcerpt, Body = ArticleBody, Cover = ArticleCover };
    }

    private void WriteLink(PostDraft draft)
    {
        draft.Content = LinkComment.Trim().Length > 0 ? LinkComment.Trim() : null;
        draft.Link = new PostLink { Url = LinkUrl, Title = LinkTitle, SiteName = LinkSiteName, Description = LinkDescription, Image = LinkImage };
    }

    /// <summary>
    /// Saves an edited post, or (<paramref name="publishNow"/>) sends a scheduled post out now. A scheduled post's
    /// changed time is checked like a new one; an unchanged time is left as it is.
    /// </summary>
    public async Task<bool> SaveAsync(bool publishNow = false)
    {
        if (Post is not { } post || IsBusy) return false;
        var locked = IsContentLocked;
        if (!locked && Validate() is { } invalid)
        {
            Problem = invalid;
            return false;
        }
        DateTimeOffset? scheduledAt = null;
        if (IsScheduledPost && !publishNow && post.ScheduledAt != ScheduleAt)
        {
            if (TimingProblem() is { } timing)
            {
                ScheduleProblem = timing;
                return false;
            }
            scheduledAt = ScheduleAt;
        }
        IsBusy = true;
        Problem = null;
        try
        {
            var update = new PostDraft { Kind = post.Kind, Audience = Audience, CommentsEnabled = CommentsEnabled, ScheduledAt = scheduledAt, PublishNow = publishNow };
            if (!IsCmsArticle) update.Locale = Locale;
            if (IsCmsArticle)
            {
                // A CMS article's text is edited in the CMS
            }
            else if (locked)
            {
                update.Content = Caption;
            }
            else
            {
                switch (post.Kind)
                {
                    case PostKind.Text:
                        update.Content = Text;
                        break;
                    case PostKind.Video:
                        update.Content = VideoComment;
                        break;
                    case PostKind.Article:
                        WriteArticle(update);
                        break;
                    case PostKind.Link:
                        WriteLink(update);
                        break;
                    case PostKind.Cards:
                        update.Title = CardsTitle;
                        update.Slides = Cards.Where(c => c.Image != null)
                            .Select(c => new PostSlide { Id = c.Id, Image = c.Image, Heading = c.Heading, Body = c.Body, Position = c.Position }).ToList();
                        break;
                    default:
                        update.Content = Caption;
                        break;
                }
            }
            await _api.UpdateAsync(ChannelId, post.Id, update);
            Done?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("post was not saved", ex);
            Problem = new PostProblem(publishNow ? "studio.posts.publishFailed" : "studio.posts.saveFailed");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
