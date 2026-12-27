using System;
using System.Collections.Generic;
using System.Threading;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using Tizen.Applications;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;

namespace AlUmmahNow.TizenTv
{
    public sealed partial class TvApp
    {
        private AppSettings _settings = null!;
        private SettingsStore _store = null!;
        private ViewerSearchViewModel _search = null!;
        private ViewerNavigationViewModel _navigation = null!;
        private CancellationTokenSource? _request;
        private ViewerSearchResults? _results;
        private ViewerBrowsePageViewModel? _browse;
        private TextField? _entry;
        private TextLabel? _watchStats;
        private int _headerIndex = -1;
        private int _selection;
        private readonly List<(TextLabel Label, Action Open)> _actions = new();

        private static string? TvLanguage()
        {
            try { return Tizen.System.SystemSettings.LocaleLanguage; }
            catch (Exception e) when (e is UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
            {
                return Localizer.SystemLanguage();
            }
        }

        private sealed class TvBrowser : IBrowserLauncher
        {
            public void Open(Uri uri) => AppControl.SendLaunchRequest(new AppControl
            {
                Operation = AppControlOperations.View, Uri = uri.AbsoluteUri
            });
        }

        private void ResetSearch()
        {
            _request?.Cancel();
            _request?.Dispose();
            _request = null;
            _results = null;
            _browse = null;
            _entry = null;
            _selection = 0;
            _headerIndex = -1;
            _grid = null;
        }

        private void RenderHeader()
        {
            _actions.Clear();
            AddAction(_localizer["viewer.search"], () => _navigator.Push(new Route.Search(new ViewerSearchQuery(""))), 24, 1040, 340);
            AddAction(_localizer["settings.language"], () => _navigator.Push(new Route.Settings()), 24, 1410, 390);
            Highlight(_headerIndex);
        }

        private void AddAction(string title, Action open, int y, int x = Margin, int width = ScreenWidth - (2 * Margin))
        {
            var label = Label(title, 22, x, y, width);
            label.Ellipsis = true;
            label.Name = title;
            _root!.Add(label);
            _actions.Add((label, open));
        }

        private void Highlight(int selected)
        {
            for (var i = 0; i < _actions.Count; i++)
            {
                var label = _actions[i].Label;
                label.BackgroundColor = i == selected ? Lantern : Color.Transparent;
                label.TextColor = i == selected ? Night : Text;
            }
        }

        private void RenderMenu()
        {
            CloseWatch();
            _actions.Clear();
            _root!.BackgroundColor = Night;
            if (_navigator.Current is Route.Settings)
            {
                _root.Add(Label(_localizer["settings.language"], 32, Margin, 50, 1600));
                var labels = _localizer.LanguageLabels();
                for (var i = 0; i < labels.Length; i++)
                {
                    var choice = AppLanguage.Choices[i];
                    AddAction((choice == _settings.Language ? "✓ " : "") + labels[i], () =>
                    {
                        _settings.Language = choice;
                        _store.Save(_settings);
                        _localizer.Language = _localizer.ResolveLanguage(choice);
                        _navigator.Back();
                    }, 180 + (i * 90));
                }
            }
            else if (_navigator.Current is Route.Search route)
            {
                if (route.Query == new ViewerSearchQuery(""))
                {
                    _root.Add(Label(_localizer["viewer.search"], 32, Margin, 50, 1600));
                    _entry = new TextField
                    {
                        Focusable = true, PointSize = 26, MaxLength = 200, TextColor = Text,
                        PlaceholderText = _localizer["viewer.search"], BackgroundColor = Of("#234355"),
                        Position2D = new Position2D(Margin, 175), Size2D = new Size2D(ScreenWidth - 2 * Margin, 96)
                    };
                    _root.Add(_entry);
                    FocusManager.Instance.SetCurrentFocusView(_entry);
                    _entry.GetInputMethodContext().ShowInputPanel();
                    return;
                }
                RenderResults(route);
            }
            else RenderBrowse();
            _selection = Math.Min(_selection, Math.Max(0, _actions.Count - 1));
            Highlight(_selection);
            if (_selection < _actions.Count)
                _root.PositionY = -Math.Max(0, _actions[_selection].Label.PositionY - 910);
        }

        private void RenderResults(Route.Search route)
        {
            if (_results == null)
            {
                _request = new CancellationTokenSource();
                var results = _results = new ViewerSearchResults(_search, route.Query, _request.Token);
                results.Changed += Render;
                _page.After(() => _ = results.LoadAsync());
            }
            var state = _results;
            var y = 140;
            if (state.Empty)
            {
                var heading = Label(_localizer["viewer.search.empty"], 32, Margin, 24, 1650);
                heading.Name = heading.Text;
                _root!.Add(heading);
                if (route.Query.Text.Length > 0)
                {
                    var explanation = Label(_search.NoMatch(route.Query.Text), 22, Margin, y, 1700);
                    explanation.Ellipsis = true;
                    _root.Add(explanation);
                    y += 85;
                }
                if (state.Filtered)
                {
                    AddAction(_localizer["viewer.search.clearFilters"], () => _navigator.Replace(new Route.Search(state.Cleared)), y);
                    y += 85;
                }
                if (state.Channels.Count > 0)
                {
                    _root.Add(Label(_localizer["viewer.explore.channels"], 25, Margin, y, 1600));
                    y += 80;
                    foreach (var channel in state.Channels)
                    {
                        AddAction(channel.Title.For(_localizer.Language), () => _search.Open(channel), y);
                        y += 72;
                    }
                }
                if (state.Topics.Count > 0)
                {
                    _root.Add(Label(_localizer["viewer.explore.categories"], 25, Margin, y, 1600));
                    y += 80;
                    foreach (var topic in state.Topics)
                    {
                        AddAction(topic.Title.For(_localizer.Language), () => state.Discovery.Browse(topic), y);
                        y += 72;
                    }
                }
                return;
            }

            _root!.Add(Label(_localizer["viewer.search.results"], 32, Margin, 24, 1650));
            foreach (var item in state.Items)
            {
                AddAction(_search.Display(item), () => _search.Open(item), y);
                y += 80;
            }
            Status(y, state.Loading, state.Failed, state.HasMore, () => _ = state.LoadAsync());
        }

        private void RenderBrowse()
        {
            if (_browse == null)
            {
                _request = new CancellationTokenSource();
                var route = _navigator.Current is Route.Channel channel ? new Route.Channel(channel.Id, "videos") : _navigator.Current;
                var browse = _browse = new ViewerBrowsePageViewModel(route, _navigator, _search, _navigation, _localizer, _request.Token, _live);
                browse.Changed += Render;
                browse.LiveChanged += Render;
                _page.After(() => _ = browse.LoadAsync());
            }
            var page = _browse;
            _root!.Add(Label(page.Heading, 32, Margin, 24, 1650));
            var y = 140;
            foreach (var card in page.LiveNow)
            {
                AddAction(card.Label, () => page.OpenLive(card), y);
                y += 80;
            }
            foreach (var row in page.Rows)
            {
                if (row.Open != null) AddAction(row.Label, row.Open, y);
                else _root.Add(Label(row.Label, 22, Margin, y, 1650));
                y += 80;
            }
            Status(y, page.Loading, page.Failed, page.HasMore, () => _ = page.LoadAsync());
        }

        private void Status(int y, bool loading, bool failed, bool more, Action load)
        {
            if (loading || failed)
                _root!.Add(Label(_localizer[loading ? "viewer.search.loading" : "viewer.search.error"], 22, Margin, y, 1650));
            if (!loading && (failed || more))
                AddAction(_localizer[failed ? "viewer.search.retry" : "viewer.search.more"], load, y + 80);
        }

        private bool MenuKey(string key)
        {
            if (_navigator.Current is Route.Home)
            {
                if (_headerIndex < 0)
                {
                    if (key != "Up" || (_grid?.Row ?? 0) != 0) return false;
                    _headerIndex = 0;
                }
                else if (key == "Return") { _actions[_headerIndex].Open(); return true; }
                else if (key is "Down" or "Escape" or "XF86Back") _headerIndex = -1;
                else if (key is "Left" or "Right") _headerIndex = (key == "Right") != _localizer.IsRtl ? 1 : 0;
                Highlight(_headerIndex);
                UpdateFocus();
                return true;
            }

            if (key is "Escape" or "XF86Back") return _navigator.Back();
            if (_entry != null)
            {
                if (key == "Return" && !string.IsNullOrWhiteSpace(_entry.Text))
                {
                    var query = _entry.Text.Trim();
                    _entry.GetInputMethodContext().HideInputPanel();
                    FocusManager.Instance.ClearFocus();
                    _navigator.Replace(new Route.Search(new ViewerSearchQuery(query)));
                }
                return true;
            }
            if (key == "Return" && _selection < _actions.Count) _actions[_selection].Open();
            else if (key is "Up" or "Down")
            {
                _selection = Math.Max(0, Math.Min(_actions.Count - 1, _selection + (key == "Up" ? -1 : 1)));
                Render();
            }
            return true;
        }
    }
}
