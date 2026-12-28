using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Tags;

/// <summary>
/// The tag field of every form that takes tags (edit, upload, bulk edit, templates, live): the tags, what is being typed,
/// and what is offered: tags found in this video's own words, the channel's own tags and Islamic terms, and the other
/// language's word for a tag just added. Nothing offered is added without a tap, and the field works the same when
/// the server has no suggestions to give.
/// </summary>
public sealed class TagFieldViewModel : ObservableObject, IDisposable
{
    /// <summary>Asked for after this pause in typing a tag.</summary>
    public static readonly TimeSpan SearchAfter = TimeSpan.FromMilliseconds(250);

    /// <summary>Asked for after this pause in writing the title or description.</summary>
    public static readonly TimeSpan VideoAfter = TimeSpan.FromMilliseconds(1200);

    /// <summary>While the server is still looking, the same request goes again this often, for a minute.</summary>
    public static readonly TimeSpan VideoPoll = TimeSpan.FromSeconds(3);

    public const int VideoMaxPolls = 20;

    /// <summary>Suggestions shown at once.</summary>
    public const int MaxShown = 8;

    /// <summary>The tags of the video at once; the next follow as these are added or dismissed, as on the website.</summary>
    public const int MaxFromVideo = 10;

    /// <summary>More than are shown: the tags the item has already are left out here.</summary>
    private const int AskedFor = 50;

    private ITagsApi? _api;
    private readonly Func<string?> _channelId;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<TagSuggestion>> _found = new(StringComparer.Ordinal);

    private IReadOnlyList<string> _tags = Array.Empty<string>();
    private string _text = "";
    private IReadOnlyList<string> _setTags = Array.Empty<string>();
    private string _setText = "";
    private IReadOnlyList<TagSuggestion> _ofVideo = Array.Empty<TagSuggestion>();
    private IReadOnlyList<TagCounterpart> _counterparts = Array.Empty<TagCounterpart>();
    private VideoTagText? _video;
    private string? _askedVideo;
    private bool _finding;
    private bool _looked;
    private bool _noSuggestions;
    private bool _noVideoTags;
    private bool _noCounterparts;
    private int _shown;
    private CancellationTokenSource? _searching;
    private CancellationTokenSource? _looking;
    private CancellationTokenSource _open = new();

    /// <param name="api">Null: the field has no suggestions.</param>
    /// <param name="channelId">The channel whose tags are suggested; null while there is none.</param>
    public TagFieldViewModel(ITagsApi? api, Func<string?> channelId, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _api = api;
        _channelId = channelId;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>For a page whose services come after it.</summary>
    public ITagsApi? Api
    {
        get => _api;
        set => _api = value;
    }

    /// <summary>The person changed the tags or the text in the box (not <see cref="Set"/>).</summary>
    public event EventHandler? Edited;

    public IReadOnlyList<string> Tags => _tags;

    /// <summary>What is in the box: being typed, or a tag that can't be added as it is.</summary>
    public string Text => _text;

    /// <summary>Why what is in the box can't be added.</summary>
    public TagProblem Problem => TagRules.Add(_tags, _text).Problem;

    /// <summary>The message under the box, or null.</summary>
    public string? ProblemKey => Problem switch
    {
        TagProblem.TooLong => "studio.tags.tooLong",
        TagProblem.TooMany => "studio.tags.tooMany",
        _ => null,
    };

    /// <summary>Tags or text differ from what <see cref="Set"/> gave.</summary>
    public bool IsChanged => _text != _setText || !_tags.SequenceEqual(_setTags);

    /// <summary>Nothing typed: the channel's own tags, most used first. While typing: the ones like the text, then Islamic terms.</summary>
    public IReadOnlyList<TagSuggestion> Suggestions
    {
        get
        {
            if (IsFull) return Array.Empty<TagSuggestion>();
            var query = Query;
            var key = TagRules.Key(query);
            if (!_found.TryGetValue(key, out var found))
            {
                // Until the server answers, what is known already
                found = _found.Values.SelectMany(f => f).Where(s => TagRules.Key(s.Tag).Contains(key, StringComparison.Ordinal)).ToList();
            }

            var above = FromVideo.Select(s => s.Tag).Concat(Offers.Select(o => o.Counterpart)).Select(TagRules.Key).ToHashSet(StringComparer.Ordinal);
            return Offered(found, s => s.Tag).Where(s => (IsTyping || s.Source == "channel") && !above.Contains(TagRules.Key(s.Tag))).Take(MaxShown).ToList();
        }
    }

    /// <summary>"From this video": found in its title, description, captions and their translations, best first.</summary>
    public IReadOnlyList<TagSuggestion> FromVideo => IsFull ? Array.Empty<TagSuggestion>() : Offered(_ofVideo, s => s.Tag).Take(MaxFromVideo).ToList();

    /// <summary>More tags of this video are being looked for.</summary>
    public bool IsFinding => _finding && !IsFull;

    /// <summary>The other language's word for the tags just added, where this video does not have it already.</summary>
    public IReadOnlyList<TagCounterpart> Offers => IsFull
        ? Array.Empty<TagCounterpart>()
        : Offered(_counterparts, c => c.Counterpart).Where(c => TagRules.Has(_tags, c.Tag) && !TagRules.Has(FromVideo.Select(s => s.Tag), c.Counterpart)).ToList();

    private bool IsFull => _tags.Count >= TagRules.MaxCount;

    /// <summary>A tag is being typed: the suggestions are the ones like it.</summary>
    public bool IsTyping => Query.Length > 0;

    public string SuggestionsKey => IsTyping ? "studio.tags.suggestions" : "studio.tags.channel";

    /// <summary>The form of a live stream: there is no video yet, only what is written about it.</summary>
    public bool IsLive { get; init; }

    public string FromVideoKey => IsLive ? "studio.tags.fromText" : "studio.tags.fromVideo";

    public string AddAllFromVideoKey => IsLive ? "studio.tags.addAllFromText" : "studio.tags.addAllFromVideo";

    /// <summary>The tag being typed, without its hash.</summary>
    private string Query => TagRules.Split(_text.Substring(TagRules.UnfinishedFrom(_text))).FirstOrDefault() is { Length: <= TagRules.MaxLength } typed ? typed : "";

    /// <summary>The tags of a stored item or a cleared form. A stored tag that breaks the limits waits in the box, with the message.</summary>
    public void Set(IEnumerable<string> tags)
    {
        var fits = TagRules.Take(Array.Empty<string>(), TagRules.Clean(tags));
        _tags = _setTags = fits.Tags;
        _text = _setText = Rest(fits.Left, "");
        _counterparts = Array.Empty<TagCounterpart>();
        Raise();
    }

    /// <summary>A new form: other tags, and what was dismissed may be offered again.</summary>
    public void Reset(IEnumerable<string>? tags = null)
    {
        _dismissed.Clear();
        ForgetVideo();
        _video = null;
        Set(tags ?? Array.Empty<string>());
    }

    /// <summary>Another channel: its own tags are asked for.</summary>
    public void ChannelChanged()
    {
        _searching?.Cancel();
        _found.Clear();
        _counterparts = Array.Empty<TagCounterpart>();
        _noSuggestions = _noVideoTags = _noCounterparts = false;
        ForgetVideo();
        Raise();
        if (_shown == 0) return;
        Search(TimeSpan.Zero);
        Look();
    }

    /// <summary>The field is on screen: suggestions are asked for from now on.</summary>
    public void Show()
    {
        if (_shown++ > 0) return;
        if (_open.IsCancellationRequested) _open = new CancellationTokenSource();
        Search(TimeSpan.Zero);
        Look();
    }

    /// <summary>The page closed: nothing more is asked.</summary>
    public void Hide()
    {
        if (_shown == 0 || --_shown > 0) return;
        StopAsking();
    }

    public void Dispose()
    {
        _shown = 0;
        StopAsking();
    }

    private void StopAsking()
    {
        _open.Cancel();
        _searching?.Cancel();
        if (_looked) return;
        // Asked again when the page is back, at once for a stored video
        _looking?.Cancel();
        _looking = null;
        _askedVideo = null;
        _finding = false;
    }

    // Typing

    /// <summary>
    /// The box's text after a key or a paste. A separator or the next hash adds what is before it; a paste of several tags
    /// adds them all. What can't be added stays in the box, whole, with a separator after it so that the next tag never runs
    /// into it. Making it shorter adds nothing by itself: it is still being changed.
    /// </summary>
    public void Type(string text)
    {
        if (text == _text) return;
        var pasted = Inserted(_text, text) is { Length: > 1 } piece && (TagRules.UnfinishedFrom(piece) > 0 || TagRules.Split(piece).Count > 1);
        var tail = pasted ? text.Length : TagRules.HasEnd(Inserted(_text, text)) ? TagRules.UnfinishedFrom(text) : 0;
        var head = text.Substring(0, tail);
        var written = TagRules.Split(head);
        var add = TagRules.Take(_tags, written);
        // Nothing to take out of the box: the text stays as it is typed, and the caret where it is
        if (tail == 0 || (written.Count > 0 && add.Left.Count == written.Count)) _text = text;
        else _text = Rest(add.Left, text.Substring(tail));
        _tags = add.Tags;
        AfterEdit(add.Added);
    }

    /// <summary>Pastes over the selected part of the box, for a box that would drop what is after a line break.</summary>
    public void Paste(string pasted, int start, int length)
    {
        start = Math.Clamp(start, 0, _text.Length);
        length = Math.Clamp(length, 0, _text.Length - start);
        Type(_text.Substring(0, start) + pasted.Replace("\r\n", "\n").Replace('\r', '\n') + _text.Substring(start + length));
    }

    /// <summary>The Enter key: as <see cref="Commit"/>, and it ends what can't be added as a comma does.</summary>
    public bool Enter()
    {
        if (Commit()) return true;
        if (TagRules.Split(_text.Substring(TagRules.UnfinishedFrom(_text))).Count > 0)
        {
            _text = Rest(TagRules.Split(_text), "");
            AfterEdit(Array.Empty<string>());
        }

        return false;
    }

    /// <summary>
    /// Leaving the field or Save: what is typed becomes tags. False when something can't, and stays in the box with
    /// <see cref="ProblemKey"/>.
    /// </summary>
    public bool Commit()
    {
        if (_text.Length == 0) return true;
        var add = TagRules.Add(_tags, _text);
        if (add.Added.Count == 0 && add.Left.Count > 0 && add.Left.Count == TagRules.Split(_text).Count) return false;
        _tags = add.Tags;
        _text = Rest(add.Left, "");
        AfterEdit(add.Added);
        return add.Left.Count == 0;
    }

    /// <summary>For Save: as <see cref="Commit"/>, but stored tags nobody touched never stop it.</summary>
    public bool CommitForSave() => !IsChanged || Commit();

    public void Remove(string tag)
    {
        var kept = _tags.Where(t => t != tag).ToList();
        if (kept.Count == _tags.Count) return;
        _tags = kept;
        AfterEdit(Array.Empty<string>());
    }

    /// <summary>Backspace in an empty box.</summary>
    public void RemoveLast()
    {
        if (_text.Length == 0 && _tags.Count > 0) Remove(_tags[_tags.Count - 1]);
    }

    // What is offered

    /// <summary>A suggestion was picked: it takes the place of the text typed to find it.</summary>
    public void Add(TagSuggestion suggestion)
    {
        var add = TagRules.Take(_tags, new[] { suggestion.Tag });
        if (add.Added.Count == 0) return;
        // A tag waiting in the box with its message is not what was typed to find this one
        _text = Rest(TagRules.Split(Query.Length > 0 ? _text.Substring(0, TagRules.UnfinishedFrom(_text)) : _text), "");
        _tags = add.Tags;
        AfterEdit(add.Added);
    }

    /// <summary>One tap on the other language's word. Its own counterpart is on the item already, so none is asked for.</summary>
    public void Add(TagCounterpart offer) => AddRoom(new[] { offer.Counterpart }, ask: false);

    /// <summary>Every tag of this video that is shown, up to the limit.</summary>
    public void AddAllFromVideo() => AddRoom(FromVideo.Select(s => s.Tag), ask: true);

    /// <summary>Every word offered in the other language, up to the limit.</summary>
    public void AddAllOffers() => AddRoom(Offers.Select(o => o.Counterpart), ask: false);

    private void AddRoom(IEnumerable<string> tags, bool ask)
    {
        var add = TagRules.Take(_tags, tags.ToList());
        if (add.Added.Count == 0) return;
        _tags = add.Tags;
        AfterEdit(add.Added, ask);
    }

    /// <summary>Not this one: it stays away for as long as the form is open.</summary>
    public void Dismiss(string tag)
    {
        if (_dismissed.Add(TagRules.Key(tag))) Raise();
    }

    /// <summary>
    /// What the video says about itself, for "From this video". A change asks again after a pause; nothing written, and no
    /// video yet, asks nothing. Null: the form has no single video.
    /// </summary>
    public void SetVideo(VideoTagText? video)
    {
        if (video is { IsEmpty: true }) video = null;
        if (video?.Key == _video?.Key) return;
        _video = video;
        if (video == null || video.VideoId != null && _askedVideo != null && !_askedVideo.StartsWith(video.VideoId, StringComparison.Ordinal)) ForgetVideo();
        if (_shown > 0) Look();
        Raise();
    }

    private void ForgetVideo()
    {
        _looking?.Cancel();
        _ofVideo = Array.Empty<TagSuggestion>();
        _askedVideo = null;
        _finding = false;
    }

    private List<T> Offered<T>(IEnumerable<T> found, Func<T, string> tag)
    {
        var out_ = _tags.Select(TagRules.Key).Concat(_dismissed).ToHashSet(StringComparer.Ordinal);
        return found.Where(f => out_.Add(TagRules.Key(tag(f)))).ToList();
    }

    private void AfterEdit(IReadOnlyList<string> added, bool ask = true)
    {
        Raise();
        Edited?.Invoke(this, EventArgs.Empty);
        if (_shown > 0) Search(SearchAfter);
        if (ask && added.Count > 0) _ = AskCounterpartsAsync(added);
    }

    private void Raise() => OnPropertyChanged(string.Empty);

    /// <summary>The box: what could not be added, ended with a separator, then what is being typed.</summary>
    private static string Rest(IReadOnlyList<string> left, string tail)
    {
        tail = tail.TrimStart();
        return left.Count == 0 ? tail : TagRules.Join(left) + (TagRules.IsRightToLeft(tail.Length == 0 ? left[^1] : tail) ? "، " : ", ") + tail;
    }

    /// <summary>The piece that came into the text: the part the old and the new one do not share at their ends.</summary>
    private static string Inserted(string before, string after)
    {
        var start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
        var end = 0;
        while (end < before.Length - start && end < after.Length - start && before[before.Length - 1 - end] == after[after.Length - 1 - end]) end++;
        return after.Substring(start, after.Length - start - end);
    }

    // Asking the server. What it does not answer is not shown; the field goes on without it.

    private void Search(TimeSpan after)
    {
        var query = Query;
        _searching?.Cancel();
        if (_api == null || _noSuggestions || _found.ContainsKey(TagRules.Key(query)) || _channelId() is not { Length: > 0 } channel) return;
        var cancel = _searching = CancellationTokenSource.CreateLinkedTokenSource(_open.Token);
        _ = SearchAsync(_api, channel, query, after, cancel.Token);
    }

    private async Task SearchAsync(ITagsApi api, string channel, string query, TimeSpan after, CancellationToken cancel)
    {
        try
        {
            if (after > TimeSpan.Zero) await _delay(after, cancel);
            var found = await api.TagSuggestionsAsync(channel, query, AskedFor, cancel);
            if (cancel.IsCancellationRequested || _channelId() != channel) return;
            _found[TagRules.Key(query)] = found;
            Raise();
        }
        catch (Exception ex) when (IsQuiet(ex))
        {
            if (!cancel.IsCancellationRequested && IsMissing(ex)) _noSuggestions = true;
        }
    }

    private void Look()
    {
        if (_api == null || _noVideoTags || _video is not { } video || video.Key == _askedVideo || _channelId() is not { Length: > 0 } channel) return;
        // The first question about a stored video needs no pause: nobody is typing yet
        var after = _askedVideo == null && _looking == null && video.VideoId != null ? TimeSpan.Zero : VideoAfter;
        _looking?.Cancel();
        _askedVideo = video.Key;
        _looked = false;
        var cancel = _looking = CancellationTokenSource.CreateLinkedTokenSource(_open.Token);
        _ = LookAsync(_api, channel, video, after, cancel.Token);
    }

    private async Task LookAsync(ITagsApi api, string channel, VideoTagText video, TimeSpan after, CancellationToken cancel)
    {
        var polls = 0;
        try
        {
            if (after > TimeSpan.Zero) await _delay(after, cancel);
            _finding = true;
            Raise();
            // The same request each time, so the server finds the search it began
            var tags = _tags;
            for (; ; polls++)
            {
                var answer = await api.VideoTagsAsync(channel, video, tags, cancel);
                if (cancel.IsCancellationRequested || _channelId() != channel) return;
                _ofVideo = polls == 0 ? answer.Suggestions : After(_ofVideo, answer.Suggestions);
                if (!answer.IsPending || polls >= VideoMaxPolls) break;
                Raise();
                await _delay(VideoPoll, cancel);
            }
        }
        catch (Exception ex) when (IsQuiet(ex))
        {
            if (!cancel.IsCancellationRequested)
            {
                // What is there was found in the text before this one
                if (polls == 0) _ofVideo = Array.Empty<TagSuggestion>();
                if (IsMissing(ex)) _noVideoTags = true;
            }
        }
        finally
        {
            // Another search has taken over when this one was cancelled
            if (!cancel.IsCancellationRequested)
            {
                _finding = false;
                _looked = true;
                Raise();
            }
        }
    }

    /// <summary>Later finds go after the ones that are there: nothing moves under the pointer.</summary>
    private static IReadOnlyList<TagSuggestion> After(IReadOnlyList<TagSuggestion> shown, IReadOnlyList<TagSuggestion> found)
    {
        var known = shown.Select(s => TagRules.Key(s.Tag)).ToHashSet(StringComparer.Ordinal);
        return shown.Concat(found.Where(s => known.Add(TagRules.Key(s.Tag)))).ToList();
    }

    private async Task AskCounterpartsAsync(IReadOnlyList<string> added)
    {
        if (_api == null || _noCounterparts || _channelId() is not { Length: > 0 } channel) return;
        var cancel = _open.Token;
        try
        {
            var found = await _api.TagCounterpartsAsync(channel, added, cancel);
            if (cancel.IsCancellationRequested || _channelId() != channel || found.Count == 0) return;
            _counterparts = _counterparts.Concat(found).ToList();
            Raise();
        }
        catch (Exception ex) when (IsQuiet(ex))
        {
            if (!cancel.IsCancellationRequested && IsMissing(ex)) _noCounterparts = true;
        }
    }

    private static bool IsQuiet(Exception ex) => ex is StudioApiException or RateLimitedException or AuthRequiredException or OperationCanceledException;

    /// <summary>A server without this, or a channel this person may not edit: it is not asked again for this channel.</summary>
    private static bool IsMissing(Exception ex) => ex is StudioApiException { Status: 403 or 404 or 405 };
}
