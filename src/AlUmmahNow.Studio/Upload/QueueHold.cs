using System.Text.Json;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Upload;

/// <summary>
/// "Pause new uploads" of one account, kept on disk beside its finish steps: whether it is on, the uploads it paused
/// (they wait for "Resume uploads"), and the ones the person started by hand while it was on (they are not held again).
/// </summary>
public sealed class QueueHold
{
    private static readonly Logger Logger = Log.For("upload");

    private readonly string? _path;
    private State _state = new();

    /// <param name="path">Null keeps nothing.</param>
    public QueueHold(string? path)
    {
        _path = path;
        try
        {
            if (path != null && File.Exists(path)) _state = JsonSerializer.Deserialize<State>(File.ReadAllText(path)) ?? new();
        }
        catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
        {
            Logger.Warn("saved upload hold unreadable", ex);
        }
    }

    public bool IsOn => _state.On;

    /// <summary>"Pause everything now": the uploads that were sending were paused as well.</summary>
    public bool IsEverything => _state.On && _state.Everything;

    public IReadOnlyCollection<string> Held => _state.Held;

    public bool IsHeld(string id) => _state.Held.Contains(id);

    public bool IsLetGo(string id) => _state.LetGo.Contains(id);

    /// <summary>
    /// Not started yet: queued (or waiting for the network) with nothing sent and no video made. A file that was sending
    /// is running, also when it waits for the network or the app was restarted.
    /// </summary>
    public static bool NotStarted(UploadSnapshot item) =>
        item.Phase is UploadPhase.Queued or UploadPhase.Waiting && item.SentBytes == 0 && item.VideoId == null;

    public void TurnOn() => _state.On = true;

    public void TurnOnEverything()
    {
        _state.On = true;
        _state.Everything = true;
    }

    /// <summary>Off: what it held is handed back, to be resumed.</summary>
    public IReadOnlyList<string> TurnOff()
    {
        var held = _state.Held.ToList();
        _state = new State();
        return held;
    }

    public void Hold(string id)
    {
        _state.LetGo.Remove(id);
        if (!_state.Held.Contains(id)) _state.Held.Add(id);
    }

    /// <summary>The person started or retried it by hand: it goes, and is not held again.</summary>
    public void LetGo(string id)
    {
        _state.Held.Remove(id);
        if (_state.On && !_state.LetGo.Contains(id)) _state.LetGo.Add(id);
    }

    public bool Forget(string id) => _state.Held.Remove(id) | _state.LetGo.Remove(id);

    /// <summary>Held uploads that are no longer paused or no longer in the queue (cancelled, removed, gone) are forgotten.</summary>
    public bool Prune(IReadOnlyList<UploadSnapshot> list)
    {
        var byId = list.ToDictionary(i => i.Id, StringComparer.Ordinal);
        var removed = _state.Held.RemoveAll(id => !byId.TryGetValue(id, out var row) || row.Phase != UploadPhase.Paused);
        removed += _state.LetGo.RemoveAll(id => !byId.TryGetValue(id, out var row) || row.Phase is UploadPhase.Done or UploadPhase.Cancelled);
        return removed > 0;
    }

    public void Save()
    {
        if (_path == null) return;
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(_state));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Logger.Warn("upload hold not saved", ex);
            try
            {
                File.Delete(temp);
            }
            catch (Exception left) when (left is IOException || left is UnauthorizedAccessException)
            {
                // Left behind: nothing reads it
            }
        }
    }

    internal sealed class State
    {
        public bool On { get; set; }
        public bool Everything { get; set; }
        public List<string> Held { get; set; } = new();
        public List<string> LetGo { get; set; } = new();
    }
}
