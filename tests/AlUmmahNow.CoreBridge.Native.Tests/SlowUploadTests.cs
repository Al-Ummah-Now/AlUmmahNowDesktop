using System.Diagnostics;
using System.Globalization;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.Studio;
using Xunit;

namespace AlUmmahNow.CoreBridge.Native.Tests;

/// <summary>
/// A real file to QA over a slow line that breaks, in real time, with Studio's own upload queue: slow-upload.yml, started
/// by hand (scripts/slow-upload.sh). The first process ends in the middle as in a crash, the second goes on from the saved
/// place. The video is deleted for good afterwards. Without AUN_SLOW_UPLOAD nothing happens.
/// </summary>
public sealed class SlowUploadTests
{
    private const string Title = "QA slow upload, desktop";
    private static readonly BrandTenant Qa = new(AppBrand.Current, AppBrand.Current.Qa);
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private static string Setting(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : throw new InvalidOperationException(name + " is not set");

    [Fact]
    public async Task A_file_gets_there()
    {
        var part = Environment.GetEnvironmentVariable("AUN_SLOW_UPLOAD");
        if (string.IsNullOrEmpty(part)) return;
        Assert.Contains(".qa.", Qa.VideosApi.Host, StringComparison.Ordinal);
        using var account = await QaAccount.SignInAsync(AppBrand.Current.Qa.StudioClient, "qa-creator", Setting("QA_SEED_PASSWORD"));
        // Signing in is not what is tested: it had a good line. The script changes the line now.
        var ready = Setting("AUN_SLOW_READY");
        await File.WriteAllTextAsync(ready + ".signed-in", "");
        while (!File.Exists(ready)) await Task.Delay(100);

        var user = account.Accounts.Active!.UserId;
        var studio = new StudioApiClient(account.Transport);
        var channel = (await studio.ListMyChannelsAsync())[0].Id;
        var uploads = new CoreUploadService(account.Accounts, Qa, QaAccount.UserAgent, Setting("AUN_SLOW_STORE"), user);
        _clock.Restart();
        if (part != "go-on")
        {
            uploads.Enqueue(new UploadSpec { FilePath = Setting("AUN_SLOW_FILE"), Title = Title, ChannelId = channel, Visibility = "private" });
        }

        var before = Assert.Single(uploads.List());
        Say(part, before);
        if (part == "start")
        {
            await Until(uploads, u => u.SentBytes > u.TotalBytes / 3);
            Say("ends here, as in a crash", uploads.List()[0]);
            Process.GetCurrentProcess().Kill();
        }

        try
        {
            if (part == "go-on" && int.TryParse(Environment.GetEnvironmentVariable("AUN_SLOW_PAUSE_S"), CultureInfo.InvariantCulture, out var seconds)) await PauseAsync(uploads, seconds);
            var end = await Until(uploads, u => u.Phase is UploadPhase.Done or UploadPhase.Failed);
            Say("end", end);
            Assert.True(end.Phase == UploadPhase.Done, "it ended as " + end.Phase);
            Assert.True(part != "go-on" || before.SentBytes > 0, "it began again");
            Assert.True(before.VideoId == null || before.VideoId == end.VideoId, "another video");
        }
        finally
        {
            if (uploads.List().FirstOrDefault() is { } last)
            {
                if (last.Phase is not (UploadPhase.Done or UploadPhase.Failed)) await uploads.CancelAsync(last.Id);
                if (last.VideoId is { } video) await studio.DeleteVideosAsync(channel, new[] { video });
            }

            await uploads.StopAsync();
        }
    }

    /// <summary>The person pauses it past two thirds, and goes on much later: from what was saved.</summary>
    private async Task PauseAsync(CoreUploadService uploads, int seconds)
    {
        var id = (await Until(uploads, u => u.SentBytes > u.TotalBytes * 2 / 3)).Id;
        uploads.Pause(id);
        var paused = await Until(uploads, u => u.Phase == UploadPhase.Paused);
        Say("paused", paused);
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        uploads.Resume(id);
        var on = await Until(uploads, u => u.Phase == UploadPhase.Uploading);
        Say("goes on after the pause", on);
        Assert.True(on.SentBytes >= paused.SentBytes, "it lost what was saved");
    }

    private async Task<UploadSnapshot> Until(CoreUploadService uploads, Func<UploadSnapshot, bool> isThere)
    {
        var limit = TimeSpan.FromMinutes(90);
        var told = TimeSpan.Zero;
        UploadPhase? phase = null;
        while (true)
        {
            var now = uploads.List()[0];
            if (isThere(now)) return now;
            Assert.True(now.Phase != UploadPhase.Failed, "it failed: " + now.Error);
            Assert.True(_clock.Elapsed < limit, "not there in time");
            if (now.Phase != phase || _clock.Elapsed - told > TimeSpan.FromMinutes(1))
            {
                Say(now.Phase.ToString(), now);
                (phase, told) = (now.Phase, _clock.Elapsed);
            }

            await Task.Delay(100);
        }
    }

    /// <summary>Only times, amounts and states: the repository is public.</summary>
    private void Say(string what, UploadSnapshot u) => File.AppendAllText(Setting("AUN_SLOW_STORY"),
        string.Create(CultureInfo.InvariantCulture, $"{_clock.Elapsed.TotalSeconds,8:0.0} s  {what}: {u.Phase}, {u.SentBytes} of {u.TotalBytes} bytes saved\n"));
}
