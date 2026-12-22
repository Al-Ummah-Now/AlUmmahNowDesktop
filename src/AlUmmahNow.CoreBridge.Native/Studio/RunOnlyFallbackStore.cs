using System.Collections.Concurrent;
using AlUmmahNow.CoreBridge.Logging;

namespace AlUmmahNow.CoreBridge.Native.Studio;

/// <summary>
/// A desktop without a working keyring can still sign in: what the OS store refuses is kept in memory until the app
/// closes, never written anywhere else.
/// </summary>
internal sealed class RunOnlyFallbackStore : ISecureStore
{
    private readonly ISecureStore _inner;
    private readonly ConcurrentDictionary<string, byte[]> _kept = new();
    // Signed out while the store could not be asked: hidden now, deleted as soon as it answers
    private readonly ConcurrentDictionary<string, bool> _toDelete = new();

    public RunOnlyFallbackStore(ISecureStore inner) => _inner = inner;

    public byte[]? Get(string key) 
    {
        FinishDeletes();
        return _kept.TryGetValue(key, out var value) ? value : _toDelete.ContainsKey(key) ? null : Try(() => _inner.Get(key), null);
    }

    public void Set(string key, byte[] value)
    {
        try
        {
            _inner.Set(key, value);
            _toDelete.TryRemove(key, out _);
            _kept.TryRemove(key, out _);
        }
        catch (IOException ex)
        {
            Log.For("auth").Warn("no keyring: the sign-in lasts until the app closes", ex);
            _kept[key] = value;
        }
    }

    /// <summary>
    /// Throws when the store refuses, so a sign-out that did not remove the item never looks done. An item of this run
    /// only goes at once; what the store may still hold under that name is deleted when it answers again.
    /// </summary>
    public void Delete(string key)
    {
        var runOnly = _kept.TryRemove(key, out _);
        try
        {
            _inner.Delete(key);
            _toDelete.TryRemove(key, out _);
        }
        catch (IOException ex) when (runOnly)
        {
            Log.For("auth").Warn("the keyring can't delete now; tried again when it answers", ex);
            _toDelete[key] = true;
        }
    }

    public string[] List(string prefix)
    {
        FinishDeletes();
        return Try(() => _inner.List(prefix), Array.Empty<string>()).Where(k => !_toDelete.ContainsKey(k))
            .Union(_kept.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
    }

    private void FinishDeletes()
    {
        foreach (var key in _toDelete.Keys)
        {
            try
            {
                _inner.Delete(key);
                _toDelete.TryRemove(key, out _);
            }
            catch (IOException)
            {
                return;
            }
        }
    }

    private static T Try<T>(Func<T> read, T otherwise)
    {
        try
        {
            return read();
        }
        catch (IOException ex)
        {
            Log.For("auth").Warn("the keyring can't be read", ex);
            return otherwise;
        }
    }
}
