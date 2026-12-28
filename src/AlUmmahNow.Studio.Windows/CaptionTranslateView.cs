using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Captions;
using AlUmmahNow.Studio.Videos;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>The translation form, on the Captions page and in the video editor: the version, the languages and what it takes.</summary>
internal static class CaptionTranslateView
{
    public static StackPanel Build(Localizer l, CaptionTranslateForm form)
    {
        var card = Ui.Card(8);
        card.Children.Add(Title(l["studio.edit.translateCaptions.title"]));
        card.Children.Add(Ui.Text(l["studio.edit.translateCaptions.body"], dim: true));
        card.Children.Add(Ui.Text(l["studio.edit.translateCaptions.quranNote"], dim: true));

        var sources = form.Sources;
        var from = new ComboBox
        {
            Header = l["studio.edit.translateCaptions.from"], MinWidth = 260, IsEnabled = !form.Busy,
            ItemsSource = sources.Select(v => CaptionWords.TitleWithLanguage(l, v)).ToList(),
            SelectedIndex = sources.ToList().FindIndex(v => v.Id == form.SourceId),
        };
        AutomationProperties.SetAutomationId(from, "CaptionsTranslateFrom");
        from.SelectionChanged += (_, _) =>
        {
            if (from.SelectedIndex >= 0 && from.SelectedIndex < sources.Count) form.SourceId = sources[from.SelectedIndex].Id;
        };
        card.Children.Add(from);

        card.Children.Add(Ui.Text(l["studio.edit.translateCaptions.languagesLabel"]));
        var languages = new WrapRow();
        foreach (var code in form.Targets)
        {
            var check = new CheckBox { Content = l[EditLanguages.NameKey(code)], IsChecked = form.Chosen.Contains(code), IsEnabled = !form.Busy && form.CanChoose(code), Margin = new Thickness(0, 0, 12, 0) };
            check.Click += (_, _) => form.Toggle(code, check.IsChecked == true);
            languages.Children.Add(check);
        }

        card.Children.Add(languages);
        if (form.ShowsFull) card.Children.Add(Ui.Text(l["studio.edit.translateCaptions.languageCap"], dim: true));
        if (form.CostText is { } cost) card.Children.Add(Ui.Text(cost.Show(l), dim: true));
        if (form.Minutes != null && !form.HasMinutes) card.Children.Add(Error(l["studio.edit.translateCaptions.noMinutes"]));
        if (Note(l, form.Note) is { } note) card.Children.Add(note);

        var actions = Ui.Row();
        var go = Ui.Button(l["studio.edit.translateCaptions.confirm"], () => form.StartAsync(), accent: true, id: "CaptionsTranslateStart");
        go.IsEnabled = form.CanTranslate;
        actions.Children.Add(go);
        actions.Children.Add(Ui.Button(l["studio.edit.translateCaptions.cancel"], form.Close));
        card.Children.Add(actions);
        return card;
    }

    public static TextBlock Title(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };

    public static TextBlock? Note(Localizer l, EditNote? note)
    {
        if (note == null) return null;
        var text = Ui.Text(note.Text.Show(l));
        text.Foreground = Ui.Brush(note.Error ? "SystemFillColorCriticalBrush" : "SystemFillColorSuccessBrush");
        return text;
    }

    public static TextBlock Error(string text)
    {
        var block = Ui.Text(text);
        block.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        return block;
    }
}
