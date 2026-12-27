using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Linux;

public sealed partial class MainWindow
{
    /// <summary>The subtitle font, beside the subtitles: the usual one, or the one that adds vowel marks to Arabic.</summary>
    private Gtk.MenuButton CaptionFontButton(WatchViewModel vm)
    {
        var menu = Gtk.MenuButton.New();
        menu.SetIconName("aun-insert-text-symbolic");
        menu.SetTooltipText(_localizer["player.subtitles.font"]);
        AccessibleName.Set(menu, _localizer["player.subtitles.font"]);

        var usual = Gtk.CheckButton.NewWithLabel(_localizer["player.subtitles.font.usual"]);
        var marks = Gtk.CheckButton.NewWithLabel(_localizer["player.subtitles.font.vowelMarks"]);
        marks.SetGroup(usual);
        (vm.AddsVowelMarks ? marks : usual).SetActive(true);
        marks.OnToggled += (_, _) => ChooseCaptionFont(vm, marks.GetActive());
        var note = Gtk.Label.New(_localizer["player.subtitles.font.vowelMarks.note"]);
        note.SetWrap(true);
        note.SetMaxWidthChars(34);
        note.SetXalign(0);
        note.AddCssClass("dim-label");
        note.AddCssClass("caption");

        var title = Gtk.Label.New(_localizer["player.subtitles.font"]);
        title.AddCssClass("heading");
        title.SetXalign(0);
        var rows = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        rows.SetMarginStart(6);
        rows.SetMarginEnd(6);
        rows.SetMarginTop(4);
        rows.SetMarginBottom(4);
        rows.SetDirection(_localizer.IsRtl ? Gtk.TextDirection.Rtl : Gtk.TextDirection.Ltr);
        foreach (var row in new Gtk.Widget[] { title, usual, marks, note })
        {
            row.SetDirection(rows.GetDirection());
            rows.Append(row);
        }

        var popover = Gtk.Popover.New();
        popover.SetChild(rows);
        menu.SetPopover(popover);
        if (AlUmmahNow.App.Demo.DemoHooks.Automation == "caption-font-menu") menu.OnMap += (_, _) => menu.Popup();
        return menu;
    }

    private void ChooseCaptionFont(WatchViewModel vm, bool addsVowelMarks)
    {
        if (vm.AddsVowelMarks == addsVowelMarks) return;
        vm.AddsVowelMarks = _settings.CaptionVowelMarks = addsVowelMarks;
        _store.Save(_settings);
    }
}
