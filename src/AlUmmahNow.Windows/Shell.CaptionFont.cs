using AlUmmahNow.App.Media;
using AlUmmahNow.App.Theme;
using AlUmmahNow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace AlUmmahNow.Windows;

public sealed partial class Shell
{
    // Tashkeel Captions (SIL OFL 1.1, caption-font/ next to the app). Windows reads the file once a subtitle uses it.
    private static FontFamily? _vowelMarks;
    private static FontFamily VowelMarks => _vowelMarks ??= new FontFamily("ms-appx:///caption-font/TashkeelCaptions.ttf#Tashkeel Captions");

    /// <summary>Puts the caption in the block, with the vowel marks font on the parts that are its own.</summary>
    private static void ShowCaption(TextBlock block, string caption, IReadOnlyList<CaptionPart> parts)
    {
        if (!parts.Any(p => p.HasVowelMarks))
        {
            block.Text = caption;
            return;
        }

        block.Inlines.Clear();
        foreach (var part in parts)
        {
            var rows = part.Text.Split('\n');
            for (var i = 0; i < rows.Length; i++)
            {
                if (i > 0) block.Inlines.Add(new LineBreak());
                if (rows[i].Length == 0) continue;
                var run = new Run { Text = rows[i] };
                if (part.HasVowelMarks) run.FontFamily = VowelMarks;
                block.Inlines.Add(run);
            }
        }
    }

    /// <summary>The subtitle font, beside the subtitles: the usual one, or the one that adds vowel marks to Arabic.</summary>
    private Button CaptionFontButton(WatchViewModel vm)
    {
        var choice = new RadioButtons
        {
            Header = _localizer["player.subtitles.font"],
            ItemsSource = new[] { _localizer["player.subtitles.font.usual"], _localizer["player.subtitles.font.vowelMarks"] },
            SelectedIndex = vm.AddsVowelMarks ? 1 : 0,
        };
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedIndex >= 0) ChooseCaptionFont(vm, choice.SelectedIndex == 1);
        };
        var rows = new StackPanel { Spacing = 8, MaxWidth = 300, FlowDirection = _localizer.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        rows.Children.Add(choice);
        rows.Children.Add(new TextBlock { Text = _localizer["player.subtitles.font.vowelMarks.note"], FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = ViewerTheme.Brush("TextSecondary", IsDark, HighContrastRole.Text) });
        var button = Icon("\uE8D2", "player.subtitles.font", () => { });
        ((FontIcon)button.Content).MirroredWhenRightToLeft = false;  // a letter
        button.Flyout = new Flyout { Content = rows };
        if (AlUmmahNow.App.Demo.DemoHooks.Automation == "caption-font-menu") button.Loaded += (_, _) => button.Flyout.ShowAt(button);
        return button;
    }

    private void ChooseCaptionFont(WatchViewModel vm, bool addsVowelMarks)
    {
        if (vm.AddsVowelMarks == addsVowelMarks) return;
        vm.AddsVowelMarks = _settings.CaptionVowelMarks = addsVowelMarks;
        _store.Save(_settings);
    }

#if DEMO_HOOKS
    /// <summary>CI: how long Windows takes to lay out the first line and 200 long ones after it, and that marks are added.</summary>
    public static string MeasureCaptionFont()
    {
        static double Lay(string line)
        {
            var block = new TextBlock { FontSize = 20, TextWrapping = TextWrapping.Wrap };
            ShowCaption(block, line, new[] { new CaptionPart(line, true) });
            var time = System.Diagnostics.Stopwatch.StartNew();
            block.Measure(new global::Windows.Foundation.Size(900, double.PositiveInfinity));
            return time.Elapsed.TotalMilliseconds;
        }

        var first = Lay("السلام عليكم");
        var times = CaptionFontLines.Long().Select(Lay).OrderBy(ms => ms).ToList();
        return FormattableString.Invariant($"VOWELMARKS first={Math.Round(first, 1)}ms median={Math.Round(times[times.Count / 2], 2)}ms slowest={Math.Round(times[^1], 2)}ms");
    }
#else
    public static string MeasureCaptionFont() => "";
#endif
}
