using AlUmmahNow.App.I18n;

namespace AlUmmahNow.Studio.Videos;

/// <summary>
/// A message of the video editor: an i18n key and its arguments, or a plural key and its count. Arguments may be
/// <see cref="DateTimeOffset"/> (shown as a date and time), <see cref="ClockTime"/> (a time of day),
/// <see cref="LabelArg"/> (another key's text) or another <see cref="EditText"/>.
/// </summary>
public sealed record EditText(string Key, IReadOnlyList<object> Args, long? Count = null)
{
    public static EditText Of(string key, params object[] args) => new(key, args);

    /// <summary>A key with <c>.zero</c> … <c>.other</c> forms; the count is its {0}.</summary>
    public static EditText Plural(string key, long count) => new(key, Array.Empty<object>(), count);

    public string Show(Localizer l)
    {
        if (Count is long n) return l.Plural(Key, n);
        if (Args.Count == 0) return VideoTitleText.Show(l, Key);
        return l.Format(Key, Args.Select(a => Arg(l, a)).ToArray());
    }

    private static object Arg(Localizer l, object a) => a switch
    {
        DateTimeOffset at => l.DateTime(at),
        ClockTime clock => l.MinuteOfDay(Local(clock.At)),
        LabelArg label => l[label.Key],
        LabelList list => string.Join(l["studio.edit.listSeparator"], list.Keys.Select(k => l[k])),
        EditText text => text.Show(l),
        _ => a,
    };

    private static int Local(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local);
        return local.Hour * 60 + local.Minute;
    }
}

/// <summary>A time of day (a daily allowance coming back).</summary>
public sealed record ClockTime(DateTimeOffset At);

/// <summary>Another key's text, as an argument.</summary>
public sealed record LabelArg(string Key);

/// <summary>Other keys' texts joined into a list ("Arabic, French"), as an argument.</summary>
public sealed record LabelList(IReadOnlyList<string> Keys);

/// <summary>A message and whether it reports a failure.</summary>
public sealed record EditNote(EditText Text, bool Error = false)
{
    public static EditNote Ok(string key, params object[] args) => new(EditText.Of(key, args));

    public static EditNote Fail(string key, params object[] args) => new(EditText.Of(key, args), true);
}

/// <summary>A question the page asks before something happens (web's confirm dialog).</summary>
public sealed record ConfirmRequest(EditText Title, EditText Body, string ConfirmKey, string CancelKey, bool Destructive)
{
    public ConfirmRequest(string titleKey, EditText body, string confirmKey, string cancelKey, bool destructive)
        : this(EditText.Of(titleKey), body, confirmKey, cancelKey, destructive)
    {
    }
}
