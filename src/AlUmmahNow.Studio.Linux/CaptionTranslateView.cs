using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Captions;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Linux;

/// <summary>The translation form, on the Captions page and in the video editor: the version, the languages and what it takes.</summary>
public static class CaptionTranslateView
{
    public static Gtk.Box Build(Localizer l, CaptionTranslateForm form)
    {
        var card = Ui.Card();
        card.Append(Ui.CardTitle(l["studio.edit.translateCaptions.title"]));
        card.Append(Ui.Label(l["studio.edit.translateCaptions.body"], dim: true));
        card.Append(Ui.Label(l["studio.edit.translateCaptions.quranNote"], dim: true));

        var sources = form.Sources;
        var from = Gtk.DropDown.NewFromStrings(sources.Select(v => CaptionWords.TitleWithLanguage(l, v)).ToArray());
        from.SetHalign(Gtk.Align.Start);
        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i].Id == form.SourceId) from.SetSelected((uint)i);
        }

        from.SetSensitive(!form.Busy);
        from.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected" && from.GetSelected() < sources.Count) form.SourceId = sources[(int)from.GetSelected()].Id;
        };
        card.Append(Ui.LabelledAbove(l["studio.edit.translateCaptions.from"], from));

        card.Append(Ui.Label(l["studio.edit.translateCaptions.languagesLabel"]));
        var languages = Gtk.FlowBox.New();
        languages.SetSelectionMode(Gtk.SelectionMode.None);
        languages.SetColumnSpacing(6);
        languages.SetRowSpacing(6);
        languages.SetMaxChildrenPerLine(12);
        foreach (var code in form.Targets)
        {
            var check = Gtk.CheckButton.NewWithLabel(l[EditLanguages.NameKey(code)]);
            check.SetActive(form.Chosen.Contains(code));
            check.SetSensitive(!form.Busy && form.CanChoose(code));
            check.OnToggled += (_, _) => form.Toggle(code, check.GetActive());
            languages.Append(check);
        }

        card.Append(languages);
        if (form.ShowsFull) card.Append(Ui.Label(l["studio.edit.translateCaptions.languageCap"], dim: true));
        if (form.CostText is { } cost) card.Append(Ui.Label(cost.Show(l), dim: true));
        if (form.Minutes != null && !form.HasMinutes) card.Append(Error(l["studio.edit.translateCaptions.noMinutes"]));
        if (Note(l, form.Note) is { } note) card.Append(note);

        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var go = Ui.Button(l["studio.edit.translateCaptions.confirm"], () => _ = form.StartAsync(), "suggested-action");
        go.SetSensitive(form.CanTranslate);
        actions.Append(go);
        actions.Append(Ui.Button(l["studio.edit.translateCaptions.cancel"], form.Close, "flat"));
        card.Append(actions);
        return card;
    }

    public static Gtk.Label? Note(Localizer l, EditNote? note)
    {
        if (note == null) return null;
        var text = note.Text.Show(l);
        if (note.Error) return Error(text);
        var label = Ui.Label(text);
        label.AddCssClass("success");
        return label;
    }

    private static Gtk.Label Error(string text)
    {
        var label = Ui.Label(text);
        label.AddCssClass("error");
        return label;
    }
}
