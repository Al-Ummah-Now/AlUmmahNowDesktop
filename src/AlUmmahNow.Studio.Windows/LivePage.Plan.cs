using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Upload;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// A start on the Live page: the month and time picker of uploads, optional for a stream ("Set a start time") and
/// required for a premiere. The picker is made again when the view model's time changes from elsewhere.
/// </summary>
internal sealed class LiveStartField
{
    private readonly Localizer _l;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<DateTimeOffset?> _get;
    private readonly Action<DateTimeOffset?> _set;
    private readonly CheckBox? _on;
    private readonly StackPanel _holder = new() { Spacing = 4 };
    private SchedulePick? _pick;
    private SchedulePicker? _picker;
    private bool _syncing;

    public LiveStartField(Localizer l, Func<DateTimeOffset> now, bool optional, string id, Func<DateTimeOffset?> get, Action<DateTimeOffset?> set)
    {
        _l = l;
        _now = now;
        _get = get;
        _set = set;
        Root.Children.Add(new TextBlock { Text = l[optional ? "studio.live.startOptional" : "studio.live.start"], Foreground = LanternGlass.Res("StudioTextBrush") });
        if (optional)
        {
            _on = new CheckBox { Content = l["studio.live.startSet"] };
            AutomationProperties.SetAutomationId(_on, id + "On");
            _on.Checked += (_, _) => { if (!_syncing) _set(_get() ?? SchedulePick.TomorrowMorning(_now())); };
            _on.Unchecked += (_, _) => { if (!_syncing) _set(null); };
            Root.Children.Add(_on);
        }

        Root.Children.Add(_holder);
        Root.Children.Add(new TextBlock { Text = l["studio.live.startHelp"], Foreground = LanternGlass.Res("StudioMutedBrush"), TextWrapping = TextWrapping.Wrap });
    }

    public StackPanel Root { get; } = new() { Spacing = 6 };

    public void Render()
    {
        var value = _get();
        _syncing = true;
        if (_on != null) _on.IsChecked = value != null;
        _syncing = false;
        var shown = value ?? (_on == null ? SchedulePick.TomorrowMorning(_now()) : null);
        _holder.Visibility = shown != null ? Visibility.Visible : Visibility.Collapsed;
        if (shown is not { } at) return;
        if (_pick == null || _pick.Value != at)
        {
            _holder.Children.Clear();
            var pick = new SchedulePick(_l, at, _now);
            _pick = pick;
            _picker = new SchedulePicker(_l, pick, () => _set(pick.Value));
            _holder.Children.Add(_picker.Root);
            // A premiere's start is shown before it is chosen: it is the one that is planned
            if (value == null) _set(at);
        }

        _picker?.Render();
    }
}

/// <summary>What a stream's team sets on it (web LiveOptionsFields): its event tag and, when chat is on, its chat.</summary>
internal sealed class LiveOptionsUi
{
    private static readonly int[] SlowModes = StudioLiveChatSettings.AllowedSlowModes.ToArray();
    private static readonly string[] AiHolds = StudioLiveChatSettings.AllowedAiHolds.ToArray();
    private readonly Func<string?> _event;
    private readonly Func<StudioLiveChatSettings>? _chat;
    private readonly ComboBox _eventCombo;
    private readonly StackPanel _chatBox = new() { Spacing = 8 };
    private readonly StackPanel _allowedOnly = new() { Spacing = 8 };
    private readonly CheckBox _allow;
    private readonly CheckBox _replay;
    private readonly CheckBox _subscribers;
    private readonly ComboBox _slow;
    private readonly ComboBox _hold;
    private bool _syncing;

    public LiveOptionsUi(Localizer l, string id, Func<string?> eventType, Action<string?> setEvent, Func<StudioLiveChatSettings>? chat, Action<Action<StudioLiveChatSettings>>? editChat)
    {
        _event = eventType;
        _chat = chat;
        string H(string key) => l[key].Replace("_", "", StringComparison.Ordinal);
        _eventCombo = new ComboBox
        {
            Header = l["studio.live.eventType"],
            ItemsSource = new[] { l["studio.live.eventNone"] }.Concat(StudioLiveEvents.Types.Select(t => l[LivePlan.EventKey(t)])).ToList(),
            MinWidth = 220,
        };
        AutomationProperties.SetName(_eventCombo, l["studio.live.eventType"]);
        AutomationProperties.SetAutomationId(_eventCombo, id + "Event");
        _eventCombo.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            var i = _eventCombo.SelectedIndex;
            setEvent(i <= 0 || i > StudioLiveEvents.Types.Count ? null : StudioLiveEvents.Types[i - 1]);
        };
        Root.Children.Add(_eventCombo);

        _allow = Check(l["studio.live.chat.allowChat"], id + "AllowChat", (s, on) => s.AllowChat = on, editChat);
        _replay = Check(l["studio.live.chat.chatReplay"], id + "ChatReplay", (s, on) => s.ChatReplay = on, editChat);
        _subscribers = Check(l["studio.live.chat.subscribersOnly"], id + "SubscribersOnly", (s, on) => s.SubscribersOnly = on, editChat);
        _slow = new ComboBox
        {
            Header = H("studio.live.chat.slowMode"),
            ItemsSource = SlowModes.Select(sec => sec == 0 ? l["studio.live.chat.slowModeOff"] : l.Format("studio.live.chat.slowModeEvery", l.Number(sec))).ToList(),
            MinWidth = 220,
        };
        AutomationProperties.SetName(_slow, H("studio.live.chat.slowMode"));
        _slow.SelectionChanged += (_, _) =>
        {
            var i = _slow.SelectedIndex;
            if (!_syncing && i >= 0 && i < SlowModes.Length) editChat?.Invoke(s => s.SlowModeSeconds = SlowModes[i]);
        };
        _hold = new ComboBox
        {
            Header = H("studio.live.chat.aiHold"),
            ItemsSource = AiHolds.Select(h => l["studio.live.chat.aiHold." + h]).ToList(),
            MinWidth = 220,
        };
        AutomationProperties.SetName(_hold, H("studio.live.chat.aiHold"));
        _hold.SelectionChanged += (_, _) =>
        {
            var i = _hold.SelectedIndex;
            if (!_syncing && i >= 0 && i < AiHolds.Length) editChat?.Invoke(s => s.AiHold = AiHolds[i]);
        };
        var heading = new TextBlock { Text = l["studio.live.chatOptions"], Foreground = LanternGlass.Res("StudioTextBrush"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        _chatBox.Children.Add(heading);
        _chatBox.Children.Add(_allow);
        _chatBox.Children.Add(_replay);
        _allowedOnly.Children.Add(_subscribers);
        _allowedOnly.Children.Add(_slow);
        _allowedOnly.Children.Add(_hold);
        _chatBox.Children.Add(_allowedOnly);
        if (chat != null) Root.Children.Add(_chatBox);
    }

    public StackPanel Root { get; } = new() { Spacing = 10 };

    private CheckBox Check(string label, string id, Action<StudioLiveChatSettings, bool> set, Action<Action<StudioLiveChatSettings>>? edit)
    {
        var check = new CheckBox { Content = label };
        AutomationProperties.SetAutomationId(check, id);
        check.Checked += (_, _) => { if (!_syncing) edit?.Invoke(s => set(s, true)); };
        check.Unchecked += (_, _) => { if (!_syncing) edit?.Invoke(s => set(s, false)); };
        return check;
    }

    public void Render(LiveOffers offers)
    {
        _syncing = true;
        try
        {
            _eventCombo.Visibility = offers.Events ? Visibility.Visible : Visibility.Collapsed;
            var type = _event();
            _eventCombo.SelectedIndex = type == null ? 0 : StudioLiveEvents.Types.ToList().IndexOf(type) + 1;
            _chatBox.Visibility = offers.Chat && _chat != null ? Visibility.Visible : Visibility.Collapsed;
            if (_chat?.Invoke() is { } c)
            {
                _allow.IsChecked = c.AllowChat;
                _replay.IsChecked = c.ChatReplay;
                _subscribers.IsChecked = c.SubscribersOnly;
                _slow.SelectedIndex = Math.Max(0, Array.IndexOf(SlowModes, c.SlowModeSeconds));
                _hold.SelectedIndex = Math.Max(0, Array.IndexOf(AiHolds, c.AiHold));
                _allowedOnly.Visibility = c.AllowChat ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally
        {
            _syncing = false;
        }
    }
}

/// <summary>
/// Planning on the Live page (web LiveTab, PremiereForm, PremiereManage, LiveSettings): the choice of what to create,
/// the stream form's start and options, the premiere form, and the open premiere's and stream's own cards.
/// </summary>
internal sealed partial class LivePage
{
    private ToggleButton _kindStream = null!;
    private ToggleButton _kindPremiere = null!;
    private StackPanel _kindChoice = null!;
    private StackPanel _streamExtras = null!;
    private LiveStartField _streamStart = null!;
    private LiveOptionsUi _streamOptions = null!;
    private FrameworkElement _premiereCard = null!;
    private TextBlock _chosen = null!;
    private TextBlock _premiereTitleProblem = null!;
    private Grid _chosenRow = null!;
    private TextBox _videoSearch = null!;
    private StackPanel _pickBox = null!;
    private readonly StackPanel _candidates = new() { Spacing = 6 };
    private TextBlock _noCandidates = null!;
    private TextBox _premiereTitle = null!;
    private LiveStartField _premiereStart = null!;
    private LiveOptionsUi _premiereOptions = null!;
    private TextBlock _premiereError = null!;
    private Button _schedule = null!;
    private FrameworkElement _manageCard = null!;
    private TextBlock _manageTitle = null!;
    private TextBlock _manageStatus = null!;
    private TextBlock _reminded = null!;
    private TextBlock _manageNotice = null!;
    private Button _startNow = null!;
    private Button _swap = null!;
    private Button _cancelPremiere = null!;
    private Button _endPremiere = null!;
    private Button _watchPage = null!;
    private Button _openVideo = null!;
    private readonly StackPanel _swapBox = new() { Spacing = 6 };
    private FrameworkElement _settingsCard = null!;
    private StackPanel _settingsStartBox = null!;
    private LiveStartField _settingsStart = null!;
    private LiveOptionsUi _settingsOptions = null!;
    private TextBlock _planSettingsNotice = null!;
    private Button _saveSettings = null!;
    private string _candidatesShown = "\0";

    /// <summary>The kind choice, the stream form's extras and the premiere form; called before the create card is made.</summary>
    private void BuildPlanForms(Localizer l)
    {
        _kindStream = new ToggleButton { Content = l["studio.live.kindStream"] };
        _kindPremiere = new ToggleButton { Content = l["studio.live.newPremiere"] };
        AutomationProperties.SetAutomationId(_kindStream, "LiveKindStream");
        AutomationProperties.SetAutomationId(_kindPremiere, "LiveKindPremiere");
        _kindStream.Click += (_, _) => _vm.DraftIsPremiere = false;
        _kindPremiere.Click += (_, _) =>
        {
            _vm.DraftIsPremiere = true;
            if (_vm.PremiereCandidates.Count == 0) Ui.Observe(_vm.FindPremiereVideosAsync(""), "FindPremiereVideosAsync");
        };
        _kindChoice = Ui.Row(8);
        _kindChoice.Children.Add(_kindStream);
        _kindChoice.Children.Add(_kindPremiere);
        AutomationProperties.SetName(_kindChoice, l["studio.live.kindLabel"]);

        _streamExtras = new StackPanel { Spacing = 10 };
        _streamStart = new LiveStartField(l, () => _vm.Now, optional: true, "LiveDraftStart", () => _vm.DraftStart, v => _vm.DraftStart = v);
        _streamOptions = new LiveOptionsUi(l, "LiveDraft", () => _vm.DraftEventType, v => _vm.DraftEventType = v, () => _vm.DraftChat, _vm.SetDraftChat);
        _streamExtras.Children.Add(_streamStart.Root);
        _streamExtras.Children.Add(_streamOptions.Root);

        var premiere = new StackPanel { Spacing = 10 };
        premiere.Children.Add(CardHeading(l["studio.live.newPremiere"]));
        premiere.Children.Add(MutedLine(l["studio.live.premiereHelp"]));
        premiere.Children.Add(BoldLine(l["studio.live.video"]));
        _chosen = Ui.Clamp(BodyLine());
        _chosenRow = new Grid { ColumnSpacing = 8 };
        _chosenRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _chosenRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _chosenRow.Children.Add(_chosen);
        var change = Ui.Button(l["studio.live.videoChange"], _vm.ChangePremiereVideo, id: "LivePremiereChange");
        Grid.SetColumn(change, 1);
        _chosenRow.Children.Add(change);
        premiere.Children.Add(_chosenRow);
        _videoSearch = new TextBox { PlaceholderText = l["studio.live.videoPick"] };
        AutomationProperties.SetName(_videoSearch, l["studio.live.videoSearch"]);
        AutomationProperties.SetAutomationId(_videoSearch, "LivePremiereSearch");
        _videoSearch.TextChanged += (_, _) => { if (!_syncing) Ui.Observe(_vm.FindPremiereVideosAsync(_videoSearch.Text), "FindPremiereVideosAsync"); };
        _pickBox = new StackPanel { Spacing = 6 };
        _pickBox.Children.Add(_videoSearch);
        _noCandidates = MutedLine(l["studio.live.videoEmpty"]);
        _pickBox.Children.Add(_noCandidates);
        _pickBox.Children.Add(_candidates);
        premiere.Children.Add(_pickBox);
        _premiereTitle = new TextBox
        {
            Header = l["studio.live.title"].Replace("_", "", StringComparison.Ordinal),
            TextReadingOrder = TextReadingOrder.DetectFromContent,
            TextAlignment = TextAlignment.DetectFromContent,
        };
        AutomationProperties.SetAutomationId(_premiereTitle, "LivePremiereTitle");
        _premiereTitle.TextChanged += (_, _) => 
        {
            if (!_syncing) _vm.PremiereTitle = _premiereTitle.Text;
            RenderPremiereTitleProblem();
        };
        premiere.Children.Add(_premiereTitle);
        _premiereTitleProblem = Ui.TitleProblem(l, "");
        premiere.Children.Add(_premiereTitleProblem);
        _premiereStart = new LiveStartField(l, () => _vm.Now, optional: false, "LivePremiereStart", () => _vm.DraftStart, v => _vm.DraftStart = v);
        premiere.Children.Add(_premiereStart.Root);
        _premiereOptions = new LiveOptionsUi(l, "LivePremiere", () => _vm.DraftEventType, v => _vm.DraftEventType = v, () => _vm.DraftChat, _vm.SetDraftChat);
        premiere.Children.Add(_premiereOptions.Root);
        _premiereError = DangerLine();
        premiere.Children.Add(_premiereError);
        _schedule = Ui.Button(l["studio.live.schedule"], () => _vm.SchedulePremiereAsync(), accent: true, id: "LivePremiereSchedule");
        _premiereCard = LanternGlass.Card(premiere, _schedule);
    }

    /// <summary>The open premiere's card and the open stream's settings; added after the list of streams.</summary>
    private void BuildPlanCards(Localizer l)
    {
        var manage = new StackPanel { Spacing = 8 };
        manage.Children.Add(CardHeading(l["studio.live.premiereManage"]));
        _manageTitle = Ui.Clamp(BoldLine());
        _manageStatus = BodyLine();
        _reminded = MutedLine();
        _manageNotice = AccentLine();
        manage.Children.Add(_manageTitle);
        manage.Children.Add(_manageStatus);
        manage.Children.Add(_reminded);
        manage.Children.Add(_manageNotice);
        _startNow = Ui.Button(l["studio.live.startNow"], () => _vm.StartPremiereNowAsync(), accent: true, id: "LivePremiereStartNow");
        _swap = Ui.Button(l["studio.live.swap"], _vm.ToggleSwap, id: "LivePremiereSwap");
        _cancelPremiere = Ui.Button(l["studio.live.cancelPremiere"], () => _vm.CancelPremiereAsync(), id: "LivePremiereCancel");
        _endPremiere = Ui.Button(l["studio.live.endPremiere"], () => _vm.EndPremiereAsync(), id: "LivePremiereEnd");
        _watchPage = Ui.Button(l["studio.live.watchPage"], () => { if (_vm.SelectedStream is { } s) _vm.OpenWatch(s); }, id: "LivePremiereWatch");
        _openVideo = Ui.Button(l["studio.live.videoOpen"], () => { if (_vm.SelectedStream?.PremiereVideoId is { } id) _vm.OpenVideo?.Invoke(id); }, id: "LivePremiereVideo");
        var wrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var b in new[] { _startNow, _swap, _cancelPremiere, _endPremiere, _watchPage, _openVideo }) wrap.Children.Add(b);
        manage.Children.Add(new ScrollViewer { Content = wrap, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled });
        manage.Children.Add(_swapBox);
        _manageCard = LanternGlass.Card(manage);

        var settings = new StackPanel { Spacing = 10 };
        settings.Children.Add(CardHeading(l["studio.live.settings"]));
        _settingsStart = new LiveStartField(l, () => _vm.Now, optional: true, "LiveSettingsStart", () => _vm.SettingsStart, v => _vm.SettingsStart = v);
        _settingsStartBox = new StackPanel();
        _settingsStartBox.Children.Add(_settingsStart.Root);
        settings.Children.Add(_settingsStartBox);
        _settingsOptions = new LiveOptionsUi(l, "LiveSettings", () => _vm.SettingsEventType, v => _vm.SettingsEventType = v, null, null);
        settings.Children.Add(_settingsOptions.Root);
        _planSettingsNotice = AccentLine();
        settings.Children.Add(_planSettingsNotice);
        _saveSettings = Ui.Button(l["studio.live.save"], () => _vm.SaveSettingsAsync(), id: "LiveSettingsSave");
        _settingsCard = LanternGlass.Card(settings, _saveSettings);
    }

    private static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    private void RenderPlan()
    {
        var offers = _vm.Offers;
        var was = _syncing;
        _syncing = true;
        try
        {
            _kindChoice.Visibility = Shown(_vm.ShowsKindChoice);
            _kindStream.IsChecked = !_vm.DraftIsPremiere;
            _kindPremiere.IsChecked = _vm.DraftIsPremiere;

            _streamExtras.Visibility = Shown(_vm.ShowsStreamForm);
            if (_vm.ShowsStreamForm)
            {
                _streamStart.Root.Visibility = Shown(offers.Schedule);
                if (offers.Schedule) _streamStart.Render();
                _streamOptions.Render(offers);
            }

            _premiereCard.Visibility = Shown(_vm.ShowsPremiereForm);
            if (_vm.ShowsPremiereForm) RenderPremiereForm(offers);
            RenderManage();
            RenderPlanSettings(offers);
        }
        finally
        {
            _syncing = was;
        }
    }

    private void RenderPremiereForm(LiveOffers offers)
    {
        var video = _vm.PremiereVideo;
        _chosenRow.Visibility = Shown(video != null);
        _chosen.Text = video?.TitleFor(_l.Language) ?? "";
        _pickBox.Visibility = Shown(video == null);
        _premiereTitle.Visibility = Shown(video != null);
        if (_premiereTitle.Text != _vm.PremiereTitle) _premiereTitle.Text = _vm.PremiereTitle;
        if (video == null) RenderCandidates(_candidates, v => _vm.ChoosePremiereVideo(v, _l.Language));
        _noCandidates.Visibility = Shown(video == null && !_vm.IsFindingVideos && _vm.PremiereCandidates.Count == 0);
        _premiereStart.Render();
        _premiereOptions.Render(offers);
        _premiereError.Text = _vm.PremiereErrorKey is { } e ? AlUmmahNow.Studio.Videos.VideoTitleText.Show(_l, e) : "";
        _premiereError.Visibility = Shown(_vm.PremiereErrorKey != null);
        _schedule.Content = _l[_vm.IsSchedulingPremiere ? "studio.live.scheduling" : "studio.live.schedule"];
        RenderPremiereTitleProblem();
    }

    private void RenderPremiereTitleProblem()
    {
        var problem = _vm.PremiereVideo == null ? null : AlUmmahNow.Studio.Videos.VideoTitleText.Problem(_l, _premiereTitle.Text);
        Ui.Status(_premiereTitleProblem, problem);
        if (_schedule != null) _schedule.IsEnabled = !_vm.IsSchedulingPremiere && problem == null;
    }

    private void RenderCandidates(StackPanel box, Action<StudioVideo> choose)
    {
        var key = string.Join("\n", _vm.PremiereCandidates.Select(v => v.Id)) + "|" + box.GetHashCode();
        if (key == _candidatesShown) return;
        _candidatesShown = key;
        box.Children.Clear();
        foreach (var video in _vm.PremiereCandidates)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (video.ThumbnailUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "file")
            {
                var picture = LanternGlass.Picture(new BitmapImage(uri) { DecodePixelWidth = 192 }, new CornerRadius(6));
                picture.Width = 96;
                picture.Height = 54;
                row.Children.Add(picture);
            }

            var title = video.TitleFor(_l.Language);
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Ui.Clamp(BodyLine(title)));
            if (video.DurationSeconds is { } secs) text.Children.Add(MutedLine(_l.Duration(TimeSpan.FromSeconds(secs))));
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var pick = video;
            var button = Ui.Button(_l["studio.live.videoChoose"], () => choose(pick), name: _l.Format("studio.live.videoChooseName", title), id: "LivePremierePick_" + video.Id);
            button.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(button, 2);
            row.Children.Add(button);
            box.Children.Add(row);
        }
    }

    private void RenderManage()
    {
        var s = _vm.SelectedStream;
        var shown = _vm.CanManage && _vm.SelectedIsPremiere && s != null;
        _manageCard.Visibility = Shown(shown);
        if (!shown || s == null) return;
        _manageTitle.Text = s.Title;
        _manageStatus.Text = _vm.PremiereStatus(_l) ?? "";
        _reminded.Text = _vm.RemindedLine(_l) ?? "";
        _reminded.Visibility = Shown(_reminded.Text.Length > 0);
        _manageNotice.Text = _vm.PremiereNoticeKey is { } n ? _l[n] : "";
        _manageNotice.Foreground = LanternGlass.Res(_vm.PremiereNoticeIsError ? "StudioDangerBrush" : "StudioLinkBrush");
        _manageNotice.Visibility = Shown(_vm.PremiereNoticeKey != null);
        var scheduled = s.Status == StudioLiveStatus.Scheduled;
        _startNow.Visibility = Shown(scheduled);
        _swap.Visibility = Shown(scheduled);
        _cancelPremiere.Visibility = Shown(scheduled);
        _endPremiere.Visibility = Shown(s.Status == StudioLiveStatus.Live);
        _watchPage.Visibility = Shown(s.Status != StudioLiveStatus.Cancelled);
        _openVideo.Visibility = Shown(s.PremiereVideoId != null && _vm.OpenVideo != null);
        foreach (var b in new[] { _startNow, _swap, _cancelPremiere, _endPremiere }) b.IsEnabled = !_vm.IsChangingPremiere;
        _swapBox.Visibility = Shown(_vm.IsSwapping && scheduled);
        if (_vm.IsSwapping) RenderCandidates(_swapBox, v => Ui.Observe(_vm.SwapPremiereAsync(v), "SwapPremiereAsync"));
    }

    private void RenderPlanSettings(LiveOffers offers)
    {
        _settingsCard.Visibility = Shown(_vm.ShowsSettings);
        if (!_vm.ShowsSettings) return;
        _settingsStartBox.Visibility = Shown(_vm.SettingsTimed);
        if (_vm.SettingsTimed) _settingsStart.Render();
        _settingsOptions.Render(offers);
        _planSettingsNotice.Text = _vm.SettingsNoticeKey is { } n ? _l[n] : "";
        _planSettingsNotice.Foreground = LanternGlass.Res(_vm.SettingsNoticeIsError ? "StudioDangerBrush" : "StudioLinkBrush");
        _planSettingsNotice.Visibility = Shown(_vm.SettingsNoticeKey != null);
        _saveSettings.Content = _l[_vm.IsSavingSettings ? "studio.live.saving" : "studio.live.save"];
        _saveSettings.IsEnabled = !_vm.IsSavingSettings;
    }
}
