using AlUmmahNow.App.I18n;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// One choice between ways to do something: a label, a button for each way with a mark on the chosen one, and a line that
/// says what the chosen one means.
/// </summary>
internal sealed class LiveChoice
{
    private readonly List<(Gtk.ToggleButton Button, Gtk.Image Mark)> _options = [];
    private readonly Gtk.Label _help = Ui.Label("", dim: true);
    private bool _syncing;

    /// <param name="shown">Shows the page's choice again, also when it did not change.</param>
    public LiveChoice(string label, Action shown, params (string Text, Action Choose)[] options)
    {
        Root.Append(Ui.Label(label));
        // In the next row when they do not fit
        var row = Gtk.FlowBox.New();
        row.SetSelectionMode(Gtk.SelectionMode.None);
        row.SetColumnSpacing(8);
        row.SetRowSpacing(8);
        row.SetMinChildrenPerLine(1);
        row.SetMaxChildrenPerLine((uint)options.Length);
        row.SetHalign(Gtk.Align.Start);
        foreach (var (text, choose) in options)
        {
            var mark = Gtk.Image.NewFromIconName("aun-object-select-symbolic");
            mark.SetPixelSize(10);
            mark.SetValign(Gtk.Align.Center);
            mark.AddCssClass("choice-mark");
            var content = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            content.SetHalign(Gtk.Align.Center);
            content.Append(mark);
            content.Append(Gtk.Label.New(text));
            var button = Gtk.ToggleButton.New();
            button.SetChild(content);
            button.AddCssClass("secondary");
            button.AddCssClass("choice");
            Ui.Say(button, text + "\n" + label);
            if (_options.Count > 0) button.SetGroup(_options[0].Button);
            button.OnToggled += (_, _) =>
            {
                if (_syncing || !button.GetActive()) return;
                choose();
                shown();
            };
            _options.Add((button, mark));
            row.Insert(button, -1);
            button.GetParent()?.SetFocusable(false); // The button takes the keyboard, not the cell around it
        }

        Root.Append(row);
        Root.Append(_help);
    }

    public Gtk.Box Root { get; } = Gtk.Box.New(Gtk.Orientation.Vertical, 6);

    public void Show(int chosen, string? help, bool enabled = true)
    {
        _syncing = true;
        try
        {
            for (var i = 0; i < _options.Count; i++)
            {
                _options[i].Button.SetActive(i == chosen);
                _options[i].Button.SetSensitive(enabled);
            }
        }
        finally { _syncing = false; }

        Ui.Status(_help, help);
    }
}

/// <summary>
/// A message beside what caused it. A new one comes into view and is said once to a screen reader; the same one drawn
/// again does neither.
/// </summary>
internal sealed class LiveLine
{
    private readonly Func<bool> _open;
    private readonly Gtk.Window _window;
    private object? _said;

    /// <param name="open">Whether the Live page is the one on screen.</param>
    public LiveLine(Gtk.Window window, Func<bool> open)
    {
        _window = window;
        _open = open;
        Text.SetVisible(false);
        Text.SetWrapMode(Pango.WrapMode.WordChar); // A folder's path has no spaces to break at
        Text.SetHalign(Gtk.Align.Fill);
    }

    public Gtk.Label Text { get; } = Ui.Label("");

    /// <param name="what">What the message is; the same text said again after a retry is a new one.</param>
    public void Show(string? text, bool error, object? what = null, bool follow = true)
    {
        Ui.Status(Text, text);
        Text.RemoveCssClass(error ? "success" : "error");
        Text.AddCssClass(error ? "error" : "success");
        if (string.IsNullOrEmpty(text)) { _said = null; return; }
        if (Equals(_said, what ?? text)) return;
        _said = what ?? text;
        if (!_open()) return;
        if (follow) LiveView.Show(Text, top: false);
        Announcer.Say(_window, text, error);
    }
}

internal static class LiveView
{
    /// <summary>Scrolls the page so <paramref name="widget"/> is in the window; <paramref name="top"/>: at its top edge.</summary>
    public static void Show(Gtk.Widget widget, bool top)
    {
        // After the layout has made room for it
        var tries = 0;
        var before = double.NaN;
        GLib.Functions.TimeoutAdd(GLib.Constants.PRIORITY_DEFAULT_IDLE, 30, () =>
        {
            if ((widget.GetHeight() == 0 || !widget.GetMapped()) && ++tries < 10) return true;
            if (!widget.GetMapped() || widget.GetAncestor(Gtk.ScrolledWindow.GetGType()) is not Gtk.ScrolledWindow scroller) return false;
            // Measured inside the page: its place in the window is an old one until the last scroll is drawn, and two
            // messages at once would scroll twice as far
            var page = scroller.GetChild() is Gtk.Viewport view ? view.GetChild() : scroller.GetChild();
            if (page == null || !widget.ComputeBounds(page, out var at)) return false;
            // Options that are still sliding open have not put it in its place yet
            if (at.GetY() != before && ++tries < 30) { before = at.GetY(); return true; }
            var by = scroller.GetVadjustment();
            const double room = 24;
            double y = at.GetY() + page.GetMarginTop() - by.GetValue(), height = at.GetHeight(), shown = by.GetPageSize();
            if (top || y < room) by.SetValue(by.GetValue() + y - room);
            else if (y + height > shown - room) by.SetValue(by.GetValue() + Math.Min(y - room, y + height - shown + room));
            return false;
        });
    }
}

/// <summary>
/// A copy button that answers on itself for two seconds: a tick and "Copied", or that the clipboard refused. It keeps its
/// width and the keyboard focus.
/// </summary>
internal sealed class LiveCopy
{
    private readonly string[] _texts;
    private readonly Gtk.Stack _stack = Gtk.Stack.New();
    private readonly Func<bool> _copy;
    private uint _reset;

    /// <param name="text">What the button says before it is pressed; "Copy" when null.</param>
    public LiveCopy(Localizer l, Func<bool> copy, string name, string? text = null, string css = "secondary")
    {
        _copy = copy;
        _texts = [text ?? l["studio.live.copy"], l["studio.live.copied"], l["studio.live.copyRefused"]];
        // As wide as the widest of the three from the start
        _stack.SetHhomogeneous(true);
        for (var i = 0; i < _texts.Length; i++)
        {
            var answer = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
            answer.SetHalign(Gtk.Align.Center);
            if (i == 1) answer.Append(Gtk.Image.NewFromIconName("aun-object-select-symbolic"));
            answer.Append(Gtk.Label.New(_texts[i]));
            _stack.AddNamed(answer, $"{i}");
        }

        Button.SetChild(_stack);
        Button.AddCssClass(css);
        Ui.Named(Button, name);
        Ui.Say(Button, name);
        Button.OnClicked += (_, _) => Copy();
#if DEMO_HOOKS
        if (DemoAnswer is { } answered) Stay(refused: answered == "refused");
#endif
    }

    public Gtk.Button Button { get; } = Gtk.Button.New();

#if DEMO_HOOKS
    /// <summary>CI: every copy button shows this answer from the start: "copied" or "refused".</summary>
    private static readonly string? DemoAnswer = Environment.GetEnvironmentVariable("AUN_COPY_ANSWER") is { Length: > 0 } answer ? answer : null;

    /// <summary>CI: the answer, for as long as the picture takes.</summary>
    public void Stay(bool refused) => _stack.SetVisibleChildName(refused ? "2" : "1");
#endif

    public void Copy()
    {
        var answer = _copy() ? 1 : 2;
        _stack.SetVisibleChildName(answer == 1 ? "1" : "2");
        if (Button.GetAncestor(Gtk.Window.GetGType()) is Gtk.Window window) Announcer.Say(window, _texts[answer], answer == 2);
        if (_reset != 0) GLib.Functions.SourceRemove(_reset);
        _reset = GLib.Functions.TimeoutAdd(GLib.Constants.PRIORITY_DEFAULT, 2000, () =>
        {
            _reset = 0;
            _stack.SetVisibleChildName("0");
            return false;
        });
    }
}
