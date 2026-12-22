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

    public RunOnlyFallbackStore(ISecureStore inner) => _inner = inner;

    public byte[]? Get(string key) => _kept.TryGetValue(key, out var value) ? value : Try(() => _inner.Get(key), null);

    public void Set(string key, byte[] value)
    {
        try
        {
            _inner.Set(key, value);
            _kept.TryRemove(key, out _);
        }
        catch (IOException ex)
        {
            Log.For("auth").Warn("no keyring: the sign-in lasts until the app closes", ex);
            _kept[key] = value;
        }
    }

    /// <summary>Throws when the store still has the item: a sign-out that did not remove it must not look done.</summary>
    public void Delete(string key)
    {
        if (_kept.TryRemove(key, out _) && Try(() => _inner.Get(key), null) == null) return;
        _inner.Delete(key);
    }

    public string[] List(string prefix) =>
        Try(() => _inner.List(prefix), Array.Empty<string>()).Union(_kept.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))).ToArray();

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
