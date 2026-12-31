using AlUmmahNow.Updates.Views;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.Linux;

public sealed partial class MainWindow
{
    private NewestShortsViewModel? _newestShorts;

    /// <summary>The menu's Shorts, until its player takes this page's place.</summary>
    private Gtk.Widget BuildNewestShorts(Route.NewestShorts route, IViewerCollectionsClient client)
    {
        if (!ReferenceEquals(_newestShorts?.Route, route))
        {
            var opened = _newestShorts = new NewestShortsViewModel(route, client, _navigator, _localizer);
            opened.Changed += () =>
            {
                if (ReferenceEquals(_navigator.Current, route)) Render();
            };
        }

        var vm = _newestShorts!;
        _page.After(() => _ = vm.ShownAsync());
        return vm.State == LoadState.Loading ? StateMessage("state.loading", false)
            : vm.State == LoadState.Error ? StateMessage("state.error", vm.LoadAsync)
            : StateMessage("state.empty", vm.CanGoOn ? vm.LoadAsync : null, "viewer.search.more");
    }

    // The design's sizes (wiki AUN-FEED-RANKING, 10.2): a 9:16 picture, and each card's own 6 px around it.
    private const int ShortHeight = 256, ShortWidth = ShortHeight * 9 / 16, ShortPadding = 6;

    /// <summary>Home's row of Shorts. It follows the view model by itself: Home is not drawn anew when its answer comes.</summary>
    private Gtk.Widget BuildShortsRow(Gtk.ScrolledWindow page)
    {
        var row = _home.Shorts;
        var section = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var title = ExploreHeading(_localizer["viewer.nav.shorts"]);
        title.SetWrap(false);
        title.SetSizeRequest(-1, RailHeadingLine);
        head.Append(title);
        var all = SearchButton(_localizer["home.rank.all"], row.SeeAll);
        AccessibleName.Set(all, _localizer["home.shorts.all"]);
        head.Append(all);
        var space = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        space.SetHexpand(true);
        head.Append(space);
        var back = StepButton("home.shorts.previous", "aun-go-previous-symbolic");
        var on = StepButton("home.shorts.more", "aun-go-next-symbolic");
        head.Append(back);
        head.Append(on);
        section.Append(head);

        var strip = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        strip.AccessibleRole = Gtk.AccessibleRole.List;
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.External, Gtk.PolicyType.Never);
        scroll.SetChild(strip);
        section.Append(scroll);

        var adjustment = scroll.GetHadjustment()!;
        // The value counts from the left edge, and an Arabic row starts at the right one
        double Before() => _localizer.IsRtl ? adjustment.GetUpper() - adjustment.GetPageSize() - adjustment.GetValue() : adjustment.GetValue();
        void Step(int direction)
        {
            var step = ShortWidth + 2 * ShortPadding + strip.GetSpacing();
            adjustment.SetValue(adjustment.GetValue() + direction * (_localizer.IsRtl ? -1 : 1) * Math.Max(1, Math.Floor(adjustment.GetPageSize() / step)) * step);
        }

        void Space() => strip.SetSpacing(HomeShortsViewModel.Gap(adjustment.GetPageSize() - ShortPadding, ShortWidth) - 2 * ShortPadding);
        void Moved()
        {
            back.SetSensitive(Before() > 1);
            on.SetSensitive(adjustment.GetUpper() - adjustment.GetPageSize() - Before() > 1);
        }

        // Asked of the row itself: a scroll that never moves up or down ignores its own least height
        void Fit()
        {
            strip.SetSizeRequest(-1, -1);
            strip.Measure(Gtk.Orientation.Vertical, -1, out _, out var height, out _, out _);
            strip.SetSizeRequest(-1, height);
        }

        // Read again, the row stays at the card it was at, and the focus on its own
        IReadOnlyList<ShortCardViewModel> cards = Array.Empty<ShortCardViewModel>();
        void Show()
        {
            var step = ShortWidth + 2 * ShortPadding + strip.GetSpacing();
            var place = Before();
            var focused = -1;
            var at = 0;
            for (var child = strip.GetFirstChild(); child != null && focused < 0; child = child.GetNextSibling(), at++)
                if (child.HasFocus) focused = at;
            // One that nobody moved stays at the newest
            if (place > 1 || focused >= 0) place += HomeShortsViewModel.Moved(cards, row.Cards, (int)(place / step)) * step;
            if (focused >= 0) focused += HomeShortsViewModel.Moved(cards, row.Cards, focused);
            var wasThere = cards.Count > 0;
            cards = row.Cards;
            section.SetVisible(row.IsVisible);
            back.SetVisible(!row.IsLoading);
            on.SetVisible(!row.IsLoading);
            AccessibleName.Set(strip, _localizer[row.IsLoading ? "viewer.explore.loading" : "viewer.nav.shorts"]);
            for (var old = strip.GetFirstChild(); old != null; old = strip.GetFirstChild()) strip.Remove(old);
            if (row.IsLoading)
                for (var i = 0; i < HomeShortsViewModel.Most; i++) strip.Append(ShortPlaceholder());
            foreach (var card in row.Cards) strip.Append(BuildShortCard(card, () => row.Open(card)));
            if (scroll.GetMapped()) Fit();
            Moved();
            if (!wasThere) return;
            // The cards have their places after the next frame
            var frames = 0;
            strip.AddTickCallback((_, _) =>
            {
                if (++frames < 2) return true;
                at = 0;
                for (var child = strip.GetFirstChild(); child != null; child = child.GetNextSibling())
                    if (at++ == focused) FocusInPlace(child, page);
                adjustment.SetValue(_localizer.IsRtl ? adjustment.GetUpper() - adjustment.GetPageSize() - place : place);
                return false;
            });
        }

        scroll.OnMap += (_, _) => Fit();
        back.OnClicked += (_, _) => Step(-1);
        on.OnClicked += (_, _) => Step(1);
        adjustment.OnValueChanged += (_, _) => Moved();
        var width = 0.0;
        adjustment.OnChanged += (_, _) =>
        {
            Moved();
            if (Math.Abs(width - adjustment.GetPageSize()) < 1) return;
            width = adjustment.GetPageSize();
            // Said while the row is being laid out: its cards move afterwards
            GLib.Functions.IdleAdd(0, () =>
            {
                Space();
                return false;
            });
        };
        row.Changed += Show;
        _unbindWatch += () => row.Changed -= Show;
        // Drawn again after a long time, the pictures' addresses may have ended
        _page.After(() => _ = row.RefreshIfStaleAsync());
        Space();
        Show();
        return section;
    }

    private Gtk.Widget BuildShortCard(ShortCardViewModel card, Action open)
    {
        var button = Gtk.Button.New();
        button.AddCssClass("flat");
        button.AddCssClass("aun-short");
        button.SetValign(Gtk.Align.Start);
        button.SetHalign(Gtk.Align.Start);
        button.SetChild(ShortBody(card.Title, card.Views, card.Item.ThumbnailUrl));
        AccessibleName.Set(button, card.Spoken);
        button.OnClicked += (_, _) => open();
        return button;
    }

    /// <summary>A card without content, as tall as one with it.</summary>
    private Gtk.Widget ShortPlaceholder()
    {
        var body = ShortBody("", "", null);
        body.AddCssClass("aun-short");
        return body;
    }

    private Gtk.Box ShortBody(string title, string views, string? thumbnail)
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        // The whole picture on a soft background; the picture is not asked for its size, which would widen the card
        var slot = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        slot.SetSizeRequest(ShortWidth, ShortHeight);
        var art = Gtk.Overlay.New();
        art.AddCssClass("aun-short-art");
        art.SetChild(slot);
        var picture = Gtk.Picture.New();
        picture.SetCanShrink(true);
        picture.SetContentFit(Gtk.ContentFit.Contain);
        art.AddOverlay(picture);
        art.SetMeasureOverlay(picture, false);
        body.Append(art);
        _ = LoadThumbnailAsync(picture, thumbnail);

        var name = Gtk.Label.New(title);
        name.SetXalign(0);
        name.SetYalign(0);
        name.SetWrap(true);
        name.SetWrapMode(Pango.WrapMode.WordChar);
        name.SetLines(2);
        name.SetEllipsize(Pango.EllipsizeMode.End);
        name.SetMaxWidthChars(1);
        name.AddCssClass("heading");
        KeepRoom(name, 2, TitleTextLine);
        body.Append(name);
        var count = Gtk.Label.New(views);
        count.SetXalign(0);
        count.SetEllipsize(Pango.EllipsizeMode.End);
        count.SetMaxWidthChars(1);
        count.AddCssClass("dim-label");
        count.AddCssClass("aun-short-views");
        KeepRoom(count, 1, MetaLine);
        body.Append(count);
        return body;
    }

    /// <summary>A page of Shorts: as many tall cards in a line as fit. New ones are added; those there stay.</summary>
    private sealed class ShortsGrid
    {
        private readonly MainWindow _window;
        private int _shown;

        public ShortsGrid(MainWindow window)
        {
            _window = window;
            View = Gtk.FlowBox.New();
            View.SetSelectionMode(Gtk.SelectionMode.None);
            View.SetHomogeneous(true);
            View.SetHalign(Gtk.Align.Start);
            View.SetMinChildrenPerLine(1);
            View.SetMaxChildrenPerLine(24);
            View.SetColumnSpacing(6);
            View.SetRowSpacing(6);
            View.SetVisible(false);
        }

        public Gtk.FlowBox View { get; }

        public void Show(ViewerBrowsePageViewModel vm)
        {
            if (!vm.IsShorts) return;
            foreach (var row in vm.Rows.Skip(_shown))
            {
                if (row.Item is not { } item || row.Open is not { } open) continue;
                // The card is the one stop for the keyboard, not the cell around it
                var cell = Gtk.FlowBoxChild.New();
                cell.SetFocusable(false);
                cell.SetChild(_window.BuildShortCard(new ShortCardViewModel(item, _window._localizer), open));
                View.Append(cell);
            }

            _shown = vm.Rows.Count;
            View.SetVisible(_shown > 0);
        }

        /// <summary>The next Shorts before the end of the page is reached, and while it is not full.</summary>
        public void LoadMoreAtEnd(Gtk.ScrolledWindow page, ViewerBrowsePageViewModel vm)
        {
            var adjustment = page.GetVadjustment()!;
            var asked = false;
            void Moved()
            {
                if (asked || !vm.LoadsAtEnd
                    || adjustment.GetUpper() - adjustment.GetPageSize() - adjustment.GetValue() > ShortHeight * 2) return;
                asked = true;
                // Not while the page is being laid out
                GLib.Functions.IdleAdd(0, () =>
                {
                    asked = false;
                    _ = vm.LoadAsync();
                    return false;
                });
            }

            adjustment.OnValueChanged += (_, _) => Moved();
            adjustment.OnChanged += (_, _) => Moved();
        }
    }
}
