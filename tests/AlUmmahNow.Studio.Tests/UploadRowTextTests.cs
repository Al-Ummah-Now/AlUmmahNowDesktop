using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>What the queue's rows say on slow and broken internet, word for word as in the approved design.</summary>
public sealed class UploadRowTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static UploadSnapshot Item(UploadPhase phase, int percent = 42, Action<UploadSnapshot>? more = null)
    {
        var item = new UploadSnapshot("u", "/v.mp4", "Friday khutbah", phase, percent, 100, "v", null);
        more?.Invoke(item);
        return item;
    }

    /// <summary>Direction marks and isolates are left out: they don't show.</summary>
    private static string? Visible(string? text) =>
        text == null ? null : string.Concat(text.Where(c => !"\u061C\u200E\u200F\u2066\u2067\u2068\u2069".Contains(c)));

    private static void Says(UploadSnapshot item, (string Main, string? Second) en, (string Main, string? Second) ar, UploadRowContext? context = null)
    {
        foreach (var (language, texts) in new[] { ("en", en), ("ar", ar) })
        {
            var row = UploadRowText.Of(new Localizer(language), item, context ?? new UploadRowContext(Now));
            Assert.Equal(texts, (Visible(row.Main)!, Visible(row.Second)));
        }
    }

    private static UploadRowText Row(UploadSnapshot item) => UploadRowText.Of(new Localizer("en"), item, new UploadRowContext(Now));

    [Fact]
    public void Moving()
    {
        var up = Item(UploadPhase.Uploading);
        Says(up, ("42% uploaded", null), ("رُفع ٤٢٪", null));
        up.SecondsLeft = 3 * 3600;
        up.IsSlow = true;
        Says(up, ("42% uploaded, about 3 hours left", "Your internet is slow. Your video is still uploading."),
            ("رُفع ٤٢٪، بقي نحو ٣ ساعات", "الإنترنت بطيء لديك، والرفع مستمر."));
        Says(Item(UploadPhase.Uploading), ("Continuing from 42%", null), ("يُكمل الرفع من ٤٢٪", null), new UploadRowContext(Now, HasResumed: true));
        Says(Item(UploadPhase.Done, 100), ("Uploaded. We’re getting the video ready.", null), ("اكتمل الرفع. نجهّز المرئي الآن.", null));
        Assert.True(Row(up) is { HasBar: true, IsMoving: true });
        Assert.False(Row(Item(UploadPhase.Done, 100)).HasBar);
    }

    [Fact]
    public void TheShareIsNeverRoundedUp()
    {
        var almost = new UploadSnapshot("u", "/v.mp4", "t", UploadPhase.Uploading, 9_999, 10_000, "v", null);
        Assert.Equal("99% uploaded", Visible(Row(almost).Main));
    }

    [Fact]
    public void Waiting()
    {
        var offline = Item(UploadPhase.Waiting, more: u => u.Waiting = UploadWaiting.Internet);
        Says(offline, ("Waiting for internet. Your upload will continue on its own.", "42% is saved."),
            ("بانتظار الإنترنت. سيُكمل الرفع تلقائيًا.", "حُفظ ٤٢٪."));
        Assert.True(Row(offline) is { HasBar: true, IsMoving: false, Tone: UploadRowTone.Plain, IsFirstMain: false });
        Says(Item(UploadPhase.Queued), ("Waiting its turn", "42% is saved."), ("بانتظار دوره", "حُفظ ٤٢٪."));
        Says(Item(UploadPhase.Queued, 0), ("Waiting its turn", null), ("بانتظار دوره", null));
        Says(Item(UploadPhase.Queued, 0), ("Waiting its turn", "On slow internet, videos upload one at a time."),
            ("بانتظار دوره", "عند بطء الإنترنت تُرفع المرئيات واحدًا بعد الآخر."), new UploadRowContext(Now, IsSlowLine: true));
        Says(Item(UploadPhase.Paused), ("Paused. 42% is saved.", null), ("متوقف مؤقتًا. حُفظ ٤٢٪.", null));
    }

    [Fact]
    public void AnUploadWhosePublishTimePassedOffersAnotherOne()
    {
        var context = new UploadRowContext(Now, HasPublishPassed: true);
        Says(Item(UploadPhase.Done, 100), ("The publish time has passed. Choose a new one.", null), ("مضى وقت النشر. اختر وقتًا جديدًا.", null), context);
        var row = UploadRowText.Of(new Localizer("en"), Item(UploadPhase.Done, 100), context);
        Assert.Equal(new[] { UploadRowButton.PublishTime, UploadRowButton.Remove }, row.Buttons);
        Assert.True(row is { IsFirstMain: true, HasBar: false, Tone: UploadRowTone.NeedsYou });
        // While it still uploads nothing is asked
        Assert.Equal("42% uploaded", Visible(UploadRowText.Of(new Localizer("en"), Item(UploadPhase.Uploading), context).Main));
    }

    [Fact]
    public void NeedsThePerson()
    {
        var signIn = Item(UploadPhase.Waiting, more: u => u.Waiting = UploadWaiting.SignIn);
        Says(signIn, ("Sign in to finish this upload.", "42% is saved."), ("سجّل الدخول لإكمال هذا الرفع.", "حُفظ ٤٢٪."));
        Assert.Equal(new[] { UploadRowButton.SignIn, UploadRowButton.Cancel }, Row(signIn).Buttons);
        Assert.True(Row(signIn).IsFirstMain);

        var later = Item(UploadPhase.Waiting, 0, u => { u.Waiting = UploadWaiting.Later; u.RetryAt = Now.AddHours(5); });
        Says(later, ("Your channel can’t take more videos right now.", "Try again in 5 hours."),
            ("لا يمكن لقناتك استقبال مرئيات أخرى الآن.", "أعد المحاولة بعد ٥ ساعات."));
        Assert.Equal(new[] { UploadRowButton.Again, UploadRowButton.Remove }, Row(later).Buttons);
    }

    [Theory]
    [InlineData(28, false)]
    [InlineData(29, true)]
    [InlineData(31, true)]
    public void TheLastDayIsNamedFromTwoDaysBefore(int today, bool named)
    {
        var paused = Item(UploadPhase.Paused, more: u => u.FinishBy = new DateTime(2026, 12, 31));
        // The same day in every time zone: late in the evening far west, early far east
        foreach (var zone in new[] { -11, 0, 14 })
        {
            var context = new UploadRowContext(new DateTimeOffset(2026, 12, today, 12, 0, 0, TimeSpan.FromHours(zone)));
            if (named)
                Says(paused, ("Finish it by December 31, or it is removed.", "Paused. 42% is saved."),
                    ("أكمله قبل نهاية ٣١ ديسمبر، وإلا أُزيل.", "متوقف مؤقتًا. حُفظ ٤٢٪."), context);
            else
                Says(paused, ("Paused. 42% is saved.", null), ("متوقف مؤقتًا. حُفظ ٤٢٪.", null), context);
        }
    }

    [Theory]
    [InlineData(UploadStop.FileGone, "The video file is no longer on this device.", "Choose it again to finish the upload.", UploadRowButton.Choose, true)]
    [InlineData(UploadStop.Terms, "Agree to the Creator Terms to start this upload.", null, UploadRowButton.Terms, true)]
    [InlineData(UploadStop.Deleted, "This video was deleted, so its upload stopped.", null, UploadRowButton.Remove, false)]
    [InlineData(UploadStop.Plan, "Your channel can’t take more videos right now.", null, UploadRowButton.Again, true)]
    public void Stopped(UploadStop stop, string main, string? second, UploadRowButton first, bool isMain)
    {
        var row = Row(Item(UploadPhase.Failed, 0, u => u.Stop = stop));
        Assert.Equal((main, second), (Visible(row.Main), Visible(row.Second)));
        Assert.Equal((first, isMain, false), (row.Buttons[0], row.IsFirstMain, row.HasBar));
    }

    [Theory]
    [InlineData(20, "less than a minute left")]
    [InlineData(240, "about 4 minutes left")]
    [InlineData(3_540, "about 59 minutes left")]
    [InlineData(3_580, "about 1 hour left")]
    [InlineData(200_000, "about 2 days left")]
    public void TimeLeft(long seconds, string expected) => Assert.Equal(expected, Visible(UploadRowText.TimeLeft(new Localizer("en"), seconds)));
}
