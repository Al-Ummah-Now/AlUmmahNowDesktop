using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Captions;

/// <summary>
/// One press of Transcribe, Translate or Send. It has its own id, so when the connection drops before the answer the
/// same press goes once more and starts one run, whether or not the first one arrived.
/// </summary>
internal static class CaptionPress
{
    public static async Task<T> SendAsync<T>(Func<Guid, Task<T>> send, Func<TimeSpan, CancellationToken, Task> pause, Guid? id = null)
    {
        var request = id ?? Guid.NewGuid();
        try
        {
            return await send(request);
        }
        catch (StudioApiException ex) when (ex.IsNetwork)
        {
            await pause(TimeSpan.FromSeconds(1), CancellationToken.None);
            return await send(request);
        }
    }
}
