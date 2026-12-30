using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Upload;

public enum UploadRowTone { Plain, NeedsYou, Stopped, Done }

public enum UploadRowIcon { None, Turn, Offline, Paused, Person, Clock, FileGone, Deleted, Info, Problem, Done }

public enum UploadRowButton { Pause, Resume, StartNow, SignIn, Choose, Again, Terms, PublishTime, Edit, Cancel, Remove }

/// <summary>What a row depends on besides its upload.</summary>
/// <param name="Now">In the time zone of the person: its date is their today.</param>
/// <param name="IsHeld">"Pause new uploads" holds it.</param>
/// <param name="IsSlowLine">Another upload is on a slow line: this one starts after it.</param>
/// <param name="IsOtherFile">The file chosen for it was another one.</param>
/// <param name="HasResumed">It goes on after a break and nothing new was saved yet.</param>
/// <param name="HasPublishPassed">It is uploaded, but its publish time had passed by then.</param>
/// <param name="Outcome">What became of its video; null while it is being processed.</param>
/// <param name="CanEdit">Its video's editor can be opened.</param>
public sealed record UploadRowContext(DateTimeOffset Now, bool IsHeld = false, bool IsSlowLine = false, bool IsOtherFile = false, bool HasResumed = false, bool HasPublishPassed = false,
    UploadOutcome? Outcome = null, bool CanEdit = false);

/// <summary>
/// What an upload's row says, the same on Windows and Linux: its <see cref="Main"/> sentence, a quieter
/// <see cref="Second"/> one and its buttons. A first button that gets a stopped upload going again is
/// <see cref="IsFirstMain"/>.
/// </summary>
public sealed record UploadRowText(string Main, string? Second, UploadRowTone Tone, UploadRowIcon Icon, IReadOnlyList<UploadRowButton> Buttons)
{
    private const int ExpiresSoonDays = 2;
    private static readonly UploadRowButton[] Going = { UploadRowButton.Pause, UploadRowButton.Cancel };
    private static readonly UploadRowButton[] OnlyRemove = { UploadRowButton.Remove };

    /// <summary>The bar shows what is saved while the upload can still go on.</summary>
    public bool HasBar { get; private init; }

    /// <summary>The bar is gold while bytes are on their way, quiet while they are not.</summary>
    public bool IsMoving { get; private init; }

    public bool IsFirstMain => Buttons.FirstOrDefault() is UploadRowButton.SignIn or UploadRowButton.Choose or UploadRowButton.Again or UploadRowButton.Terms
        or UploadRowButton.PublishTime;

    public static UploadRowText Of(Localizer l, UploadSnapshot item, UploadRowContext context) => item.Phase switch
    {
        UploadPhase.Hashing or UploadPhase.Starting when item.SentBytes == 0 => Moving(l["studio.phase.hashing"], null),
        UploadPhase.Hashing or UploadPhase.Starting or UploadPhase.Uploading => Moving(
            context.HasResumed ? l.Format("studio.upload.row.resumed", Saved(l, item)) : Uploaded(l, item),
            item.IsSlow ? l["studio.upload.row.slow"] : null),
        UploadPhase.Finishing => Moving(l["studio.phase.finishing"], null),
        UploadPhase.Queued => new(l["studio.upload.row.turn"], Turn(l, item, context), UploadRowTone.Plain, UploadRowIcon.Turn, Going) { HasBar = item.SentBytes > 0 },
        UploadPhase.Waiting => Waiting(l, item, context),
        UploadPhase.Paused => Paused(l, item, context),
        UploadPhase.Done => Uploaded(l, context),
        UploadPhase.Failed => Stopped(l, item, context),
        _ => new(l["studio.phase.cancelled"], null, UploadRowTone.Plain, UploadRowIcon.None, OnlyRemove),
    };

    private static UploadRowText Uploaded(Localizer l, UploadRowContext context)
    {
        var buttons = context.CanEdit ? new[] { UploadRowButton.Edit, UploadRowButton.Remove } : OnlyRemove;
        return context.Outcome switch
        {
            UploadOutcome.Deleted => new(l["studio.upload.row.videoDeleted"], null, UploadRowTone.Plain, UploadRowIcon.Deleted, OnlyRemove),
            UploadOutcome.Failed => new(l["studio.upload.row.failed"], null, UploadRowTone.Stopped, UploadRowIcon.Problem, buttons),
            _ when context.HasPublishPassed => new(l["studio.upload.row.publishPassed"], null, UploadRowTone.NeedsYou, UploadRowIcon.Clock,
                buttons.Prepend(UploadRowButton.PublishTime).ToArray()),
            UploadOutcome.Ready => new(l["studio.upload.row.ready"], null, UploadRowTone.Done, UploadRowIcon.Done, buttons),
            _ => new(l["studio.phase.done"], null, UploadRowTone.Done, UploadRowIcon.Done, buttons),
        };
    }

    /// <summary>"about 3 hours left": in the largest unit that fits, rounded to the nearest whole one.</summary>
    public static string TimeLeft(Localizer l, long seconds) =>
        seconds < 60 ? l["studio.upload.left.moment"] : InUnits(l, "studio.upload.left.", seconds);

    /// <summary>The share the server has saved, never rounded up to one it hasn't.</summary>
    private static string Saved(Localizer l, UploadSnapshot item) => l.Percent(Math.Floor(item.Fraction * 100) / 100);

    private static string? SavedLine(Localizer l, UploadSnapshot item) =>
        item.SentBytes > 0 ? l.Format("studio.upload.row.saved", Saved(l, item)) : null;

    private static string Uploaded(Localizer l, UploadSnapshot item) => item.SecondsLeft is { } left
        ? l.Format("studio.upload.row.up", Saved(l, item), TimeLeft(l, left))
        : l.Format("studio.upload.row.upOnly", Saved(l, item));

    private static UploadRowText Moving(string main, string? second) =>
        new(main, second, UploadRowTone.Plain, UploadRowIcon.None, Going) { HasBar = true, IsMoving = true };

    private static string? Turn(Localizer l, UploadSnapshot item, UploadRowContext context) =>
        SavedLine(l, item) ?? (context.IsSlowLine ? l["studio.upload.row.turnSlow"] : null);

    private static UploadRowText Paused(Localizer l, UploadSnapshot item, UploadRowContext context)
    {
        if (context.IsHeld)
        {
            return new(l["studio.phase.held"], SavedLine(l, item), UploadRowTone.Plain, UploadRowIcon.Paused,
                new[] { UploadRowButton.StartNow, UploadRowButton.Cancel }) { HasBar = item.SentBytes > 0 };
        }

        var paused = l.Format("studio.upload.row.paused", Saved(l, item));
        var buttons = new[] { UploadRowButton.Resume, UploadRowButton.Cancel };
        return Expiry(l, item, context) is { } expiry
            ? new(expiry, paused, UploadRowTone.NeedsYou, UploadRowIcon.Clock, buttons) { HasBar = true }
            : new(paused, null, UploadRowTone.Plain, UploadRowIcon.Paused, buttons) { HasBar = true };
    }

    private static UploadRowText Waiting(Localizer l, UploadSnapshot item, UploadRowContext context)
    {
        switch (item.Waiting)
        {
            case UploadWaiting.SignIn:
                return new(l["studio.upload.row.signIn"], Expiry(l, item, context) ?? SavedLine(l, item), UploadRowTone.NeedsYou, UploadRowIcon.Person,
                    new[] { UploadRowButton.SignIn, UploadRowButton.Cancel }) { HasBar = item.SentBytes > 0 };
            case UploadWaiting.Later:
                return Plan(l, item.RetryAt - context.Now);
            default:
                var offline = l["studio.upload.row.offline"];
                return Expiry(l, item, context) is { } expiry
                    ? new(expiry, offline, UploadRowTone.NeedsYou, UploadRowIcon.Clock, Going) { HasBar = true }
                    : new(offline, SavedLine(l, item), UploadRowTone.Plain, UploadRowIcon.Offline, Going) { HasBar = item.SentBytes > 0 };
        }
    }

    private static UploadRowText Plan(Localizer l, TimeSpan? wait) => new(
        l["studio.upload.row.plan"],
        wait is { } w && w > TimeSpan.Zero ? InUnits(l, "studio.upload.again.", Math.Max(60, (long)w.TotalSeconds)) : null,
        UploadRowTone.Stopped,
        UploadRowIcon.Clock,
        new[] { UploadRowButton.Again, UploadRowButton.Remove });

    private static UploadRowText Stopped(Localizer l, UploadSnapshot item, UploadRowContext context)
    {
        static UploadRowText Row(string main, string? second, UploadRowIcon icon, params UploadRowButton[] buttons) =>
            new(main, second, UploadRowTone.Stopped, icon, buttons);

        if (item.Error?.Contains(VideoTitle.TooLongCode, StringComparison.Ordinal) == true)
            return Row(VideoTitleText.TooLong(l), null, UploadRowIcon.Problem, UploadRowButton.Remove);
        return item.Stop switch
        {
            UploadStop.Terms => new(l["studio.upload.row.terms"], null, UploadRowTone.NeedsYou, UploadRowIcon.Info,
                new[] { UploadRowButton.Terms, UploadRowButton.Cancel }),
            UploadStop.FileGone => Row(l["studio.upload.row.gone"], l[context.IsOtherFile ? "studio.upload.row.goneSame" : "studio.upload.row.goneDo"],
                UploadRowIcon.FileGone, UploadRowButton.Choose, UploadRowButton.Remove),
            UploadStop.Deleted => Row(l["studio.upload.row.deleted"], null, UploadRowIcon.Deleted, UploadRowButton.Remove),
            UploadStop.Plan => Plan(l, null),
            UploadStop.TooLarge => Row(l["studio.upload.row.large"], l["studio.upload.row.largeDo"], UploadRowIcon.Problem, UploadRowButton.Remove),
            UploadStop.Account => Row(l["studio.upload.row.account"], null, UploadRowIcon.Problem, UploadRowButton.Again, UploadRowButton.Remove),
            _ => Row(l["studio.upload.row.stopped"], null, UploadRowIcon.Problem, UploadRowButton.Again, UploadRowButton.Remove),
        };
    }

    /// <summary>From two days before the last day to finish it.</summary>
    private static string? Expiry(Localizer l, UploadSnapshot item, UploadRowContext context)
    {
        var today = context.Now.Date;
        return item.FinishBy is { } day && day >= today && day <= today.AddDays(ExpiresSoonDays)
            ? l.Format("studio.upload.row.expires", l.MonthDay(day))
            : null;
    }

    private static string InUnits(Localizer l, string key, long seconds)
    {
        var minutes = (seconds + 30) / 60;
        var hours = (minutes + 30) / 60;
        if (minutes < 60) return l.Plural(key + "minutes", minutes);
        return hours < 24 ? l.Plural(key + "hours", hours) : l.Plural(key + "days", (hours + 12) / 24);
    }
}
