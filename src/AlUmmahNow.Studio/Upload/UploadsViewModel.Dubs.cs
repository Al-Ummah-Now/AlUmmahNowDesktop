using AlUmmahNow.CoreBridge;

using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Encode;

namespace AlUmmahNow.Studio.Upload;

public sealed class DubPart
{
    public string Language { get; set; } = "";
    public string Path { get; set; } = "";
    public string? FileName { get; set; }
    public string State { get; set; } = "queued";
    public int Attempts { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int UploadPercent { get; set; }
    public DateTimeOffset? NotBefore { get; set; }
    public DateTimeOffset? WaitingSince { get; set; }
    public string? Problem { get; set; }

    public bool CanRetry => State == "failed";
    public bool IsFinished => State is "done" or "skipped";
}

public sealed partial class UploadsViewModel
{
    private const string DubPrefix = "dub:";
    private readonly HashSet<DubPart> _sendingDubs = new();
    private CancellationTokenSource _dubAccount = new();

    public IDubUploadApi? DubUpload { get; set; }
    public IEncodeBackend? DubAudioEncoder { get; set; }
    public bool DubsOn => _shell.Features.IsOn(UserFeatures.AudioTracks);
    public int StagedDubCount => Staged.Sum(plan => plan.Sidecars?.Dubs.Count ?? 0);

    public IReadOnlyList<DubPart> DubsFor(string uploadId) =>
        _steps.Get(DubPrefix + uploadId) is { } entry ? entry.Dubs : Array.Empty<DubPart>();

    public bool IsExistingDubRow(string uploadId) => uploadId.StartsWith("existing:", StringComparison.Ordinal);

    private bool CanQueue(PlannedUpload plan) =>
        !plan.IsAlreadyUploaded || (DubsOn && plan.Sidecars is { Dubs.Count: > 0 });

    private void QueueDubs(PlannedUpload plan, string id, string channelId, string? videoId)
    {
        if (!DubsOn || plan.Sidecars is not { Dubs.Count: > 0 } sidecars) return;
        var key = DubPrefix + id;
        var entry = _steps.Get(key) ?? new FinishStep
        {
            ChannelId = channelId,
            VideoId = videoId,
            Title = plan.PrimaryTitle,
            Language = videoId == null ? plan.Language : null,
        };
        foreach (var dub in sidecars.Dubs)
        {
            if (entry.Dubs.Any(part => part.Path == dub.Path && part.Language == dub.Language)) continue;
            var original = SameLanguage(ImportMetadata.LanguageCode(dub.Language), ImportMetadata.LanguageCode(entry.Language));
            entry.Dubs.Add(new DubPart
            {
                Language = dub.Language,
                Path = dub.Path,
                State = original ? "skipped" : videoId == null ? "waiting" : "queued",
                Problem = original ? "original" : null,
            });
        }
        _steps.Add(key, entry);
        _steps.Save();
    }

    public void RetryDub(string uploadId, DubPart part)
    {
        if (!DubsFor(uploadId).Contains(part) || !part.CanRetry) return;
        part.Attempts = 0;
        part.NotBefore = null;
        part.WaitingSince = null;
        part.Problem = null;
        part.State = "queued";
        _steps.Save();
        Interlocked.Exchange(ref _dirty, 1);
    }

    private IReadOnlyList<UploadSnapshot> WithDubRows(IReadOnlyList<UploadSnapshot> uploads)
    {
        var entries = _steps.Entries().Where(pair => pair.Key.StartsWith(DubPrefix, StringComparison.Ordinal));
        var rows = uploads.ToList();
#if DEMO_HOOKS
        rows.AddRange(_demoDubUploads);
#endif
        foreach (var (key, entry) in entries)
        {
            var id = key[DubPrefix.Length..];
            var row = rows.FirstOrDefault(upload => upload.Id == id);
            if (row is { Phase: UploadPhase.Done, VideoId: { } videoId } && entry.VideoId == null)
            {
                entry.VideoId = videoId;
                _steps.Save();
            }
            if (row == null && entry.VideoId != null)
                rows.Add(new UploadSnapshot(id, "", entry.Title ?? "", UploadPhase.Done, 0, 0, entry.VideoId, null));
        }
        return rows;
    }

    private void TickDubs()
    {
        // "Pause new uploads": a dub track not yet sent waits too; the ones being sent go on
        if (DubUpload is not { } api || !DubsOn || _hold.IsOn) return;
        foreach (var (key, entry) in _steps.Entries())
        {
            if (_sendingDubs.Count >= Speeds.Upload) break;
            if (!key.StartsWith(DubPrefix, StringComparison.Ordinal) || entry.VideoId is not { } videoId) continue;
            var part = entry.Dubs.FirstOrDefault(dub => !dub.IsFinished && !dub.CanRetry && !_sendingDubs.Contains(dub)
                && (dub.NotBefore == null || dub.NotBefore <= _now()));
            if (part == null || entry.Dubs.Any(_sendingDubs.Contains)) continue;

            var store = _steps;
            var token = _dubAccount.Token;
            _sendingDubs.Add(part);
            part.State = "sending";
            part.UploadPercent = 0;
            Interlocked.Exchange(ref _dirty, 1);
            var task = Task.Run(async () =>
            {
                string state;
                string? problem = null;
                TimeSpan? retryAfter = null;
                try
                {
                    (state, problem) = await SendDubAsync(api, entry, videoId, part, ReportProgress, token).ConfigureAwait(false);

                    void ReportProgress(string phase, int percent)
                    {
                        _atTick.Enqueue(() =>
                        {
                            if (store != _steps) return;
                            part.State = phase;
                            part.UploadPercent = percent;
                            Interlocked.Exchange(ref _dirty, 1);
                        });
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    state = "queued";
                }
                catch (Exception ex) when (ex is StudioApiException or AuthRequiredException or RateLimitedException
                    or IOException or UnauthorizedAccessException or Win32Exception)
                {
                    Logger.Warn("a dub could not be sent", ex);
                    if (ex is RateLimitedException rate) retryAfter = rate.RetryAfter;
                    state = "failed";
                    problem = ex switch
                    {
                        AuthRequiredException => "signIn",
                        Win32Exception => "extractor",
                        IOException or UnauthorizedAccessException => "file",
                        StudioApiException { Code: "feature_off" } => "off",
                        StudioApiException { Code: "unsupported_language" } => "unsupportedLanguage",
                        StudioApiException { Code: "unsupported_file" } => "unsupportedFile",
                        StudioApiException { Code: "unreadable_file" } => "unreadableFile",
                        StudioApiException { Code: "file_too_large" } => "tooLarge",
                        StudioApiException { Status: 400 } => "invalidRequest",
                        StudioApiException { Status: 402 } => "limit",
                        StudioApiException { Code: "duplicate_track" } => "duplicate",
                        _ => "error",
                    };
                    if (problem == "off") state = "skipped";
                }

                _atTick.Enqueue(() =>
                {
                    _sendingDubs.Remove(part);
                    part.NotBefore = null;
                    if (state == "waiting")
                    {
                        part.WaitingSince ??= _now();
                        if (_now() - part.WaitingSince >= ChaptersWait)
                        {
                            state = "failed";
                            problem = "video";
                        }
                    }
                    else
                    {
                        part.WaitingSince = null;
                    }
                    part.Problem = problem;
                    if (state == "failed")
                    {
                        part.Attempts++;
                        if (part.Attempts < MaxFinishAttempts && problem is "error" or "processingFailed" or "unreadableFile")
                        {
                            state = "backoff";
                            part.NotBefore = _now() + (retryAfter ?? TimeSpan.FromSeconds(5 * part.Attempts));
                        }
                    }
                    else if (state == "waiting" || state == "processing")
                    {
                        part.NotBefore = _now() + ProcessingPoll;
                    }
                    part.State = state;
                    store.Save();
                    if (problem == "signIn" && store == _steps) _shell.ReportAuthRequired();
                    Interlocked.Exchange(ref _dirty, 1);
                });
            });
            lock (_finishing) _details.Add(task);
            _ = task.ContinueWith(_ => { lock (_finishing) _details.Remove(task); }, TaskScheduler.Default);
        }
    }

    private async Task<(string State, string? Problem)> SendDubAsync(IDubUploadApi api, FinishStep entry, string videoId, DubPart part, Action<string, int> progress, CancellationToken ct)
    {
        var view = await api.ListDubsAsync(videoId, ct).ConfigureAwait(false);
        if (!view.Ready) return ("waiting", null);
        var originalLanguage = view.Tracks.FirstOrDefault(track => track.Kind == "original")?.Language ?? entry.Language;
        if (originalLanguage == null && Thumbnails is { } edit)
            originalLanguage = (await edit.VideoForEditAsync(entry.ChannelId, videoId, ct).ConfigureAwait(false)).Language;
        if (originalLanguage == null && view.Detected is { Count: 1 })
            originalLanguage = view.Detected[0].Language;
        if (SameLanguage(ImportMetadata.LanguageCode(originalLanguage), ImportMetadata.LanguageCode(part.Language)))
            return ("skipped", "original");

        var track = MatchingDub(view, part, part.FileName);
        if (track is { State: "ready" or "in_review" }) return ("done", null);
        if (track is { State: "rejected" }) return ("skipped", "rejected");
        if (track is { State: "processing" or "checking" }) return ("processing", null);
        if (track is { State: "failed" })
        {
            if (part.Attempts + 1 < MaxFinishAttempts) await api.RetryDubAsync(videoId, track.Id, ct).ConfigureAwait(false);
            return ("failed", track.Error == "unreadable_file" ? "unreadableFile" : "processingFailed");
        }

        var workDir = DubMedia.IsAudio(part.Path) ? null : Directory.CreateTempSubdirectory("aun-dub-");
        var converted = workDir == null ? null : Path.Combine(workDir.FullName, "audio.m4a");
        try
        {
            if (converted != null)
            {
                progress("extracting", 0);
                if (!await PrepareDubAsync(part.Path, converted, ct).ConfigureAwait(false)) return ("failed", "extract");
            }
            await using var input = File.OpenRead(converted ?? part.Path);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false)).ToLowerInvariant();
            var fileName = hash + Path.GetExtension(input.Name).ToLowerInvariant();
            if (track != null && !string.Equals(track.FileName, fileName, StringComparison.Ordinal))
                return ("failed", "changed");
            part.FileName = fileName;
            track ??= MatchingDub(view, part, fileName);
            if (track != null && track.State != "uploading") return ("processing", null);

            if (track == null)
            {
                if (view.Tracks.Any(t => t.Kind == "dub" && SameLanguage(t.Language, part.Language) && t.State is not ("failed" or "rejected")))
                    return ("failed", "duplicate");
                track = await api.CreateDubAsync(videoId, part.Language, fileName, input.Length, ct).ConfigureAwait(false);
            }
            if (track.Bytes != input.Length) return ("failed", "changed");
            var offset = track.UploadedBytes ?? 0;
            if (offset < 0 || offset > input.Length) throw new StudioApiException("Invalid saved dub offset");
            var percent = (int)(100 * offset / input.Length);
            progress("uploading", percent);
            const int chunkSize = 4 * 1024 * 1024;
            while (offset < input.Length)
            {
                input.Position = offset;
                var chunk = new byte[(int)Math.Min(chunkSize, input.Length - offset)];
                await input.ReadExactlyAsync(chunk, ct).ConfigureAwait(false);
                var next = await api.WriteDubAsync(videoId, track.Id, offset, chunk, ct).ConfigureAwait(false);
                if (next < offset + chunk.Length || next > input.Length) throw new StudioApiException("Invalid dub offset");
                offset = next;
                var nextPercent = (int)(100 * offset / input.Length);
                if (nextPercent != percent)
                {
                    progress("uploading", nextPercent);
                    percent = nextPercent;
                }
            }
            await api.CompleteDubAsync(videoId, track.Id, ct).ConfigureAwait(false);
            return ("processing", null);
        }
        finally
        {
            try { workDir?.Delete(recursive: true); }
            catch (IOException ex) { Logger.Warn("temporary dub audio could not be removed", ex); }
            catch (UnauthorizedAccessException ex) { Logger.Warn("temporary dub audio could not be removed", ex); }
        }
    }

#if DEMO_HOOKS
    private readonly List<UploadSnapshot> _demoDubUploads = new();

    /// <summary>Fixed upload snapshots for review. Each active dub belongs to an already uploaded main video.</summary>
    internal void DemoDubUpload(string id, string title, UploadPhase phase, DubPart dub)
    {
        var videoId = phase == UploadPhase.Done ? id : null;
        _demoDubUploads.Add(new UploadSnapshot(id, "", title, phase, phase == UploadPhase.Done ? 44_000_000 : 18_400_000, 44_000_000, videoId, null));
        _steps.Add(DubPrefix + id, new FinishStep { Title = title, VideoId = videoId, Dubs = new() { dub } });
        Interlocked.Exchange(ref _dirty, 1);
        Tick();
    }
#endif

    private static bool SameLanguage(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static AudioTrackInfo? MatchingDub(AudioTracksView view, DubPart part, string? fileName) =>
        fileName == null ? null : view.Tracks.FirstOrDefault(track => track.Kind == "dub" && track.Source == "upload"
            && SameLanguage(track.Language, part.Language) && track.FileName == fileName);

    private async Task<bool> PrepareDubAsync(string source, string output, CancellationToken ct)
    {
        try
        {
            return await ExtractDubAsync(source, output, "copy", ct).ConfigureAwait(false)
                || await ExtractDubAsync(source, output, "aac", ct).ConfigureAwait(false);
        }
        catch (Win32Exception) when (DubAudioEncoder != null)
        {
            // Packaged apps already have their native media backend, including on systems without an ffmpeg executable.
            try
            {
                var request = new EncodeRequest(source, output, EncodePreset.RecitationAudio);
                var encoder = new EncoderChoice("audio", EncoderKind.Software);
                await DubAudioEncoder.EncodeAsync(request, encoder, new Progress<double>(), ct).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Runtime.InteropServices.ExternalException)
            {
                Logger.Warn("native dub extraction failed", ex);
                return false;
            }
        }
    }

    private static async Task<bool> ExtractDubAsync(string source, string output, string codec, CancellationToken ct)
    {
        var info = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-i", source,
            "-map", "0:a:0", "-vn", "-map_metadata", "-1", "-c:a", codec, output })
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new IOException("Could not launch ffmpeg");
        using var stop = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        var details = await error.ConfigureAwait(false);
        if (process.ExitCode == 0) return true;
        Logger.Warn("dub extraction failed: " + details);
        return false;
    }
}
