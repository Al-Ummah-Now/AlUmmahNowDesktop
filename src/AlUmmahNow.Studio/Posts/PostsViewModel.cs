using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Posts;

/// <summary>
/// Content → Posts, as the web's PostsTab: Published / Scheduled, search, a type filter, New post, View, Edit,
/// Delete (no confirm: a 30-day soft delete with Undo) and, for a scheduled post, Publish now.
/// Writing and editing happen in <see cref="Composer"/>.
/// </summary>
public sealed partial class PostsViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("studio-posts");
    private readonly StudioShellViewModel _shell;
    private readonly IStudioPostsApi _api;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<string> _language;
    private readonly IStudioSourcesApi? _sources;
    private IReadOnlyList<StudioPost> _all = Array.Empty<StudioPost>();
    private int _page = 1;
    private int _generation;
    private (StudioPost Post, int Index)? _removed;

    [ObservableProperty] private PostState _tab = PostState.Published;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private PostKind? _kindFilter;
    [ObservableProperty] private IReadOnlyList<StudioPost> _items = Array.Empty<StudioPost>();
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _loadFailed;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private string? _noticeKey;
    [ObservableProperty] private bool _noticeIsError;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _isUndoing;
    [ObservableProperty] private string? _busyId;
    [ObservableProperty] private PostComposerViewModel? _composer;

    public PostsViewModel(StudioShellViewModel shell, IStudioPostsApi api, Func<DateTimeOffset>? now = null, Func<string>? language = null, IStudioSourcesApi? sources = null)
    {
        _shell = shell;
        _api = api;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _language = language ?? (() => "en");
        _sources = sources;
        _shell.ChannelChanged += (_, _) =>
        {
            Composer = null;
            _all = Array.Empty<StudioPost>();
            Apply();
            NoticeKey = null;
            CanUndo = false;
            OnPropertyChanged(nameof(IsAvailable));
            if (IsAvailable) _ = LoadAsync();
        };
    }

    public string? ChannelId => _shell.ActiveChannel?.Id;

    public bool IsAvailable => _shell.ActiveChannel?.Can("post.manage") == true;

    public bool IsFiltering => !string.IsNullOrWhiteSpace(Search) || KindFilter != null;

    public Func<DateTimeOffset> Now => _now;

    public bool IsEmpty => !IsLoading && !LoadFailed && Items.Count == 0;

    /// <summary>The empty list's text: nothing matches, or no posts yet (with Create your first post).</summary>
    public string EmptyKey => IsFiltering ? "studio.posts.noResults" : "studio.posts.noPostsYet";

    partial void OnTabChanged(PostState value) => _ = LoadAsync();

    partial void OnSearchChanged(string value) => Apply();

    partial void OnKindFilterChanged(PostKind? value) => Apply();

    /// <summary>The loaded posts that match the search (text, poll or quiz question, as the web's) and the type filter.</summary>
    private void Apply()
    {
        var q = Search.Trim();
        Items = _all.Where(p => (q.Length == 0 || Matches(p, q)) && (KindFilter == null || p.Kind == KindFilter)).ToList();
        OnPropertyChanged(nameof(IsFiltering));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyKey));
    }

    /// <summary>Case, tashkeel and the Arabic letter variants folded (web matchesSearch).</summary>
    private static bool Matches(StudioPost p, string q)
    {
        var needle = AlUmmahNow.Studio.Search.SuggestViewModel.Normalize(q);
        return new[] { p.Content, p.Poll?.Question, p.Quiz?.Question }
            .Any(t => t != null && AlUmmahNow.Studio.Search.SuggestViewModel.Normalize(t).Contains(needle, StringComparison.Ordinal));
    }

    public async Task LoadAsync(bool more = false)
    {
        if (ChannelId is not { } channel || !IsAvailable) return;
        if (more && (!HasMore || IsLoadingMore)) return;
        var generation = more ? _generation : ++_generation;
        var tab = Tab;
        if (more) IsLoadingMore = true;
        else IsLoading = true;
        LoadFailed = false;
        try
        {
            var page = await _api.ListAsync(channel, tab, more ? _page + 1 : 1);
            if (generation != _generation || channel != ChannelId || tab != Tab) return;
            _page = more ? _page + 1 : 1;
            _all = more ? _all.Concat(page.Items.Where(p => _all.All(x => x.Id != p.Id))).ToList() : page.Items;
            HasMore = page.HasMore;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("posts did not load", ex);
            if (generation == _generation && !more) LoadFailed = true;
            else if (generation == _generation) Say("studio.posts.loadFailed", error: true);
        }
        finally
        {
            if (generation == _generation)
            {
                IsLoading = false;
                IsLoadingMore = false;
                Apply();
            }
        }
    }

    /// <summary>After Share: "Link copied" in the page's notice, or that the clipboard refused it.</summary>
    public void LinkCopied(bool isCopied) => Say(isCopied ? "studio.share.copied" : "studio.share.refused", error: !isCopied);

    private void Say(string key, bool error = false)
    {
        NoticeIsError = error;
        NoticeKey = key;
    }

    /// <summary>Deletes at once (no confirm): the post leaves the list and Undo brings it back for a while.</summary>
    public async Task DeleteAsync(StudioPost post)
    {
        if (ChannelId is not { } channel || BusyId != null) return;
        BusyId = post.Id;
        try
        {
            await _api.DeleteAsync(channel, post.Id);
            var index = _all.ToList().FindIndex(p => p.Id == post.Id);
            _removed = (post, Math.Max(0, index));
            _all = _all.Where(p => p.Id != post.Id).ToList();
            Apply();
            Say("studio.posts.postDeleted");
            CanUndo = true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("post was not deleted", ex);
            CanUndo = false;
            Say("studio.posts.deleteFailed", error: true);
        }
        finally
        {
            BusyId = null;
        }
    }

    /// <summary>Undo: the post comes back in its place.</summary>
    public async Task UndoAsync()
    {
        if (ChannelId is not { } channel || _removed is not { } removed || IsUndoing) return;
        var tab = Tab;
        IsUndoing = true;
        try
        {
            await _api.RestoreAsync(channel, removed.Post.Id);
            // Back in its place only while the list is still that channel's and that tab's (else the next load shows it)
            if (ChannelId == channel && Tab == tab && removed.Post.State == tab && _all.All(p => p.Id != removed.Post.Id))
            {
                var list = _all.ToList();
                list.Insert(Math.Min(removed.Index, list.Count), removed.Post);
                _all = list;
            }
            _removed = null;
            CanUndo = false;
            NoticeKey = null;
            Apply();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("post was not restored", ex);
            CanUndo = false;
            Say("studio.posts.undoFailed", error: true);
        }
        finally
        {
            IsUndoing = false;
        }
    }

    public void DismissNotice()
    {
        NoticeKey = null;
        CanUndo = false;
        _removed = null;
    }

    /// <summary>A scheduled post goes out now (subscribers are told by the server); it leaves the Scheduled tab.</summary>
    public async Task PublishNowAsync(StudioPost post)
    {
        if (ChannelId is not { } channel || BusyId != null) return;
        BusyId = post.Id;
        CanUndo = false;
        try
        {
            await _api.UpdateAsync(channel, post.Id, new PostDraft { Audience = post.Audience, CommentsEnabled = post.CommentsEnabled, PublishNow = true });
            _all = _all.Where(p => p.Id != post.Id).ToList();
            Apply();
            Say("studio.posts.publishedNow");
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("post was not published now", ex);
            Say("studio.posts.publishFailed", error: true);
        }
        finally
        {
            BusyId = null;
        }
    }

    /// <summary>New post (web PostForm).</summary>
    public PostComposerViewModel? New()
    {
        if (ChannelId is not { } channel) return null;
        var composer = new PostComposerViewModel(_shell, _api, channel, null, _now, _language(), _sources);
        Hook(composer);
        return composer;
    }

    /// <summary>A post's Edit page.</summary>
    public PostComposerViewModel? Edit(StudioPost post)
    {
        if (ChannelId is not { } channel) return null;
        var composer = new PostComposerViewModel(_shell, _api, channel, post, _now, _language(), _sources);
        Hook(composer);
        return composer;
    }

    private void Hook(PostComposerViewModel composer)
    {
        _ = composer.CheckSourcesAsync();
        composer.Done += (_, _) =>
        {
            Composer = null;
            _ = LoadAsync();
        };
        CanUndo = false;
        NoticeKey = null;
        Composer = composer;
    }

    /// <summary>Back to the posts without saving.</summary>
    public void CloseComposer() => Composer = null;
}
