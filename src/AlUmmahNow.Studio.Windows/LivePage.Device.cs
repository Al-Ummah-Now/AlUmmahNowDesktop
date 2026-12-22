using AlUmmahNow.App.Theme;
using AlUmmahNow.Windowing;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Videos;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace AlUmmahNow.Studio.WindowsApp;

internal sealed partial class LivePage
{
    private Func<bool> _deviceFits = () => true;

    /// <summary>CI: the camera page ends where the page does, also in the smallest window.</summary>
    public bool DeviceFits => _deviceFits();

    private void BuildDevice(StackPanel encoder, WindowsLiveSource? source, Func<XamlRoot?> root)
    {
        var vm = _vm;
        var l = _l;
        string T(string key) => l["studio.device." + key];
        static TElement Name<TElement>(TElement element, string name) where TElement : FrameworkElement
        {
            AutomationProperties.SetName(element, name.Replace("_", ""));
            return element;
        }
        static Grid Columns(params double[] widths)
        {
            var grid = new Grid { ColumnSpacing = 10 };
            foreach (var w in widths)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? GridLength.Auto : new GridLength(w, GridUnitType.Star) });
            return grid;
        }
        static void Add(Grid grid, int index, FrameworkElement element)
        {
            Grid.SetColumn(element, index);
            grid.Children.Add(element);
        }
        static StackPanel Column(double spacing = 12) => new() { Spacing = spacing };
        var choose = Ui.Row();
        choose.Children.Add(Ui.Button(l.Join(l["studio.live.goLive"], T("this")), vm.PreviewDeviceAsync, true, T("this")));
        choose.Children.Add(Ui.Button(T("encoder"), () => _titleBox.Focus(FocusState.Programmatic), name: T("encoder")));
        Root.Children.Add(choose);
        var columns = Columns(1, 0);
        columns.ColumnSpacing = 18;
        // Three tenths of the page, and room for the buttons in a narrow window. A star column with a minimum width does
        // not take the difference from the other one: the page was wider than its window.
        columns.SizeChanged += (_, e) => columns.ColumnDefinitions[1].Width = new(Math.Max(308, (e.NewSize.Width - columns.ColumnSpacing) * .3));
        Root.Children.Add(columns);
        var left = Column();
        var leftCard = LanternGlass.Card(left);
        leftCard.VerticalAlignment = VerticalAlignment.Top;
        Add(columns, 0, leftCard);
        var night = LanternGlass.Brush(LanternGlass.Night, HighContrastRole.Window);
        var red = LanternGlass.Brush(Color.FromArgb(255, 198, 31, 49), HighContrastRole.Window);
        var white = LanternGlass.Brush(LanternGlass.OnNight, HighContrastRole.Text);
        var overlay = new Grid { Height = 300, CornerRadius = new CornerRadius(12), Background = night };
        overlay.SizeChanged += (_, e) => overlay.Height = e.NewSize.Width * 9 / 16;
        left.Children.Add(overlay);
        var picture = Name(new Image { Stretch = Stretch.Uniform, FlowDirection = FlowDirection.LeftToRight }, T("camera"));
        overlay.Children.Add(picture);
        var badges = Ui.Row();
        badges.Margin = new Thickness(12);
        badges.VerticalAlignment = VerticalAlignment.Top;
        overlay.Children.Add(badges);
        var badge = Ui.Text("");
        var viewers = Ui.Text("");
        badge.Foreground = viewers.Foreground = white;
        var audience = Ui.Row();
        audience.Spacing = 6;
        audience.Children.Add(new FontIcon { Glyph = "\uE890", FontSize = 14, Foreground = white });
        audience.Children.Add(viewers);
        foreach (var content in new FrameworkElement[] { badge, audience })
            badges.Children.Add(new Border { CornerRadius = new CornerRadius(20), Background = night, Child = content, Padding = new Thickness(12, 5, 12, 5) });
        var notice = Ui.Text("");
        left.Children.Add(notice);
        var settings = Ui.Row();
        foreach (var (label, uri) in new[] { ("cameraSettings", "ms-settings:privacy-webcam"), ("micSettings", "ms-settings:privacy-microphone") })
            settings.Children.Add(Name(new HyperlinkButton { Content = T(label), NavigateUri = new Uri(uri) }, T(label)));
        left.Children.Add(settings);
        var syncing = false;
        ComboBox Picker(string name, Action<int> select, string[]? names = null)
        {
            var combo = Name(new ComboBox { Header = name.Replace("_", ""), ItemsSource = names, HorizontalAlignment = HorizontalAlignment.Stretch }, name);
            combo.SelectionChanged += (_, _) => { if (!syncing && combo.SelectedIndex >= 0) select(combo.SelectedIndex); };
            return combo;
        }
        var inputs = Columns(1, 1);
        var cameras = Picker(T("camera"), i => vm.SelectInput(true, i));
        var mics = Picker(T("mic"), i => vm.SelectInput(false, i));
        Add(inputs, 0, cameras); Add(inputs, 1, mics);
        left.Children.Add(inputs);
        var meter = Name(new ProgressBar { Maximum = 1 }, T("level"));
        left.Children.Add(meter);
        if (source != null)
        {
            var queue = Root.DispatcherQueue;
            var bitmap = new SoftwareBitmapSource();
            var pending = 0;
            double peak = 0;
            source.MicrophonePeak += value => Interlocked.Exchange(ref peak, value);
            source.Preview += image =>
            {
                if (Interlocked.Exchange(ref pending, 1) != 0) { image.Dispose(); return; }
                if (!queue.TryEnqueue(() => Ui.Observe(ShowAsync(image), "Live preview")))
                {
                    image.Dispose();
                    Interlocked.Exchange(ref pending, 0);
                }
            };

            async Task ShowAsync(global::Windows.Graphics.Imaging.SoftwareBitmap image)
            {
                try
                {
                    if (!vm.DeviceOpen || vm.DeviceEnded) return;
                    picture.Source = bitmap;
                    await bitmap.SetBitmapAsync(image);
                    meter.Value = Interlocked.Exchange(ref peak, 0);
                }
                finally { image.Dispose(); Interlocked.Exchange(ref pending, 0); }
            }
        }
        var metrics = Columns(1, 1, 1);
        var values = new TextBlock[3];
        var labels = new TextBlock[3];
        for (var i = 0; i < 3; i++)
        {
            var tile = Column(3);
            values[i] = Ui.Text("");
            values[i].FontSize = 22;
            labels[i] = Ui.Text("", true);
            values[i].TextAlignment = labels[i].TextAlignment = TextAlignment.Center;
            tile.Children.Add(values[i]); tile.Children.Add(labels[i]); Add(metrics, i, tile);
        }
        left.Children.Add(metrics);
        var controls = Columns(0, 0, 1);
        var mute = Ui.Button(T("mute"), vm.ToggleMute);
        var flip = Ui.Button(T("camera"), vm.SwitchCamera, name: T("switch"));
        var end = Ui.Button(l["studio.live.endStream"], vm.EndDeviceAsync, name: l["studio.live.endStream"]);
        end.Background = red; end.Foreground = white; end.HorizontalAlignment = HorizontalAlignment.Right;
        Add(controls, 0, mute); Add(controls, 1, flip); Add(controls, 2, end);
        left.Children.Add(controls);
        var retry = Ui.Button(T("retry"), () => vm.RetryEnd ? vm.EndDeviceAsync() : vm.PreviewDeviceAsync(), true, T("retry"));
        left.Children.Add(retry);

        var side = Column();
        Add(columns, 1, side);
        _deviceFits = () => side.TransformToVisual(columns).TransformPoint(new(side.ActualWidth, 0)).X <= columns.ActualWidth + 1
            && columns.ActualWidth <= Root.ActualWidth - Root.Padding.Left - Root.Padding.Right + 1;
        var setup = Column();
        var setupCard = LanternGlass.Card(setup);
        side.Children.Add(setupCard);
        var tabs = Columns(1, 1);
        tabs.ColumnSpacing = 2;
        var current = Name(new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = T("this"), IsChecked = true }, T("this"));
        current.Click += (_, _) => current.IsChecked = true;
        var obs = Ui.Button(T("obs"), vm.LeaveDeviceAsync, name: T("encoder"));
        current.HorizontalAlignment = obs.HorizontalAlignment = HorizontalAlignment.Stretch;
        Add(tabs, 0, current); Add(tabs, 1, obs);
        setup.Children.Add(tabs);
        var fields = Column();
        setup.Children.Add(fields);
        TextBox Field(string label, Action<string> change)
        {
            var box = Name(new TextBox { Header = label.Replace("_", ""), TextReadingOrder = TextReadingOrder.DetectFromContent }, label);
            box.TextChanged += (_, _) => { if (!syncing) change(box.Text); };
            return box;
        }
        var title = Field(l["studio.live.title"], s => vm.DraftTitle = s);
        fields.Children.Add(title);
        var problem = Ui.TitleProblem(l, "");
        fields.Children.Add(problem);
        var who = Picker(T("who"), i => vm.DraftIsPrivate = i == 1, [T("public"), T("private")]);
        fields.Children.Add(who);
        var chatRow = Columns(1, 0);
        var chatLabel = Ui.Text(l["studio.live.chat.title"]);
        chatLabel.VerticalAlignment = VerticalAlignment.Center;
        Add(chatRow, 0, chatLabel);
        var chat = Name(new ToggleSwitch { MinWidth = 0 }.Labelled(key => l[key]), l["studio.live.chat.title"]);
        chat.Toggled += (_, _) => { if (!syncing) vm.SetDraftChat(c => c.AllowChat = chat.IsOn); };
        Add(chatRow, 1, chat); fields.Children.Add(chatRow);
        var extras = Column();
        var header = Column(2);
        header.Margin = new Thickness(0, 10, 0, 10);
        header.Children.Add(Ui.Text(T("more"))); header.Children.Add(Ui.Text(T("details"), true));
        fields.Children.Add(Name(new Expander { Header = header, Content = extras, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch }, T("more")));
        var description = Field(l["studio.live.description"], s => vm.DraftDescription = s);
        description.MaxLength = StudioLiveStream.MaxDescriptionChars;
        extras.Children.Add(description);
        var start = new LiveStartField(l, () => vm.Now, true, "LiveDeviceStart", () => vm.DraftStart, v => vm.DraftStart = v);
        extras.Children.Add(start.Root);
        var slow = Picker(l["studio.live.chat.slowMode"], i => vm.SetDraftChat(c => c.SlowModeSeconds = SlowModes[i]),
            SlowModes.Select(sec => sec == 0 ? l["studio.live.chat.slowModeOff"] : l.Plural("studio.live.chat.slowModeEvery", sec)).ToArray());
        extras.Children.Add(slow);
        var go = Ui.Button(l["studio.live.goLive"], vm.StartDeviceAsync, true, l["studio.live.goLive"]);
        go.HorizontalAlignment = HorizontalAlignment.Stretch;
        go.Height = 44;
        setup.Children.Add(go);

        var discussion = Column();
        var chatCard = LanternGlass.Card(discussion);
        side.Children.Add(chatCard);
        var chatHeading = CardHeading(l["studio.live.chat.title"]);
        discussion.Children.Add(chatHeading);
        var messages = Column(18);
        var scroll = new ScrollViewer { Content = messages, Height = 450, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        discussion.Children.Add(scroll);
        var compose = Columns(1, 0);
        var input = Name(new TextBox { PlaceholderText = T("write") }, T("write"));
        input.TextChanged += (_, _) => { if (!syncing) _chat.DraftMessage = input.Text; };
        input.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter) Ui.Observe(_chat.SendMessageAsync(), "Live chat");
        };
        var send = Ui.Button("", _chat.SendMessageAsync, true, l["studio.live.chat.send"]);
        send.Content = new SymbolIcon(Symbol.Send);
        Add(compose, 0, input); Add(compose, 1, send); discussion.Children.Add(compose);
        var chatError = DangerLine();
        discussion.Children.Add(chatError);
        var summary = Column();
        var summaryCard = LanternGlass.Card(summary);
        side.Children.Add(summaryCard);
        summary.Children.Add(CardHeading(T("ended")));
        var streamTitle = Ui.Clamp(Ui.Text(""));
        var status = AccentLine();
        var explanation = Ui.Text(T("readyHint"), true);
        var watch = Ui.Button(T("watch"), vm.WatchRecording, true, T("watch"));
        summary.Children.Add(streamTitle); summary.Children.Add(status); summary.Children.Add(explanation);
        summary.Children.Add(watch); summary.Children.Add(Ui.Button(T("done"), vm.LeaveDeviceAsync, name: T("done")));
        vm.ConfirmDeviceEnd = () => root() is { } r ? Confirm.AskAsync(r, Root.FlowDirection,
            T("end"), T("body"), l["studio.live.endStream"], T("stay")) : Task.FromResult(false);

        IReadOnlyList<LiveDevice>? devices = null;
        IReadOnlyList<StudioLiveChatMessage>? shown = null;
        byte[]? frame = null;
        void RenderDevice()
        {
            if (syncing) return;
            choose.Visibility = Shown(vm.HasDevice && vm.ShowsStreamForm && !vm.DeviceOpen);
            columns.Visibility = Shown(vm.DeviceOpen);
            encoder.Visibility = Shown(!vm.DeviceOpen);
            _kindChoice.IsHitTestVisible = !vm.DeviceOpen;
            _kindPremiere.IsEnabled = !vm.DeviceOpen;
            if (!vm.DeviceOpen) { picture.Source = null; meter.Value = 0; return; }
            syncing = true;
            if (vm.SceneFrame is { } bytes && frame != bytes)
            {
                frame = bytes;
                var art = new BitmapImage();
                picture.Source = art;
                Ui.LoadBitmap(art, () => new MemoryStream(bytes), "Live preview");
                meter.Value = .58;
            }
            var preview = vm.DeviceSetup;
            var ended = vm.DeviceEnded;
            var onAir = vm.DeviceOnAir;
            badges.Visibility = Shown(!ended && !vm.RetryEnd);
            badge.Text = vm.DeviceBadge(l);
            ((Border)badges.Children[0]).Background = onAir ? red : night;
            badges.Children[1].Visibility = Shown(onAir);
            viewers.Text = vm.DeviceViewers(l);
            Ui.Status(notice, vm.DeviceNotice(l));
            settings.Visibility = Shown(vm.DeviceFailure?.Reason == LiveFailure.AccessDenied);
            inputs.Visibility = meter.Visibility = Shown(preview);
            if (devices != vm.Cameras)
            {
                devices = vm.Cameras;
                cameras.ItemsSource = devices.Select(d => d.Name).ToArray();
                mics.ItemsSource = vm.Microphones.Select(d => d.Name).ToArray();
                if (devices.Count > 0) cameras.SelectedIndex = mics.SelectedIndex = 0;
            }
            metrics.Visibility = Shown(onAir || ended);
            values[0].Text = vm.DeviceTime(l); values[1].Text = vm.DeviceViewers(l);
            values[2].Text = ended ? vm.DeviceCount(l) : vm.DeviceConnection(l);
            labels[0].Text = T(ended ? "length" : "time");
            labels[1].Text = ended ? T("peak") : l["studio.live.health.watching"];
            labels[2].Text = T(ended ? "messages" : "connection");
            controls.Visibility = Shown(vm.DeviceProtected && !vm.RetryEnd);
            mute.Visibility = flip.Visibility = Shown(onAir);
            end.IsEnabled = vm.CanRequestEnd;
            mute.Content = T(vm.Muted ? "unmute" : "mute"); Name(mute, (string)mute.Content);
            flip.IsEnabled = vm.Cameras.Count > 1 || frame != null;
            retry.Visibility = Shown(vm.DeviceFailure != null);
            retry.IsEnabled = !vm.RetryEnd || vm.CanRequestEnd;
            setupCard.Visibility = Shown(preview);
            foreach (var field in fields.Children.OfType<Control>()) field.IsEnabled = !vm.DeviceCreated;
            chat.IsEnabled = !vm.DeviceCreated;
            SetText(title, vm.DeviceTitle); SetText(description, vm.DeviceCreated ? vm.SelectedStream?.Description ?? "" : vm.DraftDescription);
            Ui.Status(problem, VideoTitleText.Problem(l, vm.DeviceTitle));
            who.SelectedIndex = vm.DevicePrivate ? 1 : 0;
            chatRow.Visibility = Shown(vm.Offers.Chat); chat.IsOn = vm.DeviceAllowsChat;
            start.Root.Visibility = Shown(vm.Offers.Schedule);
            if (vm.Offers.Schedule) start.Render();
            slow.Visibility = Shown(vm.Offers.Chat);
            slow.SelectedIndex = Math.Max(0, Array.IndexOf(SlowModes, vm.DraftChat.SlowModeSeconds));
            go.IsEnabled = vm.DeviceReady;
            chatCard.Visibility = Shown(onAir);
            chatHeading.Text = vm.DeviceChat ? l["studio.live.chat.title"] : T("chatOff");
            scroll.Visibility = compose.Visibility = Shown(vm.DeviceChat);
            SetText(input, _chat.DraftMessage);
            send.IsEnabled = _chat.CanSend || frame != null;
            Ui.Status(chatError, _chat.ComposerErrorKey is { } error ? l[error] : null);
            if (onAir && shown != vm.DeviceMessages)
            {
                shown = vm.DeviceMessages;
                messages.Children.Clear();
                foreach (var m in shown.TakeLast(8))
                {
                    var row = Columns(0, 1);
                    Add(row, 0, LanternGlass.Avatar(System.Globalization.StringInfo.GetNextTextElement(m.AuthorName), null, 28, true));
                    var text = Column(2);
                    text.Children.Add(Ui.Clamp(Ui.Text(m.AuthorName, true), 1)); text.Children.Add(Ui.Text(m.Text));
                    Add(row, 1, text); messages.Children.Add(row);
                }
                scroll.DispatcherQueue.TryEnqueue(() => scroll.ChangeView(null, scroll.ScrollableHeight, null, true));
            }
            summaryCard.Visibility = Shown(ended);
            streamTitle.Text = vm.DeviceTitle;
            var ready = vm.RecordingReady;
            status.Text = ready ? l["studio.live.health.recordingReady"] : T("preparing");
            explanation.Visibility = Shown(!ready); watch.IsEnabled = ready;
            syncing = false;
        }
        vm.DeviceChanged += RenderDevice;
        vm.PropertyChanged += (_, _) => RenderDevice();
        _chat.PropertyChanged += (_, _) => RenderDevice();
        RenderDevice();
    }
}
