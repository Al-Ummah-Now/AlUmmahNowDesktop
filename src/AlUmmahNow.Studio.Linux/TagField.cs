using System.Runtime.InteropServices;
using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Tags;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Every form's tag field: the tags as chips, the box the next one is typed in, and what is offered under it. The box is made
/// once and kept, and a group is drawn again only when it changed, so typing and the keyboard's place are never lost.
/// </summary>
public sealed class TagField
{
    /// <summary>
    /// Leaving the field adds what is typed a moment later: a new row of chips must not move the button being pressed from
    /// under the pointer.
    /// </summary>
    private const uint CommitAfterLeaving = 300;

    private readonly Localizer _l;
    private readonly TagFieldViewModel _vm;
    private readonly string _name;
    private readonly Gtk.Entry _entry = Gtk.Entry.New();
    private readonly ChipRows _tags;
    private readonly Gtk.Label _problem = Ui.Label("");
    private readonly Group _offers;
    private readonly Group _fromVideo;
    private readonly Group _suggestions;
    private IReadOnlyList<string>? _drawn;
    private uint _left;
    private bool _shown;

    public TagField(Localizer l, TagFieldViewModel vm, string? name = null)
    {
        _l = l;
        _vm = vm;
        _name = name ?? l["studio.tags.label"];
        _entry.AddCssClass("tag-entry");
        _tags = new ChipRows(_entry);
        _tags.Box.AddCssClass("tag-box");
        // Anywhere in the frame is the box, as in any text field
        var press = Gtk.GestureClick.New();
        press.OnPressed += (_, a) =>
        {
            if (_tags.Box.Pick(a.X, a.Y, Gtk.PickFlags.Default)?.Handle.DangerousGetHandle() == _tags.Box.Handle.DangerousGetHandle()) _entry.GrabFocusWithoutSelecting();
        };
        _tags.Box.AddController(press);
        _problem.AddCssClass("error");
        _problem.SetHalign(Gtk.Align.Fill);
        _offers = new Group(l["studio.tags.offers"], l["studio.tags.addAll"], l["studio.tags.addAllOffers"], () => After(vm.AddAllOffers));
        _fromVideo = new Group(l[vm.FromVideoKey], l["studio.tags.addAll"], l[vm.AddAllFromVideoKey], () => After(vm.AddAllFromVideo));
        _suggestions = new Group(l[vm.SuggestionsKey], null, null, null);
        foreach (var part in new Gtk.Widget[] { _tags.Box, _problem, _fromVideo.Box, _offers.Box, _suggestions.Box }) Box.Append(part);

        _entry.OnChanged += (_, _) =>
        {
            if (_entry.GetText() != _vm.Text) _vm.Type(_entry.GetText());
            // A longer text may need a row of its own
            _tags.Box.QueueResize();
        };
        _entry.OnActivate += (_, _) => _vm.Enter();
        var keys = Gtk.EventControllerKey.New();
        // Before the entry's own keys: it takes Backspace even when it is empty
        keys.SetPropagationPhase(Gtk.PropagationPhase.Capture);
        var held = false;
        keys.OnKeyPressed += (_, a) =>
        {
            if (a.Keyval != Gdk.Constants.KEY_BackSpace || _entry.GetText().Length > 0)
            {
                held = a.Keyval == Gdk.Constants.KEY_BackSpace;
                return false;
            }

            // Held down to empty the box, it stops there
            if (!held) _vm.RemoveLast();
            held = true;
            return true;
        };
        keys.OnKeyReleased += (_, _) => held = false;
        _entry.AddController(keys);
        var focus = Gtk.EventControllerFocus.New();
        focus.OnEnter += (_, _) => Stay();
        focus.OnLeave += (_, _) =>
        {
            Stay();
            _left = GLib.Functions.TimeoutAdd(0, CommitAfterLeaving, () =>
            {
                _left = 0;
                _vm.Commit();
                return false;
            });
        };
        Box.AddController(focus);
        Box.OnMap += (_, _) =>
        {
            if (_shown) return;
            _shown = true;
            _vm.PropertyChanged += OnChanged;
            _vm.Show();
            Draw(quiet: true);
#if DEMO_HOOKS
            // CI's dialogs with tags: down to what is offered, once it is there
            if (AlUmmahNow.Studio.Demo.TagScenes.IsDialog(AlUmmahNow.App.Demo.DemoHooks.Scene)) GLib.Functions.TimeoutAdd(0, 1200, () =>
            {
                if (Box.GetAncestor(Gtk.ScrolledWindow.GetGType()) is Gtk.ScrolledWindow scroll && scroll.GetVadjustment() is { } v) v.SetValue(v.GetUpper() - v.GetPageSize());
                return false;
            });
#endif
        };
        Box.OnUnmap += (_, _) =>
        {
            if (!_shown) return;
            _shown = false;
            Stay();
            _vm.PropertyChanged -= OnChanged;
            _vm.Hide();
        };
        Draw(quiet: true);
    }

    public Gtk.Box Box { get; } = Gtk.Box.New(Gtk.Orientation.Vertical, 8);

    private void Stay()
    {
        if (_left != 0) GLib.Functions.SourceRemove(_left);
        _left = 0;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Draw(quiet: false);

    /// <summary>A pressed chip goes away: the keyboard goes back to the box.</summary>
    private void After(Action act)
    {
        act();
        _entry.GrabFocusWithoutSelecting();
    }

    private void Draw(bool quiet)
    {
        if (_entry.GetText() != _vm.Text)
        {
            // Not inside the entry's own change: it places the caret after that
            GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT, () =>
            {
                if (_entry.GetText() == _vm.Text) return false;
                _entry.SetText(_vm.Text);
                _entry.SetPosition(-1);
                return false;
            });
        }

        var problem = _vm.ProblemKey is { } key ? _l[key] : null;
        var isNewProblem = problem != null && problem != _problem.GetText();
        Ui.Status(_problem, problem);
        Ui.Say(_entry, problem == null ? _name : _name + ". " + problem);
        var added = _vm.Tags.Except(_drawn ?? Array.Empty<string>()).ToList();
        if (_drawn == null || !_vm.Tags.SequenceEqual(_drawn))
        {
            _drawn = _vm.Tags;
            _tags.Fill(_drawn.Select(Tag));
        }

        _entry.SetPlaceholderText(_drawn.Count > 0 ? "" : _l["studio.tags.placeholder"]);
        _suggestions.Name(_l[_vm.SuggestionsKey]);

        _offers.Draw(_vm.Offers.Select(o => o.Counterpart).ToList(), null, () => _vm.Offers.Select(o => Offered(o.Counterpart, TagFieldText.OfferLanguage(_l, o),
            TagFieldText.About(_l, o), TagFieldText.AddName(_l, o), () => _vm.Add(o), canDismiss: true)));
        _fromVideo.Draw(_vm.FromVideo.Select(s => s.Tag + s.Source).ToList(), _vm.IsFinding ? _l["studio.tags.finding"] : null, () => _vm.FromVideo.Select(s => Offered(s.Tag, "",
            TagFieldText.About(_l, s), TagFieldText.AddName(_l, s), () => _vm.Add(s), canDismiss: true)));
        _suggestions.Draw(_vm.Suggestions.Select(s => s.Tag).ToList(), null, () => _vm.Suggestions.Select(s => Offered(s.Tag, "",
            TagFieldText.About(_l, s), TagFieldText.AddName(_l, s), () => _vm.Add(s), canDismiss: false)));
        if (quiet || Box.GetRoot() is not Gtk.Window window) return;
        if (isNewProblem) Announcer.Say(window, problem!, important: true);
        else if (added.Count > 0) Announcer.Say(window, TagFieldText.Added(_l, added));
    }

    /// <summary>A tag on the item, with its remove button at the end of the app's direction, whatever the tag's is.</summary>
    private Gtk.Widget Tag(string tag)
    {
        var chip = Chip("tag-chip");
        // The space before it is the chip's: a margin on what runs the other way would change sides
        var before = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        before.SetMarginStart(12);
        before.SetTooltipText(tag);
        before.Append(Name(tag));
        chip.Append(before);
        chip.Append(Close(TagFieldText.RemoveName(_l, tag), () => After(() => _vm.Remove(tag))));
        return chip;
    }

    /// <summary>A tag that can be added: a plus, the tag, and × where it can be dismissed.</summary>
    private Gtk.Widget Offered(string tag, string language, string tip, string name, Action add, bool canDismiss)
    {
        var chip = Chip("tag-offer");
        var words = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        var plus = Gtk.Label.New("+");
        plus.AddCssClass("tag-plus");
        words.Append(plus);
        words.Append(Name(tag));
        if (language.Length > 0)
        {
            var named = Gtk.Label.New(language);
            named.AddCssClass("dim-label");
            words.Append(named);
        }

        var button = Gtk.Button.New();
        button.SetChild(words);
        button.AddCssClass("flat");
        button.SetHexpand(true);
        Ui.Named(button, tip);
        Ui.Say(button, name);
        button.OnClicked += (_, _) => After(add);
        chip.Append(button);
        if (canDismiss) chip.Append(Close(TagFieldText.DismissName(_l, tag), () => After(() => _vm.Dismiss(tag))));
        return chip;
    }

    private static Gtk.Box Chip(string css)
    {
        var chip = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        chip.AddCssClass(css);
        return chip;
    }

    /// <summary>The tag, cut with "…" where the row ends. Only this has the tag's own direction.</summary>
    private static Gtk.Label Name(string tag)
    {
        var name = Gtk.Label.New(tag);
        name.SetEllipsize(Pango.EllipsizeMode.End);
        name.SetSingleLineMode(true);
        name.SetXalign(0);
        Ui.SetTextDirection(name, TagRules.IsRightToLeft(tag));
        return name;
    }

    private static Gtk.Button Close(string name, Action click)
    {
        var button = Gtk.Button.NewFromIconName("aun-window-close-symbolic");
        button.AddCssClass("flat");
        button.AddCssClass("circular");
        button.SetValign(Gtk.Align.Center);
        Ui.Named(button, name);
        Ui.Say(button, name);
        button.OnClicked += (_, _) => click();
        return button;
    }

    /// <summary>Offered tags under one heading, with "Add all" for two or more. Nothing to offer: nothing is shown.</summary>
    private sealed class Group
    {
        private readonly ChipRows _chips = new();
        private readonly Gtk.Label _finding = Ui.Label("", dim: true);
        private readonly Gtk.Label _title;
        private readonly Gtk.Button? _all;
        private IReadOnlyList<string>? _drawn;

        public Group(string title, string? all, string? allName, Action? addAll)
        {
            var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            head.SetSizeRequest(-1, 30);
            var label = Ui.Label(title, dim: true);
            label.AddCssClass("caption-heading");
            label.SetWrap(false);
            head.Append(label);
            _title = label;
            if (all != null)
            {
                _all = Ui.QuietButton(all, addAll!);
                _all.AddCssClass("tag-all");
                _all.SetValign(Gtk.Align.Center);
                Ui.Say(_all, allName!);
                head.Append(_all);
            }

            _finding.AddCssClass("caption");
            _finding.SetValign(Gtk.Align.Center);
            head.Append(_finding);
            Box.Append(head);
            Box.Append(_chips.Box);
        }

        public void Name(string title) => _title.SetText(title);

        public Gtk.Box Box { get; } = Gtk.Box.New(Gtk.Orientation.Vertical, 4);

        public void Draw(IReadOnlyList<string> keys, string? finding, Func<IEnumerable<Gtk.Widget>> chips)
        {
            if (_drawn == null || !keys.SequenceEqual(_drawn))
            {
                _drawn = keys;
                _chips.Fill(chips());
            }

            Ui.Status(_finding, finding);
            _all?.SetVisible(keys.Count > 1);
            Box.SetVisible(keys.Count > 0 || finding != null);
        }
    }
}

/// <summary>
/// Widgets in a row, and in the next one when they do not fit, each as wide as it needs and never wider than the row (a
/// GtkFlowBox sets them in columns, so one long tag would spread every row). A text box after them takes what the last row
/// has left, or a row of its own when that is too little.
/// </summary>
internal sealed class ChipRows
{
    private const int Spacing = 8;
    private const int LeastEntry = 160;

    // Held for as long as the app runs: GTK keeps calling them, and Gtk.CustomLayout.New lets the garbage collector take them
    private static readonly Gtk.Internal.CustomRequestModeFunc OnMode = new Gtk.Internal.CustomRequestModeFuncCallHandler(_ => Gtk.SizeRequestMode.HeightForWidth).NativeCallback;
    private static readonly Gtk.Internal.CustomMeasureFunc OnMeasure = new Gtk.Internal.CustomMeasureFuncCallHandler(Measure).NativeCallback;
    private static readonly Gtk.Internal.CustomAllocateFunc OnAllocate = new Gtk.Internal.CustomAllocateFuncCallHandler(Allocate).NativeCallback;

    public ChipRows(Gtk.Entry? entry = null)
    {
        // The box takes the layout over
        Gtk.Internal.Widget.SetLayoutManager(Box.Handle.DangerousGetHandle(), Gtk.Internal.CustomLayout.New(OnMode, OnMeasure, OnAllocate));
        if (entry != null) Box.Append(entry);
        Box.SetVisible(entry != null);
    }

    public Gtk.Box Box { get; } = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);

    public void Fill(IEnumerable<Gtk.Widget> chips)
    {
        // The text box stays where it is: it keeps the keyboard and what is typed in it
        for (var child = Box.GetFirstChild(); child != null;)
        {
            var next = child.GetNextSibling();
            if (child is not Gtk.Entry) Box.Remove(child);
            child = next;
        }

        Gtk.Widget? last = null;
        foreach (var chip in chips)
        {
            Box.InsertChildAfter(chip, last);
            last = chip;
        }

        Box.SetVisible(Box.GetFirstChild() != null);
    }

    private static IEnumerable<Gtk.Widget> Children(Gtk.Widget box)
    {
        for (var child = box.GetFirstChild(); child != null; child = child.GetNextSibling())
            if (child.ShouldLayout()) yield return child;
    }

    private static void Measure(Gtk.Widget box, Gtk.Orientation orientation, int forSize, out int minimum, out int natural, out int minimumBaseline, out int naturalBaseline)
    {
        minimum = natural = 0;
        minimumBaseline = naturalBaseline = -1;
        if (orientation == Gtk.Orientation.Horizontal)
        {
            foreach (var child in Children(box))
            {
                child.Measure(Gtk.Orientation.Horizontal, -1, out var least, out var wanted, out _, out _);
                minimum = Math.Max(minimum, least);
                natural += (natural > 0 ? Spacing : 0) + wanted;
            }

            return;
        }

        minimum = natural = Place(box, forSize < 0 ? int.MaxValue : forSize, null);
    }

    private static void Allocate(Gtk.Widget box, int width, int height, int baseline) =>
        Place(box, width, (child, x, y, w, h) =>
        {
            var at = new Allocation { X = box.GetDirection() == Gtk.TextDirection.Rtl ? width - x - w : x, Y = y, Width = w, Height = h };
            SizeAllocate(child.Handle.DangerousGetHandle(), ref at, -1);
        });

    /// <summary>GdkRectangle</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Allocation
    {
        public int X, Y, Width, Height;
    }

    // Gir.Core leaves it out
    [DllImport("libgtk-4.so.1", EntryPoint = "gtk_widget_size_allocate")]
    private static extern void SizeAllocate(IntPtr widget, ref Allocation at, int baseline);

    /// <summary>Its text in full, with room for the caret and the next letters.</summary>
    private static int WidthOf(Gtk.Entry entry)
    {
        entry.CreatePangoLayout(entry.GetText()).GetPixelSize(out var text, out _);
        return Math.Max(LeastEntry, text + 28);
    }

    /// <summary>The height the rows take.</summary>
    private static int Place(Gtk.Widget box, int room, Action<Gtk.Widget, int, int, int, int>? place)
    {
        int x = 0, y = 0, row = 0;
        foreach (var child in Children(box))
        {
            child.Measure(Gtk.Orientation.Horizontal, -1, out var least, out var wanted, out _, out _);
            if (child is Gtk.Entry entry) wanted = WidthOf(entry);
            var width = Math.Max(least, Math.Min(wanted, room));
            child.Measure(Gtk.Orientation.Vertical, width, out _, out var height, out _, out _);
            if (x > 0 && x + width > room)
            {
                x = 0;
                y += row + Spacing;
                row = 0;
            }

            place?.Invoke(child, x, y, child is Gtk.Entry ? room - x : width, height);
            x += width + Spacing;
            row = Math.Max(row, height);
        }

        return y + row;
    }
}
