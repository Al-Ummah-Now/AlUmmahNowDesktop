using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.Credits;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Live;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;

namespace AlUmmahNow.TizenTv
{
    /// <summary>10-foot viewer: absolute layout at 1920x1080, mirrored by hand for RTL, D-pad driven.</summary>
    public sealed partial class TvApp : NUIApplication
    {
        private const int ScreenWidth = 1920, Margin = 96, CardWidth = 400, CardHeight = 225, CardGap = 32, RowHeight = 400, TopInset = 120;

        private static readonly Color Night = Of(AppBrand.Background);
        private static readonly Color Lantern = Of(AppBrand.TvAccent);
        private static readonly Color Text = new Color(247f / 255, 241f / 255, 232f / 255, 1);

        /// <summary>A brand's "#RRGGBB".</summary>
        private static Color Of(string hex)
        {
            var v = Convert.ToInt32(hex.Substring(1), 16);
            return new Color(((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f, 1);
        }

        private Localizer _localizer = null!;
        private Navigator _navigator = null!;
        private HomeViewModel _home = null!;
        private TizenMediaPlayer _player = null!;
        private HttpCatalogClient _catalog = null!;
        private PageRenderer _page = null!;
        private WatchViewModel? _watch;
        private TvFocusGrid? _grid;
        private View? _root;
        private View? _rows;
        private int _rowHeight = RowHeight;
        private readonly List<List<View>> _cards = new List<List<View>>();
        private TextLabel? _caption;
        private TextLabel? _time;

        protected override async void OnCreate()
        {
            base.OnCreate();
            var window = Window.Instance;
            window.BackgroundColor = Color.Transparent;
            window.KeyEvent += OnKey;

            _store = new SettingsStore(System.IO.Path.Combine(DirectoryInfo.Data, "settings.json"));
            _settings = _store.Load();
            _localizer = new Localizer { PrimaryLanguage = TvLanguage };
            _localizer.Language = _localizer.ResolveLanguage(_settings.Language);
            LocaleChanged += (_, args) =>
            {
                _localizer.PrimaryLanguage = () => args.Locale;
                _localizer.Language = _localizer.ResolveLanguage(_settings.Language);
            };
            var http = new HttpClient(new ViewerLanguageHandler(_localizer)) { Timeout = TimeSpan.FromSeconds(30) };
            _catalog = new HttpCatalogClient(http, AppEnvironment.BuildDefault.VideosApi);
            _navigator = new Navigator();
            var api = AppEnvironment.BuildDefault.VideosApi;
            _search = new ViewerSearchViewModel(new HttpViewerSearchClient(_catalog, api, http), _settings, _store,
                _navigator, _localizer, AppEnvironment.BuildDefault.Site, new TvBrowser());
            _navigation = new ViewerNavigationViewModel(_navigator, _search, new HttpEventsClient(http, api));
            _home = new HomeViewModel(_catalog, _localizer, _navigator,
                categoriesHidden: new CategoriesSwitch(_catalog.AreCategoriesHiddenAsync, _settings, _store).AreHiddenAsync);
            _live = new HttpLiveClient(http, AppEnvironment.BuildDefault.VideosApi, ct => Task.FromResult<string?>(null));
            _liveList = new LiveListViewModel(_live, _localizer, _navigator);
            _player = new TizenMediaPlayer(SynchronizationContext.Current!, window);
            _page = new PageRenderer(Build);
            _livePage = new LivePage(_page, id => new LiveWatchViewModel(id, _live, _catalog, _player, new NullMediaSession(), _localizer));
            _navigator.Changed += (s, e) =>
            {
                ResetSearch();
                Render();
                if (_navigator.Current is Route.Home) _ = RefreshLiveAsync();
            };
            _localizer.LanguageChanged += (s, e) => Render();

            Render();
            await Task.WhenAll(_home.LoadAsync(), _liveList.LoadAsync());
            Render();
        }

        private TextLabel Label(string text, float size, int x, int y, int width)
        {
            var label = new TextLabel(text)
            {
                PointSize = size,
                TextColor = Text,
                Size2D = new Size2D(width, (int)(size * 3)),
                Position2D = new Position2D(Mirror(x, width), y),
                HorizontalAlignment = _localizer.IsRtl ? HorizontalAlignment.End : HorizontalAlignment.Begin,
            };
            return label;
        }

        private int Mirror(int x, int width) => _localizer.IsRtl ? ScreenWidth - x - width : x;

        private void Render() => _page.Render();

        private void Build()
        {
            if (_root != null)
            {
                Window.Instance.Remove(_root);
                _root.Dispose();
            }

            _caption = null;
            _time = null;
            _credits = null;
            _creditPanel = null;
            _creditRows.Clear();
            _cards.Clear();
            _rows = null;
            _root = new View { Size2D = new Size2D(ScreenWidth, 1080) };
            Window.Instance.Add(_root);

            if (!(_navigator.Current is Route.Live)) CloseLive();
            if (_navigator.Current is Route.Watch route) RenderWatch(route.VideoId);
            else if (_navigator.Current is Route.Live live) RenderLive(live.StreamId);
            else if (_navigator.Current is Route.Home) RenderHome();
            else RenderMenu();
        }

        private void RenderHome()
        {
            CloseWatch();
            _root!.BackgroundColor = Night;
            _root.Add(Label(_localizer["app.name"], 36, Margin, 12, 820));
            RenderHeader();
            if (_home.State != LoadState.Content)
            {
                var key = _home.State == LoadState.Loading ? "state.loading" : _home.State == LoadState.Error ? "state.error" : "state.empty";
                _root.Add(Label(_localizer[key], 32, Margin, 480, ScreenWidth - (2 * Margin)));
                return;
            }

            // The live row first, while there is something on air or coming
            _rowItems = new List<(string Title, List<(string Title, string? Image, string Stats, ChannelCredit? Credit, Action Open)> Items)>();
            if (_liveList.All.Count > 0)
            {
                _rowItems.Add((_localizer["live.title"], _liveList.All.Select(s => (LiveTitle(s), s.ThumbnailUrl, "", (ChannelCredit?)null, (Action)(() => _liveList.Open(s)))).ToList()));
            }

            foreach (var rail in _home.Rails)
            {
                _rowItems.Add((rail.Title, rail.Items.Select(v => (v.Title, v.ThumbnailUrl, v.Stats, v.Credit, (Action)(() => _home.Open(v)))).ToList()));
            }

            // A credited video has a line more under its title
            _rowHeight = _rowItems.Any(r => r.Items.Any(i => i.Credit != null)) ? RowHeight + 40 : RowHeight;
            _grid = new TvFocusGrid(_rowItems.Select(r => r.Items.Count).ToList());
            _rows = new View { Position2D = new Position2D(0, TopInset), Size2D = new Size2D(ScreenWidth, _rowHeight * _rowItems.Count) };
            _root.Add(_rows);
            for (var r = 0; r < _rowItems.Count; r++)
            {
                _rows.Add(Label(_rowItems[r].Title, 30, Margin, r * _rowHeight, 900));
                var cards = new List<View>();
                for (var c = 0; c < _rowItems[r].Items.Count; c++)
                {
                    var item = _rowItems[r].Items[c];
                    var card = BuildCard(item.Title, item.Image, item.Stats, item.Credit);
                    card.Position2D = new Position2D(Mirror(Margin + (c * (CardWidth + CardGap)), CardWidth), (r * _rowHeight) + 70);
                    _rows.Add(card);
                    cards.Add(card);
                }

                _cards.Add(cards);
            }

            UpdateFocus();
        }

        private View BuildCard(string title, string? thumbnailUrl, string stats, ChannelCredit? credit)
        {
            var view = new View { Size2D = new Size2D(CardWidth, CardHeight + (credit == null ? 100 : 140)) };
            var image = new ImageView { Size2D = new Size2D(CardWidth, CardHeight) };
            if (thumbnailUrl != null) image.ResourceUrl = thumbnailUrl;
            view.Add(image);
            view.Add(new TextLabel(title)
            {
                PointSize = 20,
                TextColor = Text,
                Ellipsis = true,
                Size2D = new Size2D(CardWidth, 50),
                Position2D = new Position2D(0, CardHeight + 12),
                HorizontalAlignment = _localizer.IsRtl ? HorizontalAlignment.End : HorizontalAlignment.Begin,
            });
            if (credit != null) view.Add(CreditNames(credit, 16, CardWidth, 42, CardHeight + 58));
            if (stats.Length > 0)
                view.Add(new TextLabel(stats)
                {
                    PointSize = 16, TextColor = Text, Ellipsis = true,
                    Size2D = new Size2D(CardWidth, 42), Position2D = new Position2D(0, CardHeight + (credit == null ? 58 : 98)),
                    HorizontalAlignment = _localizer.IsRtl ? HorizontalAlignment.End : HorizontalAlignment.Begin
                });
            return view;
        }

        private void UpdateFocus()
        {
            if (_grid == null || _rows == null) return;
            for (var r = 0; r < _cards.Count; r++)
            {
                for (var c = 0; c < _cards[r].Count; c++)
                {
                    var focused = _headerIndex < 0 && r == _grid.Row && c == _grid.Column;
                    _cards[r][c].Scale = focused ? new Vector3(1.08f, 1.08f, 1) : Vector3.One;
                    _cards[r][c].BackgroundColor = focused ? Lantern : Color.Transparent;
                }
            }

            _rows.PositionY = TopInset - (_grid.Row * _rowHeight);
            var shift = Math.Max(0, _grid.Column - 2) * (CardWidth + CardGap);
            for (var c = 0; c < _cards[_grid.Row].Count; c++)
            {
                var x = Margin + (c * (CardWidth + CardGap)) - shift;
                _cards[_grid.Row][c].PositionX = Mirror(x, CardWidth);
            }
        }

        private void RenderWatch(string id)
        {
            _root!.BackgroundColor = Color.Transparent;
            if (_watch == null)
            {
                var vm = _watch = new WatchViewModel(_catalog, _player, new NullMediaSession(), _localizer);
                vm.PropertyChanged += (s, e) =>
                {
                    if (ReferenceEquals(vm, _watch) && _credits == null && vm.Credit is { } credit && _root != null) AddCredit(credit, 32, ScreenWidth - (2 * Margin));
                    SyncWatch();
                };
                _page.After(() =>
                {
                    if (ReferenceEquals(vm, _watch)) _ = vm.LoadAsync(id);
                });
            }

            if (_watch.Credit is { } known) AddCredit(known, 32, ScreenWidth - (2 * Margin));
            _watchStats = Label("", 20, Margin + 650, 1000, 1000);
            _root.Add(_watchStats);
            AddTimedText();
        }

        private void AddTimedText()
        {
            _caption = new TextLabel("")
            {
                PointSize = 34,
                TextColor = Text,
                MultiLine = true,
                HorizontalAlignment = HorizontalAlignment.Center,
                Size2D = new Size2D(ScreenWidth - 200, 180),
                Position2D = new Position2D(100, 800),
            };
            _root!.Add(_caption);
            _time = Label("", 26, Margin, 1000, 600);
            _root.Add(_time);
            SyncWatch();
        }

        private void SyncWatch()
        {
            var watch = _watch ?? LiveWatch?.Watch;
            if (watch == null || _caption == null || _time == null) return;
            if (_watch != null && _watchStats != null) _watchStats.Text = watch.Stats;
            _caption.Text = watch.PlainCaption;
            _time.Text = watch.IsLive ? "" : _localizer.Duration(watch.Position) + " / " + _localizer.Duration(watch.Duration);
        }

        private void CloseWatch()
        {
            _watch?.Dispose();
            _watch = null;
            _watchStats = null;
        }

        private void OnKey(object sender, Window.KeyEventArgs e)
        {
            if (e.Key.State != Key.StateType.Down) return;
            var name = e.Key.KeyPressedName;
            if (CreditKey(name)) return;
            if (LiveWatch != null)
            {
                OnLiveKey(LiveWatch, name);
                return;
            }

            if (_watch != null)
            {
                switch (name)
                {
                    case "Return": case "XF86PlayBack": case "XF86AudioPlay": case "XF86AudioPause": _watch.TogglePlay(); break;
                    case "Right": _watch.SkipByArrow(right: true); break;
                    case "Left": _watch.SkipByArrow(right: false); break;
                    case "XF86Back": case "Escape": _navigator.Back(); break;
                }

                return;
            }

            if (MenuKey(name)) return;
            if (name == "XF86Back" || name == "Escape")
            {
                Exit();
                return;
            }

            if (name == "XF86Red")
            {
                _navigator.Push(new Route.Settings());
                return;
            }

            if (_grid == null) return;
            if (name == "Return")
            {
                _rowItems[_grid.Row].Items[_grid.Column].Open();
                return;
            }

            DpadKey? key = name == "Up" ? DpadKey.Up : name == "Down" ? DpadKey.Down : name == "Left" ? DpadKey.Left : name == "Right" ? DpadKey.Right : (DpadKey?)null;
            if (key is { } k && _grid.Move(k, _localizer.IsRtl)) UpdateFocus();
        }

        private static void Main(string[] args) => new TvApp().Run(args);
    }
}
