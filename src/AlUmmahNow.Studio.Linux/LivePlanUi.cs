using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Linux;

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
    private readonly Gtk.CheckButton? _on;
    private readonly Gtk.Box _holder = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private SchedulePick? _pick;
    private SchedulePicker? _picker;
    private bool _syncing;

    public LiveStartField(Localizer l, Func<DateTimeOffset> now, bool optional, Func<DateTimeOffset?> get, Action<DateTimeOffset?> set)
    {
        _l = l;
        _now = now;
        _get = get;
        _set = set;
        Root.Append(Ui.Label(l[optional ? "studio.live.startOptional" : "studio.live.start"]));
        if (optional)
        {
            _on = Gtk.CheckButton.NewWithLabel(l["studio.live.startSet"]);
            _on.OnToggled += (_, _) =>
            {
                if (_syncing) return;
                _set(_on.GetActive() ? _get() ?? SchedulePick.TomorrowMorning(_now()) : null);
            };
            Root.Append(_on);
        }

        Root.Append(_holder);
        Root.Append(Ui.Label(l["studio.live.startHelp"], dim: true));
    }

    public Gtk.Box Root { get; } = Gtk.Box.New(Gtk.Orientation.Vertical, 6);

    public void Render()
    {
        var value = _get();
        _syncing = true;
        _on?.SetActive(value != null);
        _syncing = false;
        var shown = value ?? (_on == null ? SchedulePick.TomorrowMorning(_now()) : null);
        _holder.SetVisible(shown != null);
        if (shown is not { } at) return;
        if (_pick == null || _pick.Value != at)
        {
            Ui.Clear(_holder);
            var pick = new SchedulePick(_l, at, _now);
            _pick = pick;
            _picker = new SchedulePicker(_l, pick, () => _set(pick.Value));
            _holder.Append(_picker.Root);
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
    private readonly Gtk.DropDown _eventDrop;
    private readonly Gtk.Box _eventBox;
    private readonly Gtk.Box _chatBox = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.CheckButton _allow;
    private readonly Gtk.CheckButton _replay;
    private readonly Gtk.CheckButton _subscribers;
    private readonly Gtk.DropDown _slow;
    private readonly Gtk.DropDown _hold;
    private readonly Gtk.Box _allowedOnly = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private bool _syncing;

    public LiveOptionsUi(Localizer l, Func<string?> eventType, Action<string?> setEvent, Func<StudioLiveChatSettings>? chat, Action<Action<StudioLiveChatSettings>>? editChat)
    {
        _event = eventType;
        _chat = chat;
        var events = new[] { l["studio.live.eventNone"] }.Concat(StudioLiveEvents.Types.Select(t => l[LivePlan.EventKey(t)])).ToArray();
        _eventDrop = Gtk.DropDown.NewFromStrings(events);
        _eventDrop.OnNotify += (_, e) =>
        {
            if (_syncing || e.Pspec.GetName() != "selected") return;
            var i = (int)_eventDrop.GetSelected();
            setEvent(i <= 0 || i > StudioLiveEvents.Types.Count ? null : StudioLiveEvents.Types[i - 1]);
        };
        _eventBox = Ui.LabelledAbove(l["studio.live.eventType"], _eventDrop);
        Root.Append(_eventBox);

        _allow = Check(l["studio.live.chat.allowChat"], (s, on) => s.AllowChat = on, editChat);
        _replay = Check(l["studio.live.chat.chatReplay"], (s, on) => s.ChatReplay = on, editChat);
        _subscribers = Check(l["studio.live.chat.subscribersOnly"], (s, on) => s.SubscribersOnly = on, editChat);
        _slow = Gtk.DropDown.NewFromStrings(SlowModes.Select(sec => sec == 0 ? l["studio.live.chat.slowModeOff"] : l.Format("studio.live.chat.slowModeEvery", l.Number(sec))).ToArray());
        _slow.OnNotify += (_, e) =>
        {
            var i = (int)_slow.GetSelected();
            if (!_syncing && e.Pspec.GetName() == "selected" && i >= 0 && i < SlowModes.Length) editChat?.Invoke(s => s.SlowModeSeconds = SlowModes[i]);
        };
        _hold = Gtk.DropDown.NewFromStrings(AiHolds.Select(h => l["studio.live.chat.aiHold." + h]).ToArray());
        _hold.OnNotify += (_, e) =>
        {
            var i = (int)_hold.GetSelected();
            if (!_syncing && e.Pspec.GetName() == "selected" && i >= 0 && i < AiHolds.Length) editChat?.Invoke(s => s.AiHold = AiHolds[i]);
        };
        _chatBox.Append(Ui.Label(l["studio.live.chatOptions"]));
        _chatBox.Append(_allow);
        _chatBox.Append(_replay);
        _allowedOnly.Append(_subscribers);
        _allowedOnly.Append(Ui.LabelledAbove(l["studio.live.chat.slowMode"], _slow));
        _allowedOnly.Append(Ui.LabelledAbove(l["studio.live.chat.aiHold"], _hold));
        _chatBox.Append(_allowedOnly);
        if (chat != null) Root.Append(_chatBox);
    }

    public Gtk.Box Root { get; } = Gtk.Box.New(Gtk.Orientation.Vertical, 10);

    private Gtk.CheckButton Check(string label, Action<StudioLiveChatSettings, bool> set, Action<Action<StudioLiveChatSettings>>? edit)
    {
        var check = Gtk.CheckButton.NewWithLabel(label);
        check.OnToggled += (_, _) =>
        {
            if (!_syncing) edit?.Invoke(s => set(s, check.GetActive()));
        };
        return check;
    }

    public void Render(LiveOffers offers)
    {
        _syncing = true;
        try
        {
            _eventBox.SetVisible(offers.Events);
            var type = _event();
            _eventDrop.SetSelected(type == null ? 0u : (uint)(StudioLiveEvents.Types.ToList().IndexOf(type) + 1));
            _chatBox.SetVisible(offers.Chat && _chat != null);
            if (_chat?.Invoke() is { } c)
            {
                _allow.SetActive(c.AllowChat);
                _replay.SetActive(c.ChatReplay);
                _subscribers.SetActive(c.SubscribersOnly);
                _slow.SetSelected((uint)Math.Max(0, Array.IndexOf(SlowModes, c.SlowModeSeconds)));
                _hold.SetSelected((uint)Math.Max(0, Array.IndexOf(AiHolds, c.AiHold)));
                _allowedOnly.SetVisible(c.AllowChat);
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
internal sealed class LivePlanUi
{
    private readonly Localizer _l;
    private readonly StudioLiveViewModel _vm;
    private readonly Gtk.ToggleButton _kindStream;
    private readonly Gtk.ToggleButton _kindPremiere;
    private readonly LiveStartField _streamStart;
    private readonly LiveOptionsUi _streamOptions;
    private readonly Gtk.Label _chosen = Ui.Label("");
    private readonly Gtk.Box _chosenRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.SearchEntry _search = Gtk.SearchEntry.New();
    private readonly Gtk.Box _pickBox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Box _candidates = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private readonly Gtk.Label _noCandidates;
    private readonly Gtk.Entry _premiereTitle = Gtk.Entry.New();
    private readonly Gtk.Box _premiereTitleBox;
    private readonly Gtk.Label _premiereTitleProblem;
    private readonly LiveStartField _premiereStart;
    private readonly LiveOptionsUi _premiereOptions;
    private readonly Gtk.Label _premiereError = Ui.Label("");
    private readonly Gtk.Button _schedule;
    private readonly Gtk.Label _manageTitle = Ui.Label("");
    private readonly Gtk.Label _manageStatus = Ui.Label("");
    private readonly Gtk.Label _reminded = Ui.Label("", dim: true);
    private readonly Gtk.Label _manageNotice = Ui.Label("");
    private readonly Gtk.Button _openVideo;
    private readonly Gtk.Button _startNow;
    private readonly Gtk.Button _swap;
    private readonly Gtk.Button _cancel;
    private readonly Gtk.Button _end;
    private readonly Gtk.Button _watchPage;
    private readonly Gtk.Box _swapBox = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private readonly LiveStartField _settingsStart;
    private readonly LiveOptionsUi _settingsOptions;
    private readonly Gtk.Label _settingsNotice = Ui.Label("");
    private readonly Gtk.Button _save;
    private readonly Gtk.Box _settingsStartBox = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
    private bool _syncing;
    private string _candidatesShown = "\0";

    public LivePlanUi(Localizer l, StudioLiveViewModel vm)
    {
        _l = l;
        _vm = vm;

        // What to create, when both are on
        _kindStream = Gtk.ToggleButton.NewWithLabel(l["studio.live.kindStream"]);
        _kindPremiere = Gtk.ToggleButton.NewWithLabel(l["studio.live.newPremiere"]);
        _kindPremiere.SetGroup(_kindStream);
        _kindStream.OnToggled += (_, _) => { if (!_syncing && _kindStream.GetActive()) vm.DraftIsPremiere = false; };
        _kindPremiere.OnToggled += (_, _) =>
        {
            if (_syncing || !_kindPremiere.GetActive()) return;
            vm.DraftIsPremiere = true;
            if (vm.PremiereCandidates.Count == 0) _ = vm.FindPremiereVideosAsync("");
        };
        KindChoice.Append(_kindStream);
        KindChoice.Append(_kindPremiere);
        Ui.Say(KindChoice, l["studio.live.kindLabel"]);

        // The stream form's start and options
        _streamStart = new LiveStartField(l, () => vm.Now, optional: true, () => vm.DraftStart, v => vm.DraftStart = v);
        _streamOptions = new LiveOptionsUi(l, () => vm.DraftEventType, v => vm.DraftEventType = v, () => vm.DraftChat, vm.SetDraftChat);
        StreamExtras.Append(_streamStart.Root);
        StreamExtras.Append(_streamOptions.Root);

        // The premiere form
        var premiere = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        premiere.Append(Ui.CardTitle(l["studio.live.newPremiere"]));
        premiere.Append(Ui.Label(l["studio.live.premiereHelp"], dim: true));
        premiere.Append(Ui.Label(l["studio.live.video"]));
        _chosen.SetHexpand(true);
        Ui.Clamp(_chosen);
        _chosenRow.Append(_chosen);
        _chosenRow.Append(Ui.Button(l["studio.live.videoChange"], vm.ChangePremiereVideo));
        premiere.Append(_chosenRow);
        _search.SetPlaceholderText(l["studio.live.videoPick"]);
        Ui.Say(_search, l["studio.live.videoSearch"]);
        _search.OnSearchChanged += (_, _) => { if (!_syncing) _ = vm.FindPremiereVideosAsync(_search.GetText()); };
        _pickBox.Append(_search);
        _noCandidates = Ui.Label(l["studio.live.videoEmpty"], dim: true);
        _pickBox.Append(_noCandidates);
        _pickBox.Append(_candidates);
        premiere.Append(_pickBox);
        _premiereTitle.OnChanged += (_, _) => 
        {
            if (!_syncing) vm.PremiereTitle = _premiereTitle.GetText();
            RenderTitleProblem();
        };
        _premiereTitleBox = Ui.LabelledAbove(l["studio.live.title"], _premiereTitle);
        premiere.Append(_premiereTitleBox);
        _premiereTitleProblem = Ui.TitleProblem(l, "");
        premiere.Append(_premiereTitleProblem);
        _premiereStart = new LiveStartField(l, () => vm.Now, optional: false, () => vm.DraftStart, v => vm.DraftStart = v);
        premiere.Append(_premiereStart.Root);
        _premiereOptions = new LiveOptionsUi(l, () => vm.DraftEventType, v => vm.DraftEventType = v, () => vm.DraftChat, vm.SetDraftChat);
        premiere.Append(_premiereOptions.Root);
        _premiereError.AddCssClass("error");
        premiere.Append(_premiereError);
        _schedule = Ui.Button(l["studio.live.schedule"], () => _ = vm.SchedulePremiereAsync(), "suggested-action");
        PremiereCard = Ui.Card(premiere, _schedule);

        // The open premiere
        var manage = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        manage.Append(Ui.CardTitle(l["studio.live.premiereManage"]));
        _manageTitle.AddCssClass("heading");
        Ui.Clamp(_manageTitle);
        manage.Append(_manageTitle);
        manage.Append(_manageStatus);
        manage.Append(_reminded);
        manage.Append(_manageNotice);
        var actions = Gtk.FlowBox.New();
        actions.SetSelectionMode(Gtk.SelectionMode.None);
        actions.SetColumnSpacing(8);
        actions.SetRowSpacing(8);
        _startNow = Ui.Button(l["studio.live.startNow"], () => _ = vm.StartPremiereNowAsync(), "suggested-action");
        _swap = Ui.Button(l["studio.live.swap"], vm.ToggleSwap);
        _cancel = Ui.Button(l["studio.live.cancelPremiere"], () => _ = vm.CancelPremiereAsync());
        _end = Ui.Button(l["studio.live.endPremiere"], () => _ = vm.EndPremiereAsync(), "destructive-action");
        _watchPage = Ui.Button(l["studio.live.watchPage"], () => { if (vm.SelectedStream is { } s) vm.OpenWatch(s); });
        _openVideo = Ui.Button(l["studio.live.videoOpen"], () => { if (vm.SelectedStream?.PremiereVideoId is { } id) vm.OpenVideo?.Invoke(id); }, "flat");
        foreach (var b in new[] { _startNow, _swap, _cancel, _end, _watchPage, _openVideo }) actions.Insert(b, -1);
        manage.Append(actions);
        manage.Append(_swapBox);
        ManageCard = Ui.Card(manage);

        // The open stream's settings
        var settings = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        settings.Append(Ui.CardTitle(l["studio.live.settings"]));
        _settingsStart = new LiveStartField(l, () => vm.Now, optional: true, () => vm.SettingsStart, v => vm.SettingsStart = v);
        _settingsStartBox.Append(_settingsStart.Root);
        settings.Append(_settingsStartBox);
        _settingsOptions = new LiveOptionsUi(l, () => vm.SettingsEventType, v => vm.SettingsEventType = v, null, null);
        settings.Append(_settingsOptions.Root);
        settings.Append(_settingsNotice);
        _save = Ui.Button(l["studio.live.save"], () => _ = vm.SaveSettingsAsync());
        SettingsCard = Ui.Card(settings, _save);
    }

    public Gtk.Box KindChoice { get; } = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);

    public Gtk.Box StreamExtras { get; } = Gtk.Box.New(Gtk.Orientation.Vertical, 10);

    public Gtk.Box PremiereCard { get; }

    public Gtk.Box ManageCard { get; }

    public Gtk.Box SettingsCard { get; }

    public void Render()
    {
        var offers = _vm.Offers;
        _syncing = true;
        try
        {
            KindChoice.SetVisible(_vm.ShowsKindChoice);
            _kindStream.SetActive(!_vm.DraftIsPremiere);
            _kindPremiere.SetActive(_vm.DraftIsPremiere);

            StreamExtras.SetVisible(_vm.ShowsStreamForm);
            if (_vm.ShowsStreamForm)
            {
                _streamStart.Root.SetVisible(offers.Schedule);
                if (offers.Schedule) _streamStart.Render();
                _streamOptions.Render(offers);
            }

            PremiereCard.SetVisible(_vm.ShowsPremiereForm);
            if (_vm.ShowsPremiereForm) RenderPremiereForm(offers);
            RenderManage();
            RenderSettings(offers);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RenderPremiereForm(LiveOffers offers)
    {
        var video = _vm.PremiereVideo;
        _chosenRow.SetVisible(video != null);
        _chosen.SetText(video?.TitleFor(_l.Language) ?? "");
        _pickBox.SetVisible(video == null);
        _premiereTitleBox.SetVisible(video != null);
        if (_premiereTitle.GetText() != _vm.PremiereTitle) _premiereTitle.SetText(_vm.PremiereTitle);
        if (video == null) RenderCandidates(_candidates, v => _vm.ChoosePremiereVideo(v, _l.Language));
        _noCandidates.SetVisible(video == null && !_vm.IsFindingVideos && _vm.PremiereCandidates.Count == 0);
        _premiereStart.Render();
        _premiereOptions.Render(offers);
        Ui.Status(_premiereError, _vm.PremiereErrorKey is { } e ? AlUmmahNow.Studio.Videos.VideoTitleText.Show(_l, e) : null);
        _schedule.SetLabel(_l[_vm.IsSchedulingPremiere ? "studio.live.scheduling" : "studio.live.schedule"]);
        RenderTitleProblem();
    }

    private void RenderTitleProblem()
    {
        var problem = _vm.PremiereVideo == null ? null : AlUmmahNow.Studio.Videos.VideoTitleText.Problem(_l, _premiereTitle.GetText());
        Ui.Status(_premiereTitleProblem, problem);
        _schedule?.SetSensitive(!_vm.IsSchedulingPremiere && problem == null);
    }

    private void RenderCandidates(Gtk.Box box, Action<StudioVideo> choose)
    {
        var key = string.Join("\n", _vm.PremiereCandidates.Select(v => v.Id)) + "|" + box.GetHashCode();
        if (key == _candidatesShown) return;
        _candidatesShown = key;
        Ui.Clear(box);
        foreach (var video in _vm.PremiereCandidates)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            row.Append(Ui.Thumbnail(video.ThumbnailUrl, 96, 54));
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            text.SetHexpand(true);
            var title = video.TitleFor(_l.Language);
            text.Append(Ui.VideoTitle(title));
            if (video.DurationSeconds is { } secs) text.Append(Ui.Label(_l.Duration(TimeSpan.FromSeconds(secs)), dim: true));
            row.Append(text);
            var pick = video;
            var button = Ui.Button(_l["studio.live.videoChoose"], () => choose(pick));
            Ui.Say(button, _l.Format("studio.live.videoChooseName", title));
            button.SetValign(Gtk.Align.Center);
            row.Append(button);
            box.Append(row);
        }
    }

    private void RenderManage()
    {
        var s = _vm.SelectedStream;
        var shown = _vm.CanManage && _vm.SelectedIsPremiere && s != null;
        ManageCard.SetVisible(shown);
        if (!shown || s == null) return;
        _manageTitle.SetText(s.Title);
        _manageStatus.SetText(_vm.PremiereStatus(_l) ?? "");
        Ui.Status(_reminded, _vm.RemindedLine(_l));
        Ui.Status(_manageNotice, _vm.PremiereNoticeKey is { } n ? _l[n] : null);
        if (_vm.PremiereNoticeIsError) _manageNotice.AddCssClass("error");
        else _manageNotice.RemoveCssClass("error");
        var scheduled = s.Status == StudioLiveStatus.Scheduled;
        _startNow.SetVisible(scheduled);
        _swap.SetVisible(scheduled);
        _cancel.SetVisible(scheduled);
        _end.SetVisible(s.Status == StudioLiveStatus.Live);
        _watchPage.SetVisible(s.Status != StudioLiveStatus.Cancelled);
        _openVideo.SetVisible(s.PremiereVideoId != null && _vm.OpenVideo != null);
        foreach (var b in new[] { _startNow, _swap, _cancel, _end }) b.SetSensitive(!_vm.IsChangingPremiere);
        _swapBox.SetVisible(_vm.IsSwapping && scheduled);
        if (_vm.IsSwapping) RenderCandidates(_swapBox, v => _ = _vm.SwapPremiereAsync(v));
    }

    private void RenderSettings(LiveOffers offers)
    {
        SettingsCard.SetVisible(_vm.ShowsSettings);
        if (!_vm.ShowsSettings) return;
        _settingsStartBox.SetVisible(_vm.SettingsTimed);
        if (_vm.SettingsTimed) _settingsStart.Render();
        _settingsOptions.Render(offers);
        Ui.Status(_settingsNotice, _vm.SettingsNoticeKey is { } n ? _l[n] : null);
        if (_vm.SettingsNoticeIsError) _settingsNotice.AddCssClass("error");
        else _settingsNotice.RemoveCssClass("error");
        _save.SetLabel(_l[_vm.IsSavingSettings ? "studio.live.saving" : "studio.live.save"]);
        _save.SetSensitive(!_vm.IsSavingSettings);
    }
}
