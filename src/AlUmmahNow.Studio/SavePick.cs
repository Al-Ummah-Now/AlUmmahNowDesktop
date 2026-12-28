namespace AlUmmahNow.Studio;

/// <summary>
/// Asks where to save. Windows' picker makes an empty file at the place that was chosen before it answers: left there, it
/// looked like a file to replace, and it stayed when nothing was saved after all.
/// </summary>
public static class SavePick
{
    /// <summary>The chosen path, or null. A file that was there with something in it is not touched.</summary>
    /// <exception cref="IOException">The chosen place has no path on this computer.</exception>
    public static async Task<string?> RunAsync(Func<Task<string?>> pick)
    {
        // File times are up to 2 s coarse on some drives
        var asked = DateTime.UtcNow.AddSeconds(-2);
        if (await pick() is not { } path) return null;
        if (path.Length == 0) throw new IOException("not a place with a path");
        try
        {
            // The time it was written, not made: a new file soon after a deleted one of the same name gets the old one's
            if (new FileInfo(path) is { Exists: true, Length: 0 } file && file.LastWriteTimeUtc >= asked) file.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CoreBridge.Logging.Log.For("files").Warn("the picker's empty file stays", ex);
        }

        return path;
    }
}
