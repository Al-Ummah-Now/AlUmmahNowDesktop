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
/// Studio Live control room (E19 19.7, Lantern Glass): stream list and creation, hidden-by-default stream key and
/// server URL with copy actions, and one-click OBS profile / service file export.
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

    private readonly object _clipboardGate = new();
    private bool _syncing;
    private uint _ownedClipboardSequence;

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

        // Card 3: Encoder settings & one-click OBS export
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

        _streamKeyField = NonSelectableLtrField(H("studio.live.streamKey"), "LiveStreamKey");
        _revealKeyButton = Ui.Button(l["studio.live.reveal"], () => _vm.ToggleRevealKey(), name: l["studio.live.revealKey"], id: "LiveRevealKey");
        var copyKey = Ui.Button(l["studio.live.copy"], () => _vm.CopyStreamKey(), name: l["studio.live.copyStreamKey"], id: "LiveCopyStreamKey");
        _credentialsBox.Children.Add(CredentialRow(H("studio.live.streamKey"), _streamKeyField.Box, _revealKeyButton, copyKey));
        _credentialsBox.Children.Add(MutedLine(l["studio.live.keyWarning"]));

        _ffmpegField = NonSelectableLtrField(H("studio.live.ffmpeg"), "LiveFfmpegCommand");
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

    private static (Border Box, TextBlock Text) NonSelectableLtrField(string label, string id)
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
            Child = text,
        };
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

        // Encoder card
        var sel = _vm.SelectedStream;
        Ui.Status(_selectedTitle, sel?.Title);
        string? encoderHint = sel == null ? _l["studio.live.pickStreamHint"]
            : !sel.HasEncoderIngest ? _l["studio.live.premiereNoEncoder"]
            : sel.IsSettled ? _l["studio.live.settledNoEncoder"]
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

    private void CopyPublicText(string value)
    {
        lock (_clipboardGate)
        {
            _ownedClipboardSequence = 0;
        }

        try
        {
            var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(value);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception)
        {
        }
    }

    private void CopySecretText(string value)
    {
        try
        {
            var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(value);
            var options = new global::Windows.ApplicationModel.DataTransfer.ClipboardContentOptions
            {
                IsAllowedInHistory = false,
                IsRoamable = false,
            };
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(package, options);
            var seq = GetClipboardSequenceNumber();
            lock (_clipboardGate)
            {
                _ownedClipboardSequence = seq;
            }
        }
        catch (Exception)
        {
            lock (_clipboardGate)
            {
                _ownedClipboardSequence = 0;
            }
        }
    }

    private void ClearOwnedSecret(string secret) => ClearOwnedSecretNow();

    public void ClearOwnedSecretNow()
    {
        uint expected;
        lock (_clipboardGate)
        {
            expected = _ownedClipboardSequence;
            _ownedClipboardSequence = 0;
        }

        if (expected == 0 || GetClipboardSequenceNumber() != expected) return;

        var deadline = Environment.TickCount64 + 200;
        while (true)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    if (GetClipboardSequenceNumber() == expected)
                    {
                        _ = EmptyClipboard();
                    }
                }
                finally
                {
                    _ = CloseClipboard();
                }

                return;
            }

            if (Environment.TickCount64 >= deadline || GetClipboardSequenceNumber() != expected) return;
            Thread.Sleep(10);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();
}
