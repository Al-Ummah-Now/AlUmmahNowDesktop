using AlUmmahNow.Updates.Views;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Theme;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge.Duplicates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Windows;

/// <summary>
/// Signed-in viewer library ("You"): Watch later and personal playlists with "Remove duplicates"
/// gated by the <c>duplicates</c> key in GET /api/me/features (AUN-DUPLICATES).
/// </summary>
public sealed partial class Shell
{
    private ViewerLibraryViewModel _library = null!;
    private bool _libraryLoaded;

    public ViewerLibraryViewModel Library => _library;

    private void InitLibrary(IViewerLibraryApi libraryApi, IDuplicatesApi duplicatesApi)
    {
        _library = new ViewerLibraryViewModel(libraryApi, duplicatesApi, _auth);
        _library.PropertyChanged += (_, _) =>
        {
            if (_navigator.Current is Route.Library) Render();
        };
    }

    private FrameworkElement BuildLibrary(Route.Library route)
    {
        if (!_libraryLoaded)
        {
            _libraryLoaded = true;
            _page.After(() => CrashLog.Observe(LoadLibraryForRouteAsync(route), "load viewer library route"));
        }

        var column = new StackPanel { Spacing = 16, Padding = new Thickness(24, 18, 24, 24) };
        var title = new TextBlock { Text = _localizer["viewer.nav.managePlaylists"], FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.Bold };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        column.Children.Add(title);

        if (!_library.IsSignedIn)
        {
            column.Children.Add(new TextBlock
            {
                Text = _localizer["duplicates.library.signInPrompt"],
                TextWrapping = TextWrapping.Wrap,
                Foreground = ViewerTheme.Brush("TextMuted", IsDark, HighContrastRole.Text),
            });
            var signIn = new Button { Content = _localizer["auth.signIn"] };
            signIn.Click += (_, _) => CrashLog.Observe(_auth.SignInAsync(), "sign in to viewer library");
            column.Children.Add(signIn);
            return new ScrollViewer { Content = column };
        }

        if (_search?.Subscriptions is { } subscriptions)
            column.Children.Add(SearchButton(_localizer["viewer.subscriptions.all"], subscriptions.OpenAll));

        if (_library.IsLoading)
        {
            column.Children.Add(new TextBlock
            {
                Text = _localizer["duplicates.loading"],
                Foreground = ViewerTheme.Brush("TextMuted", IsDark, HighContrastRole.Text),
            });
            return new ScrollViewer { Content = column };
        }

        if (_library.LoadFailed)
        {
            column.Children.Add(new TextBlock { Text = _localizer["duplicates.error.unknown"], TextWrapping = TextWrapping.Wrap });
            var retry = new Button { Content = _localizer["duplicates.retry"] };
            retry.Click += (_, _) => CrashLog.Observe(_library.LoadAsync(), "retry loading viewer library");
            column.Children.Add(retry);
            return new ScrollViewer { Content = column };
        }

        if (_library.ActiveCleanup is { } cleanup)
        {
            column.Children.Add(BuildCleanupPanel(cleanup));
        }

        if (_library.Collections.Count == 0)
        {
            column.Children.Add(new TextBlock
            {
                Text = _localizer["duplicates.library.empty"],
                Foreground = ViewerTheme.Brush("TextMuted", IsDark, HighContrastRole.Text),
            });
            return new ScrollViewer { Content = column };
        }

        foreach (var col in _library.Collections)
        {
            column.Children.Add(BuildCollectionRow(col));
        }

        return new ScrollViewer { Content = column };
    }

    private async Task LoadLibraryForRouteAsync(Route.Library route)
    {
        await _library.LoadAsync();
        if (!string.IsNullOrEmpty(route.OpenCollectionId) && _library.CanRemoveDuplicates)
        {
            var match = _library.Collections.FirstOrDefault(c => c.Id == route.OpenCollectionId);
            if (match != null) await OpenLibraryCleanupAsync(match);
        }
        Render();
    }

    private async Task OpenLibraryCleanupAsync(ViewerLibraryCollection col)
    {
        var vm = await _library.OpenCleanupAsync(col, col.TitleFor(_localizer.Language));
        if (vm != null)
        {
            vm.Confirm = (key, args) => AskLibraryConfirmAsync(key, args);
            vm.PropertyChanged += (_, _) =>
            {
                if (_navigator.Current is Route.Library) Render();
            };
            Render();
        }
    }

    private async Task<bool> AskLibraryConfirmAsync(string key, object[] args)
    {
        if (_root.XamlRoot is not { } root) return false;
        var heading = DuplicateText.ConfirmHeading(_localizer, key, args);
        var dialog = new ContentDialog
        {
            FlowDirection = _localizer.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Title = heading,
            Content = new TextBlock { Text = _localizer[key], TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = _localizer[key + ".ok"],
            CloseButtonText = _localizer["common.cancel"],
            DefaultButton = ContentDialogButton.Close,
        };
        return await DialogAvailability.ShowAsync(dialog, root) == ContentDialogResult.Primary;
    }

    private FrameworkElement BuildCollectionRow(ViewerLibraryCollection col)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = col.CollectionType == DuplicatePlaylistCollectionType.WatchLater
            ? _localizer["duplicates.library.watchLater"]
            : col.TitleFor(_localizer.Language);

        var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = Localizer.Isolate(titleText),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.DetectFromContent,
        });
        info.Children.Add(new TextBlock
        {
            Text = DuplicateText.VideosCount(_localizer, col.VideoCount),
            Foreground = ViewerTheme.Brush("TextMuted", IsDark, HighContrastRole.Text),
        });
        var openCollection = new Button { Content = info, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        openCollection.Click += (_, _) => _navigator.Push(col.CollectionType == DuplicatePlaylistCollectionType.WatchLater
            ? new Route.Collection(AlUmmahNow.CoreBridge.ViewerCollection.WatchLater) : new Route.Playlist(col.Id));
        grid.Children.Add(openCollection);

        if (_library.CanRemoveDuplicates)
        {
            var btn = new Button { Content = _localizer["duplicates.removeDuplicates"], VerticalAlignment = VerticalAlignment.Center };
            AutomationName(btn, _localizer["duplicates.removeDuplicates"] + ": " + titleText);
            AutomationProperties.SetAutomationId(btn, "LibraryRemoveDuplicates-" + col.Id);
            btn.Click += (_, _) => CrashLog.Observe(OpenLibraryCleanupAsync(col), "open library cleanup");
            Grid.SetColumn(btn, 1);
            grid.Children.Add(btn);
        }

        return Updates.Card(grid);
    }

    private FrameworkElement BuildCleanupPanel(PlaylistDuplicatesViewModel vm)
    {
        var body = new StackPanel { Spacing = 10 };
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var heading = new TextBlock
        {
            Text = _localizer.Join(vm.Title, _localizer["duplicates.playlist.heading"]),
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        head.Children.Add(heading);

        var close = new Button { Content = _localizer["duplicates.close"] };
        close.Click += (_, _) =>
        {
            _library.CloseCleanup();
            Render();
        };
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        body.Children.Add(head);

        foreach (var job in vm.ActiveJobs)
        {
            body.Children.Add(new TextBlock
            {
                Text = _localizer.Join(DuplicateText.JobKind(_localizer, job.Kind), DuplicateText.JobStatus(_localizer, job)),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (vm.FailedJob is { } failed)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = _localizer.Join(DuplicateText.JobKind(_localizer, failed.Kind), DuplicateText.JobStatus(_localizer, failed)),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (vm.CanRetryFailedJob)
            {
                var retry = new Button { Content = _localizer["duplicates.retry"] };
                retry.Click += (_, _) => CrashLog.Observe(vm.RetryFailedJobAsync(), "retry library cleanup");
                row.Children.Add(retry);
            }
            body.Children.Add(row);
        }

        if (vm.ErrorKey is { } errKey)
        {
            body.Children.Add(new TextBlock { Text = _localizer[errKey], TextWrapping = TextWrapping.Wrap });
        }

        if (vm.IsLoading)
        {
            body.Children.Add(new TextBlock
            {
                Text = _localizer["duplicates.loading"],
                Foreground = ViewerTheme.Brush("TextMuted", IsDark, HighContrastRole.Text),
            });
        }
        else if (vm.IsEmpty)
        {
            body.Children.Add(new TextBlock
            {
                Text = _localizer["duplicates.emptyEntries"],
                Foreground = ViewerTheme.Brush("TextMuted", IsDark, HighContrastRole.Text),
            });
        }
        else
        {
            foreach (var group in vm.Groups)
            {
                var gbox = new StackPanel { Spacing = 6 };
                var gtitle = group.Available && group.Video != null
                    ? group.Video.TitleFor(_localizer.Language)
                    : _localizer["duplicates.playlist.unavailableVideo"];
                gbox.Children.Add(new TextBlock
                {
                    Text = Localizer.Isolate(gtitle),
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.DetectFromContent,
                });

                var keeperId = vm.KeeperOf(group.VideoId);
                foreach (var entry in group.Entries)
                {
                    var erow = new Grid { ColumnSpacing = 8 };
                    erow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    erow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var isKeeper = entry.Id == keeperId;
                    var pos = _localizer.Format("duplicates.playlist.position", entry.Position);
                    var added = entry.AddedAt is DateTimeOffset at
                        ? _localizer.Format("duplicates.playlist.addedAt", _localizer.Date(at))
                        : _localizer["duplicates.compare.unavailable"];
                    var info = new TextBlock
                    {
                        Text = _localizer.Join(pos, added),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextWrapping = TextWrapping.Wrap,
                    };
                    if (!isKeeper) info.Foreground = ViewerTheme.Brush("TextMuted", IsDark, HighContrastRole.Text);
                    erow.Children.Add(info);

                    var ctrls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    if (isKeeper)
                    {
                        var keptRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                        keptRow.Children.Add(new FontIcon
                        {
                            Glyph = "\uE73E",
                            FontSize = 12,
                            Foreground = ViewerTheme.Brush("Primary", IsDark, HighContrastRole.HighlightText),
                            VerticalAlignment = VerticalAlignment.Center,
                        });
                        keptRow.Children.Add(new TextBlock
                        {
                            Text = _localizer["duplicates.playlist.keptEntry"],
                            FontSize = 12,
                            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                            Foreground = ViewerTheme.Brush("Primary", IsDark, HighContrastRole.HighlightText),
                            VerticalAlignment = VerticalAlignment.Center,
                        });
                        var badge = new Border
                        {
                            CornerRadius = new CornerRadius(12),
                            Padding = new Thickness(10, 4, 10, 4),
                            BorderThickness = new Thickness(0),
                            Background = SystemBrushes.Brush(ViewerTheme.AccentAt(44), HighContrastRole.Highlight),
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = keptRow,
                        };
                        AutomationName(badge, _localizer["duplicates.playlist.keptEntry"]);
                        ctrls.Children.Add(badge);
                    }
                    else
                    {
                        var keepBtn = new Button { Content = _localizer["duplicates.playlist.keepEntry"] };
                        AutomationName(keepBtn, _localizer["duplicates.playlist.keepEntry"] + ": " + pos);
                        keepBtn.Click += (_, _) => vm.SetKeeper(group.VideoId, entry.Id);
                        ctrls.Children.Add(keepBtn);

                        var check = new CheckBox
                        {
                            Content = _localizer["duplicates.playlist.removeEntry"],
                            IsChecked = vm.IsSelectedForRemoval(group.VideoId, entry.Id),
                            MinWidth = 0,
                        };
                        AutomationName(check, _localizer["duplicates.playlist.removeEntry"] + ": " + pos);
                        check.Click += (_, _) => vm.ToggleRemove(group.VideoId, entry.Id);
                        ctrls.Children.Add(check);
                    }

                    Grid.SetColumn(ctrls, 1);
                    erow.Children.Add(ctrls);
                    gbox.Children.Add(erow);
                }

                body.Children.Add(gbox);
            }

            var remove = new Button
            {
                Content = vm.SelectedRemovalCount > 0
                    ? _localizer["duplicates.removeDuplicates"] + " (" + _localizer.Number(vm.SelectedRemovalCount) + ")"
                    : _localizer["duplicates.removeDuplicates"],
                IsEnabled = vm.CanRemove,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            AutomationName(remove, _localizer["duplicates.removeDuplicates"]);
            AutomationProperties.SetAutomationId(remove, "LibraryDuplicatesConfirmRemove");
            remove.Click += (_, _) => CrashLog.Observe(vm.RemoveSelectedAsync(), "remove library duplicates");
            body.Children.Add(remove);
        }

        return Updates.Card(body);
    }
}
