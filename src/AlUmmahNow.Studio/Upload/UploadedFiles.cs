using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AlUmmahNow.CoreBridge.Logging;

namespace AlUmmahNow.Studio.Upload;

/// <summary>
/// A file's upload fingerprint, exactly as api-videos keys an upload on it (web <c>lib/upload/fingerprint.ts</c>, api-videos
/// <c>lib/uploads/initiateOnce.ts</c>): its name, size, last write time in milliseconds, and the SHA-256 of its first and
/// last MiB (the whole file when it is 2 MiB or less).
/// </summary>
public sealed record FileFingerprint(string Name, long Size, long LastModified, string Hash)
{
    public const int EdgeBytes = 1024 * 1024;

    /// <exception cref="IOException">The file could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be opened.</exception>
    public static FileFingerprint Compute(string path)
    {
        var info = new FileInfo(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        var size = file.Length;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (size <= 2L * EdgeBytes)
        {
            Append(sha, file, 0, size);
        }
        else
        {
            Append(sha, file, 0, EdgeBytes);
            Append(sha, file, size - EdgeBytes, EdgeBytes);
        }

        var hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        return new FileFingerprint(info.Name, size, new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds(), hash);
    }

    private static void Append(IncrementalHash sha, FileStream file, long offset, long count)
    {
        file.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[1 << 16];
        while (count > 0)
        {
            var read = file.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (read <= 0) throw new IOException("The file ended early");
            sha.AppendData(buffer, 0, read);
            count -= read;
        }
    }

    /// <summary>
    /// The server's claim key for this file in a channel by an uploader: SHA-256 of
    /// <c>JSON.stringify([channelId, userId, name, size, lastModified, hash])</c>.
    /// </summary>
    public string ClaimKey(string channelId, string userId)
    {
        var json = "[" + Js(channelId) + "," + Js(userId) + "," + Js(Name) + "," + Size.ToString(CultureInfo.InvariantCulture) + ","
            + LastModified.ToString(CultureInfo.InvariantCulture) + "," + Js(Hash) + "]";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    /// <summary>A string as JavaScript's JSON.stringify writes it.</summary>
    internal static string Js(string value)
    {
        var sb = new StringBuilder("\"");
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    var lone = char.IsHighSurrogate(c) ? i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1])
                        : char.IsLowSurrogate(c) && (i == 0 || !char.IsHighSurrogate(value[i - 1]));
                    if (c < 0x20 || lone) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }

        return sb.Append('"').ToString();
    }
}

/// <summary>An upload this account finished: the video its file became.</summary>
public sealed class UploadedFile
{
    public string VideoId { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string FileName { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

/// <summary>
/// The files one account uploaded from this computer, by their claim key (<see cref="FileFingerprint.ClaimKey"/>), so the
/// same file staged again is shown as already uploaded instead of making a second video. Kept on disk; the uploads still
/// on their way wait under their upload id until they are done.
/// </summary>
public sealed class UploadedFiles
{
    private static readonly Logger Logger = Log.For("upload");

    private readonly object _gate = new();
    private readonly string? _path;
    private readonly object _saveGate = new();
    internal Action<string, string> WriteSnapshot { get; init; } = File.WriteAllText;
    private readonly Dictionary<string, (string VideoId, DateTimeOffset At)?> _awaitingFingerprint = new();
    private State _state = new();

    /// <param name="path">Null keeps nothing.</param>
    public UploadedFiles(string? path)
    {
        _path = path;
        try
        {
            if (path != null && File.Exists(path)) _state = JsonSerializer.Deserialize<State>(File.ReadAllText(path)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Logger.Warn("the uploaded files' record is unreadable", ex);
        }
    }

    public UploadedFile? Find(string key)
    {
        lock (_gate) return _state.Done.GetValueOrDefault(key);
    }

    /// <summary>Whether any file was uploaded to the channel: without one, no staged file can have been.</summary>
    public bool HasAny(string channelId)
    {
        lock (_gate) return _state.Done.Values.Any(f => f.ChannelId == channelId);
    }

    /// <summary>An upload was queued for the file with this key: it is recorded once it is done.</summary>
    public void Pending(string uploadId, string key, string channelId, string fileName)
    {
        lock (_gate) _state.Pending[uploadId] = new PendingFile { Key = key, ChannelId = channelId, FileName = fileName };
        Save();
    }

    internal void AwaitFingerprint(string uploadId)
    {
        lock (_gate) _awaitingFingerprint[uploadId] = null;
    }

    internal void FinishFingerprint(string uploadId, PendingFile? file)
    {
        lock (_gate)
        {
            if (!_awaitingFingerprint.Remove(uploadId, out var completed) || file == null) return;
            if (completed is { } done) Record(file, done.VideoId, done.At);
            else _state.Pending[uploadId] = file;
        }
        Save();
    }

    private void Record(PendingFile file, string videoId, DateTimeOffset at) =>
        _state.Done[file.Key] = new UploadedFile { VideoId = videoId, ChannelId = file.ChannelId, FileName = file.FileName, At = at };

    public bool IsPending(string uploadId)
    {
        lock (_gate) return _state.Pending.ContainsKey(uploadId);
    }

    /// <summary>The upload is done: its file is the video's from now on. False when nothing waited for it.</summary>
    public bool Done(string uploadId, string videoId, DateTimeOffset at)
    {
        lock (_gate)
        {
            if (_awaitingFingerprint.ContainsKey(uploadId))
            {
                _awaitingFingerprint[uploadId] ??= (videoId, at);
                return true;
            }
            if (!_state.Pending.Remove(uploadId, out var pending)) return false;
            Record(pending, videoId, at);
        }

        Save();
        return true;
    }

    /// <summary>The upload went away (removed, cancelled): nothing to record.</summary>
    public void Drop(string uploadId)
    {
        bool removed;
        lock (_gate)
        {
            if (_awaitingFingerprint.GetValueOrDefault(uploadId) == null) _awaitingFingerprint.Remove(uploadId);
            removed = _state.Pending.Remove(uploadId);
        }
        if (removed) Save();
    }

    /// <summary>The video is gone from the server: the file is new again.</summary>
    public UploadedFile? Forget(string key, string expectedVideoId)
    {
        lock (_gate)
        {
            var current = _state.Done.GetValueOrDefault(key);
            if (current?.VideoId != expectedVideoId) return current;
            _state.Done.Remove(key);
        }
        Save();
        return null;
    }

    private void Save()
    {
        if (_path == null) return;
        lock (_saveGate)
        {
            string json;
            lock (_gate) json = JsonSerializer.Serialize(_state);
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                WriteSnapshot(temp, json);
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warn("the uploaded files' record was not saved", ex);
                try
                {
                    File.Delete(temp);
                }
                catch (Exception left) when (left is IOException or UnauthorizedAccessException)
                {
                    // Left behind: nothing reads it
                }
            }
        }
    }

    public sealed class PendingFile
    {
        public string Key { get; set; } = "";
        public string ChannelId { get; set; } = "";
        public string FileName { get; set; } = "";
    }

    public sealed class State
    {
        public Dictionary<string, UploadedFile> Done { get; set; } = new();
        public Dictionary<string, PendingFile> Pending { get; set; } = new();
    }
}
