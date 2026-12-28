using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Live;

namespace AlUmmahNow.Studio;

/// <summary>Saves a file where the person chooses, and says beside the button how that went: never nothing.</summary>
public static class FileSave
{
    /// <param name="pick">Asks where; null when the person closed the question.</param>
    /// <param name="saved">What to say once <paramref name="bytes"/> are in the chosen file.</param>
    /// <returns>What to say; null when no place was chosen.</returns>
    public static async Task<LiveMessage?> RunAsync(Func<Task<string?>> pick, byte[] bytes, Func<string, LiveMessage> saved)
    {
        string? path = null;
        try
        {
            path = await pick();
            if (string.IsNullOrEmpty(path)) return null;
            await File.WriteAllBytesAsync(path, bytes);
            return saved(path);
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            Log.For("files").Warn("a file was not saved", ex);
            return Refused(ex, path);
        }
    }

    /// <summary>Asks where, for a page that writes the file later. A place that cannot be used is said, not taken for a closed question.</summary>
    public static async Task<string?> PickAsync(Func<Task<string?>> pick, Action<LiveMessage> refused)
    {
        try
        {
            return await pick() is { Length: > 0 } path ? path : null;
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            Log.For("files").Warn("not a place to save in", ex);
            refused(Refused(ex, null));
            return null;
        }
    }

    internal static bool IsRefusal(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    /// <param name="path">The chosen file; null when the place that was chosen has no path.</param>
    internal static LiveMessage Refused(Exception ex, string? path) =>
        path == null ? new("studio.insights.noFolder", true, [])
        : Path.GetDirectoryName(path) is { Length: > 0 } folder ? Problem(ex, folder)
        : new("studio.insights.saveFailed", true, []);

    /// <summary>Which folder could not be written, and what to do.</summary>
    internal static LiveMessage Problem(Exception ex, string folder) =>
        // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL, ENOSPC
        (ex.HResult & 0xFFFF) is 112 or 39 && OperatingSystem.IsWindows() || ex.HResult == 28 && !OperatingSystem.IsWindows()
            ? new("studio.live.obs.failedFull", true, [Localizer.IsolatePath(folder)])
            : new("studio.live.obs.failedFolder", true, [Localizer.IsolatePath(folder)]);
}
