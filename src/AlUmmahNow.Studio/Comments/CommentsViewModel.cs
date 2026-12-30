using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Comments;

/// <summary>
/// Studio → Comments, as on the web (<c>components/studio/comments/CommentsTab.tsx</c>, spec §4.7): the channel's
/// video and post comments in one place. Inbox, Held for review and Removed (kept 90 days, with Restore); live search
/// and the No reply / Has a link / Only this filters; per-comment Approve, Remove, Restore, Reply as the channel, Pin,
/// Heart, Hold for review, Report and Block; bulk Approve / Remove / Restore on up to 50; and Blocked people.
/// Shown to roles with <c>comment.moderate</c>; the API checks every action again.
/// </summary>
public sealed partial class CommentsViewModel : ObservableObject
{
    public static readonly TimeSpan SearchPause = TimeSpan.FromMilliseconds(300);
    private static readonly Logger Logger = Log.For("comments");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioCommentsApi _api;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SendPause _replyPause;
    private int _loadGeneration;
    private CancellationTokenSource? _searchPause;
    private string _query = "";
    private readonly HashSet<string> _changed = new(StringComparer.Ordinal);

    [ObservableProperty] private StudioCommentTab _tab = StudioCommentTab.Inbox;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _noReply;
    [ObservableProperty] private bool _hasLink;
    [ObservableProperty] private string? _target;
    [ObservableProperty] private string? _targetTitle;
    [ObservableProperty] private IReadOnlyList<StudioComment> _items = Array.Empty<StudioComment>();
    [ObservableProperty] private string? _nextCursor;
    [ObservableProperty] private bool _indexing;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private bool _loadFailed;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private IReadOnlyCollection<string> _selected = Array.Empty<string>();
    [ObservableProperty] private string? _replyingTo;
    [ObservableProperty] private string _replyText = "";
    [ObservableProperty] private bool _isSendingReply;
    /// <summary>Why the reply was not posted, shown in its form: the page's notice may be scrolled away.</summary>
    [ObservableProperty] private string? _replyProblem;
    [ObservableProperty] private IReadOnlyList<StudioChannelBlock>? _blocks;
    [ObservableProperty] private bool _blocksFailed;
    [ObservableProperty] private string? _unblocking;
    [ObservableProperty] private string? _noticeKey;
    [ObservableProperty] private IReadOnlyList<object> _noticeArgs = Array.Empty<object>();

    public CommentsViewModel(StudioShellViewModel shell, IStudioCommentsApi api, Func<TimeSpan, CancellationToken, Task>? delay = null, SendPause? pause = null)
    {
        _shell = shell;
        _api = api;
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
        _replyPause = pause ?? new SendPause();
        _shell.ChannelChanged += (_, _) => OnChannelChanged();
    }

    /// <summary>Asks before Remove and Block by i18n key ("&lt;key&gt;.heading", "&lt;key&gt;", "&lt;key&gt;.ok"). Defaults to no.</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>The comment's video or post on the site (the web's "On {title}" link): a video's short link; a post's page, as the row does not say who the post is for.</summary>
    public static string? SiteLink(StudioComment comment, string shortLinkHost, string language) =>
        comment.Kind == StudioCommentKind.Post
            ? StudioShareLinks.PostPage(comment.TargetId, shortLinkHost, language)
            : ShortLinks.Video(comment.TargetId, shortLinkHost, lang: language);

    /// <summary>The page language, for titles and names that have one per language.</summary>
    public Func<string> Language { get; set; } = () => "ar";

    public StudioChannel? ActiveChannel => _shell.ActiveChannel;

    /// <summary>The nav item: Comments is there for roles that can moderate the channel's comments.</summary>
    public bool IsAvailable => _shell.ActiveChannel?.Can("comment.moderate") == true;

    /// <summary>Replying as the channel needs <c>channel.speak</c>.</summary>
    public bool CanSpeak => _shell.ActiveChannel?.Can("channel.speak") == true;

    public bool IsFiltering => _query.Length > 0 || !string.IsNullOrEmpty(Target) || NoReply || HasLink;

    public bool IsEmpty => !IsLoading && !LoadFailed && Items.Count == 0;

    /// <summary>The comments a checkbox can pick: site-moderation holds only the site's moderators can act on.</summary>
    public IReadOnlyList<StudioComment> Selectable => Items.Where(c => !(Tab == StudioCommentTab.Held && c.HeldByModeration)).ToList();

    public IReadOnlyList<StudioComment> SelectedComments => Items.Where(c => Selected.Contains(c.Id)).ToList();

    public bool AllSelected
    {
        get
        {
            var first = Selectable.Take(StudioComment.BulkMax).ToList();
            return first.Count > 0 && first.All(c => Selected.Contains(c.Id));
        }
    }

    public bool AtSelectionLimit => Selected.Count >= StudioComment.BulkMax;

    /// <summary>Bulk bar: Approve on Held, Remove off Removed, Restore on Removed.</summary>
    public bool CanBulkApprove => Tab == StudioCommentTab.Held;
    public bool CanBulkRemove => Tab != StudioCommentTab.Removed;
    public bool CanBulkRestore => Tab == StudioCommentTab.Removed;

    /// <summary>The row's footer buttons and More menu, as on the web.</summary>
    public bool CanApprove(StudioComment c) => Tab == StudioCommentTab.Held && !c.HeldByModeration;

    /// <summary>Only the new text of a public comment waits: it can be refused and the comment stays up.</summary>
    public bool CanKeepText(StudioComment c) => CanApprove(c) && c.PublicText != null;

    /// <summary>Its writer changed it while the creator was deciding: the new text is shown, to decide on again.</summary>
    public bool HasChanged(StudioComment c) => _changed.Contains(c.Id);
    public bool CanRemove(StudioComment c) => Tab != StudioCommentTab.Removed && !c.HeldByModeration;
    public bool CanRestore(StudioComment c) => Tab == StudioCommentTab.Removed;
    public bool CanReply(StudioComment c) => CanSpeak && Tab != StudioCommentTab.Removed && !c.HeldByModeration;
    public bool CanPin(StudioComment c) => Tab == StudioCommentTab.Inbox && c.IsTopLevel;
    public bool CanHeart(StudioComment c) => Tab == StudioCommentTab.Inbox;
    public bool CanHold(StudioComment c) => Tab == StudioCommentTab.Inbox;
    /// <summary>
    /// Written by the signed-in person, as themselves or as any channel, or by a channel they manage: their own, so
    /// no Report or Block (the website's rule).
    /// </summary>
    public bool IsOwn(StudioComment c)
    {
        var me = _shell.ActiveAccount?.UserId;
        if (string.IsNullOrEmpty(me)) return false;
        if (string.Equals(c.AuthorUserId, me, StringComparison.Ordinal)) return true;
        return !string.IsNullOrEmpty(c.AuthorChannelId) && _shell.Channels.Any(ch => string.Equals(ch.Id, c.AuthorChannelId, StringComparison.Ordinal));
    }

    public bool CanReport(StudioComment c) => !IsOwn(c);
    public bool CanBlock(StudioComment c) => !string.IsNullOrEmpty(c.AuthorUserId) && !IsOwn(c);
    public bool CanSelect(StudioComment c) => !c.HeldByModeration;

    /// <summary>The empty state's line: the filtered text while filtering, else the tab's own.</summary>
    public string EmptyKey => IsFiltering ? "studio.comments.empty.filtered" : "studio.comments.empty." + StudioComments.TabKey(Tab);

    /// <summary>The indexing banner: a different line once some comments are there.</summary>
    public string IndexingKey => Items.Count > 0 ? "studio.comments.indexingMore" : "studio.comments.indexing";

    public string? Notice(Localizer l)
    {
        if (string.IsNullOrEmpty(NoticeKey)) return null;
        return NoticeArgs.Count == 0 ? l[NoticeKey!] : l.Format(NoticeKey!, NoticeArgs.ToArray());
    }

    partial void OnTabChanged(StudioCommentTab value)
    {
        ReplyingTo = null;
        _ = LoadAsync();
    }

    partial void OnNoReplyChanged(bool value) => _ = LoadAsync();

    partial void OnHasLinkChanged(bool value) => _ = LoadAsync();

    partial void OnTargetChanged(string? value)
    {
        if (value == null) TargetTitle = null;
        _ = LoadAsync();
    }

    /// <summary>Search waits for a pause in typing, as the web does.</summary>
    partial void OnSearchChanged(string value)
    {
        _searchPause?.Cancel();
        var cts = _searchPause = new CancellationTokenSource();
        _ = SearchAfterPauseAsync(value, cts.Token);
    }

    private async Task SearchAfterPauseAsync(string value, CancellationToken ct)
    {
        try
        {
            await _delay(SearchPause, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (ct.IsCancellationRequested) return;
        var trimmed = (value ?? "").Trim();
        if (trimmed == _query) return;
        _query = trimmed;
        await LoadAsync();
    }

    /// <summary>"Only comments on this": filters the list to one video or post.</summary>
    public void ShowOnlyThis(StudioComment comment, string language)
    {
        TargetTitle = comment.TitleIn(language);
        Target = comment.TargetKey;
    }

    public void ClearTarget() => Target = null;

    private void OnChannelChanged()
    {
        Items = Array.Empty<StudioComment>();
        Selected = Array.Empty<string>();
        NextCursor = null;
        ReplyingTo = null;
        Blocks = null;
        Target = null;
        ClearNotice();
        OnPropertyChanged(nameof(ActiveChannel));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(CanSpeak));
        if (IsAvailable) _ = LoadAsync();
    }

    public async Task LoadAsync(bool more = false)
    {
        if (_shell.ActiveAccount == null || _shell.ActiveChannel is not { } channel || !IsAvailable)
        {
            Items = Array.Empty<StudioComment>();
            Refresh();
            return;
        }
        if (more && string.IsNullOrEmpty(NextCursor)) return;

        var gen = Interlocked.Increment(ref _loadGeneration);
        if (more) IsLoadingMore = true;
        else
        {
            _changed.Clear();
            Items = Array.Empty<StudioComment>();
            Selected = Array.Empty<string>();
            NextCursor = null;
            IsLoading = true;
            LoadFailed = false;
        }
        Refresh();
        try
        {
            var page = await _api.ListCommentsAsync(channel.Id, new StudioCommentQuery
            {
                Tab = Tab,
                Search = _query.Length > 0 ? _query : null,
                Target = Target,
                NoReply = NoReply,
                HasLink = HasLink,
                Cursor = more ? NextCursor : null,
                Limit = StudioComment.PageSize,
            });
            if (gen != _loadGeneration || _shell.ActiveChannel?.Id != channel.Id) return;
            Items = more ? Items.Concat(page.Items.Where(n => Items.All(o => o.Id != n.Id))).ToList() : page.Items;
            NextCursor = page.NextCursor;
            Indexing = page.Indexing;
            if (!more) Selected = Array.Empty<string>();
            if (Target != null && TargetTitle == null)
            {
                TargetTitle = Items.FirstOrDefault(c => c.TargetKey == Target)?.TitleIn(Language());
            }
        }
        catch (AuthRequiredException)
        {
            if (gen == _loadGeneration) _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
        {
            Logger.Warn("comments did not load", ex);
            if (gen == _loadGeneration)
            {
                if (more) SetNotice("studio.comments.loadFailed");
                else LoadFailed = true;
            }
        }
        finally
        {
            if (gen == _loadGeneration)
            {
                IsLoading = false;
                IsLoadingMore = false;
                Refresh();
            }
        }
    }

    public void Toggle(StudioComment comment)
    {
        if (!CanSelect(comment)) return;
        var next = new HashSet<string>(Selected);
        if (!next.Remove(comment.Id))
        {
            if (next.Count >= StudioComment.BulkMax) return;
            next.Add(comment.Id);
        }
        Selected = next.ToList();
        Refresh();
    }

    public void ToggleAll()
    {
        Selected = AllSelected ? Array.Empty<string>() : Selectable.Take(StudioComment.BulkMax).Select(c => c.Id).ToList();
        Refresh();
    }

    public void ClearSelection()
    {
        Selected = Array.Empty<string>();
        Refresh();
    }

    /// <summary>Runs one action; returns the ids that succeeded and sets the notice like the web.</summary>
    private async Task<HashSet<string>> RunAsync(StudioCommentAction action, IReadOnlyList<StudioComment> comments)
    {
        var ok = new HashSet<string>();
        if (_shell.ActiveChannel is not { } channel || comments.Count == 0) return ok;
        IsBusy = true;
        ClearNotice();
        try
        {
            var results = await _api.ActOnCommentsAsync(channel.Id, action, comments.Take(StudioComment.BulkMax).ToList());
            foreach (var r in results.Where(r => r.Ok)) ok.Add(r.CommentId);
            ShowChanged(results);
            var failed = results.Where(r => !r.Ok).ToList();
            if (comments.Count == 1)
            {
                if (failed.Count == 0) SetNotice("studio.comments.done." + StudioComments.ActionKey(action));
                else SetNotice(failed[0].Error switch
                {
                    "held_by_moderation" => "studio.comments.errors.heldByModeration",
                    "text_changed" when failed[0].Current != null => "studio.comments.textChanged",
                    _ => "studio.comments.failed",
                });
            }
            else
            {
                SetNotice("studio.comments.bulk.result", ok.Count, failed.Count);
            }
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
        {
            Logger.Warn("comment action failed", ex);
            SetNotice("studio.comments.failed");
        }
        finally
        {
            IsBusy = false;
        }
        return ok;
    }

    /// <summary>
    /// Puts the new text in the place of each one its writer changed meanwhile, and takes it out of the selection:
    /// the next bulk action must not decide on a text nobody chose.
    /// </summary>
    private void ShowChanged(IReadOnlyList<StudioCommentResult> results)
    {
        var now = results.Where(r => r.Current != null).ToDictionary(r => r.CommentId, r => r.Current!);
        if (now.Count == 0) return;
        _changed.UnionWith(now.Keys);
        Items = Items.Select(c => !now.TryGetValue(c.Id, out var text) ? c : c.With(x =>
        {
            x.Text = text.Text;
            x.PublicText = text.PublicText;
            x.TextVersion = text.TextVersion;
        })).ToList();
        Selected = Selected.Where(id => !now.ContainsKey(id)).ToList();
        Refresh();
    }

    /// <summary>Approve, remove, restore, hold and keeping the current text move a comment to another list.</summary>
    private async Task MoveOutAsync(StudioCommentAction action, IReadOnlyList<StudioComment> comments)
    {
        var ok = await RunAsync(action, comments);
        if (ok.Count == 0) return;
        Items = Items.Where(c => !ok.Contains(c.Id)).ToList();
        Selected = Selected.Where(id => !ok.Contains(id)).ToList();
        Refresh();
    }

    public Task ApproveAsync(StudioComment comment) => MoveOutAsync(StudioCommentAction.Approve, new[] { comment });

    public Task KeepTextAsync(StudioComment comment) => MoveOutAsync(StudioCommentAction.DiscardEdit, new[] { comment });

    public Task RestoreAsync(StudioComment comment) => MoveOutAsync(StudioCommentAction.Restore, new[] { comment });

    public Task HoldAsync(StudioComment comment) => MoveOutAsync(StudioCommentAction.Hold, new[] { comment });

    public async Task RemoveAsync(IReadOnlyList<StudioComment> comments)
    {
        if (comments.Count == 0) return;
        var confirmed = await Confirm("studio.comments.removeConfirm", Array.Empty<object>());
        if (confirmed) await MoveOutAsync(StudioCommentAction.Remove, comments);
    }

    public Task RemoveAsync(StudioComment comment) => RemoveAsync(new[] { comment });

    public Task BulkApproveAsync() => MoveOutAsync(StudioCommentAction.Approve, SelectedComments);

    public Task BulkRemoveAsync() => RemoveAsync(SelectedComments);

    public Task BulkRestoreAsync() => MoveOutAsync(StudioCommentAction.Restore, SelectedComments);

    /// <summary>Pin / unpin (one pinned comment per video or post: pinning replaces the old one) and heart / unheart.</summary>
    public async Task ToggleFlagAsync(StudioComment comment, StudioCommentAction action)
    {
        var ok = await RunAsync(action, new[] { comment });
        if (!ok.Contains(comment.Id)) return;
        Items = Items.Select(c =>
        {
            if (action is StudioCommentAction.Heart or StudioCommentAction.Unheart)
            {
                return c.Id == comment.Id ? c.With(x => x.IsHearted = action == StudioCommentAction.Heart) : c;
            }
            if (c.Kind == comment.Kind && c.TargetId == comment.TargetId)
            {
                return c.With(x => x.IsPinned = action == StudioCommentAction.Pin && c.Id == comment.Id);
            }
            return c;
        }).ToList();
        Refresh();
    }

    public Task TogglePinAsync(StudioComment comment) => ToggleFlagAsync(comment, comment.IsPinned ? StudioCommentAction.Unpin : StudioCommentAction.Pin);

    public Task ToggleHeartAsync(StudioComment comment) => ToggleFlagAsync(comment, comment.IsHearted ? StudioCommentAction.Unheart : StudioCommentAction.Heart);

    public async Task BlockAsync(StudioComment comment, string language)
    {
        if (_shell.ActiveChannel is not { } channel || !CanBlock(comment)) return;
        var name = comment.AuthorIn(language);
        var confirmed = await Confirm("studio.comments.blockConfirm", new object[] { name });
        if (!confirmed) return;
        IsBusy = true;
        try
        {
            await _api.BlockAsync(channel.Id, comment.AuthorUserId);
            SetNotice("studio.comments.done.block", name);
            Blocks = null;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
        {
            Logger.Warn("block failed", ex);
            SetNotice("studio.comments.failed");
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void StartReply(StudioComment comment)
    {
        ReplyingTo = ReplyingTo == comment.Id ? null : comment.Id;
        ReplyText = "";
    }

    public void CancelReply()
    {
        ReplyingTo = null;
        ReplyText = "";
    }

    public bool CanSendReply => !IsSendingReply && ReplyText.Trim().Length > 0;

    partial void OnReplyingToChanged(string? value) => ReplyProblem = null;

    partial void OnReplyTextChanged(string value) => OnPropertyChanged(nameof(CanSendReply));

    partial void OnIsSendingReplyChanged(bool value) => OnPropertyChanged(nameof(CanSendReply));

    /// <summary>Replies as the channel; a reply to a reply goes under its top-level comment.</summary>
    public async Task SendReplyAsync()
    {
        if (_shell.ActiveChannel is not { } channel || ReplyingTo is not { } id) return;
        var comment = Items.FirstOrDefault(c => c.Id == id);
        var text = ReplyText.Trim();
        if (comment == null || text.Length == 0) return;
        if (text.Length > StudioComments.MaxReplyChars) text = text.Substring(0, StudioComments.MaxReplyChars);
        if (_replyPause.IsOn)
        {
            ReplyProblem = SendPause.TextKey;
            return;
        }
        ReplyProblem = null;
        IsSendingReply = true;
        try
        {
            await _api.ReplyAsync(channel.Id, comment, text);
            SetNotice("studio.comments.reply.sent");
            ReplyingTo = null;
            ReplyText = "";
            Items = Items.Select(c => c.Id == id ? c.With(x => { x.HasChannelReply = true; x.RepliesCount += 1; }) : c).ToList();
            Refresh();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
        {
            Logger.Warn("reply as channel failed", ex);
            ReplyProblem = _replyPause.Begins(ex) ? SendPause.TextKey : "studio.comments.reply.failed";
        }
        finally
        {
            IsSendingReply = false;
        }
    }

    /// <summary>Reports a comment to the site's moderators, as the web's report form does. True when it was sent.</summary>
    public async Task<bool> ReportAsync(StudioComment comment, string reason, string? customReason, string? description)
    {
        if (_shell.ActiveChannel is not { } channel || !StudioComments.ReportReasons.Contains(reason)) return false;
        if (description != null && description.Length > StudioComments.MaxReportChars) description = description.Substring(0, StudioComments.MaxReportChars);
        IsBusy = true;
        try
        {
            await _api.ReportAsync(channel.Id, comment, reason, reason == "other" ? customReason : null, description);
            SetNotice("studio.report.thankYou");
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (ex.Status == 409)
        {
            SetNotice("studio.report.alreadyReported");
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
        {
            Logger.Warn("report failed", ex);
            SetNotice("studio.report.failed");
        }
        finally
        {
            IsBusy = false;
        }
        return false;
    }

    /// <summary>Blocked people dialog: loads the list each time it opens.</summary>
    public async Task LoadBlocksAsync()
    {
        if (_shell.ActiveChannel is not { } channel) return;
        Blocks = null;
        BlocksFailed = false;
        try
        {
            var list = await _api.ListBlocksAsync(channel.Id);
            if (_shell.ActiveChannel?.Id == channel.Id) Blocks = list;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
        {
            Logger.Warn("blocked people did not load", ex);
            BlocksFailed = true;
        }
    }

    public async Task UnblockAsync(StudioChannelBlock person)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        Unblocking = person.UserId;
        try
        {
            await _api.UnblockAsync(channel.Id, person.UserId);
            Blocks = Blocks?.Where(p => p.UserId != person.UserId).ToList();
            SetNotice("studio.comments.done.unblock", person.DisplayName);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
        {
            Logger.Warn("unblock failed", ex);
            SetNotice("studio.comments.failed");
        }
        finally
        {
            Unblocking = null;
        }
    }

    private void SetNotice(string key, params object[] args)
    {
        NoticeArgs = args;
        NoticeKey = key;
    }

    private void ClearNotice()
    {
        NoticeArgs = Array.Empty<object>();
        NoticeKey = null;
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsFiltering));
        OnPropertyChanged(nameof(EmptyKey));
        OnPropertyChanged(nameof(IndexingKey));
        OnPropertyChanged(nameof(Selectable));
        OnPropertyChanged(nameof(SelectedComments));
        OnPropertyChanged(nameof(AllSelected));
        OnPropertyChanged(nameof(AtSelectionLimit));
        OnPropertyChanged(nameof(CanBulkApprove));
        OnPropertyChanged(nameof(CanBulkRemove));
        OnPropertyChanged(nameof(CanBulkRestore));
    }
}
