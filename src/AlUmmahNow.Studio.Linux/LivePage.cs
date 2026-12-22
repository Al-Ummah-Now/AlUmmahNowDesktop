using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Studio Live control room (E19 19.7, Lantern Glass): stream list and creation, live-refreshed stream health with
/// Go live / End stream controls, hidden-by-default stream key and server URL with copy actions, OBS export, and
/// live chat with moderation and chat settings.
/// </summary>
public sealed partial class LivePage
{
    private static readonly int[] SlowModes = StudioLiveChatSettings.AllowedSlowModes.ToArray();
    private static readonly string[] AiHolds = StudioLiveChatSettings.AllowedAiHolds.ToArray();

    private readonly Localizer _l;
    private readonly StudioLiveViewModel _vm;
    private readonly StudioLiveChatViewModel _chat;
    private readonly Gtk.Window _window;

    private readonly Gtk.Label _quota = Ui.Label("", dim: true);
    private readonly Gtk.Label _readOnly = Ui.Label("");
    private readonly Gtk.Label _error = Ui.Label("");
    private readonly Gtk.Label _notice = Ui.Label("");

    private readonly Gtk.Box _createCard;
    private readonly Gtk.Entry _titleEntry = Gtk.Entry.New();
    private readonly Gtk.Entry _descEntry = Gtk.Entry.New();
    private readonly Gtk.CheckButton _privateCheck;
    private readonly LivePlanUi _plan;
    private readonly Gtk.Button _createButton;
    private readonly Gtk.Label _titleProblem;

    private readonly Gtk.Label _loadingStreams = Ui.Label("", dim: true);
    private readonly Gtk.Label _emptyStreams;
    private readonly Gtk.Button _retryStreams;
    private readonly Gtk.Box _streamsBox = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Button _loadMoreButton;

    private readonly Gtk.Box _healthCard;
    private readonly Gtk.Label _healthStreamTitle = Ui.Label("", dim: true);
    private readonly Gtk.Label _phaseHeadline = Ui.Label("");
    private readonly Gtk.Label _startedAtLabel = Ui.Label("", dim: true);
    private readonly (Gtk.Box Box, Gtk.Label Value) _connMetric;
    private readonly (Gtk.Box Box, Gtk.Label Value) _signalMetric;
    private readonly (Gtk.Box Box, Gtk.Label Value) _bitrateMetric;
    private readonly (Gtk.Box Box, Gtk.Label Value) _droppedMetric;
    private readonly (Gtk.Box Box, Gtk.Label Value) _watchingMetric;
    private readonly Gtk.Label _recordingStatus = Ui.Label("", dim: true);
    private readonly Gtk.Box _healthFooter = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Button _deviceButton;
    private readonly Gtk.Button _goLiveButton;
    private readonly Gtk.Button _endStreamButton;

    private readonly Gtk.Label _selectedTitle = Ui.Label("", dim: true);
    private readonly Gtk.Label _encoderState = Ui.Label("", dim: true);
    private readonly Gtk.Label _ingestError = Ui.Label("");
    private readonly Gtk.Box _credentialsBox = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
    private readonly Gtk.Entry _serverUrlEntry = Gtk.Entry.New();
    private readonly (Gtk.Box Box, Gtk.Label Label) _streamKeyField;
    private readonly Gtk.Button _revealKeyButton;
    private readonly Gtk.Label _revealKeyLabel;
    private readonly (Gtk.Box Box, Gtk.Label Label) _ffmpegField;
    private readonly Gtk.Label _protocolHelp = Ui.Label("", dim: true);
    private readonly Gtk.Box _obsFooter = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Button _exportObsButton;
    private readonly Gtk.Button _saveServiceButton;

    private readonly Gtk.Box _chatCard;
    private readonly Gtk.Box _pinnedBox = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Label _pinnedAuthor = Ui.Label("");
    private readonly Gtk.Label _pinnedText = Ui.Label("");
    private readonly Gtk.Button _unpinBannerButton;
    private readonly Gtk.Box _heldSection = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Label _heldHeading = Ui.Label("");
    private readonly Gtk.Box _heldList = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Button _loadOlderChatButton;
    private readonly Gtk.Label _chatStatusLabel = Ui.Label("", dim: true);
    private readonly Gtk.Button _retryChatButton;
    private readonly Gtk.Box _chatMessagesBox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Box _chatNoticeRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Label _chatNoticeLabel = Ui.Label("");
    private readonly Gtk.Button _undoRemoveButton;
    private readonly Gtk.Label _chatNotOpenLabel;
    private readonly Gtk.Box _composerBox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Entry _chatEntry = Gtk.Entry.New();
    private readonly Gtk.Button _chatSendButton;
    private readonly Gtk.Label _chatCounterLabel = Ui.Label("", dim: true);
    private readonly Gtk.Label _composerErrorLabel = Ui.Label("");

    private readonly Gtk.Box _chatSettingsCard;
    private readonly Gtk.CheckButton _allowChatCheck;
    private readonly Gtk.CheckButton _chatReplayCheck;
    private readonly Gtk.CheckButton _subscribersOnlyCheck;
    private readonly Gtk.DropDown _slowModeDrop;
    private readonly Gtk.DropDown _aiHoldDrop;
    private readonly Gtk.Label _settingsNoticeLabel = Ui.Label("", dim: true);
    private readonly Gtk.Button _saveSettingsButton;
    private readonly Gtk.Box _saveRow;

    private bool _syncing;
    private IntPtr _ownedClipboardContentHandle;

    public LivePage(Localizer l, StudioLiveViewModel vm, Gtk.Window window, GstLiveSource? source)
    {
        _l = l;
        _vm = vm;
        _chat = vm.Chat;
        _window = window;
        _vm.Confirm = ConfirmKeys.For(window, l);
        _vm.CopyToClipboard = CopyPublicText;
        _vm.CopySecretToClipboard = CopySecretText;
        _vm.ClearOwnedSecretFromClipboard = _ => ClearOwnedSecret();
        _vm.PickObsFolder = PickFolderAsync;
        _vm.PickObsServiceSavePath = PickSaveServiceAsync;

        Root = Gtk.ScrolledWindow.New();
        var page = Ui.Page(14);
        Root.SetChild(page);

        _readOnly.AddCssClass("warning");
        _error.AddCssClass("error");
        _notice.AddCssClass("success");
        page.Append(_quota);
        page.Append(_readOnly);
        page.Append(_error);
        page.Append(_notice);

        // Card 1: New live stream (shown when active channel has live.manage)
        var createBody = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        createBody.Append(Ui.CardTitle(l["studio.live.newStream"]));
        _titleEntry.OnChanged += (_, _) =>
        {
            if (!_syncing) _vm.DraftTitle = _titleEntry.GetText();
            RenderTitleProblem();
        };
        _descEntry.SetMaxLength(StudioLiveStream.MaxDescriptionChars);
        _descEntry.OnChanged += (_, _) =>
        {
            if (!_syncing) _vm.DraftDescription = _descEntry.GetText();
        };
        createBody.Append(Ui.LabelledAbove(l["studio.live.title"], _titleEntry));
        _titleProblem = Ui.TitleProblem(l, "");
        createBody.Append(_titleProblem);
        createBody.Append(Ui.LabelledAbove(l["studio.live.description"], _descEntry));

        var privateRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        _privateCheck = Gtk.CheckButton.NewWithLabel(l["studio.live.private"]);
        _privateCheck.OnToggled += (_, _) =>
        {
            if (!_syncing) _vm.DraftIsPrivate = _privateCheck.GetActive();
        };
        privateRow.Append(_privateCheck);
        var privateHint = Ui.Label(l["studio.live.privateHint"], dim: true);
        privateHint.SetValign(Gtk.Align.Center);
        privateRow.Append(privateHint);
        createBody.Append(privateRow);

        _plan = new LivePlanUi(l, vm);
        createBody.Append(_plan.StreamExtras);
        _createButton = Ui.Button(l["studio.live.create"], () => _ = _vm.CreateStreamAsync(), "suggested-action");
        _createCard = Ui.Card(createBody, _createButton);
        page.Append(_plan.KindChoice);
        var encoder = Gtk.Box.New(Gtk.Orientation.Vertical, 14);
        BuildDevice(page, encoder, source);
        page.Append(encoder);
        page = encoder;
        page.Append(_createCard);
        page.Append(_plan.PremiereCard);

        // Card 2: Channel's live streams
        var streamsBody = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        var streamsHeader = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var streamsHeading = Ui.CardTitle(l["studio.live.streams"]);
        streamsHeading.SetHexpand(true);
        streamsHeader.Append(streamsHeading);
        _retryStreams = Ui.Button(l["studio.live.retry"], () => _ = _vm.LoadAsync());
        streamsHeader.Append(_retryStreams);
        streamsBody.Append(streamsHeader);

        _emptyStreams = Ui.Label(l["studio.live.empty"], dim: true);
        streamsBody.Append(_loadingStreams);
        streamsBody.Append(_emptyStreams);
        streamsBody.Append(_streamsBox);

        _loadMoreButton = Ui.Button(l["studio.live.loadMore"], () => _ = _vm.LoadMoreAsync());
        _loadMoreButton.SetHalign(Gtk.Align.Start);
        streamsBody.Append(_loadMoreButton);
        page.Append(Ui.Card(streamsBody));
        page.Append(_plan.ManageCard);

        // Card 3: Stream health & Go live / End stream controls
        var healthBody = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        healthBody.Append(Ui.CardTitle(l["studio.live.health.title"]));
        healthBody.Append(_healthStreamTitle);
        _phaseHeadline.AddCssClass("heading");
        healthBody.Append(_phaseHeadline);
        healthBody.Append(_startedAtLabel);

        var metricsFlow = Gtk.FlowBox.New();
        metricsFlow.SetSelectionMode(Gtk.SelectionMode.None);
        metricsFlow.SetMaxChildrenPerLine(5);
        metricsFlow.SetColumnSpacing(10);
        metricsFlow.SetRowSpacing(10);
        _connMetric = MetricTile(l["studio.live.health.connection"]);
        _signalMetric = MetricTile(l["studio.live.health.signal"]);
        _bitrateMetric = MetricTile(l["studio.live.health.bitrate"]);
        _droppedMetric = MetricTile(l["studio.live.health.droppedFrames"]);
        _watchingMetric = MetricTile(l["studio.live.health.watching"]);
        foreach (var tile in new[] { _connMetric.Box, _signalMetric.Box, _bitrateMetric.Box, _droppedMetric.Box, _watchingMetric.Box })
        {
            metricsFlow.Insert(tile, -1);
        }

        healthBody.Append(metricsFlow);
        healthBody.Append(_recordingStatus);

        _goLiveButton = Ui.Button(l["studio.live.goLive"], () => _ = _vm.GoLiveAsync(), "suggested-action");
        _endStreamButton = Ui.Button(l["studio.live.endStream"], () => _ = _vm.EndStreamAsync(), "destructive-action");
        _deviceButton = Ui.Button(l["studio.device.this"], () => _ = vm.PreviewSelectedAsync());
        Ui.Say(_deviceButton, l.Join(l["studio.live.goLive"], l["studio.device.this"]));
        _healthFooter.Append(_deviceButton);
        _healthFooter.Append(_goLiveButton);
        _healthFooter.Append(_endStreamButton);
        _healthCard = Ui.Card(healthBody, _healthFooter);
        page.Append(_healthCard);

        // Card 4: Encoder settings & one-click OBS export
        var encoderBody = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        encoderBody.Append(Ui.CardTitle(l["studio.live.encoder"]));
        encoderBody.Append(_selectedTitle);
        encoderBody.Append(_encoderState);
        _ingestError.AddCssClass("error");
        encoderBody.Append(_ingestError);

        ConfigureReadOnlyLtr(_serverUrlEntry);
        var copyUrl = SayButton(l["studio.live.copy"], l["studio.live.copyServerUrl"], () => _vm.CopyServerUrl());
        _credentialsBox.Append(CredentialRow(l["studio.live.serverUrl"], _serverUrlEntry, copyUrl));

        _streamKeyField = NonSelectableLtrField(l["studio.live.streamKey"]);
        (_revealKeyButton, _revealKeyLabel) = SayButtonWithLabel(l["studio.live.reveal"], l["studio.live.revealKey"], () => _vm.ToggleRevealKey());
        var copyKey = SayButton(l["studio.live.copy"], l["studio.live.copyStreamKey"], () => _vm.CopyStreamKey());
        _credentialsBox.Append(CredentialRow(l["studio.live.streamKey"], _streamKeyField.Box, _revealKeyButton, copyKey));
        _credentialsBox.Append(Ui.Label(l["studio.live.keyWarning"], dim: true));

        _ffmpegField = NonSelectableLtrField(l["studio.live.ffmpeg"]);
        var copyFfmpeg = SayButton(l["studio.live.copy"], l["studio.live.copyFfmpeg"], () => _vm.CopyFfmpegCommand());
        _credentialsBox.Append(CredentialRow(l["studio.live.ffmpeg"], _ffmpegField.Box, copyFfmpeg));
        _credentialsBox.Append(_protocolHelp);
        encoderBody.Append(_credentialsBox);

        _exportObsButton = Ui.Button(l["studio.live.obs.export"], () => _ = _vm.ExportToObsAsync(), "suggested-action");
        _saveServiceButton = Ui.Button(l["studio.live.obs.saveService"], () => _ = _vm.SaveObsServiceFileAsync());
        _obsFooter.Append(_saveServiceButton);
        _obsFooter.Append(_exportObsButton);
        page.Append(Ui.Card(encoderBody, _obsFooter));

        // Card 5: Live chat & moderation
        var chatBody = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        chatBody.Append(Ui.CardTitle(l["studio.live.chat.title"]));

        _pinnedBox.AddCssClass("card");
        _pinnedBox.AddCssClass("aun-pad");
        var pinnedContent = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        pinnedContent.SetHexpand(true);
        _pinnedAuthor.AddCssClass("heading");
        pinnedContent.Append(_pinnedAuthor);
        pinnedContent.Append(_pinnedText);
        _pinnedBox.Append(pinnedContent);
        _unpinBannerButton = SayButton(l["studio.live.chat.unpin"], l["studio.live.chat.unpin"], () =>
        {
            if (_chat.PinnedMessage is { } p) _ = _chat.PinOrUnpinAsync(p);
        }, "flat");
        _unpinBannerButton.SetValign(Gtk.Align.Center);
        _pinnedBox.Append(_unpinBannerButton);
        chatBody.Append(_pinnedBox);

        _heldHeading.AddCssClass("heading");
        _heldSection.Append(_heldHeading);
        _heldSection.Append(_heldList);
        chatBody.Append(_heldSection);

        _loadOlderChatButton = Ui.Button(l["studio.live.chat.older"], () => _ = _chat.LoadOlderAsync(), "flat");
        _loadOlderChatButton.SetHalign(Gtk.Align.Start);
        chatBody.Append(_loadOlderChatButton);

        chatBody.Append(_chatStatusLabel);
        _retryChatButton = Ui.Button(l["studio.live.retry"], () => _ = _chat.ReloadAsync());
        _retryChatButton.SetHalign(Gtk.Align.Start);
        chatBody.Append(_retryChatButton);
        chatBody.Append(_chatMessagesBox);

        _chatNoticeLabel.SetHexpand(true);
        _undoRemoveButton = Ui.Button(l["studio.live.chat.undo"], () => _ = _chat.UndoRemoveAsync(), "flat");
        _chatNoticeRow.Append(_chatNoticeLabel);
        _chatNoticeRow.Append(_undoRemoveButton);
        chatBody.Append(_chatNoticeRow);

        _chatNotOpenLabel = Ui.Label(l["studio.live.chat.notOpen"], dim: true);
        chatBody.Append(_chatNotOpenLabel);

        var inputRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        _chatEntry.SetHexpand(true);
        _chatEntry.SetPlaceholderText(l["studio.live.chat.placeholder"]);
        Ui.Named(_chatEntry, l["studio.live.chat.placeholder"]);
        Ui.Say(_chatEntry, l["studio.live.chat.placeholder"]);
        _chatEntry.OnChanged += (_, _) =>
        {
            if (!_syncing) _chat.DraftMessage = _chatEntry.GetText();
        };
        _chatEntry.OnActivate += (_, _) => _ = _chat.SendMessageAsync();
        _chatSendButton = Ui.Button(l["studio.live.chat.send"], () => _ = _chat.SendMessageAsync(), "suggested-action");
        inputRow.Append(_chatEntry);
        inputRow.Append(_chatSendButton);
        _composerBox.Append(inputRow);
        _composerBox.Append(_chatCounterLabel);
        _composerErrorLabel.AddCssClass("error");
        _composerBox.Append(_composerErrorLabel);
        chatBody.Append(_composerBox);

        _chatCard = Ui.Card(chatBody);
        page.Append(_chatCard);

        // Card 6: Live chat settings
        var settingsBody = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        settingsBody.Append(Ui.CardTitle(l["studio.live.chat.settings"]));

        _allowChatCheck = Gtk.CheckButton.NewWithLabel(l["studio.live.chat.allowChat"]);
        _allowChatCheck.OnToggled += (_, _) => { if (!_syncing) _chat.EditSettings(s => s.AllowChat = _allowChatCheck.GetActive()); };
        settingsBody.Append(_allowChatCheck);

        _chatReplayCheck = Gtk.CheckButton.NewWithLabel(l["studio.live.chat.chatReplay"]);
        _chatReplayCheck.OnToggled += (_, _) => { if (!_syncing) _chat.EditSettings(s => s.ChatReplay = _chatReplayCheck.GetActive()); };
        settingsBody.Append(_chatReplayCheck);

        _subscribersOnlyCheck = Gtk.CheckButton.NewWithLabel(l["studio.live.chat.subscribersOnly"]);
        _subscribersOnlyCheck.OnToggled += (_, _) => { if (!_syncing) _chat.EditSettings(s => s.SubscribersOnly = _subscribersOnlyCheck.GetActive()); };
        settingsBody.Append(_subscribersOnlyCheck);

        var slowOptions = SlowModes.Select(sec => sec == 0 ? l["studio.live.chat.slowModeOff"] : l.Plural("studio.live.chat.slowModeEvery", sec)).ToArray();
        _slowModeDrop = Gtk.DropDown.NewFromStrings(slowOptions);
        _slowModeDrop.OnNotify += (_, e) =>
        {
            if (_syncing || e.Pspec.GetName() != "selected") return;
            var idx = (int)_slowModeDrop.GetSelected();
            if (idx >= 0 && idx < SlowModes.Length) _chat.EditSettings(s => s.SlowModeSeconds = SlowModes[idx]);
        };
        settingsBody.Append(Ui.LabelledAbove(l["studio.live.chat.slowMode"], _slowModeDrop));

        var holdOptions = AiHolds.Select(h => l["studio.live.chat.aiHold." + h]).ToArray();
        _aiHoldDrop = Gtk.DropDown.NewFromStrings(holdOptions);
        _aiHoldDrop.OnNotify += (_, e) =>
        {
            if (_syncing || e.Pspec.GetName() != "selected") return;
            var idx = (int)_aiHoldDrop.GetSelected();
            if (idx >= 0 && idx < AiHolds.Length) _chat.EditSettings(s => s.AiHold = AiHolds[idx]);
        };
        settingsBody.Append(Ui.LabelledAbove(l["studio.live.chat.aiHold"], _aiHoldDrop));
        _chatSettingsCard = Ui.Card(settingsBody);

        // The open stream's settings come last: one Save stores them and the chat's
        page.Append(_plan.SettingsCard);
        page.Append(_chatSettingsCard);
        _saveSettingsButton = Ui.Button(l["studio.live.save"], () => _ = _vm.SaveAsync());
        _saveRow = Ui.PageSave(_saveSettingsButton, _settingsNoticeLabel);
        page.Append(_saveRow);

        _vm.PropertyChanged += (_, _) => Render();
        _chat.PropertyChanged += (_, _) => Render();
        Render();
    }

    public Gtk.ScrolledWindow Root { get; }

    /// <summary>
    /// A button whose visible text is short ("Copy") while screen readers announce <paramref name="say"/> ("Copy stream key").
    /// As in <see cref="Disclosure"/>, a box around the label keeps GTK from binding the button's AT-SPI name to the short text.
    /// </summary>
    private static (Gtk.Button Button, Gtk.Label Label) SayButtonWithLabel(string text, string say, Action onClick, string? css = null)
    {
        var label = Gtk.Label.New(text);
        var inner = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        inner.SetHalign(Gtk.Align.Center);
        inner.Append(label);
        var b = Gtk.Button.New();
        b.SetChild(inner);
        if (css != null) b.AddCssClass(css);
        Ui.Named(b, say);
        Ui.Say(b, say);
        b.OnClicked += (_, _) => onClick();
        return (b, label);
    }

    private static Gtk.Button SayButton(string text, string say, Action onClick, string? css = null) =>
        SayButtonWithLabel(text, say, onClick, css).Button;

    private static (Gtk.Box Box, Gtk.Label Value) MetricTile(string labelText)
    {
        var box = Ui.Card(2);
        box.SetSizeRequest(132, -1);
        var val = Ui.Label("");
        val.AddCssClass("heading");
        box.Append(val);
        box.Append(Ui.Label(labelText, dim: true));
        return (box, val);
    }

    private void UpdateMetric((Gtk.Box Box, Gtk.Label Value) tile, string labelKey, string valueText)
    {
        tile.Value.SetText(valueText);
        Ui.Say(tile.Box, _l.Join(_l[labelKey], valueText));
    }

    private static void ConfigureReadOnlyLtr(Gtk.Entry entry)
    {
        entry.SetEditable(false);
        entry.SetHexpand(true);
        Ui.SetTextDirection(entry, rtl: false);
    }

    private static (Gtk.Box Box, Gtk.Label Label) NonSelectableLtrField(string labelText)
    {
        var text = Gtk.Label.New("");
        text.SetSelectable(false);
        text.SetXalign(0);
        text.SetHexpand(true);
        text.SetEllipsize(Pango.EllipsizeMode.End);
        Ui.SetTextDirection(text, rtl: false);

        var box = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        box.AddCssClass("card");
        box.AddCssClass("aun-pad");
        box.SetHexpand(true);
        Ui.SetTextDirection(box, rtl: false);
        Ui.Say(box, labelText);
        box.Append(text);
        return (box, text);
    }

    private static Gtk.Box CredentialRow(string labelText, Gtk.Widget field, params Gtk.Button[] actions)
    {
        var block = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        var label = Gtk.Label.New(labelText);
        label.SetHalign(Gtk.Align.Start);
        label.SetXalign(0);
        if (field is Gtk.Entry) label.SetMnemonicWidget(field);
        Ui.Say(field, labelText);
        block.Append(label);

        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        row.Append(field);
        foreach (var button in actions) row.Append(button);
        block.Append(row);
        return block;
    }

    /// <summary>A title over the cap says so under its field, and the stream is not created until it is shorter.</summary>
    private void RenderTitleProblem()
    {
        var problem = VideoTitleText.Problem(_l, _titleEntry.GetText());
        Ui.Status(_titleProblem, problem);
        _createButton?.SetSensitive(_vm.CanManage && !_vm.IsCreating && problem == null);
    }

    private void Render()
    {
        Ui.Status(_quota, _vm.QuotaLine(_l));
        Ui.Status(_readOnly, _vm.ActiveChannel != null && !_vm.CanManage ? _l["studio.live.readOnly"] : null);
        Ui.Status(_error, _vm.ErrorKey is { } err ? VideoTitleText.Show(_l, err) : null);
        Ui.Status(_notice, _vm.FormattedNotice(_l));

        _createCard.SetVisible(_vm.ShowsStreamForm);
        _plan.Render();
        _syncing = true;
        try
        {
            SetText(_titleEntry, _vm.DraftTitle);
            SetText(_descEntry, _vm.DraftDescription);
            if (_privateCheck.GetActive() != _vm.DraftIsPrivate) _privateCheck.SetActive(_vm.DraftIsPrivate);
        }
        finally
        {
            _syncing = false;
        }

        _createButton.SetLabel(_vm.IsCreating ? _l["studio.live.creating"] : _l["studio.live.create"]);
        RenderTitleProblem();
        _titleEntry.SetEditable(_vm.CanManage && !_vm.IsCreating);
        _descEntry.SetEditable(_vm.CanManage && !_vm.IsCreating);
        _privateCheck.SetSensitive(_vm.CanManage && !_vm.IsCreating);

        Ui.Status(_loadingStreams, _vm.IsLoading ? _l["studio.shell.loading"] : null);
        _retryStreams.SetVisible(_vm.ErrorKey == "studio.live.loadFailed" && !_vm.IsLoading);
        _emptyStreams.SetVisible(!_vm.IsLoading && _vm.ErrorKey != "studio.live.loadFailed" && _vm.Streams.Count == 0);
        _loadMoreButton.SetVisible(_vm.HasMore);
        _loadMoreButton.SetSensitive(!_vm.IsLoadingMore);

        Ui.Clear(_streamsBox);
        foreach (var stream in _vm.Streams)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            row.AddCssClass("card");
            row.AddCssClass("aun-pad");

            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            text.SetHexpand(true);
            var title = Ui.VideoTitle(stream.Title);
            title.AddCssClass("heading");
            text.Append(title);

            var statusText = _l["studio.live.status." + StatusKey(stream.Status)];
            var kindText = stream.HasEncoderIngest ? null : _l["studio.live.premiere"];
            var visText = stream.IsPrivate ? _l["studio.live.private"] : null;
            var eventText = stream.EventType is { } type ? _l[LivePlan.EventKey(type)] : null;
            text.Append(Ui.Label(_l.Join(statusText, kindText, eventText, visText, StudioLiveViewModel.RowWhen(_l, stream)), dim: true));
            row.Append(text);

            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            actions.SetValign(Gtk.Align.Center);
            if (_vm.SelectedStream?.Id == stream.Id)
            {
                var selected = Ui.Label(_l["studio.live.selected"], dim: true, start: false);
                selected.SetWrap(false);
                actions.Append(selected);
            }
            else
            {
                var target = stream;
                var selectName = _l.Format("studio.live.selectName", stream.Title);
                actions.Append(SayButton(_l["studio.live.select"], selectName, () => _ = _vm.SelectStreamAsync(target)));
            }

            {
                var target = stream;
                actions.Append(SayButton(_l["studio.live.watch"], _l.Format("studio.live.watchName", stream.Title), () => _vm.OpenWatch(target), "flat"));
            }

            if (_vm.CanManage)
            {
                var target = stream;
                var deleteName = _l.Format("studio.live.deleteName", stream.Title);
                actions.Append(SayButton(_l["studio.live.delete"], deleteName, () => _ = _vm.DeleteStreamAsync(target), "flat"));
            }

            row.Append(actions);
            _streamsBox.Append(row);
        }

        var sel = _vm.SelectedStream;

        // Stream health card
        var showHealth = sel is { HasEncoderIngest: true };
        _healthCard.SetVisible(showHealth);
        if (showHealth)
        {
            Ui.Status(_healthStreamTitle, sel!.Title);
            _phaseHeadline.SetText(_l[_vm.PhaseHeadlineKey]);
            Ui.Status(_startedAtLabel, _vm.StartedAtDisplay(_l));
            UpdateMetric(_connMetric, "studio.live.health.connection", _l[_vm.ConnectionStateKey]);
            UpdateMetric(_signalMetric, "studio.live.health.signal", _l[_vm.SignalStateKey]);
            UpdateMetric(_bitrateMetric, "studio.live.health.bitrate", _vm.BitrateDisplay(_l));
            UpdateMetric(_droppedMetric, "studio.live.health.droppedFrames", _vm.DroppedFramesDisplay(_l));
            UpdateMetric(_watchingMetric, "studio.live.health.watching", _vm.WatchingDisplay(_l));
            Ui.Status(_recordingStatus, _vm.RecordingStatusKey is { } rk ? _l[rk] : null);

            var showGoLive = _vm.CanManage && _vm.Phase == StudioGoLivePhase.Ready;
            var showEnd = _vm.CanManage && (_vm.Phase == StudioGoLivePhase.Waiting || _vm.Phase == StudioGoLivePhase.Live);
            _goLiveButton.SetVisible(showGoLive);
            var chooseDevice = _vm.HasDevice && _vm.Offers.Streams;
            _deviceButton.SetVisible(showGoLive && chooseDevice);
            _deviceButton.SetSensitive(_vm.CanGoLive);
            _goLiveButton.SetLabel(_vm.IsStarting ? _l["studio.live.starting"] : _l[chooseDevice ? "studio.device.encoder" : "studio.live.goLive"]);
            _goLiveButton.SetSensitive(_vm.CanGoLive);

            _endStreamButton.SetVisible(showEnd);
            _endStreamButton.SetLabel(_vm.IsEnding ? _l["studio.live.ending"] : _l["studio.live.endStream"]);
            _endStreamButton.SetSensitive(_vm.CanEndStream);
            _healthFooter.SetVisible(showGoLive || showEnd);
        }

        // Encoder card
        Ui.Status(_selectedTitle, sel?.Title);
        string? encoderHint = sel == null ? _l["studio.live.pickStreamHint"]
            : !sel.HasEncoderIngest ? _l["studio.live.premiereNoEncoder"]
            : (sel.IsSettled || _vm.Phase == StudioGoLivePhase.Ended) ? _l["studio.live.settledNoEncoder"]
            : _vm.IsLoadingIngest ? _l["studio.shell.loading"]
            : null;
        Ui.Status(_encoderState, encoderHint);
        Ui.Status(_ingestError, _vm.IngestErrorKey is { } ie ? _l[ie] : null);

        var hasIngest = _vm.Ingest != null && encoderHint == null && _vm.IngestErrorKey == null;
        _credentialsBox.SetVisible(hasIngest);
        _obsFooter.SetVisible(hasIngest);
        _exportObsButton.SetSensitive(hasIngest);
        _saveServiceButton.SetSensitive(hasIngest);

        if (_vm.Ingest is { } ingest)
        {
            SetText(_serverUrlEntry, ingest.Url);
            _streamKeyField.Label.SetText(_vm.DisplayedStreamKey);
            _ffmpegField.Label.SetText(_vm.DisplayedFfmpegCommand);
            var revealText = _vm.IsKeyRevealed ? _l["studio.live.hide"] : _l["studio.live.reveal"];
            var revealSay = _vm.IsKeyRevealed ? _l["studio.live.hideKey"] : _l["studio.live.revealKey"];
            _revealKeyLabel.SetText(revealText);
            Ui.Named(_revealKeyButton, revealSay);
            Ui.Say(_revealKeyButton, revealSay);
            Ui.Status(_protocolHelp, _vm.ProtocolHelpKey is { } hk ? _l[hk] : null);
        }

        RenderChat();
        RenderSave();
    }

    private void RenderSave()
    {
        _saveRow.SetVisible(_vm.ShowsSave);
        _saveSettingsButton.SetLabel(_l[_vm.IsSaving ? "studio.live.saving" : "studio.live.save"]);
        _saveSettingsButton.SetSensitive(!_vm.IsSaving);
        var (key, isError) = _vm.SaveNotice;
        Ui.Status(_settingsNoticeLabel, key != null ? _l[key] : null);
        if (isError) _settingsNoticeLabel.AddCssClass("error");
        else _settingsNoticeLabel.RemoveCssClass("error");
    }

    private void RenderChat()
    {
        var showChat = _chat.IsVisible;
        _chatCard.SetVisible(showChat);
        _chatSettingsCard.SetVisible(showChat && _chat.CanManageSettings);
        if (!showChat) return;

        // Pinned banner
        if (_chat.PinnedMessage is { } pinned)
        {
            _pinnedBox.SetVisible(true);
            _pinnedAuthor.SetText(_l.Join(_l["studio.live.chat.pinned"], pinned.AuthorName));
            _pinnedText.SetText(pinned.Text);
            var canUnpin = _chat.CanPin(pinned);
            _unpinBannerButton.SetVisible(canUnpin);
            var unpinSay = _l.Format("studio.live.chat.unpinFor", pinned.AuthorName);
            Ui.Named(_unpinBannerButton, unpinSay);
            Ui.Say(_unpinBannerButton, unpinSay);
        }
        else
        {
            _pinnedBox.SetVisible(false);
        }

        // Held for review queue
        var showHeld = _chat.CanModerate && _chat.HeldMessages.Count > 0;
        _heldSection.SetVisible(showHeld);
        Ui.Clear(_heldList);
        if (showHeld)
        {
            _heldHeading.SetText(_l.Format("studio.live.chat.heldCount", _l.Number(_chat.HeldMessages.Count)));
            foreach (var held in _chat.HeldMessages)
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
                row.AddCssClass("card");
                row.AddCssClass("aun-pad");
                var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                text.SetHexpand(true);
                var author = Ui.Label(held.AuthorName);
                author.AddCssClass("heading");
                text.Append(author);
                text.Append(Ui.Label(held.Text));
                row.Append(text);

                var target = held;
                var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
                actions.SetValign(Gtk.Align.Center);
                var showSay = _l.Format("studio.live.chat.heldShowFor", held.AuthorName);
                actions.Append(SayButton(_l["studio.live.chat.heldShow"], showSay, () => _ = _chat.ApproveHeldAsync(target)));
                var removeSay = _l.Format("studio.live.chat.heldRemoveFor", held.AuthorName);
                actions.Append(SayButton(_l["studio.live.chat.heldRemove"], removeSay, () => _ = _chat.RemoveHeldAsync(target), "flat"));
                row.Append(actions);
                _heldList.Append(row);
            }
        }

        _loadOlderChatButton.SetVisible(_chat.HasMore);
        _loadOlderChatButton.SetSensitive(!_chat.IsLoadingOlder);

        string? emptyStatus = _chat.Messages.Count > 0 ? null : _chat.Status switch
        {
            StudioLiveChatLoadStatus.Loading => _l["studio.live.chat.loading"],
            StudioLiveChatLoadStatus.Failed => _l["studio.live.chat.failed"],
            StudioLiveChatLoadStatus.Closed => _l["studio.live.chat.closed"],
            _ => _l["studio.live.chat.empty"],
        };
        Ui.Status(_chatStatusLabel, emptyStatus);
        _retryChatButton.SetVisible(_chat.Messages.Count == 0 && _chat.Status == StudioLiveChatLoadStatus.Failed);

        Ui.Clear(_chatMessagesBox);
        foreach (var msg in _chat.Messages)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            row.AddCssClass("card");
            row.AddCssClass("aun-pad");
            var content = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            content.SetHexpand(true);
            var roleText = msg.AuthorRole == "owner" ? _l["studio.live.chat.owner"]
                : msg.AuthorRole == "moderator" ? _l["studio.live.chat.moderator"]
                : null;
            var authorLine = Ui.Label(_l.Join(msg.AuthorName, roleText));
            authorLine.AddCssClass("heading");
            content.Append(authorLine);
            content.Append(Ui.Label(msg.Text));
            row.Append(content);

            var target = msg;
            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
            actions.SetValign(Gtk.Align.Center);
            if (_chat.CanPin(msg))
            {
                var isPinned = _chat.PinnedMessage?.Id == msg.Id;
                var pinLabel = _l[isPinned ? "studio.live.chat.unpin" : "studio.live.chat.pin"];
                var pinSay = _l.Format(isPinned ? "studio.live.chat.unpinFor" : "studio.live.chat.pinFor", msg.AuthorName);
                actions.Append(SayButton(pinLabel, pinSay, () => _ = _chat.PinOrUnpinAsync(target), "flat"));
            }

            if (_chat.CanRemove(msg))
            {
                var removeSay = _l.Format("studio.live.chat.removeFor", msg.AuthorName);
                actions.Append(SayButton(_l["studio.live.chat.remove"], removeSay, () => _ = _chat.RemoveMessageAsync(target), "flat"));
            }

            if (_chat.CanBlockAuthor(msg))
            {
                var blockSay = _l.Format("studio.live.chat.blockFor", msg.AuthorName);
                actions.Append(SayButton(_l["studio.live.chat.block"], blockSay, () => _ = _chat.BlockAuthorAsync(target), "flat"));
            }

            row.Append(actions);
            _chatMessagesBox.Append(row);
        }

        // Moderation notice + Undo
        if (_chat.ChatNoticeKey is { } cnk)
        {
            _chatNoticeRow.SetVisible(true);
            _chatNoticeLabel.SetText(_l[cnk]);
            if (_chat.ChatNoticeIsError) _chatNoticeLabel.AddCssClass("error");
            else _chatNoticeLabel.RemoveCssClass("error");
            _undoRemoveButton.SetVisible(_chat.UndoMessage != null);
        }
        else
        {
            _chatNoticeRow.SetVisible(false);
        }

        // Composer
        var streamActive = _vm.SelectedStream is { IsSettled: false } && _vm.Phase != StudioGoLivePhase.Ended && _chat.Status != StudioLiveChatLoadStatus.Closed;
        _chatNotOpenLabel.SetVisible(streamActive && !_chat.CanPost);
        _composerBox.SetVisible(streamActive && _chat.CanPost);
        if (streamActive && _chat.CanPost)
        {
            _syncing = true;
            try
            {
                SetText(_chatEntry, _chat.DraftMessage);
            }
            finally
            {
                _syncing = false;
            }

            var sendText = _chat.WaitSecondsRemaining > 0
                ? _l.Format("studio.live.chat.wait", _l.Number(_chat.WaitSecondsRemaining))
                : _chat.IsSending ? _l["studio.live.chat.sending"] : _l["studio.live.chat.send"];
            _chatSendButton.SetLabel(sendText);
            _chatSendButton.SetSensitive(_chat.CanSend);
            _chatEntry.SetEditable(!_chat.IsSending);
            Ui.Status(_chatCounterLabel, _chat.ShowCharacterCounter ? _l.Format("studio.live.chat.left", _l.Number(_chat.RemainingCharacters)) : null);
            Ui.Status(_composerErrorLabel, _chat.ComposerErrorKey is { } cek ? _l[cek] : null);
        }

        // Settings card
        if (_chat.CanManageSettings)
        {
            var edited = _chat.EditedSettings;
            _syncing = true;
            try
            {
                if (_allowChatCheck.GetActive() != edited.AllowChat) _allowChatCheck.SetActive(edited.AllowChat);
                if (_chatReplayCheck.GetActive() != edited.ChatReplay) _chatReplayCheck.SetActive(edited.ChatReplay);
                if (_subscribersOnlyCheck.GetActive() != edited.SubscribersOnly) _subscribersOnlyCheck.SetActive(edited.SubscribersOnly);
                var slowIdx = Math.Max(0, Array.IndexOf(SlowModes, edited.SlowModeSeconds));
                if (_slowModeDrop.GetSelected() != (uint)slowIdx) _slowModeDrop.SetSelected((uint)slowIdx);
                var holdIdx = Math.Max(0, Array.IndexOf(AiHolds, edited.AiHold));
                if (_aiHoldDrop.GetSelected() != (uint)holdIdx) _aiHoldDrop.SetSelected((uint)holdIdx);
            }
            finally
            {
                _syncing = false;
            }
        }
    }

    private static string StatusKey(StudioLiveStatus status) => status switch
    {
        StudioLiveStatus.Live => "live",
        StudioLiveStatus.Ended => "ended",
        StudioLiveStatus.Cancelled => "cancelled",
        _ => "scheduled",
    };

    private static void SetText(Gtk.Entry entry, string value)
    {
        if (entry.GetText() != value) entry.SetText(value);
    }

    private void CopyPublicText(string text)
    {
        _ownedClipboardContentHandle = IntPtr.Zero;
        Gdk.Display.GetDefault()?.GetClipboard().SetText(text);
    }

    private void CopySecretText(string secret)
    {
        var cb = Gdk.Display.GetDefault()?.GetClipboard();
        if (cb == null) return;
        cb.SetText(secret);
        _ownedClipboardContentHandle = cb.GetContent()?.Handle.DangerousGetHandle() ?? IntPtr.Zero;
    }

    private bool ClearOwnedSecret()
    {
        var owned = _ownedClipboardContentHandle;
        _ownedClipboardContentHandle = IntPtr.Zero;
        if (owned == IntPtr.Zero) return true;
        var cb = Gdk.Display.GetDefault()?.GetClipboard();
        if (cb != null && cb.IsLocal() && cb.GetContent() is { } current && current.Handle.DangerousGetHandle() == owned)
        {
            cb.SetContent(null);
        }

        return true;
    }

    private async Task<string?> PickFolderAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.live.obs.pickFolder"]);
            var folder = await dialog.SelectFolderAsync(_window);
            return folder?.GetPath();
        }
        catch (GLib.GException)
        {
            return null;
        }
    }

    private async Task<string?> PickSaveServiceAsync(string suggested)
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.live.obs.saveFileTitle"]);
            dialog.SetInitialName(suggested);
            var file = await dialog.SaveAsync(_window);
            return file?.GetPath();
        }
        catch (GLib.GException)
        {
            return null;
        }
    }
}
