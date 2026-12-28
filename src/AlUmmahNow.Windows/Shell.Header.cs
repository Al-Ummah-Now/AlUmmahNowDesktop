using System;
using System.Collections.Generic;
using System.Linq;
using AlUmmahNow.App.Navigation;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.Graphics;

namespace AlUmmahNow.Windows;

/// <summary>The header in a narrow window (<see cref="ViewerHeaderFit"/>), and the least size of the window.</summary>
public sealed partial class Shell
{
    /// <summary>The least the pages are made for; the header's own row can ask for more (larger text).</summary>
    private const double MinWindowWidth = 440, MinWindowHeight = 400;

    private const double SearchMaxWidth = 480;

    private double _headerMinWidth;

    /// <summary>Gives the header's parts their room, now and whenever the window or a button changes size.</summary>
    private void FitHeader(Grid bar, StackPanel start, TextBlock name, AutoSuggestBox? search, StackPanel actions, Button theme)
    {
        var word = theme.Content;
        var icon = new FontIcon { Glyph = IsDark ? "\uE706" : "\uE708", FontSize = 16 };
        double nameWidth = 0, wordWidth = 0, iconWidth = 0;
        bar.SizeChanged += (_, _) => Fit();
        start.SizeChanged += (_, _) => Fit();
        actions.SizeChanged += (_, _) => Fit();

        double Width(FrameworkElement element)
        {
            element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return element.DesiredSize.Width;
        }

        // A row measures its children at their own width, also when the row itself is cut
        double Others(StackPanel row, FrameworkElement except) =>
            row.Children.Where(c => c != except && c.Visibility == Visibility.Visible).Sum(c => c.DesiredSize.Width + row.Spacing);

        void Fit()
        {
            if (bar.ActualWidth <= 0) return;
            if (wordWidth <= 0)
            {
                nameWidth = Width(name) + start.Spacing;
                wordWidth = Width(theme);
                theme.Content = icon;
                iconWidth = Width(theme);
                theme.Content = word;
            }

            var padding = bar.Padding.Left + bar.Padding.Right;
            var fit = ViewerHeaderFit.For(bar.ActualWidth - padding, Others(start, name) + Others(actions, theme), nameWidth, wordWidth, iconWidth);
            name.Visibility = fit.ShowName ? Visibility.Visible : Visibility.Collapsed;
            object content = fit.ThemeIcon ? icon : word;
            if (!ReferenceEquals(theme.Content, content)) theme.Content = content;
            if (search != null)
            {
                Grid.SetRow(search, fit.SearchBelow ? 1 : 0);
                Grid.SetColumn(search, fit.SearchBelow ? 0 : 1);
                Grid.SetColumnSpan(search, fit.SearchBelow ? 3 : 1);
                search.MaxWidth = fit.SearchBelow ? double.PositiveInfinity : SearchMaxWidth;
                search.Margin = fit.SearchBelow ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 12, 0);
            }

            if (_headerMinWidth == fit.MinWidth + padding) return;
            _headerMinWidth = fit.MinWidth + padding;
            KeepMinimumSize();
        }
    }

    /// <summary>The window is never too small for its header, and never has to be larger than its display.</summary>
    public void KeepMinimumSize()
    {
        // The small video window has a least size of its own
        if (_normalBounds.HasValue || ViewerWindow.Presenter is not OverlappedPresenter presenter) return;
        var work = DisplayArea.GetFromWindowId(ViewerWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var frame = Math.Max(0, ViewerWindow.Size.Width - ViewerWindow.ClientSize.Width);
        var width = Math.Min(work.Width, (int)Math.Ceiling(Math.Max(MinWindowWidth, _headerMinWidth) * WindowScale) + frame);
        var height = Math.Min(work.Height, (int)Math.Ceiling(MinWindowHeight * WindowScale));
        presenter.PreferredMinimumWidth = width;
        presenter.PreferredMinimumHeight = height;
        // The least size stops the pointer, not a window that is smaller already
        var size = ViewerWindow.Size;
        if (presenter.State == OverlappedPresenterState.Restored && (size.Width < width || size.Height < height))
            ViewerWindow.Resize(new SizeInt32(Math.Max(size.Width, width), Math.Max(size.Height, height)));
    }

#if DEMO_HOOKS
    /// <summary>CI: where the header's search and buttons are, and what is wrong with it.</summary>
    public (string Places, string Wrong) HeaderPlaces()
    {
        if (_root.Children[0] is not StackPanel { Children: [Grid bar, ..] }) return ("", "no header");
        var places = new List<string>();
        var wrong = new List<string>();
        var controls = bar.Children.OfType<StackPanel>().SelectMany(row => row.Children.OfType<Button>()).Cast<Control>().Concat(bar.Children.OfType<AutoSuggestBox>())
            .Where(control => control.Visibility == Visibility.Visible).ToList();
        foreach (var control in controls)
        {
            var name = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(control) is { Length: > 0 } said ? said : control.Name + (control as Button)?.Content;
            var at = control.TransformToVisual(_root).TransformBounds(new Rect(0, 0, control.ActualWidth, control.ActualHeight));
            places.Add($"{name}:{(int)at.Left}-{(int)at.Right}");
            if (at.Width < (control is AutoSuggestBox ? 200 : 24) || at.Left < 0 || at.Right > _root.ActualWidth) wrong.Add(name);
        }

        if (!controls.OfType<AutoSuggestBox>().Any()) wrong.Add("no search");
        // Search, Back, menu, account, settings, theme and language; signed in, the bell
        if (controls.Count != (_auth.IsSignedIn ? 8 : 7)) wrong.Add($"{controls.Count} controls");
        return ($"{(int)_root.ActualWidth}x{(int)_root.ActualHeight} {string.Join(" ", places)}", string.Join(",", wrong));
    }
#endif
}
