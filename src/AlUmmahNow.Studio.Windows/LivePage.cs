using System.Runtime.InteropServices;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Live;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio Live control room (E19 19.7, Lantern Glass): stream list and creation, live-refreshed stream health with
/// Go live / End stream controls, hidden-by-default stream key and server URL with copy actions, and OBS export.
/// </summary>
internal sealed class LivePage
{
    private readonly Localizer _l;
    private readonly StudioLiveViewModel _vm;

    private readonly TextBlock _quota;
    private readonly TextBlock _readOnly;
    private readonly TextBlock _error;
    private readonly TextBlock _notice;

    private readonly FrameworkElement _createCard;
    private readonly TextBox _titleBox;
    private readonly TextBox _descBox;
    private readonly CheckBox _privateCheck;
    private readonly Button _createButton;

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
    private bool _syncing;
    private string? _pendingSecretText;
    private ulong _pendingSecretToken;

    public LivePage(
        Localizer l,
        StudioLiveViewModel vm,
        Func<XamlRoot?> root,
        Func<Task<string?>> pickFolder,
        Func<string, Task<string?>> pickSaveService)
    {
        _l = l;
        _vm = vm;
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
            MaxLength = StudioLiveStream.MaxTitleChars,
            TextReadingOrder = TextReadingOrder.DetectFromContent,
            TextAlignment = TextAlignment.DetectFromContent,
        };
        AutomationProperties.SetName(_titleBox, H("studio.live.title"));
        AutomationProperties.SetAutomationId(_titleBox, "LiveDraftTitle");
        _titleBox.TextChanged += (_, _) =>
        {
            if (!_syncing) _vm.DraftTitle = _titleBox.Text;
        };
        createBody.Children.Add(_titleBox);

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

        _createButton = Ui.Button(l["studio.live.create"], () => _ = _vm.CreateStreamAsync(), accent: true, id: "LiveCreateStream");
        _createCard = LanternGlass.Card(createBody, _createButton);
        Root.Children.Add(_createCard);

        // Card 2: Channel's live streams
        var streamsBody = new StackPanel { Spacing = 10 };
        var streamsHeader = new Grid { ColumnSpacing = 8 };
        streamsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        streamsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        streamsHeader.Children.Add(CardHeading(l["studio.live.streams"]));
        _retryStreams = Ui.Button(l["studio.live.retry"], () => _ = _vm.LoadAsync(), id: "LiveRetryStreams");
        Grid.SetColumn(_retryStreams, 1);
        streamsHeader.Children.Add(_retryStreams);
        streamsBody.Children.Add(streamsHeader);

        _loadingStreams = MutedLine();
        _emptyStreams = MutedLine(l["studio.live.empty"]);
        streamsBody.Children.Add(_loadingStreams);
        streamsBody.Children.Add(_emptyStreams);
        streamsBody.Children.Add(_streamsBox);

        _loadMoreButton = Ui.Button(l["studio.live.loadMore"], () => _ = _vm.LoadMoreAsync(), id: "LiveLoadMore");
        streamsBody.Children.Add(_loadMoreButton);
        Root.Children.Add(LanternGlass.Card(streamsBody));

        // Card 3: Stream health & Go live / End stream controls
        var healthBody = new StackPanel { Spacing = 10 };
        healthBody.Children.Add(CardHeading(l["studio.live.health.title"]));
        _healthStreamTitle = MutedLine();
        _phaseHeadline = new TextBlock
        {
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = LanternGlass.Res("StudioTextBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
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

        _goLiveButton = Ui.Button(l["studio.live.goLive"], () => _ = _vm.GoLiveAsync(), accent: true, id: "LiveGoLive");
        _endStreamButton = Ui.Button(l["studio.live.endStream"], () => _ = _vm.EndStreamAsync(), id: "LiveEndStream");
        _endStreamButton.Background = LanternGlass.Res("StudioDangerFillBrush");
        _endStreamButton.Foreground = LanternGlass.Res("StudioOnDangerFillBrush");
        _endStreamButton.BorderBrush = LanternGlass.Res("StudioDangerEdgeBrush");
        _healthActions.Children.Add(_goLiveButton);
        _healthActions.Children.Add(_endStreamButton);
        healthBody.Children.Add(_healthActions);
        _healthCard = LanternGlass.Card(healthBody);
        Root.Children.Add(_healthCard);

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

        _saveServiceButton = Ui.Button(l["studio.live.obs.saveService"], () => _ = _vm.SaveObsServiceFileAsync(), id: "LiveSaveObsService");
        _exportObsButton = Ui.Button(l["studio.live.obs.export"], () => _ = _vm.ExportToObsAsync(), accent: true, id: "LiveExportObs");
        _obsActions.Children.Add(_saveServiceButton);
        _obsActions.Children.Add(_exportObsButton);
        encoderBody.Children.Add(_obsActions);
        Root.Children.Add(LanternGlass.Card(encoderBody));

        _vm.PropertyChanged += (_, _) => Render();
        Render();
    }

    public StackPanel Root { get; }

    private static (Border Tile, TextBlock Value) MetricTile(string labelText, string id)
    {
        var value = new TextBlock
        {
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = LanternGlass.Res("StudioTextBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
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
        Ui.Status(_error, _vm.ErrorKey is { } err ? _l[err] : null);
        Ui.Status(_notice, _vm.FormattedNotice(_l));

        _createCard.Visibility = _vm.CanManage ? Visibility.Visible : Visibility.Collapsed;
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
        _createButton.IsEnabled = _vm.CanManage && !_vm.IsCreating;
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
            text.Children.Add(new TextBlock
            {
                Text = stream.Title,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = LanternGlass.Res("StudioTextBrush"),
                TextWrapping = TextWrapping.Wrap,
            });

            var statusText = _l["studio.live.status." + StatusKey(stream.Status)];
            var kindText = stream.HasEncoderIngest ? null : _l["studio.live.premiere"];
            var visText = stream.IsPrivate ? _l["studio.live.private"] : null;
            var createdText = stream.DateCreated is { } dt ? _l.Format("studio.live.created", _l.Date(dt)) : null;
            text.Children.Add(MutedLine(_l.Join(statusText, kindText, visText, createdText)));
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
                    () => _ = _vm.SelectStreamAsync(target),
                    name: _l.Format("studio.live.selectName", stream.Title),
                    id: "LiveOpen_" + stream.Id));
            }

            if (_vm.CanManage)
            {
                var target = stream;
                actions.Children.Add(Ui.Button(
                    _l["studio.live.delete"],
                    () => _ = _vm.DeleteStreamAsync(target),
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
            var goLabel = _vm.IsStarting ? _l["studio.live.starting"] : _l["studio.live.goLive"];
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
