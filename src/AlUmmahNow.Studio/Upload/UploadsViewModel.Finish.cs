using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Upload;

/// <summary>What is sent once a video is uploaded: its details, invitations and publish time.</summary>
public sealed partial class UploadsViewModel
{
    /// <summary>So often the server may say it is busy with the video; after that it is an attempt that failed.</summary>
    internal const int MaxBusyAnswers = 20;

    /// <summary>The pause before the next try without internet.</summary>
    private static readonly TimeSpan OfflinePause = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan ShortestLimitPause = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A time this near can have passed for the server while this computer's clock says otherwise. A refused time that is
    /// further away was refused for being too far ahead.
    /// </summary>
    private static readonly TimeSpan NearTime = TimeSpan.FromDays(180);

    /// <summary>Its publish time had passed when the upload ended: its row says so and offers another one.</summary>
    public bool HasPublishPassed(string uploadId) => _steps.Get(uploadId) is { HasPublishPassed: true };

    /// <summary>Another publish time for an upload whose own had passed.</summary>
    public void ChoosePublishTime(string uploadId, DateTimeOffset at, string timeZone)
    {
        if (_steps.Get(uploadId) is not { HasPublishPassed: true } step) return;
        var isStopped = step.IsOnlyTimeLeft || step.Attempts >= MaxFinishAttempts;
        lock (step)
        {
            step.TimeZone = timeZone;
            step.PublishAt = at;
            step.HasPublishPassed = step.IsOnlyTimeLeft = false;
            step.Attempts = step.BusyAnswers = 0;
        }

        _steps.Save();
        if (isStopped)
        {
            lock (_finishing) _finishing.Remove(uploadId);
        }
        else
        {
            Wake(uploadId);
        }

        Interlocked.Exchange(ref _dirty, 1);
        Tick();
    }

    private async Task FinishAsync(FinishSteps steps, FinishStep step, string uploadId, string videoId)
    {
        var goesOn = true;
        try
        {
            // Whatever comes of one of them, the others are sent
            var failed = new List<Exception>();
            if (step.Language != null || step.Format != null || step.CommentSettings != null)
            {
                await SendAsync(steps, failed,
                    () => _api.UpdateVideoAsync(step.ChannelId, videoId, new VideoChanges { Language = step.Language, Format = step.Format, CommentSettings = step.CommentSettings }),
                    () => step.Language = step.Format = step.CommentSettings = null).ConfigureAwait(false);
            }

            if (step.ThumbnailFile != null)
            {
                await SendAsync(steps, failed, () => SendThumbnailAsync(steps, step, videoId),
                    () => step.ThumbnailFile = step.ThumbnailName = step.ThumbnailType = null).ConfigureAwait(false);
            }

            foreach (var playlist in step.PlaylistIds.ToList())
            {
                await SendAsync(steps, failed, () => _api.AddToPlaylistAsync(step.ChannelId, playlist, new[] { videoId }),
                    () => step.PlaylistIds.Remove(playlist)).ConfigureAwait(false);
            }

            if (step.Captions.Count > 0)
            {
                await SendAsync(steps, failed, () => SendCaptionsAsync(steps, step, videoId), () => step.Captions.Clear()).ConfigureAwait(false);
            }

            if (await InviteAsync(steps, step, videoId).ConfigureAwait(false) is { } notInvited) failed.Add(notInvited);
            if (step.PublishAt is { } at)
            {
                var hasPassed = false;
                await SendAsync(steps, failed, async () => hasPassed = !await ScheduleAsync(step, videoId, at).ConfigureAwait(false), () =>
                {
                    step.PublishAt = null;
                    step.HasPublishPassed = hasPassed;
                }).ConfigureAwait(false);
            }

            // Saved once the server knows the video's length; until then the step waits
            var isWaiting = step.Chapters != null
                && !await SendWhenReadyAsync(steps, failed, () => SendChaptersAsync(steps, step, videoId), () => step.Chapters = null).ConfigureAwait(false);
            // The captions of the file first: what is transcribed and translated comes after them.
            // Transcribed here in the background; then the server translates the captions
            if (step.Captions.Count == 0 && !isWaiting)
            {
                isWaiting = !TranscriptionDone(steps, step, uploadId, videoId)
                    || !await SendWhenReadyAsync(steps, failed, () => SendTranslationAsync(steps, step, videoId), step.TranslateTo.Clear).ConfigureAwait(false);
            }

            if (failed.FirstOrDefault(IsNoAnswerYet) is { } noAnswer) throw noAnswer;
            // Tried again with the next look at what it waits for
            if (isWaiting) return;
            if ((failed.FirstOrDefault(ex => !IsBusy(ex)) ?? failed.FirstOrDefault()) is { } failure) throw failure;
            if (step.NotInvited.Count > 0) _notInvited[uploadId] = step.NotInvited;
            step.Attempts = step.BusyAnswers = 0;
            lock (step)
            {
                // Another time was chosen meanwhile
                if (step.PublishAt != null) return;
                step.IsOnlyTimeLeft = step.HasPublishPassed;
            }

            goesOn = false;
            if (!step.IsOnlyTimeLeft) steps.Remove(uploadId);
            Logger.Info("finished an upload's details");
        }
        catch (AuthRequiredException)
        {
            _atTick.Enqueue(_shell.ReportAuthRequired);
        }
        catch (RateLimitedException ex)
        {
            Logger.Info("an upload's details wait for the server's limit");
            step.NotBefore = _now() + (ex.RetryAfter > ShortestLimitPause ? ex.RetryAfter : ShortestLimitPause);
        }
        catch (StudioApiException ex) when (ex.IsNetwork)
        {
            Logger.Info("an upload's details wait for the internet");
            step.NotBefore = _now() + OfflinePause;
        }
        catch (StudioApiException ex) when (IsBusy(ex) && step.BusyAnswers < MaxBusyAnswers)
        {
            step.BusyAnswers++;
            Logger.Info($"the server is still busy with an upload's video ({step.BusyAnswers})");
            step.NotBefore = _now() + TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(2, step.BusyAnswers)));
        }
        catch (StudioApiException ex)
        {
            var attempts = steps.Failed(step, ex.Message);
            Logger.Warn($"finishing an upload failed (attempt {attempts})", ex);
            // Invitations have their own line in the upload's row
            if (attempts >= MaxFinishAttempts && !IsOnlyInvitations(step)) _atTick.Enqueue(() => ErrorKey = "studio.upload.finishFailed");
        }
        finally
        {
            steps.Save();
            if (goesOn && steps.Get(uploadId) is { } left && left.Attempts < MaxFinishAttempts)
            {
                // Try again on a later tick: after a pause, or once the video may be processed.
                var now = _now();
                var pause = left.NotBefore is { } until && until > now ? until - now : TimeSpan.FromSeconds(Math.Min(60, 5 * left.Attempts));
                _ = PauseFor(uploadId, pause).ContinueWith(_ => EndPass(uploadId), TaskScheduler.Default);
            }
            else if (!goesOn)
            {
                // Its time may be chosen
                EndPass(uploadId);
            }

            Interlocked.Exchange(ref _dirty, 1);
        }
    }

    private void EndPass(string uploadId)
    {
        lock (_finishing) _finishing.Remove(uploadId);
        Interlocked.Exchange(ref _dirty, 1);
    }

    /// <summary>No internet, or too many requests: nothing else is asked now, and it is not an attempt that failed.</summary>
    private static bool IsNoAnswerYet(Exception ex) => ex is RateLimitedException or StudioApiException { IsNetwork: true };

    /// <summary>The server still works on the video and takes this later.</summary>
    private static bool IsBusy(Exception ex) => ex is StudioApiException { Status: 409, Code: "job_in_progress" };

    /// <summary>
    /// Sends one detail; what the server refuses is added to <paramref name="failed"/> and the detail is kept. One that is off
    /// for this person (404 feature_off / 402) is dropped quietly.
    /// </summary>
    private Task SendAsync(FinishSteps steps, List<Exception> failed, Func<Task> send, Action drop) => SendWhenReadyAsync(steps, failed, async () =>
    {
        await send().ConfigureAwait(false);
        return true;
    }, drop);

    /// <summary><see cref="SendAsync"/> for a detail that waits for the video.</summary>
    /// <returns>False while it waits.</returns>
    private async Task<bool> SendWhenReadyAsync(FinishSteps steps, List<Exception> failed, Func<Task<bool>> send, Action drop)
    {
        try
        {
            if (!await send().ConfigureAwait(false)) return false;
        }
        catch (StudioApiException ex) when (ex.HidesFeature)
        {
            Logger.Info("an upload detail is off: " + ex.Message);
            _atTick.Enqueue(() => _ = _shell.RefreshFeaturesAsync(force: true));
        }
        catch (StudioApiException ex) when (!ex.IsNetwork)
        {
            failed.Add(ex);
            return true;
        }

        drop();
        steps.Save();
        return true;
    }

    /// <summary>Saves the publish time. The server's codes for a schedule that is there already end it: the answer to an earlier try was lost.</summary>
    /// <returns>False when the time has passed.</returns>
    private async Task<bool> ScheduleAsync(FinishStep step, string videoId, DateTimeOffset at)
    {
        try
        {
            await _api.ScheduleAsync(step.ChannelId, videoId, at, step.TimeZone).ConfigureAwait(false);
        }
        catch (StudioApiException ex) when (ex is { Status: 409, Code: "SCH004" or "SCH005" or "premiere_scheduled" })
        {
            Logger.Info("an upload was scheduled already: " + ex.Code);
        }
        catch (StudioApiException ex) when (ex is { Status: 400, Code: "SCH001" } && at < _now() + NearTime)
        {
            Logger.Info("the publish time of an upload has passed");
            return false;
        }

        return true;
    }

#if DEMO_HOOKS
    /// <summary>The demo's upload whose publish time has passed.</summary>
    internal void DemoPublishPassed(string uploadId)
    {
        _steps.Add(uploadId, new FinishStep { HasPublishPassed = true, IsOnlyTimeLeft = true });
        Interlocked.Exchange(ref _dirty, 1);
    }
#endif
}
