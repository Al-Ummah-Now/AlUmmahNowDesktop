using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Collaborations;

/// <summary>How far a channel in the Collaborators field is. <see cref="New"/> and <see cref="Refused"/> exist only in the form.</summary>
public enum CollaboratorState { New, Waiting, Accepted, Declined, Expired, Withdrawn, Refused }

/// <summary>One channel in the Collaborators field. <see cref="Link"/>: waiting only.</summary>
public sealed record CollaboratorRow(CollaborationChannel Channel, CollaboratorState State = CollaboratorState.New, bool Analytics = false, string? Link = null)
{
    public string Id => Channel.Id;

    /// <summary>Takes one of the video's places, and goes back to the server with a save.</summary>
    public bool HoldsPlace => State is CollaboratorState.New or CollaboratorState.Waiting or CollaboratorState.Accepted;

    public bool CanInviteAgain => State is CollaboratorState.Declined or CollaboratorState.Expired or CollaboratorState.Withdrawn;

    /// <summary>Viewers see its name now, so taking it off is asked first.</summary>
    public bool IsShown => State == CollaboratorState.Accepted;

    /// <summary>The state in words, always beside its icon.</summary>
    public string StateKey => "studio.collab.states." + Word;

    /// <summary>One line about a state that needs one, or null.</summary>
    public string? HelpKey => State is CollaboratorState.Declined or CollaboratorState.Expired or CollaboratorState.Withdrawn or CollaboratorState.Refused
        ? "studio.collab.stateHelp." + Word
        : null;

    private string Word => State.ToString().ToLowerInvariant();
}

/// <summary>A channel picked on the upload form, invited once the video exists.</summary>
public sealed record CollaboratorDraft(CollaborationChannel Channel, bool Analytics);

public enum CollaboratorsPhase { Loading, Ready, Failed, Hidden }

public enum CollaboratorSearch { Idle, Searching, Found, Failed }

/// <summary>
/// The Collaborators field of one video, one recording or an upload form, as web Studio's. It is saved with the page's own
/// Save.
/// </summary>
public sealed partial class CollaboratorsViewModel : ObservableObject
{
    /// <summary>How many a video can have, until the server says otherwise.</summary>
    public const int UsualLimit = 10;
    public const int SearchLength = 2;
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    private static readonly Logger Logger = Log.For("collaborators");

    private readonly ICollaborationsApi _api;
    private readonly CreditedItem? _item;
    private readonly string _channelId;
    private readonly Action _authRequired;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private CancellationTokenSource? _pending;
    private IReadOnlyList<CollaboratorChange> _saved = Array.Empty<CollaboratorChange>();
    private string _revision = "";

    [ObservableProperty] private CollaboratorsPhase _phase;
    [ObservableProperty] private IReadOnlyList<CollaboratorRow> _rows;
    [ObservableProperty] private int _limit = UsualLimit;
    [ObservableProperty] private CollaboratorSearch _search;
    [ObservableProperty] private IReadOnlyList<CollaborationChannel> _found = Array.Empty<CollaborationChannel>();

    /// <summary>What a save did, as an i18n key.</summary>
    [ObservableProperty] private string? _errorKey;

    /// <param name="item">Null on the upload form, where the video does not exist yet.</param>
    public CollaboratorsViewModel(ICollaborationsApi api, string channelId, CreditedItem? item, IEnumerable<CollaboratorDraft>? drafts = null,
        Action? authRequired = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _api = api;
        _item = item;
        _channelId = channelId;
        _authRequired = authRequired ?? (() => { });
        _delay = delay ?? Task.Delay;
        _phase = item == null ? CollaboratorsPhase.Ready : CollaboratorsPhase.Loading;
        _rows = (drafts ?? Array.Empty<CollaboratorDraft>()).Select(d => new CollaboratorRow(d.Channel, Analytics: d.Analytics)).ToList();
    }

    /// <summary>The rows changed by hand, so there may be something to save.</summary>
    public event EventHandler? Edited;

    /// <summary>What a save sends: the whole list in order. A closed row nobody invited again is left out.</summary>
    public IReadOnlyList<CollaboratorChange> Changes => Rows.Where(r => r.HoldsPlace).Select(r => new CollaboratorChange(r.Id, r.Analytics)).ToList();

    public bool HasChanges => Phase == CollaboratorsPhase.Ready && !Changes.SequenceEqual(_saved);
    public int Used => Rows.Count(r => r.HoldsPlace);
    public bool IsFull => Used >= Limit;

    /// <summary>What an upload keeps until its video exists.</summary>
    public IReadOnlyList<CollaboratorDraft> Drafts => Rows.Where(r => r.HoldsPlace).Select(r => new CollaboratorDraft(r.Channel, r.Analytics)).ToList();

    // Reading

    public async Task LoadAsync()
    {
        if (_item == null) return;
        if (Phase != CollaboratorsPhase.Ready) Phase = CollaboratorsPhase.Loading;
        try
        {
            Take(await _api.CollaboratorsAsync(_channelId, _item));
        }
        catch (AuthRequiredException)
        {
            _authRequired();
        }
        catch (StudioApiException ex) when (ex.IsFeatureOff)
        {
            Phase = CollaboratorsPhase.Hidden;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("collaborators did not load", ex);
            if (Phase != CollaboratorsPhase.Ready) Phase = CollaboratorsPhase.Failed;
        }
    }

    private void Take(CollaboratorList list)
    {
        var refused = new HashSet<string>(list.Refused);
        // A refused channel is not in the saved list: it keeps its place in the form, marked.
        var marked = Rows.Select((row, at) => (row, at)).Where(x => refused.Contains(x.row.Id)).ToList();
        var rows = list.Collaborators.Where(e => !refused.Contains(e.Channel.Id) && StateOf(e.State) != null)
            .Select(e => new CollaboratorRow(e.Channel, StateOf(e.State)!.Value, e.Analytics, e.Link)).ToList();
        foreach (var (row, at) in marked) rows.Insert(Math.Min(at, rows.Count), row with { State = CollaboratorState.Refused, Link = null });
        Limit = list.Limit;
        _revision = list.Revision;
        Rows = rows;
        _saved = Changes;
        Phase = CollaboratorsPhase.Ready;
        Edited?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The states a saved list shows; a removed or cancelled channel is no longer on the video.</summary>
    private static CollaboratorState? StateOf(CollaborationState state) => state switch
    {
        CollaborationState.Waiting => CollaboratorState.Waiting,
        CollaborationState.Accepted => CollaboratorState.Accepted,
        CollaborationState.Declined => CollaboratorState.Declined,
        CollaborationState.Expired => CollaboratorState.Expired,
        CollaborationState.Withdrawn => CollaboratorState.Withdrawn,
        _ => null,
    };

    // Editing

    public bool IsAdded(CollaborationChannel channel) => Rows.Any(r => r.Id == channel.Id);

    public void Add(CollaborationChannel channel)
    {
        if (IsFull || channel.Id == _channelId || IsAdded(channel)) return;
        ClearSearch();
        ErrorKey = null;
        Change(Rows.Append(new CollaboratorRow(channel)));
    }

    public void Remove(string id) => Change(Rows.Where(r => r.Id != id));

    public void InviteAgain(string id)
    {
        if (!IsFull) Change(Rows.Select(r => r.Id == id ? r with { State = CollaboratorState.New, Link = null } : r));
    }

    public void SetAnalytics(string id, bool on)
    {
        if (Rows.Any(r => r.Id == id && r.Analytics != on)) Change(Rows.Select(r => r.Id == id ? r with { Analytics = on } : r));
    }

    public bool CanMove(string id, int step) => IndexOf(id) is >= 0 and var at && at + step >= 0 && at + step < Rows.Count;

    public void Move(string id, int step)
    {
        if (CanMove(id, step)) MoveTo(id, IndexOf(id) + step);
    }

    /// <summary>Puts the dragged row where the row it was dropped on is. Anything else dropped here is ignored.</summary>
    public bool MoveOnto(string id, string target)
    {
        if (id == target || IndexOf(id) < 0 || IndexOf(target) is not (>= 0 and var to)) return false;
        MoveTo(id, to);
        return true;
    }

    private int IndexOf(string id) => Rows.Select((row, at) => (row, at)).Where(x => x.row.Id == id).Select(x => x.at).DefaultIfEmpty(-1).First();

    private void MoveTo(string id, int to)
    {
        var rows = Rows.ToList();
        var row = rows[IndexOf(id)];
        rows.Remove(row);
        rows.Insert(to, row);
        Change(rows);
    }

    private void Change(IEnumerable<CollaboratorRow> rows)
    {
        Rows = rows.ToList();
        Edited?.Invoke(this, EventArgs.Empty);
    }

    // Searching

    private void ClearSearch()
    {
        _pending?.Cancel();
        Found = Array.Empty<CollaborationChannel>();
        Search = CollaboratorSearch.Idle;
    }

    /// <summary>The text changed: the search before it is dropped.</summary>
    public async Task FindAsync(string text)
    {
        _pending?.Cancel();
        var query = text.Trim().TrimStart('@').Trim();
        if (query.Length < SearchLength)
        {
            ClearSearch();
            return;
        }

        var token = (_pending = new CancellationTokenSource()).Token;
        if (Search != CollaboratorSearch.Found) Search = CollaboratorSearch.Searching;
        try
        {
            await _delay(Debounce, token);
            if (token.IsCancellationRequested) return;
            var found = await _api.ChannelsToInviteAsync(query, token);
            if (token.IsCancellationRequested) return;
            Found = found.Where(c => c.Id != _channelId).ToList();
            Search = CollaboratorSearch.Found;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            if (token.IsCancellationRequested) return;
            Logger.Warn("channel search failed", ex);
            Search = CollaboratorSearch.Failed;
        }
    }

    // Saving

    /// <summary>True when everything is saved; else <see cref="ErrorKey"/> says what is not, and the rows show it.</summary>
    public async Task<bool> SaveAsync()
    {
        if (_item == null || !HasChanges) return true;
        ErrorKey = null;
        try
        {
            var answer = await _api.SaveCollaboratorsAsync(_channelId, _item, _revision, Changes);
            Take(answer);
            if (answer.Refused.Count == 0) return true;
            ErrorKey = "studio.collab.notInvited";
        }
        catch (AuthRequiredException)
        {
            _authRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("collaborators not saved", ex);
            ErrorKey = MessageOf(ex);
            // Somebody saved another list meanwhile: that one is shown, so nothing of theirs is lost.
            if (ex is StudioApiException { Code: "changed_elsewhere" }) await LoadAsync();
        }

        return false;
    }

    /// <summary>What to say about a refusal.</summary>
    public static string MessageOf(Exception ex) => (ex as StudioApiException)?.Code switch
    {
        "invitation_closed" => "studio.collab.invitationClosed",
        // The video can't be shown yet, so accepting has to wait; the invitation stays open.
        "accept_after_live" or "item_not_ready" => "studio.collab.notReadyToJoin",
        _ => "studio.collab.actionFailed",
    };
}
