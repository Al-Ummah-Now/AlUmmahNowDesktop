using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Studio.Linux;

/// <summary>Small GTK helpers shared by the pages.</summary>
public static class Ui
{
    public static Gtk.Box Page(int spacing = 10)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, spacing);
        box.SetMarginStart(20);
        box.SetMarginEnd(20);
        box.SetMarginTop(16);
        box.SetMarginBottom(16);
        return box;
    }

    public static Gtk.Label Label(string text, bool dim = false, bool start = true)
    {
        var label = Gtk.Label.New(text);
        if (start) label.SetHalign(Gtk.Align.Start);
        WrapWhenFull(label);
        label.SetXalign(0);
        if (dim) label.AddCssClass("dim-label");
        return label;
    }

    /// <summary>A field of several lines, whose text does not touch its frame.</summary>
    public static Gtk.TextView TextArea()
    {
        var view = Gtk.TextView.New();
        view.SetTopMargin(6);
        view.SetBottomMargin(6);
        view.SetLeftMargin(8);
        view.SetRightMargin(8);
        return view;
    }

    /// <summary>
    /// Wraps only where the line is full. By default GTK asks for the narrowest width that fits the row's height, so a
    /// short text beside a taller label or button broke over two lines with room beside it ("3 hours / ago").
    /// </summary>
    public static void WrapWhenFull(Gtk.Label label)
    {
        label.SetWrap(true);
        label.SetNaturalWrapMode(Gtk.NaturalWrapMode.None);
    }

    /// <summary>
    /// An address, a path or a code, always left to right: on one line where it fits, else broken after a dot or a slash.
    /// </summary>
    public static Gtk.Label Address(string text)
    {
        var label = Label(text);
        label.SetMarkup(AlUmmahNow.Studio.Shell.AddressText.PangoMarkup(text));
        label.SetWrapMode(Pango.WrapMode.WordChar);
        label.AddCssClass("monospace");
        label.SetSelectable(true);
        LeftToRightAtStart(label);
        return label;
    }

    /// <summary>Reads left to right and stands where the page's lines begin: its own start is the left in Arabic too.</summary>
    public static void LeftToRightAtStart(Gtk.Widget widget)
    {
        SetTextDirection(widget, rtl: false);
        widget.SetHalign(Gtk.Widget.GetDefaultDirection() == Gtk.TextDirection.Rtl ? Gtk.Align.End : Gtk.Align.Start);
    }

    /// <summary>A state in a rounded label on a card, in the theme's colours. <paramref name="tone"/>: good, bad, busy or quiet.</summary>
    public static Gtk.Label Pill(string text, string tone)
    {
        var pill = Gtk.Label.New(text);
        pill.AddCssClass("status-pill");
        pill.AddCssClass(tone);
        pill.SetValign(Gtk.Align.Center);
        return pill;
    }

    /// <summary>A video's title in a list or a dialog: up to <paramref name="lines"/> lines, then an ellipsis (titles have no short limit).</summary>
    public static Gtk.Label VideoTitle(string text, int lines = 2, bool dim = false) => Clamp(Label(text, dim), lines);

    public static Gtk.Label Clamp(Gtk.Label label, int lines = 2)
    {
        label.SetWrap(true);
        label.BreakWithoutHyphen();
        label.SetLines(lines);
        label.SetEllipsize(Pango.EllipsizeMode.End);
        return label;
    }

    /// <summary>The message under a title's field while it is over the cap; hidden otherwise.</summary>
    public static Gtk.Label TitleProblem(AlUmmahNow.App.I18n.Localizer l, string? title)
    {
        var label = Label("");
        label.AddCssClass("error");
        // As wide as the field, so the message wraps at the field's edge
        label.SetHalign(Gtk.Align.Fill);
        Status(label, AlUmmahNow.Studio.Videos.VideoTitleText.Problem(l, title));
        return label;
    }

    /// <summary>
    /// A text button. With no class, or "flat", it is a secondary action: a raised surface with an outline, as Windows'
    /// default button and the web's secondary button (GTK's flat style drew bare text that did not read as a button).
    /// </summary>
    public static Gtk.Button Button(string text, Action onClick, string? css = null)
    {
        var b = Gtk.Button.NewWithLabel(text);
        b.AddCssClass(css is null or "flat" ? "secondary" : css);
        b.OnClicked += (_, _) => onClick();
        return b;
    }

    /// <summary>A text-only action where Windows draws one without a frame too: a card's Edit and Delete, Sign out.</summary>
    public static Gtk.Button QuietButton(string text, Action onClick)
    {
        var b = Gtk.Button.NewWithLabel(text);
        b.AddCssClass("flat");
        b.OnClicked += (_, _) => onClick();
        return b;
    }

    /// <summary>
    /// Share, as the web's ShareLinkButton: copies the short link <paramref name="link"/> gives (null: nothing happens)
    /// and says "Link copied" on the button for 2.5 seconds, or that the clipboard refused. <paramref name="name"/> is what screen readers call it.
    /// </summary>
    public static Gtk.Button ShareButton(AlUmmahNow.App.I18n.Localizer l, Func<string?> link, string? name = null)
    {
        Gtk.Button? button = null;
        uint pending = 0;
        button = Button(l["studio.share"], () =>
        {
            if (link() is not { } url) return;
            var answer = l[Copy(url) ? "studio.share.copied" : "studio.share.refused"];
            button!.SetLabel(answer);
            Say(button, answer);
            if (pending != 0) GLib.Functions.SourceRemove(pending);
            pending = GLib.Functions.TimeoutAdd(0, 2500, () =>
            {
                pending = 0;
                button.SetLabel(l["studio.share"]);
                Say(button, name ?? l["studio.share"]);
                return false;
            });
        });
        if (name != null)
        {
            Named(button, name);
            Say(button, name);
        }

        return button;
    }

    /// <summary>Copies <paramref name="text"/>; false when the clipboard did not take it.</summary>
    public static bool Copy(string text)
    {
        if (Gdk.Display.GetDefault()?.GetClipboard() is not { } clipboard) return false;
        clipboard.SetText(text);
        // GTK claims it at once, or leaves it to whoever has it
        return clipboard.IsLocal();
    }

    /// <summary>
    /// A round logo: our own initials (one grapheme per word, «قناة النور» → «ق») on gold for a channel or
    /// teal for a person until the picture loads, then the picture. Not Adw.Avatar: its own palette wins.
    /// </summary>
    public static Gtk.Widget Avatar(string? initials, Gdk.Texture? picture, int size, bool person)
    {
        var face = Gtk.Overlay.New();
        face.SetSizeRequest(size, size);
        face.SetHalign(Gtk.Align.Center);
        face.SetValign(Gtk.Align.Center);
        face.SetOverflow(Gtk.Overflow.Hidden);
        face.AddCssClass("studio-avatar");
        face.AddCssClass(person ? "person" : "channel");
        var label = Gtk.Label.New(initials ?? "");
        label.SetHalign(Gtk.Align.Center);
        label.SetValign(Gtk.Align.Center);
        label.SetSizeRequest(size, size);
        label.SetDirection(Gtk.TextDirection.Ltr);
        face.SetChild(label);
        if (picture != null)
        {
            var image = Gtk.Picture.NewForPaintable(picture);
            image.SetContentFit(Gtk.ContentFit.Cover);
            image.SetCanShrink(true);
            face.AddOverlay(image);
        }

        return face;
    }

    /// <summary>
    /// A Lantern Glass card: gold edge, top sheen, gold glow (glass.css). Buttons go in
    /// <paramref name="footer"/>, end-aligned under a hairline.
    /// </summary>
    public static Gtk.Box Card(Gtk.Widget body, Gtk.Widget? footer = null)
    {
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        card.AddCssClass("card");
        body.SetMarginStart(18);
        body.SetMarginEnd(18);
        body.SetMarginTop(14);
        body.SetMarginBottom(16);
        card.Append(body);
        if (footer != null)
        {
            var bar = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
            bar.AddCssClass("card-footer");
            footer.SetHalign(Gtk.Align.End);
            footer.SetHexpand(true);
            bar.Append(footer);
            card.Append(bar);
        }

        return card;
    }

    /// <summary>A heading inside a card.</summary>
    /// <summary>
    /// Line boxes (px) for one line of text in either script. An Arabic line is a few pixels shorter than a Latin one, so
    /// without them every English card and form came out taller than its Arabic twin.
    /// </summary>
    public const int PageTitleLine = 40, CardTitleLine = 30, FieldLabelLine = 24, CaptionLine = 20;

    public static Gtk.Label CardTitle(string text)
    {
        var label = Label(text);
        label.AddCssClass("title-4");
        label.SetWrap(false);
        label.SetSizeRequest(-1, CardTitleLine);
        return label;
    }

    /// <summary>A video file's tile: night blue with a gold film glyph (the server makes the real thumbnail).</summary>
    public static Gtk.Widget FileTile(int width, int height)
    {
        var tile = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        tile.AddCssClass("file-tile");
        tile.SetSizeRequest(width, height);
        tile.SetValign(Gtk.Align.Center);
        // The glyph expands to centre itself in the tile; without this, GTK passes that expansion up through every
        // parent, and a list of files stretched to the height of the card beside it (rows ~150 px apart on Upload).
        tile.SetVexpand(false);
        var icon = Gtk.Image.NewFromIconName("aun-video-x-generic-symbolic");
        icon.SetPixelSize(height * 2 / 5);
        icon.SetVexpand(true);
        icon.SetValign(Gtk.Align.Center);
        tile.Append(icon);
        return tile;
    }

    private static readonly HttpClient ThumbHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>The bytes of a thumbnail: a local file (the demo's title cards) from disk, else over HTTP.</summary>
    public static Task<byte[]> ThumbnailBytesAsync(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile ? File.ReadAllBytesAsync(uri.LocalPath) : ThumbHttp.GetByteArrayAsync(url);

    /// <summary>A small thumbnail: the night tile until the image loads (or when there is none).</summary>
    public static Gtk.Widget Thumbnail(string? url, int width, int height)
    {
        var frame = Gtk.Overlay.New();
        frame.SetSizeRequest(width, height);
        frame.SetValign(Gtk.Align.Center);
        frame.SetOverflow(Gtk.Overflow.Hidden);
        frame.AddCssClass("file-tile");
        frame.SetChild(FileTile(width, height));
        if (url is { Length: > 0 }) _ = LoadAsync();
        return frame;

        async Task LoadAsync()
        {
            try
            {
                var data = await ThumbnailBytesAsync(url);
                var picture = Gtk.Picture.NewForPaintable(Gdk.Texture.NewFromBytes(GLib.Bytes.New(data)));
                picture.SetContentFit(Gtk.ContentFit.Cover);
                picture.SetCanShrink(true);
                frame.AddOverlay(picture);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or GLib.GException)
            {
                // The night tile stays.
            }
        }
    }

    /// <summary>
    /// A file on this computer, shown by its own first frame: the night tile until GStreamer has read the frame, and for
    /// good when the file can't be decoded.
    /// </summary>
    public static Gtk.Widget LocalPoster(string path, int width, int height)
    {
        var frame = Gtk.Overlay.New();
        frame.SetSizeRequest(width, height);
        frame.SetValign(Gtk.Align.Center);
        frame.SetOverflow(Gtk.Overflow.Hidden);
        frame.AddCssClass("file-tile");
        frame.SetChild(FileTile(width, height));
        _ = LoadAsync();
        return frame;

        async Task LoadAsync()
        {
            var data = await VideoPoster.FrameAsync(path);
            if (data == null) return;
            try
            {
                var picture = Gtk.Picture.NewForPaintable(Gdk.Texture.NewFromBytes(GLib.Bytes.New(data)));
                picture.SetContentFit(Gtk.ContentFit.Cover);
                picture.SetCanShrink(true);
                frame.AddOverlay(picture);
            }
            catch (GLib.GException)
            {
                // The night tile stays.
            }
        }
    }

    /// <summary>
    /// The row that ends a page or tab: how the last save went, the other buttons, then Save. Nothing goes below it, and
    /// a page has one (SaveEndsPageTests).
    /// </summary>
    public static Gtk.Box PageSave(Gtk.Button save, Gtk.Widget? status = null, params Gtk.Widget[] before)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var room = status ?? Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        var words = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        words.SetHexpand(true);
        room.SetHexpand(true);
        room.SetValign(Gtk.Align.Center);
        words.Append(room);
        row.Append(words);
        foreach (var button in before)
        {
            button.SetValign(Gtk.Align.Center);
            row.Append(button);
        }

        save.SetValign(Gtk.Align.Center);
        row.Append(save);
        return row;
    }

    public static void Clear(Gtk.Box box)
    {
        while (box.GetFirstChild() is { } child) box.Remove(child);
    }

    /// <summary>Tooltip with the full action ("Edit <title>"); screen readers read it after the control's name (<see cref="Say"/> sets that).</summary>
    public static T Named<T>(T widget, string name) where T : Gtk.Widget
    {
        widget.SetTooltipText(name);
        return widget;
    }

    /// <summary>What a screen reader calls the control, where its text alone does not say it ("22", or a row's "Remove").</summary>
    public static void Say(Gtk.Widget widget, string name) => AccessibleName.Set(widget, name);

    /// <summary>The same, with the label above the control (narrow cards).</summary>
    public static Gtk.Box LabelledAbove(string text, Gtk.Widget control)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        var label = Gtk.Label.NewWithMnemonic(text);
        label.SetMnemonicWidget(control);
        label.SetXalign(0);
        label.SetWrap(true);
        box.Append(label);
        box.Append(control);
        return box;
    }

    /// <summary>Labels a control for screen readers through a visible label (AT-SPI labelled-by).</summary>
    /// <summary>
    /// A dialog form: one label column and one control column, so every field starts at the same
    /// offset and fills the same width (as the Windows dialogs). Add rows with <see cref="FormRow"/>.
    /// </summary>
    public static Gtk.Grid Form()
    {
        var grid = Gtk.Grid.New();
        grid.SetColumnSpacing(12);
        grid.SetRowSpacing(8);
        grid.SetSizeRequest(460, -1);
        return grid;
    }

    /// <summary>A labelled row of a <see cref="Form"/>: the label at the start, the control filling the rest.</summary>
    public static void FormRow(Gtk.Grid form, string text, Gtk.Widget control, bool top = false)
    {
        var row = 0;
        for (var child = form.GetFirstChild(); child != null; child = child.GetNextSibling()) row++;
        row /= 2;
        var label = Gtk.Label.NewWithMnemonic(text);
        label.SetMnemonicWidget(control);
        label.SetHalign(Gtk.Align.Start);
        label.SetXalign(0);
        // A long label ("Tags (comma-separated)") wraps rather than widening the label column.
        label.SetWrap(true);
        label.SetMaxWidthChars(16);
        label.SetValign(top ? Gtk.Align.Start : Gtk.Align.Center);
        if (top) label.SetMarginTop(6);
        control.SetHexpand(true);
        control.SetHalign(Gtk.Align.Fill);
        form.Attach(label, 0, row, 1, 1);
        form.Attach(control, 1, row, 1, 1);
    }

    /// <summary>
    /// Sets a text control's direction on it and everything inside it: a GTK widget without its own direction takes
    /// the interface's, not its parent's, so an entry's text part would otherwise keep the interface direction.
    /// </summary>
    public static void SetTextDirection(Gtk.Widget widget, bool rtl)
    {
        var dir = rtl ? Gtk.TextDirection.Rtl : Gtk.TextDirection.Ltr;
        if (widget.GetDirection() != dir) widget.SetDirection(dir);
        for (var child = widget.GetFirstChild(); child != null; child = child.GetNextSibling()) SetTextDirection(child, rtl);
    }

    public static Gtk.Box Labelled(string text, Gtk.Widget control)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var label = Gtk.Label.NewWithMnemonic(text);
        label.SetMnemonicWidget(control);
        row.Append(label);
        row.Append(control);
        return row;
    }

    public static Gtk.Label Heading(string text)
    {
        var h = Label(text);
        // Headings stay on one line; next to a button they would otherwise wrap word by word.
        h.SetWrap(false);
        h.AddCssClass("heading");
        return h;
    }

    /// <summary>Asks where to save a file; null when the person closed the question.</summary>
    /// <exception cref="IOException">The chosen place has no path on this computer.</exception>
    public static async Task<string?> PickSaveAsync(Gtk.Window window, string title, string name)
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(title);
            dialog.SetInitialName(name);
            return await dialog.SaveAsync(window) is { } file ? file.GetPath() ?? throw new IOException("not a place with a path") : null;
        }
        catch (GLib.GException)
        {
            return null;
        }
    }

    /// <summary>Sets a status line and hides it when empty, so empty lines leave no gap.</summary>
    public static void Status(Gtk.Label label, string? text)
    {
        label.SetText(text ?? "");
        label.SetVisible(!string.IsNullOrEmpty(text));
    }

    /// <summary>A padded card (Adwaita "card" plus the app's padding class).</summary>
    public static Gtk.Box Card(int spacing = 8)
    {
        var b = Gtk.Box.New(Gtk.Orientation.Vertical, spacing);
        b.AddCssClass("card");
        b.AddCssClass("aun-pad");
        return b;
    }
}
