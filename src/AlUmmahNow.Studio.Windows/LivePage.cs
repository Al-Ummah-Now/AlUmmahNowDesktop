using System.Runtime.InteropServices;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Videos;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio Live control room (E19 19.7, Lantern Glass): stream list and creation, live-refreshed stream health with
/// Go live / End stream controls, hidden-by-default stream key and server URL with copy actions, OBS export, and
/// live chat with moderation and chat settings.
/// </summary>
internal sealed partial class LivePage
{
    private static readonly int[] SlowModes = StudioLiveChatSettings.AllowedSlowModes.ToArray();
    private static readonly string[] AiHolds = StudioLiveChatSettings.AllowedAiHolds.ToArray();

    private readonly Localizer _l;
    private readonly StudioLiveViewModel _vm;
    private readonly StudioLiveChatViewModel _chat;

    private readonly TextBlock _quota;
    private readonly TextBlock _readOnly;
    private readonly TextBlock _error;
    private readonly TextBlock _notice;

    private readonly FrameworkElement _createCard;
    private readonly TextBox _titleBox;
    private readonly TextBox _descBox;
    private readonly CheckBox _privateCheck;
    private readonly Button _createButton;
    private readonly TextBlock _titleProblem;

    private readonly TextBlock _loadingStreams;
    private readonly TextBlock _emptyStreams;
    private readonly Button _retryStreams;
    private readonly StackPanel _streamsBox = new() { Spacing = 8 };
    private readonly Button _loadMoreButton;

    private readonly FrameworkElement _healthCard;
    private readonly TextBlock _healthStreamTitle;
    private readonly TextBlock _phaseHeadline;
    private readonly TextBlock _startedAtText;
    private readonly (Border Tile, TextBlock Value) _connMetric;
    private readonly (Border Tile, TextBlock Value) _signalMetric;
    private readonly (Border Tile, TextBlock Value) _bitrateMetric;
    private readonly (Border Tile, TextBlock Value) _droppedMetric;
    private readonly (Border Tile, TextBlock Value) _watchingMetric;
    private readonly TextBlock _recordingStatus;
    private readonly WrapRow _healthActions = new();
    private readonly Button _deviceButton;
    private readonly Button _goLiveButton;
    private readonly Button _endStreamButton;

    private readonly TextBlock _selectedTitle;
    private readonly TextBlock _encoderState;
    private readonly TextBlock _ingestError;
    private readonly StackPanel _credentialsBox = new() { Spacing = 10 };
    private readonly TextBox _serverUrlBox;
    private readonly (Border Box, TextBlock Text) _streamKeyField;
    private readonly Button _revealKeyButton;
    private readonly (Border Box, TextBlock Text) _ffmpegField;
    private readonly TextBlock _protocolHelp;
    private readonly WrapRow _obsActions = new();
    private readonly Button _exportObsButton;
    private readonly Button _saveServiceButton;

    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const uint GmemZeroInit = 0x0040;
    private static long _nextSecretToken;
    private static uint _cfExcludeFromMonitor;
    private static uint _cfCanIncludeInHistory;
    private static uint _cfCanUploadToCloud;
    private static uint _cfStudioSecretToken;

    private readonly object _clipboardGate = new();

    private readonly FrameworkElement _chatCard;
    private readonly Border _pinnedBanner;
    private readonly TextBlock _pinnedAuthor;
    private readonly TextBlock _pinnedText;
    private readonly Button _unpinBannerButton;
    private readonly StackPanel _heldSection = new() { Spacing = 6 };
    private readonly TextBlock _heldHeading;
    private readonly StackPanel _heldList = new() { Spacing = 6 };
    private readonly Button _loadOlderChatButton;
    private readonly TextBlock _chatStatusText;
    private readonly Button _retryChatButton;
    private readonly StackPanel _chatMessagesBox = new() { Spacing = 6 };
    private readonly Grid _chatNoticeRow = new() { ColumnSpacing = 8 };
    private readonly TextBlock _chatNoticeText;
    private readonly Button _undoRemoveButton;
    private readonly TextBlock _chatNotOpenText;
    private readonly StackPanel _composerBox = new() { Spacing = 6 };
    private readonly TextBox _chatInput;
    private readonly Button _chatSendButton;
    private readonly TextBlock _chatCounterText;
    private readonly TextBlock _composerErrorText;

    private readonly FrameworkElement _chatSettingsCard;
    private readonly CheckBox _allowChatCheck;
    private readonly CheckBox _chatReplayCheck;
    private readonly CheckBox _subscribersOnlyCheck;
    private readonly ComboBox _slowModeCombo;
    private readonly ComboBox _aiHoldCombo;
    private readonly TextBlock _settingsNoticeText;
    private readonly Button _saveSettingsButton;
    private readonly Grid _saveRow;
    private bool _syncing;
    private string? _pendingSecretText;
    private ulong _pendingSecretToken;

    public LivePage(
        Localizer l,
        StudioLiveViewModel vm,
        Func<XamlRoot?> root,
        Func<Task<string?>> pickFolder,
        Func<string, Task<string?>> pickSaveService, WindowsLiveSource? source)
    {
        _l = l;
        _vm = vm;
        _chat = vm.Chat;
        _vm.Confirm = ConfirmKeys.For(root, l);
        _vm.CopyToClipboard = CopyPublicText;
        _vm.CopySecretToClipboard = CopySecretText;
        _vm.ClearOwnedSecretFromClipboard = ClearOwnedSecret;
        _vm.PickObsFolder = pickFolder;
        _vm.PickObsServiceSavePath = pickSaveService;

        Root = new StackPanel { Spacing = 18, Padding = new Thickness(16, 4, 16, 8) };

        _quota = MutedLine();
        _readOnly = MutedLine();
        _error = DangerLine();
        _notice = AccentLine();
        Root.Children.Add(_quota);
        Root.Children.Add(_readOnly);
        Root.Children.Add(_error);
        Root.Children.Add(_notice);

        string H(string key) => l[key].Replace("_", "", StringComparison.Ordinal);

        // Card 1: New live stream (shown when active channel has live.manage)
        var createBody = new StackPanel { Spacing = 10 };
        createBody.Children.Add(CardHeading(l["studio.live.newStream"]));
        _titleBox = new TextBox
        {
            Header = H("studio.live.title"),
            TextReadingOrder = TextReadingOrder.DetectFromContent,
            TextAlignment = TextAlignment.DetectFromContent,
        };
        AutomationProperties.SetName(_titleBox, H("studio.live.title"));
        AutomationProperties.SetAutomationId(_titleBox, "LiveDraftTitle");
        _titleBox.TextChanged += (_, _) =>
        {
            if (!_syncing) _vm.DraftTitle = _titleBox.Text;
            RenderTitleProblem();
        };
        createBody.Children.Add(_titleBox);
        _titleProblem = Ui.TitleProblem(l, "");
        createBody.Children.Add(_titleProblem);

        _descBox = new TextBox
        {
            Header = H("studio.live.description"),
            MaxLength = StudioLiveStream.MaxDescriptionChars,
            TextReadingOrder = TextReadingOrder.DetectFromContent,
            TextAlignment = TextAlignment.DetectFromContent,
        };
        AutomationProperties.SetName(_descBox, H("studio.live.description"));
        AutomationProperties.SetAutomationId(_descBox, "LiveDraftDescription");
        _descBox.TextChanged += (_, _) =>
        {
            if (!_syncing) _vm.DraftDescription = _descBox.Text;
        };
        createBody.Children.Add(_descBox);

        var privateRow = new StackPanel { Spacing = 2 };
        _privateCheck = new CheckBox { Content = l["studio.live.private"] };
        AutomationProperties.SetName(_privateCheck, l["studio.live.private"]);
        AutomationProperties.SetAutomationId(_privateCheck, "LiveDraftPrivate");
        _privateCheck.Checked += (_, _) => { if (!_syncing) _vm.DraftIsPrivate = true; };
        _privateCheck.Unchecked += (_, _) => { if (!_syncing) _vm.DraftIsPrivate = false; };
        privateRow.Children.Add(_privateCheck);
        privateRow.Children.Add(MutedLine(l["studio.live.privateHint"]));
        createBody.Children.Add(privateRow);

        BuildPlanForms(l);
        createBody.Children.Add(_streamExtras);
        _createButton = Ui.Button(l["studio.live.create"], () => _vm.CreateStreamAsync(), accent: true, id: "LiveCreateStream");
        _createCard = LanternGlass.Card(createBody, _createButton);
        Root.Children.Add(_kindChoice);
        var encoder = new StackPanel { Spacing = 18 };
        BuildDevice(encoder, source, root);
        Root.Children.Add(encoder);
        encoder.Children.Add(_createCard);
        encoder.Children.Add(_premiereCard);

        // Card 2: Channel's live streams
        var streamsBody = new StackPanel { Spacing = 10 };
        var streamsHeader = new Grid { ColumnSpacing = 8 };
        streamsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        streamsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        streamsHeader.Children.Add(CardHeading(l["studio.live.streams"]));
        _retryStreams = Ui.Button(l["studio.live.retry"], () => _vm.LoadAsync(), id: "LiveRetryStreams");
        Grid.SetColumn(_retryStreams, 1);
        streamsHeader.Children.Add(_retryStreams);
        streamsBody.Children.Add(streamsHeader);

        _loadingStreams = MutedLine();
        _emptyStreams = MutedLine(l["studio.live.empty"]);
        streamsBody.Children.Add(_loadingStreams);
        streamsBody.Children.Add(_emptyStreams);
        streamsBody.Children.Add(_streamsBox);

        _loadMoreButton = Ui.Button(l["studio.live.loadMore"], () => _vm.LoadMoreAsync(), id: "LiveLoadMore");
        streamsBody.Children.Add(_loadMoreButton);
        encoder.Children.Add(LanternGlass.Card(streamsBody));
        BuildPlanCards(l);
        encoder.Children.Add(_manageCard);

        // Card 3: Stream health & Go live / End stream controls
        var healthBody = new StackPanel { Spacing = 10 };
        healthBody.Children.Add(CardHeading(l["studio.live.health.title"]));
        _healthStreamTitle = MutedLine();
        _phaseHeadline = BoldLine();
        _startedAtText = MutedLine();
        healthBody.Children.Add(_healthStreamTitle);
        healthBody.Children.Add(_phaseHeadline);
        healthBody.Children.Add(_startedAtText);

        var metricsRow = new WrapRow();
        _connMetric = MetricTile(l["studio.live.health.connection"], "LiveMetricConnection");
        _signalMetric = MetricTile(l["studio.live.health.signal"], "LiveMetricSignal");
        _bitrateMetric = MetricTile(l["studio.live.health.bitrate"], "LiveMetricBitrate");
        _droppedMetric = MetricTile(l["studio.live.health.droppedFrames"], "LiveMetricDropped");
        _watchingMetric = MetricTile(l["studio.live.health.watching"], "LiveMetricWatching");
        metricsRow.Children.Add(_connMetric.Tile);
        metricsRow.Children.Add(_signalMetric.Tile);
        metricsRow.Children.Add(_bitrateMetric.Tile);
        metricsRow.Children.Add(_droppedMetric.Tile);
        metricsRow.Children.Add(_watchingMetric.Tile);
        healthBody.Children.Add(metricsRow);

        _recordingStatus = MutedLine();
        healthBody.Children.Add(_recordingStatus);

        _goLiveButton = Ui.Button(l["studio.live.goLive"], () => _vm.GoLiveAsync(), accent: true, id: "LiveGoLive");
        _endStreamButton = Ui.Button(l["studio.live.endStream"], () => _vm.EndStreamAsync(), id: "LiveEndStream");
        _endStreamButton.Background = LanternGlass.Res("StudioDangerFillBrush");
        _endStreamButton.Foreground = LanternGlass.Res("StudioOnDangerFillBrush");
        _endStreamButton.BorderBrush = LanternGlass.Res("StudioDangerEdgeBrush");
        _deviceButton = Ui.Button(l["studio.device.this"], vm.PreviewSelectedAsync, name: l.Join(l["studio.live.goLive"], l["studio.device.this"]));
        _healthActions.Children.Add(_deviceButton);
        _healthActions.Children.Add(_goLiveButton);
        _healthActions.Children.Add(_endStreamButton);
        healthBody.Children.Add(_healthActions);
        _healthCard = LanternGlass.Card(healthBody);
        encoder.Children.Add(_healthCard);

        // Card 4: Encoder settings & one-click OBS export
        var encoderBody = new StackPanel { Spacing = 10 };
        encoderBody.Children.Add(CardHeading(l["studio.live.encoder"]));
        _selectedTitle = MutedLine();
        _encoderState = MutedLine();
        _ingestError = DangerLine();
        encoderBody.Children.Add(_selectedTitle);
        encoderBody.Children.Add(_encoderState);
        encoderBody.Children.Add(_ingestError);

        // Server URL, stream key and ffmpeg command are strictly LTR so they never mirror in RTL.
        // Revealed credentials use non-selectable TextBlocks so Ctrl+C cannot bypass secret clipboard protections.
        _serverUrlBox = ReadOnlyLtrBox(H("studio.live.serverUrl"), "LiveServerUrl");
        var copyUrl = Ui.Button(l["studio.live.copy"], () => _vm.CopyServerUrl(), name: l["studio.live.copyServerUrl"], id: "LiveCopyServerUrl");
        _credentialsBox.Children.Add(CredentialRow(H("studio.live.serverUrl"), _serverUrlBox, copyUrl));

        _streamKeyField = NonSelectableLtrField(H("studio.live.streamKey"), "LiveStreamKey", () => _vm.CopyStreamKey());
        _revealKeyButton = Ui.Button(l["studio.live.reveal"], () => _vm.ToggleRevealKey(), name: l["studio.live.revealKey"], id: "LiveRevealKey");
        var copyKey = Ui.Button(l["studio.live.copy"], () => _vm.CopyStreamKey(), name: l["studio.live.copyStreamKey"], id: "LiveCopyStreamKey");
        _credentialsBox.Children.Add(CredentialRow(H("studio.live.streamKey"), _streamKeyField.Box, _revealKeyButton, copyKey));
        _credentialsBox.Children.Add(MutedLine(l["studio.live.keyWarning"]));

        _ffmpegField = NonSelectableLtrField(H("studio.live.ffmpeg"), "LiveFfmpegCommand", () => _vm.CopyFfmpegCommand());
        var copyFfmpeg = Ui.Button(l["studio.live.copy"], () => _vm.CopyFfmpegCommand(), name: l["studio.live.copyFfmpeg"], id: "LiveCopyFfmpeg");
        _credentialsBox.Children.Add(CredentialRow(H("studio.live.ffmpeg"), _ffmpegField.Box, copyFfmpeg));

        _protocolHelp = MutedLine();
        _credentialsBox.Children.Add(_protocolHelp);
        encoderBody.Children.Add(_credentialsBox);

        _saveServiceButton = Ui.Button(l["studio.live.obs.saveService"], () => _vm.SaveObsServiceFileAsync(), id: "LiveSaveObsService");
        _exportObsButton = Ui.Button(l["studio.live.obs.export"], () => _vm.ExportToObsAsync(), accent: true, id: "LiveExportObs");
        _obsActions.Children.Add(_saveServiceButton);
        _obsActions.Children.Add(_exportObsButton);
        encoderBody.Children.Add(_obsActions);
        encoder.Children.Add(LanternGlass.Card(encoderBody));

        // Card 5: Live chat & moderation
        var chatBody = new StackPanel { Spacing = 10 };
        chatBody.Children.Add(CardHeading(l["studio.live.chat.title"]));

        var pinnedGrid = new Grid { ColumnSpacing = 10 };
        pinnedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pinnedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var pinnedStack = new StackPanel { Spacing = 2 };
        _pinnedAuthor = BoldLine();
        _pinnedText = BodyLine();
        pinnedStack.Children.Add(_pinnedAuthor);
        pinnedStack.Children.Add(_pinnedText);
        pinnedGrid.Children.Add(pinnedStack);
        _unpinBannerButton = Ui.Button(l["studio.live.chat.unpin"], () =>
        {
            if (_chat.PinnedMessage is { } p) Ui.Observe(_chat.PinOrUnpinAsync(p), "PinOrUnpinAsync");
        }, id: "LiveChatUnpinBanner");
        _unpinBannerButton.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_unpinBannerButton, 1);
        pinnedGrid.Children.Add(_unpinBannerButton);
        _pinnedBanner = InnerSurface(pinnedGrid);
        chatBody.Children.Add(_pinnedBanner);

        _heldHeading = BoldLine();
        _heldSection.Children.Add(_heldHeading);
        _heldSection.Children.Add(_heldList);
        chatBody.Children.Add(_heldSection);

        _loadOlderChatButton = Ui.Button(l["studio.live.chat.older"], () => _chat.LoadOlderAsync(), id: "LiveChatLoadOlder");
        chatBody.Children.Add(_loadOlderChatButton);

        _chatStatusText = MutedLine();
        _retryChatButton = Ui.Button(l["studio.live.retry"], () => _chat.ReloadAsync(), id: "LiveChatRetry");
        chatBody.Children.Add(_chatStatusText);
        chatBody.Children.Add(_retryChatButton);
        chatBody.Children.Add(_chatMessagesBox);

        _chatNoticeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _chatNoticeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _chatNoticeText = AccentLine();
        _chatNoticeText.VerticalAlignment = VerticalAlignment.Center;
        _undoRemoveButton = Ui.Button(l["studio.live.chat.undo"], () => _chat.UndoRemoveAsync(), id: "LiveChatUndo");
        Grid.SetColumn(_undoRemoveButton, 1);
        _chatNoticeRow.Children.Add(_chatNoticeText);
        _chatNoticeRow.Children.Add(_undoRemoveButton);
        chatBody.Children.Add(_chatNoticeRow);

        _chatNotOpenText = MutedLine(l["studio.live.chat.notOpen"]);
        chatBody.Children.Add(_chatNotOpenText);

        var inputGrid = new Grid { ColumnSpacing = 8 };
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _chatInput = new TextBox
        {
            PlaceholderText = l["studio.live.chat.placeholder"],
            TextReadingOrder = TextReadingOrder.DetectFromContent,
            TextAlignment = TextAlignment.DetectFromContent,
        };
        AutomationProperties.SetName(_chatInput, l["studio.live.chat.placeholder"]);
        AutomationProperties.SetAutomationId(_chatInput, "LiveChatInput");
        _chatInput.TextChanged += (_, _) =>
        {
            if (!_syncing) _chat.DraftMessage = _chatInput.Text;
        };
        _chatInput.KeyDown += (_, e) =>
        {
            if (e.Key != global::Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Ui.Observe(_chat.SendMessageAsync(), "SendMessageAsync");
        };
        _chatSendButton = Ui.Button(l["studio.live.chat.send"], () => _chat.SendMessageAsync(), accent: true, id: "LiveChatSend");
        Grid.SetColumn(_chatSendButton, 1);
        inputGrid.Children.Add(_chatInput);
        inputGrid.Children.Add(_chatSendButton);
        _chatCounterText = MutedLine();
        _composerErrorText = DangerLine();
        _composerBox.Children.Add(inputGrid);
        _composerBox.Children.Add(_chatCounterText);
        _composerBox.Children.Add(_composerErrorText);
        chatBody.Children.Add(_composerBox);

        _chatCard = LanternGlass.Card(chatBody);
        encoder.Children.Add(_chatCard);

        // Card 6: Live chat settings
        var settingsBody = new StackPanel { Spacing = 10 };
        settingsBody.Children.Add(CardHeading(l["studio.live.chat.settings"]));

        _allowChatCheck = new CheckBox { Content = l["studio.live.chat.allowChat"] };
        AutomationProperties.SetName(_allowChatCheck, l["studio.live.chat.allowChat"]);
        AutomationProperties.SetAutomationId(_allowChatCheck, "LiveChatSettingAllow");
        _allowChatCheck.Checked += (_, _) => { if (!_syncing) _chat.EditSettings(s => s.AllowChat = true); };
        _allowChatCheck.Unchecked += (_, _) => { if (!_syncing) _chat.EditSettings(s => s.AllowChat = false); };
        settingsBody.Children.Add(_allowChatCheck);

        _chatReplayCheck = new CheckBox { Content = l["studio.live.chat.chatReplay"] };
        AutomationProperties.SetName(_chatReplayCheck, l["studio.live.chat.chatReplay"]);
        AutomationProperties.SetAutomationId(_chatReplayCheck, "LiveChatSettingReplay");
        _chatReplayCheck.Checked += (_, _) => { if (!_syncing) _chat.EditSettings(s => s.ChatReplay = true); };
        _chatReplayCheck.Unchecked += (_, _) => { if (!_syncing) _chat.EditSettings(s => s.ChatReplay = false); };
        settingsBody.Children.Add(_chatReplayCheck);

        _subscribersOnlyCheck = new CheckBox { Content = l["studio.live.chat.subscribersOnly"] };
        AutomationProperties.SetName(_subscribersOnlyCheck, l["studio.live.chat.subscribersOnly"]);
        AutomationProperties.SetAutomationId(_subscribersOnlyCheck, "LiveChatSettingSubscribers");
        _subscribersOnlyCheck.Checked += (_, _) => { if (!_syncing) _chat.EditSettings(s => s.SubscribersOnly = true); };
        _subscribersOnlyCheck.Unchecked += (_, _) => { if (!_syncing) _chat.EditSettings(s => s.SubscribersOnly = false); };
        settingsBody.Children.Add(_subscribersOnlyCheck);

        var slowOptions = SlowModes.Select(sec => sec == 0 ? l["studio.live.chat.slowModeOff"] : l.Plural("studio.live.chat.slowModeEvery", sec)).ToList();
        _slowModeCombo = new ComboBox
        {
            Header = H("studio.live.chat.slowMode"),
            ItemsSource = slowOptions,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(_slowModeCombo, H("studio.live.chat.slowMode"));
        AutomationProperties.SetAutomationId(_slowModeCombo, "LiveChatSettingSlowMode");
        _slowModeCombo.SelectionChanged += (_, _) =>
        {
            if (_syncing || _slowModeCombo.SelectedIndex < 0 || _slowModeCombo.SelectedIndex >= SlowModes.Length) return;
            _chat.EditSettings(s => s.SlowModeSeconds = SlowModes[_slowModeCombo.SelectedIndex]);
        };
        settingsBody.Children.Add(_slowModeCombo);

        var holdOptions = AiHolds.Select(h => l["studio.live.chat.aiHold." + h]).ToList();
        _aiHoldCombo = new ComboBox
        {
            Header = H("studio.live.chat.aiHold"),
            ItemsSource = holdOptions,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(_aiHoldCombo, H("studio.live.chat.aiHold"));
        AutomationProperties.SetAutomationId(_aiHoldCombo, "LiveChatSettingAiHold");
        _aiHoldCombo.SelectionChanged += (_, _) =>
        {
            if (_syncing || _aiHoldCombo.SelectedIndex < 0 || _aiHoldCombo.SelectedIndex >= AiHolds.Length) return;
            _chat.EditSettings(s => s.AiHold = AiHolds[_aiHoldCombo.SelectedIndex]);
        };
        settingsBody.Children.Add(_aiHoldCombo);

        _chatSettingsCard = LanternGlass.Card(settingsBody);

        // The open stream's settings come last: one Save stores them and the chat's
        encoder.Children.Add(_settingsCard);
        encoder.Children.Add(_chatSettingsCard);
        _settingsNoticeText = AccentLine();
        _saveSettingsButton = Ui.Button(l["studio.live.save"], () => _vm.SaveAsync(), id: "LiveSave");
        _saveRow = Ui.PageSave(_saveSettingsButton, _settingsNoticeText);
        encoder.Children.Add(_saveRow);

        _vm.PropertyChanged += (_, _) => Render();
        _chat.PropertyChanged += (_, _) => Render();
        Render();
    }

    public StackPanel Root { get; }

    private static Border InnerSurface(UIElement child) => new()
    {
        Padding = new Thickness(12, 8, 12, 8),
        CornerRadius = new CornerRadius(10),
        Background = LanternGlass.Res("StudioCardBrush"),
        BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
        BorderThickness = new Thickness(1),
        Child = child,
    };

    private static (Border Tile, TextBlock Value) MetricTile(string labelText, string id)
    {
        var value = BoldLine();
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(value);
        content.Children.Add(MutedLine(labelText));
        var tile = new Border
        {
            MinWidth = 128,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(10),
            Background = LanternGlass.Res("StudioCardBrush"),
            BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
            BorderThickness = new Thickness(1),
            Child = content,
        };
        AutomationProperties.SetAutomationId(tile, id);
        return (tile, value);
    }

    private void UpdateMetric((Border Tile, TextBlock Value) metric, string labelKey, string valueText)
    {
        metric.Value.Text = valueText;
        AutomationProperties.SetName(metric.Tile, _l.Join(_l[labelKey], valueText));
    }

    private static TextBlock CardHeading(string text)
    {
        var heading = new TextBlock
        {
            Text = text,
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            Foreground = LanternGlass.Res("StudioTextBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        return heading;
    }

    /// <summary>A title over the cap says so under its field, and the stream is not created until it is shorter.</summary>
    private void RenderTitleProblem()
    {
        var problem = VideoTitleText.Problem(_l, _titleBox.Text);
        Ui.Status(_titleProblem, problem);
        if (_createButton != null) _createButton.IsEnabled = _vm.CanManage && !_vm.IsCreating && problem == null;
    }

    private static TextBlock BoldLine(string text = "") => new()
    {
        Text = text,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = LanternGlass.Res("StudioTextBrush"),
        TextWrapping = TextWrapping.Wrap,
    };

    private static TextBlock BodyLine(string text = "") => new()
    {
        Text = text,
        Foreground = LanternGlass.Res("StudioTextBrush"),
        TextWrapping = TextWrapping.Wrap,
        TextReadingOrder = TextReadingOrder.DetectFromContent,
    };

    private static TextBlock MutedLine(string text = "") => new()
    {
        Text = text,
        Foreground = LanternGlass.Res("StudioMutedBrush"),
        TextWrapping = TextWrapping.Wrap,
    };

    private static TextBlock DangerLine() => new()
    {
        Foreground = LanternGlass.Res("StudioDangerBrush"),
        TextWrapping = TextWrapping.Wrap,
    };

    private static TextBlock AccentLine() => new()
    {
        Foreground = LanternGlass.Res("StudioLinkBrush"),
        TextWrapping = TextWrapping.Wrap,
    };

    private static TextBox ReadOnlyLtrBox(string label, string id)
    {
        var box = new TextBox
        {
            IsReadOnly = true,
            FlowDirection = FlowDirection.LeftToRight,
            TextReadingOrder = TextReadingOrder.UseFlowDirection,
            TextAlignment = TextAlignment.Left,
        };
        AutomationProperties.SetName(box, label);
        AutomationProperties.SetAutomationId(box, id);
        return box;
    }

    private static (Border Box, TextBlock Text) NonSelectableLtrField(string label, string id, Action onCopy)
    {
        var text = new TextBlock
        {
            IsTextSelectionEnabled = false,
            FlowDirection = FlowDirection.LeftToRight,
            TextReadingOrder = TextReadingOrder.UseFlowDirection,
            TextAlignment = TextAlignment.Left,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = LanternGlass.Res("StudioTextBrush"),
        };
        var box = new Border
        {
            MinHeight = 34,
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(6),
            Background = LanternGlass.Res("StudioCardBrush"),
            BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
            BorderThickness = new Thickness(1),
            FlowDirection = FlowDirection.LeftToRight,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden,
            Child = text,
        };
        box.PointerPressed += (_, e) =>
        {
            box.Focus(FocusState.Pointer);
            e.Handled = true;
        };
        var copyAccelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Key = global::Windows.System.VirtualKey.C,
            Modifiers = global::Windows.System.VirtualKeyModifiers.Control,
            ScopeOwner = box,
        };
        copyAccelerator.Invoked += (_, e) =>
        {
            onCopy();
            e.Handled = true;
        };
        box.KeyboardAccelerators.Add(copyAccelerator);
        AutomationProperties.SetName(box, label);
        AutomationProperties.SetAutomationId(box, id);
        return (box, text);
    }

    private static StackPanel CredentialRow(string labelText, FrameworkElement field, params Button[] actions)
    {
        var block = new StackPanel { Spacing = 4 };
        block.Children.Add(new TextBlock
        {
            Text = labelText,
            Foreground = LanternGlass.Res("StudioTextBrush"),
            TextWrapping = TextWrapping.Wrap,
        });

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(field);
        for (var i = 0; i < actions.Length; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(actions[i], i + 1);
            row.Children.Add(actions[i]);
        }

        block.Children.Add(row);
        return block;
    }

    private void Render()
    {
        Ui.Status(_quota, _vm.QuotaLine(_l));
        Ui.Status(_readOnly, _vm.ActiveChannel != null && !_vm.CanManage ? _l["studio.live.readOnly"] : null);
        Ui.Status(_error, _vm.ErrorKey is { } err ? VideoTitleText.Show(_l, err) : null);
        Ui.Status(_notice, _vm.FormattedNotice(_l));

        _createCard.Visibility = _vm.ShowsStreamForm ? Visibility.Visible : Visibility.Collapsed;
        RenderPlan();
        _syncing = true;
        try
        {
            SetText(_titleBox, _vm.DraftTitle);
            SetText(_descBox, _vm.DraftDescription);
            if (_privateCheck.IsChecked != _vm.DraftIsPrivate) _privateCheck.IsChecked = _vm.DraftIsPrivate;
        }
        finally
        {
            _syncing = false;
        }

        var createLabel = _vm.IsCreating ? _l["studio.live.creating"] : _l["studio.live.create"];
        _createButton.Content = createLabel;
        AutomationProperties.SetName(_createButton, createLabel);
        RenderTitleProblem();
        _titleBox.IsReadOnly = !_vm.CanManage || _vm.IsCreating;
        _descBox.IsReadOnly = !_vm.CanManage || _vm.IsCreating;
        _privateCheck.IsEnabled = _vm.CanManage && !_vm.IsCreating;

        Ui.Status(_loadingStreams, _vm.IsLoading ? _l["studio.shell.loading"] : null);
        _retryStreams.Visibility = _vm.ErrorKey == "studio.live.loadFailed" && !_vm.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        _emptyStreams.Visibility = !_vm.IsLoading && _vm.ErrorKey != "studio.live.loadFailed" && _vm.Streams.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _loadMoreButton.Visibility = _vm.HasMore ? Visibility.Visible : Visibility.Collapsed;
        _loadMoreButton.IsEnabled = !_vm.IsLoadingMore;

        _streamsBox.Children.Clear();
        foreach (var stream in _vm.Streams)
        {
            var row = new Grid
            {
                ColumnSpacing = 12,
                Padding = new Thickness(14, 10, 14, 10),
                Background = LanternGlass.Res("StudioCardBrush"),
                BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(Ui.Clamp(BoldLine(stream.Title)));

            var statusText = _l["studio.live.status." + StatusKey(stream.Status)];
            var kindText = stream.HasEncoderIngest ? null : _l["studio.live.premiere"];
            var visText = stream.IsPrivate ? _l["studio.live.private"] : null;
            var eventText = stream.EventType is { } type ? _l[LivePlan.EventKey(type)] : null;
            text.Children.Add(MutedLine(_l.Join(statusText, kindText, eventText, visText, StudioLiveViewModel.RowWhen(_l, stream))));
            row.Children.Add(text);

            var actions = Ui.Row(8);
            actions.VerticalAlignment = VerticalAlignment.Center;
            if (_vm.SelectedStream?.Id == stream.Id)
            {
                actions.Children.Add(new TextBlock
                {
                    Text = _l["studio.live.selected"],
                    Foreground = LanternGlass.Res("StudioLinkBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            else
            {
                var target = stream;
                actions.Children.Add(Ui.Button(
                    _l["studio.live.select"],
                    () => _vm.SelectStreamAsync(target),
                    name: _l.Format("studio.live.selectName", stream.Title),
                    id: "LiveOpen_" + stream.Id));
            }

            {
                var target = stream;
                actions.Children.Add(Ui.Button(
                    _l["studio.live.watch"],
                    () => _vm.OpenWatch(target),
                    name: _l.Format("studio.live.watchName", stream.Title),
                    id: "LiveWatch_" + stream.Id));
            }

            if (_vm.CanManage)
            {
                var target = stream;
                actions.Children.Add(Ui.Button(
                    _l["studio.live.delete"],
                    () => _vm.DeleteStreamAsync(target),
                    name: _l.Format("studio.live.deleteName", stream.Title),
                    id: "LiveDelete_" + stream.Id));
            }

            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);
            _streamsBox.Children.Add(row);
        }

        var sel = _vm.SelectedStream;

        // Stream health card
        var showHealth = sel is { HasEncoderIngest: true };
        _healthCard.Visibility = showHealth ? Visibility.Visible : Visibility.Collapsed;
        if (showHealth)
        {
            Ui.Status(_healthStreamTitle, sel!.Title);
            _phaseHeadline.Text = _l[_vm.PhaseHeadlineKey];
            Ui.Status(_startedAtText, _vm.StartedAtDisplay(_l));
            UpdateMetric(_connMetric, "studio.live.health.connection", _l[_vm.ConnectionStateKey]);
            UpdateMetric(_signalMetric, "studio.live.health.signal", _l[_vm.SignalStateKey]);
            UpdateMetric(_bitrateMetric, "studio.live.health.bitrate", _vm.BitrateDisplay(_l));
            UpdateMetric(_droppedMetric, "studio.live.health.droppedFrames", _vm.DroppedFramesDisplay(_l));
            UpdateMetric(_watchingMetric, "studio.live.health.watching", _vm.WatchingDisplay(_l));
            Ui.Status(_recordingStatus, _vm.RecordingStatusKey is { } rk ? _l[rk] : null);

            var showGoLive = _vm.CanManage && _vm.Phase == StudioGoLivePhase.Ready;
            var showEnd = _vm.CanManage && (_vm.Phase == StudioGoLivePhase.Waiting || _vm.Phase == StudioGoLivePhase.Live);
            var chooseDevice = _vm.HasDevice && _vm.Offers.Streams;
            _deviceButton.Visibility = Shown(showGoLive && chooseDevice);
            _deviceButton.IsEnabled = _vm.CanGoLive;
            var goLabel = _vm.IsStarting ? _l["studio.live.starting"] : _l[chooseDevice ? "studio.device.encoder" : "studio.live.goLive"];
            _goLiveButton.Content = goLabel;
            AutomationProperties.SetName(_goLiveButton, goLabel);
            _goLiveButton.Visibility = showGoLive ? Visibility.Visible : Visibility.Collapsed;
            _goLiveButton.IsEnabled = _vm.CanGoLive;

            var endLabel = _vm.IsEnding ? _l["studio.live.ending"] : _l["studio.live.endStream"];
            _endStreamButton.Content = endLabel;
            AutomationProperties.SetName(_endStreamButton, endLabel);
            _endStreamButton.Visibility = showEnd ? Visibility.Visible : Visibility.Collapsed;
            _endStreamButton.IsEnabled = _vm.CanEndStream;
            _healthActions.Visibility = (showGoLive || showEnd) ? Visibility.Visible : Visibility.Collapsed;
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
        _credentialsBox.Visibility = hasIngest ? Visibility.Visible : Visibility.Collapsed;
        _obsActions.Visibility = hasIngest ? Visibility.Visible : Visibility.Collapsed;
        _exportObsButton.IsEnabled = hasIngest;
        _saveServiceButton.IsEnabled = hasIngest;

        if (_vm.Ingest is { } ingest)
        {
            SetText(_serverUrlBox, ingest.Url);
            _streamKeyField.Text.Text = _vm.DisplayedStreamKey;
            _ffmpegField.Text.Text = _vm.DisplayedFfmpegCommand;
            var revealText = _vm.IsKeyRevealed ? _l["studio.live.hide"] : _l["studio.live.reveal"];
            var revealSay = _vm.IsKeyRevealed ? _l["studio.live.hideKey"] : _l["studio.live.revealKey"];
            _revealKeyButton.Content = revealText;
            AutomationProperties.SetName(_revealKeyButton, revealSay);
            Ui.Status(_protocolHelp, _vm.ProtocolHelpKey is { } hk ? _l[hk] : null);
        }

        RenderChat();
        RenderSave();
    }

    private void RenderSave()
    {
        _saveRow.Visibility = Shown(_vm.ShowsSave);
        var label = _l[_vm.IsSaving ? "studio.live.saving" : "studio.live.save"];
        _saveSettingsButton.Content = label;
        AutomationProperties.SetName(_saveSettingsButton, label);
        _saveSettingsButton.IsEnabled = !_vm.IsSaving;
        var (key, isError) = _vm.SaveNotice;
        _settingsNoticeText.Foreground = LanternGlass.Res(isError ? "StudioDangerBrush" : "StudioLinkBrush");
        Ui.Status(_settingsNoticeText, key != null ? _l[key] : null);
    }

    private void RenderChat()
    {
        var showChat = _chat.IsVisible;
        _chatCard.Visibility = showChat ? Visibility.Visible : Visibility.Collapsed;
        _chatSettingsCard.Visibility = (showChat && _chat.CanManageSettings) ? Visibility.Visible : Visibility.Collapsed;
        if (!showChat) return;

        if (_chat.PinnedMessage is { } pinned)
        {
            _pinnedBanner.Visibility = Visibility.Visible;
            _pinnedAuthor.Text = _l.Join(_l["studio.live.chat.pinned"], pinned.AuthorName);
            _pinnedText.Text = pinned.Text;
            var canUnpin = _chat.CanPin(pinned);
            _unpinBannerButton.Visibility = canUnpin ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(_unpinBannerButton, _l.Format("studio.live.chat.unpinFor", pinned.AuthorName));
        }
        else
        {
            _pinnedBanner.Visibility = Visibility.Collapsed;
        }

        var showHeld = _chat.CanModerate && _chat.HeldMessages.Count > 0;
        _heldSection.Visibility = showHeld ? Visibility.Visible : Visibility.Collapsed;
        _heldList.Children.Clear();
        if (showHeld)
        {
            _heldHeading.Text = _l.Format("studio.live.chat.heldCount", _l.Number(_chat.HeldMessages.Count));
            foreach (var held in _chat.HeldMessages)
            {
                var target = held;
                var itemStack = new StackPanel { Spacing = 6 };
                itemStack.Children.Add(BoldLine(held.AuthorName));
                itemStack.Children.Add(BodyLine(held.Text));
                var actions = new WrapRow();
                actions.Children.Add(Ui.Button(
                    _l["studio.live.chat.heldShow"],
                    () => _chat.ApproveHeldAsync(target),
                    name: _l.Format("studio.live.chat.heldShowFor", held.AuthorName),
                    id: "LiveChatHeldShow_" + held.Id));
                actions.Children.Add(Ui.Button(
                    _l["studio.live.chat.heldRemove"],
                    () => _chat.RemoveHeldAsync(target),
                    name: _l.Format("studio.live.chat.heldRemoveFor", held.AuthorName),
                    id: "LiveChatHeldRemove_" + held.Id));
                itemStack.Children.Add(actions);
                _heldList.Children.Add(InnerSurface(itemStack));
            }
        }

        _loadOlderChatButton.Visibility = _chat.HasMore ? Visibility.Visible : Visibility.Collapsed;
        _loadOlderChatButton.IsEnabled = !_chat.IsLoadingOlder;

        string? emptyStatus = _chat.Messages.Count > 0 ? null : _chat.Status switch
        {
            StudioLiveChatLoadStatus.Loading => _l["studio.live.chat.loading"],
            StudioLiveChatLoadStatus.Failed => _l["studio.live.chat.failed"],
            StudioLiveChatLoadStatus.Closed => _l["studio.live.chat.closed"],
            _ => _l["studio.live.chat.empty"],
        };
        Ui.Status(_chatStatusText, emptyStatus);
        _retryChatButton.Visibility = (_chat.Messages.Count == 0 && _chat.Status == StudioLiveChatLoadStatus.Failed) ? Visibility.Visible : Visibility.Collapsed;

        _chatMessagesBox.Children.Clear();
        foreach (var msg in _chat.Messages)
        {
            var target = msg;
            var itemStack = new StackPanel { Spacing = 4 };
            var roleText = msg.AuthorRole == "owner" ? _l["studio.live.chat.owner"]
                : msg.AuthorRole == "moderator" ? _l["studio.live.chat.moderator"]
                : null;
            itemStack.Children.Add(BoldLine(_l.Join(msg.AuthorName, roleText)));
            itemStack.Children.Add(BodyLine(msg.Text));

            var actions = new WrapRow();
            if (_chat.CanPin(msg))
            {
                var isPinned = _chat.PinnedMessage?.Id == msg.Id;
                actions.Children.Add(Ui.Button(
                    _l[isPinned ? "studio.live.chat.unpin" : "studio.live.chat.pin"],
                    () => _chat.PinOrUnpinAsync(target),
                    name: _l.Format(isPinned ? "studio.live.chat.unpinFor" : "studio.live.chat.pinFor", msg.AuthorName),
                    id: "LiveChatPin_" + msg.Id));
            }

            if (_chat.CanRemove(msg))
            {
                actions.Children.Add(Ui.Button(
                    _l["studio.live.chat.remove"],
                    () => _chat.RemoveMessageAsync(target),
                    name: _l.Format("studio.live.chat.removeFor", msg.AuthorName),
                    id: "LiveChatRemove_" + msg.Id));
            }

            if (_chat.CanBlockAuthor(msg))
            {
                actions.Children.Add(Ui.Button(
                    _l["studio.live.chat.block"],
                    () => _chat.BlockAuthorAsync(target),
                    name: _l.Format("studio.live.chat.blockFor", msg.AuthorName),
                    id: "LiveChatBlock_" + msg.Id));
            }

            if (actions.Children.Count > 0) itemStack.Children.Add(actions);
            _chatMessagesBox.Children.Add(InnerSurface(itemStack));
        }

        if (_chat.ChatNoticeKey is { } cnk)
        {
            _chatNoticeRow.Visibility = Visibility.Visible;
            _chatNoticeText.Text = _l[cnk];
            _chatNoticeText.Foreground = LanternGlass.Res(_chat.ChatNoticeIsError ? "StudioDangerBrush" : "StudioLinkBrush");
            _undoRemoveButton.Visibility = _chat.UndoMessage != null ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            _chatNoticeRow.Visibility = Visibility.Collapsed;
        }

        var streamActive = _vm.SelectedStream is { IsSettled: false } && _vm.Phase != StudioGoLivePhase.Ended && _chat.Status != StudioLiveChatLoadStatus.Closed;
        _chatNotOpenText.Visibility = (streamActive && !_chat.CanPost) ? Visibility.Visible : Visibility.Collapsed;
        _composerBox.Visibility = (streamActive && _chat.CanPost) ? Visibility.Visible : Visibility.Collapsed;
        if (streamActive && _chat.CanPost)
        {
            _syncing = true;
            try
            {
                SetText(_chatInput, _chat.DraftMessage);
            }
            finally
            {
                _syncing = false;
            }

            var sendText = _chat.WaitSecondsRemaining > 0
                ? _l.Format("studio.live.chat.wait", _l.Number(_chat.WaitSecondsRemaining))
                : _chat.IsSending ? _l["studio.live.chat.sending"] : _l["studio.live.chat.send"];
            _chatSendButton.Content = sendText;
            AutomationProperties.SetName(_chatSendButton, sendText);
            _chatSendButton.IsEnabled = _chat.CanSend;
            _chatInput.IsReadOnly = _chat.IsSending;
            Ui.Status(_chatCounterText, _chat.ShowCharacterCounter ? _l.Format("studio.live.chat.left", _l.Number(_chat.RemainingCharacters)) : null);
            Ui.Status(_composerErrorText, _chat.ComposerErrorKey is { } cek ? _l[cek] : null);
        }

        if (_chat.CanManageSettings)
        {
            var edited = _chat.EditedSettings;
            _syncing = true;
            try
            {
                if (_allowChatCheck.IsChecked != edited.AllowChat) _allowChatCheck.IsChecked = edited.AllowChat;
                if (_chatReplayCheck.IsChecked != edited.ChatReplay) _chatReplayCheck.IsChecked = edited.ChatReplay;
                if (_subscribersOnlyCheck.IsChecked != edited.SubscribersOnly) _subscribersOnlyCheck.IsChecked = edited.SubscribersOnly;
                var slowIdx = Math.Max(0, Array.IndexOf(SlowModes, edited.SlowModeSeconds));
                if (_slowModeCombo.SelectedIndex != slowIdx) _slowModeCombo.SelectedIndex = slowIdx;
                var holdIdx = Math.Max(0, Array.IndexOf(AiHolds, edited.AiHold));
                if (_aiHoldCombo.SelectedIndex != holdIdx) _aiHoldCombo.SelectedIndex = holdIdx;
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

    private static void SetText(TextBox box, string value)
    {
        if (box.Text != value) box.Text = value;
    }

    private static void EnsureClipboardFormats()
    {
        if (_cfExcludeFromMonitor == 0) _cfExcludeFromMonitor = RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing");
        if (_cfCanIncludeInHistory == 0) _cfCanIncludeInHistory = RegisterClipboardFormatW("CanIncludeInClipboardHistory");
        if (_cfCanUploadToCloud == 0) _cfCanUploadToCloud = RegisterClipboardFormatW("CanUploadToCloudClipboard");
        if (_cfStudioSecretToken == 0) _cfStudioSecretToken = RegisterClipboardFormatW("AlUmmahNow.Studio.SecretOwnershipToken");
    }

    private static bool SetZeroDwordFormat(uint format)
    {
        if (format == 0) return false;
        var hMem = GlobalAlloc(GmemMoveable | GmemZeroInit, sizeof(uint));
        if (hMem == IntPtr.Zero) return false;
        if (SetClipboardData(format, hMem) == IntPtr.Zero)
        {
            _ = GlobalFree(hMem);
            return false;
        }

        return true;
    }

    private static bool SetUInt64Format(uint format, ulong value)
    {
        if (format == 0) return false;
        var hMem = GlobalAlloc(GmemMoveable, sizeof(ulong));
        if (hMem == IntPtr.Zero) return false;
        var ptr = GlobalLock(hMem);
        if (ptr == IntPtr.Zero)
        {
            _ = GlobalFree(hMem);
            return false;
        }

        try
        {
            Marshal.WriteInt64(ptr, (long)value);
        }
        finally
        {
            _ = GlobalUnlock(hMem);
        }

        if (SetClipboardData(format, hMem) == IntPtr.Zero)
        {
            _ = GlobalFree(hMem);
            return false;
        }

        return true;
    }

    private static bool TryReadClipboardUnicodeText(out string? text)
    {
        text = null;
        var hData = GetClipboardData(CfUnicodeText);
        if (hData == IntPtr.Zero) return false;
        var byteSize = GlobalSize(hData);
        if (byteSize == 0) return false;
        var ptr = GlobalLock(hData);
        if (ptr == IntPtr.Zero) return false;
        try
        {
            var maxChars = (int)Math.Min(byteSize / sizeof(char), 1_048_576);
            var chars = new char[maxChars];
            Marshal.Copy(ptr, chars, 0, maxChars);
            var nul = Array.IndexOf(chars, '\0');
            text = new string(chars, 0, nul >= 0 ? nul : maxChars);
            return true;
        }
        finally
        {
            _ = GlobalUnlock(hData);
        }
    }

    private static bool TryReadClipboardUInt64(uint format, out ulong value)
    {
        value = 0;
        var hData = GetClipboardData(format);
        if (hData == IntPtr.Zero) return false;
        if (GlobalSize(hData) < sizeof(ulong)) return false;
        var ptr = GlobalLock(hData);
        if (ptr == IntPtr.Zero) return false;
        try
        {
            value = (ulong)Marshal.ReadInt64(ptr);
            return true;
        }
        finally
        {
            _ = GlobalUnlock(hData);
        }
    }

    private void DropPendingSecret(string expectedText, ulong expectedToken)
    {
        lock (_clipboardGate)
        {
            if (_pendingSecretToken == expectedToken && string.Equals(_pendingSecretText, expectedText, StringComparison.Ordinal))
            {
                _pendingSecretText = null;
                _pendingSecretToken = 0;
            }
        }
    }

    private void CopyPublicText(string value)
    {
        try
        {
            var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(value);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            lock (_clipboardGate)
            {
                _pendingSecretText = null;
                _pendingSecretToken = 0;
            }
        }
        catch (Exception)
        {
        }
    }

    private void CopySecretText(string value)
    {
        var token = (ulong)Interlocked.Increment(ref _nextSecretToken);
        var byteCount = checked(((nuint)value.Length + 1) * sizeof(char));
        var deadline = Environment.TickCount64 + 200;
        while (true)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    if (!EmptyClipboard())
                    {
                        return;
                    }

                    lock (_clipboardGate)
                    {
                        _pendingSecretText = null;
                        _pendingSecretToken = 0;
                    }

                    EnsureClipboardFormats();
                    _ = SetZeroDwordFormat(_cfExcludeFromMonitor);
                    _ = SetZeroDwordFormat(_cfCanIncludeInHistory);
                    _ = SetZeroDwordFormat(_cfCanUploadToCloud);
                    var tokenSaved = SetUInt64Format(_cfStudioSecretToken, token);

                    var hText = GlobalAlloc(GmemMoveable, byteCount);
                    if (hText == IntPtr.Zero)
                    {
                        _ = EmptyClipboard();
                        return;
                    }

                    var ptr = GlobalLock(hText);
                    if (ptr == IntPtr.Zero)
                    {
                        _ = GlobalFree(hText);
                        _ = EmptyClipboard();
                        return;
                    }

                    try
                    {
                        Marshal.Copy(value.ToCharArray(), 0, ptr, value.Length);
                        Marshal.WriteInt16(ptr, value.Length * sizeof(char), 0);
                    }
                    finally
                    {
                        _ = GlobalUnlock(hText);
                    }

                    if (SetClipboardData(CfUnicodeText, hText) == IntPtr.Zero)
                    {
                        _ = GlobalFree(hText);
                        _ = EmptyClipboard();
                        return;
                    }

                    // Captured while OpenClipboard is still held so another copy cannot interleave before recording ownership.
                    lock (_clipboardGate)
                    {
                        _pendingSecretText = value;
                        _pendingSecretToken = tokenSaved ? token : 0;
                    }

                    return;
                }
                finally
                {
                    _ = CloseClipboard();
                }
            }

            if (Environment.TickCount64 >= deadline) return;
            Thread.Sleep(10);
        }
    }

    private bool ClearOwnedSecret(string secret) => TryClearOwnedSecretNow();

    public bool TryClearOwnedSecretNow()
    {
        string? expectedText;
        ulong expectedToken;
        lock (_clipboardGate)
        {
            expectedText = _pendingSecretText;
            expectedToken = _pendingSecretToken;
        }

        if (string.IsNullOrEmpty(expectedText))
        {
            return true;
        }

        var deadline = Environment.TickCount64 + 200;
        while (true)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    EnsureClipboardFormats();
                    if (!IsClipboardFormatAvailable(CfUnicodeText)
                        || (expectedToken != 0 && _cfStudioSecretToken != 0 && !IsClipboardFormatAvailable(_cfStudioSecretToken)))
                    {
                        // Content is no longer ours; drop pending record without erasing the current owner's clipboard.
                        DropPendingSecret(expectedText, expectedToken);
                        return true;
                    }

                    if (!TryReadClipboardUnicodeText(out var currentText))
                    {
                        return false;
                    }

                    var tokenMatches = true;
                    if (expectedToken != 0 && _cfStudioSecretToken != 0)
                    {
                        if (!TryReadClipboardUInt64(_cfStudioSecretToken, out var currentToken))
                        {
                            return false;
                        }

                        tokenMatches = currentToken == expectedToken;
                    }

                    if (!tokenMatches || !string.Equals(currentText, expectedText, StringComparison.Ordinal))
                    {
                        DropPendingSecret(expectedText, expectedToken);
                        return true;
                    }

                    if (!EmptyClipboard())
                    {
                        // Keep pending record intact so Tick() or awaited shutdown retries.
                        return false;
                    }

                    DropPendingSecret(expectedText, expectedToken);
                    return true;
                }
                finally
                {
                    _ = CloseClipboard();
                }
            }

            if (Environment.TickCount64 >= deadline)
            {
                return false;
            }

            Thread.Sleep(10);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint RegisterClipboardFormatW(string lpszFormat);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nuint GlobalSize(IntPtr hMem);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);
}
