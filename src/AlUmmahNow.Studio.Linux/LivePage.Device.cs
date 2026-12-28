using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Linux;

public sealed partial class LivePage
{
    /// <summary>CI: nothing on the camera page is past the window's edge, also in the smallest window.</summary>
    public bool DeviceFits => Root.GetHadjustment() is { } across && across.GetPageSize() > 0 && across.GetUpper() <= across.GetPageSize();

#if DEMO_HOOKS
    /// <summary>CI's "live-tags" scene: the new stream's form scrolled to its description and tags.</summary>
    public void ShowTags() => GLib.Functions.TimeoutAdd(0, 200, () =>
    {
        if (Root.GetVadjustment() is not { } v || Root.GetChild() is not { } page || !_draftTags.TranslateCoordinates(page, 0, 0, out _, out var y)) return true;
        v.SetValue(Math.Min(y - 160, v.GetUpper() - v.GetPageSize()));
        return false;
    });
#endif

    private void BuildDevice(Gtk.Box page, GstLiveSource? source)
    {
        var vm = _vm;
        var l = _l;
        string T(string key) => l["studio.device." + key];
        static Gtk.Box Row(int spacing = 10) => Gtk.Box.New(Gtk.Orientation.Horizontal, spacing);
        static Gtk.Box Column(int spacing = 12) => Gtk.Box.New(Gtk.Orientation.Vertical, spacing);
        static TWidget Name<TWidget>(TWidget widget, string name) where TWidget : Gtk.Widget
        {
            AccessibleName.Set(widget, name);
            return widget;
        }
        Gtk.Button Button(string text, Action action, string? css = null) => Name(Ui.Button(text, action, css), text);
        var from = SourceChoice(() => _ = vm.ChooseSourceAsync(true), () => _ = vm.ChooseSourceAsync(false));
        page.Append(from.Root);
        var columns = Row(18);
        page.Append(columns);
        var left = Column();
        var leftCard = Ui.Card(left);
        leftCard.SetHexpand(true);
        leftCard.SetValign(Gtk.Align.Start);
        columns.Append(leftCard);
        var picture = Name(Gtk.Picture.New(), T("camera"));
        picture.SetCanShrink(true);
        picture.SetContentFit(Gtk.ContentFit.Contain);
        picture.SetDirection(Gtk.TextDirection.Ltr);
        var overlay = Gtk.Overlay.New();
        overlay.AddCssClass("device-picture");
        overlay.SetOverflow(Gtk.Overflow.Hidden);
        var stage = Column();
        overlay.SetChild(stage);
        overlay.AddOverlay(picture);
        overlay.AddTickCallback((_, _) =>
        {
            var height = overlay.GetWidth() * 9 / 16;
            if (height != stage.HeightRequest) stage.SetSizeRequest(-1, height);
            return true;
        });
        left.Append(overlay);
        var off = Column();
        off.SetHalign(Gtk.Align.Center);
        off.SetValign(Gtk.Align.Center);
        var offText = Ui.Label(T("off"), start: false);
        offText.AddCssClass("device-off");
        offText.SetJustify(Gtk.Justification.Center);
        var turnOn = Button(T("turnOn"), () => _ = vm.PreviewDeviceAsync(), "suggested-action");
        turnOn.SetHalign(Gtk.Align.Center);
        off.Append(offText); off.Append(turnOn);
        overlay.AddOverlay(off);
        var badges = Row();
        badges.SetHalign(Gtk.Align.Start);
        badges.SetValign(Gtk.Align.Start);
        badges.SetMarginStart(12);
        badges.SetMarginTop(12);
        overlay.AddOverlay(badges);
        var badge = Ui.Label("");
        var viewers = Ui.Label("");
        badge.AddCssClass("device-badge");
        badges.Append(badge);
        var audience = Row(6);
        audience.AddCssClass("device-badge");
        audience.Append(Gtk.Image.NewFromIconName("aun-view-reveal-symbolic"));
        audience.Append(viewers);
        badges.Append(audience);
        LiveLine Beside(Gtk.Box box)
        {
            var line = new LiveLine(_window, () => vm.IsTabSelected);
            box.Append(line.Text);
            return line;
        }
        var notice = Beside(left);
        var hears = Beside(left); // Above the choice of a microphone, where it is seen without scrolling
        var inputs = Row();
        inputs.SetHomogeneous(true);
        left.Append(inputs);
        var meter = Name(Gtk.ProgressBar.New(), T("level"));
        meter.AddCssClass("device-meter");
        left.Append(meter);
        // Not with the picture: the level is there on air too, and when the camera sends nothing
        var listening = false;
        void Listen()
        {
            if (listening || !vm.ShowsMicrophone) return;
            listening = true;
            GLib.Functions.TimeoutAdd(GLib.Constants.PRIORITY_DEFAULT, 100, () =>
            {
                meter.SetFraction(vm.ReadMicrophone());
                return listening = vm.ShowsMicrophone;
            });
        }
        void Picture(byte[] bytes)
        {
            using var data = GLib.Bytes.New(bytes);
            using var texture = Gdk.Texture.NewFromBytes(data);
            picture.SetPaintable(texture);
        }
        if (source != null)
        {
            var ui = SynchronizationContext.Current!;
            source.PreviewJpeg += bytes => ui.Post(_ =>
            {
                if (!vm.ShowsPicture) return; // One that was on its way when the person left
                try { Picture(bytes); }
                catch (GLib.GException) { }
            }, null);
        }
        // Each as wide as its own words: three as wide as the longest pushed the side column out of a narrow window
        var metrics = Row();
        var values = new Gtk.Label[3];
        var labels = new Gtk.Label[3];
        for (var i = 0; i < 3; i++)
        {
            var tile = Column(3);
            tile.SetHexpand(true);
            values[i] = Ui.Label("", start: false);
            values[i].AddCssClass("title-2");
            labels[i] = Ui.Label("", dim: true, start: false);
            values[i].SetJustify(Gtk.Justification.Center); labels[i].SetJustify(Gtk.Justification.Center);
            values[i].SetXalign(.5f); labels[i].SetXalign(.5f);
            tile.Append(values[i]); tile.Append(labels[i]); metrics.Append(tile);
        }
        left.Append(metrics);
        var controls = Row();
        var mute = Button(T("mute"), vm.ToggleMute);
        var flip = Name(Button(T("camera"), vm.SwitchCamera), T("switch"));
        var end = Button(l["studio.live.endStream"], () => _ = vm.EndDeviceAsync(), "destructive-action");
        end.SetHexpand(true); end.SetHalign(Gtk.Align.End);
        controls.Append(mute); controls.Append(flip); controls.Append(end);
        // Above what comes and goes: "Reconnecting…" must not move a button away from under the pointer
        left.InsertChildAfter(controls, notice.Text.GetPrevSibling());
        Gtk.Button Retry() => Button(T("retry"), () => _ = vm.RetryEnd ? vm.EndDeviceAsync() : vm.PreviewDeviceAsync(), "suggested-action");
        var retry = Retry();
        left.Append(retry);

        var side = Column();
        side.SetSizeRequest(330, -1);
        // One width in every state, so the picture never changes size when the stream starts or ends
        var sideWidth = Adw.Clamp.New();
        sideWidth.SetMaximumSize(330);
        sideWidth.SetHexpand(false);
        sideWidth.SetValign(Gtk.Align.Start);
        sideWidth.SetChild(side);
        columns.Append(sideWidth);
        var setup = Column();
        var setupCard = Ui.Card(setup);
        side.Append(setupCard);
        var back = Button(T("backToStream"), () => _ = vm.ChooseSourceAsync(false));
        setup.Append(back);
        var syncing = false;
        var fields = Column();
        setup.Append(fields);
        Gtk.Entry Field(string label, Action<string> change, Gtk.Box parent)
        {
            var entry = Name(Gtk.Entry.New(), label.Replace("_", ""));
            entry.OnChanged += (_, _) => { if (!syncing) change(entry.GetText()); };
            parent.Append(Ui.LabelledAbove(label, entry));
            return entry;
        }
        Gtk.DropDown Picker(Gtk.Box parent, string label, string[] names, Action<int> change)
        {
            var drop = Name(Gtk.DropDown.NewFromStrings(names), label.Replace("_", ""));
            drop.OnNotify += (_, e) => { if (!syncing && e.Pspec.GetName() == "selected") change((int)drop.GetSelected()); };
            parent.Append(Ui.LabelledAbove(label, drop));
            return drop;
        }
        var title = Field(l["studio.live.title"], s => vm.DraftTitle = s, fields);
        var problem = Ui.TitleProblem(l, "");
        fields.Append(problem);
        var titleLine = Beside(fields);
        var who = Picker(fields, T("who"), [T("public"), T("private")], i => vm.DraftIsPrivate = i == 1);
        var chatRow = Row();
        var chatLabel = Ui.Label(l["studio.live.chat.title"]);
        chatLabel.SetHexpand(true);
        chatRow.Append(chatLabel);
        var chat = Name(Gtk.Switch.New(), l["studio.live.chat.title"]);
        chat.OnNotify += (_, e) => { if (!syncing && e.Pspec.GetName() == "active") vm.SetDraftChat(c => c.AllowChat = chat.GetActive()); };
        chatRow.Append(chat); fields.Append(chatRow);
        var extras = Column();
        var disclosure = new Disclosure(l, T("more"), extras);
        var more = disclosure.Root;
        more.SetSpacing(2);
        more.InsertChildAfter(Ui.Label(T("details"), dim: true), more.GetFirstChild());
        extras.SetMarginTop(10);
        fields.Append(more);
        var description = Field(l["studio.live.description"], s => vm.DraftDescription = s, extras);
        description.SetMaxLength(StudioLiveStream.MaxDescriptionChars);
        extras.Append(Ui.LabelledAbove(l["studio.tags.label"], new TagField(l, vm.TagField).Box));
        var start = new LiveStartField(l, () => vm.Now, true, () => vm.DraftStart, v => vm.DraftStart = v);
        extras.Append(start.Root);
        var startLine = Beside(extras);
        var slow = Picker(extras, l["studio.live.chat.slowMode"], SlowModes.Select(sec => sec == 0 ? l["studio.live.chat.slowModeOff"] : l.Plural("studio.live.chat.slowModeEvery", sec)).ToArray(),
            i => vm.SetDraftChat(c => c.SlowModeSeconds = SlowModes[i]));
        var go = Button(l["studio.live.goLive"], () => _ = vm.StartDeviceAsync(), "suggested-action");
        go.SetSizeRequest(-1, 44);
        setup.Append(go);
        var needs = Ui.Label("", dim: true);
        setup.Append(needs);
        var goLine = Beside(setup);
        var goRetry = Retry();
        setup.Append(goRetry);

        var discussion = Column();
        var chatCard = Ui.Card(discussion);
        side.Append(chatCard);
        var chatHeading = Ui.CardTitle(l["studio.live.chat.title"]);
        discussion.Append(chatHeading);
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetSizeRequest(-1, 450);
        var messages = Column(18);
        scroll.SetChild(ScrollRoom.List(messages));
        discussion.Append(scroll);
        var compose = Row();
        var input = Name(Gtk.Entry.New(), T("write"));
        input.SetPlaceholderText(T("write"));
        input.SetHexpand(true);
        input.OnChanged += (_, _) => { if (!syncing) _chat.DraftMessage = input.GetText(); };
        input.OnActivate += (_, _) => _ = _chat.SendMessageAsync();
        var send = Name(Gtk.Button.NewFromIconName("aun-send-symbolic"), l["studio.live.chat.send"]);
        send.AddCssClass("suggested-action");
        send.OnClicked += (_, _) => _ = _chat.SendMessageAsync();
        compose.Append(input); compose.Append(send); discussion.Append(compose);
        var chatError = Ui.Label("");
        discussion.Append(chatError);
        var summary = Column();
        var summaryCard = Ui.Card(summary);
        side.Append(summaryCard);
        summary.Append(Ui.CardTitle(T("ended")));
        var streamTitle = Ui.VideoTitle("");
        summary.Append(streamTitle);
        var status = Ui.Label("");
        var explanation = Ui.Label(T("readyHint"), dim: true);
        var watch = Button(T("watch"), vm.WatchRecording, "suggested-action");
        summary.Append(status); summary.Append(explanation); summary.Append(watch);
        summary.Append(Button(T("done"), () => _ = vm.LeaveDeviceAsync()));
        vm.ConfirmDeviceEnd = () => Confirm.AskAsync(_window, T("end"), T("body"), l["studio.live.endStream"], T("stay"));

        IReadOnlyList<LiveDevice>? devices = null;
        Gtk.DropDown? cameras = null, mics = null;
        IReadOnlyList<StudioLiveChatMessage>? shown = null;
        byte[]? frame = null;
        void RenderDevice()
        {
            if (syncing) return;
            syncing = true;
            try { DrawDevice(); }
            finally { syncing = false; }
        }
        void DrawDevice()
        {
            from.Root.SetVisible(vm.ShowsSourceChoice);
            from.Show(vm.DeviceShown ? 0 : 1, l[vm.SourceHelpKey]);
            columns.SetVisible(vm.DeviceShown);
            if (!vm.DeviceShown || vm.CameraOff) { frame = null; picture.SetPaintable(null); }
            if (!vm.DeviceShown) return;
            off.SetVisible(vm.CameraOff);
            offText.SetText(T(vm.CameraStarting ? "turningOn" : "off"));
            turnOn.SetVisible(!vm.CameraStarting);
            turnOn.SetSensitive(vm.CanTurnCameraOn);
            back.SetVisible(vm.CanGoBackToStream);
            if (vm.SceneFrame is { } bytes && frame != bytes && !vm.CameraOff) Picture(frame = bytes);
            var preview = vm.DeviceSetup;
            var ended = vm.DeviceEnded;
            var onAir = vm.DeviceOnAir;
            badges.SetVisible(!ended && !vm.RetryEnd && !vm.CameraOff);
            badge.SetText(vm.DeviceBadge(l));
            if (onAir) badge.AddCssClass("on-air"); else badge.RemoveCssClass("on-air");
            audience.SetVisible(onAir);
            viewers.SetText(vm.DeviceViewers(l));
            var trouble = vm.DeviceNotice(l);
            // Beside "Go live" when that is what failed, else under the picture. On air it is seen where the person looks
            var wrong = vm.DeviceFailure != null || preview;
            notice.Show(vm.FailedAtStart ? null : trouble, wrong, follow: !onAir);
            // A weak connection, a stream that ended elsewhere or a muted microphone is no success
            static void Amber(LiveLine line, bool amber)
            {
                if (amber) { line.Text.RemoveCssClass("success"); line.Text.AddCssClass("warning"); }
                else line.Text.RemoveCssClass("warning");
            }
            Amber(notice, !wrong);
            goLine.Show(vm.FailedAtStart ? trouble : vm.MessageText(l, LiveSpot.Create), true, vm.FailedAtStart ? null : vm.Message(LiveSpot.Create));
            titleLine.Show(VideoTitleText.Problem(l, vm.DeviceTitle) == null ? vm.MessageText(l, LiveSpot.Title) : null, true, vm.Message(LiveSpot.Title));
            if (vm.Message(LiveSpot.Start) != null || vm.Message(LiveSpot.Tags) != null) disclosure.Open();
            startLine.Show(vm.MessageText(l, LiveSpot.Start), true, vm.Message(LiveSpot.Start));
            Ui.Status(needs, vm.DeviceNeedsKey is { } need ? l[need] : null);
            var on = preview && !vm.CameraOff && vm.Cameras.Count > 0;
            inputs.SetVisible(on);
            meter.SetVisible(vm.ShowsMicrophone);
            Listen();
            var silent = vm.MicrophoneKey == "studio.device.silent";
            hears.Show(vm.MicrophoneKey is { } about ? l[about] : null, silent, follow: silent && preview);
            Amber(hears, !silent);
            if (devices != vm.Cameras)
            {
                devices = vm.Cameras;
                Ui.Clear(inputs);
                if (devices.Count > 0)
                {
                    cameras = Picker(inputs, T("camera"), devices.Select(d => d.Name).ToArray(), i => vm.SelectInput(true, i));
                    mics = Picker(inputs, T("mic"), vm.Microphones.Select(d => d.Name).ToArray(), i => vm.SelectInput(false, i));
                }
            }
            if (devices.Count > 0)
            {
                cameras?.SetSelected((uint)Math.Max(0, vm.Cameras.ToList().FindIndex(d => d.Id == vm.Inputs.Camera)));
                mics?.SetSelected((uint)Math.Max(0, vm.Microphones.ToList().FindIndex(d => d.Id == vm.Inputs.Microphone)));
            }
            metrics.SetVisible(onAir || ended);
            values[0].SetText(vm.DeviceTime(l)); values[1].SetText(vm.DeviceViewers(l));
            values[2].SetText(ended ? vm.DeviceCount(l) : vm.DeviceConnection(l));
            labels[0].SetText(T(ended ? "length" : "time"));
            labels[1].SetText(ended ? T("peak") : l["studio.live.health.watching"]);
            labels[2].SetText(T(ended ? "messages" : "connection"));
            controls.SetVisible(vm.DeviceProtected && !vm.RetryEnd);
            mute.SetVisible(onAir); flip.SetVisible(onAir);
            end.SetSensitive(vm.CanRequestEnd);
            mute.SetLabel(T(vm.Muted ? "unmute" : "mute")); AccessibleName.Set(mute, mute.GetLabel()!);
            flip.SetSensitive(vm.Cameras.Count > 1 || frame != null);
            retry.SetVisible(vm.DeviceFailure != null && !vm.FailedAtStart);
            goRetry.SetVisible(vm.FailedAtStart);
            retry.SetSensitive(!vm.RetryEnd || vm.CanRequestEnd);
            setupCard.SetVisible(preview);
            fields.SetSensitive(!vm.DeviceCreated);
            SetText(title, vm.DeviceTitle); SetText(description, vm.DeviceCreated ? vm.SelectedStream?.Description ?? "" : vm.DraftDescription);
            Ui.Status(problem, VideoTitleText.Problem(l, vm.DeviceTitle));
            who.SetSelected(vm.DevicePrivate ? 1u : 0u);
            chatRow.SetVisible(vm.Offers.Chat); chat.SetActive(vm.DeviceAllowsChat);
            start.Root.SetVisible(vm.Offers.Schedule);
            if (vm.Offers.Schedule) start.Render();
            slow.GetParent()?.SetVisible(vm.Offers.Chat);
            slow.SetSelected((uint)Math.Max(0, Array.IndexOf(SlowModes, vm.DraftChat.SlowModeSeconds)));
            go.SetSensitive(vm.DeviceReady);
            chatCard.SetVisible(onAir);
            chatHeading.SetText(vm.DeviceChat ? l["studio.live.chat.title"] : T("chatOff"));
            scroll.SetVisible(vm.DeviceChat); compose.SetVisible(vm.DeviceChat);
            SetText(input, _chat.DraftMessage);
            send.SetSensitive(_chat.CanSend || frame != null);
            Ui.Status(chatError, _chat.ComposerErrorKey is { } error ? l[error] : null);
            if (onAir && shown != vm.DeviceMessages)
            {
                shown = vm.DeviceMessages;
                Ui.Clear(messages);
                foreach (var m in shown.TakeLast(8))
                {
                    var row = Row();
                    row.Append(Ui.Avatar(System.Globalization.StringInfo.GetNextTextElement(m.AuthorName), null, 28, true));
                    var text = Column(2);
                    text.Append(Ui.VideoTitle(m.AuthorName, 1, true)); text.Append(Ui.Label(m.Text));
                    row.Append(text); messages.Append(row);
                }
                GLib.Functions.IdleAdd(0, () => { var a = scroll.GetVadjustment(); a.SetValue(a.GetUpper()); return false; });
            }
            summaryCard.SetVisible(ended);
            streamTitle.SetText(vm.DeviceTitle);
            var ready = vm.RecordingReady;
            status.SetText(ready ? l["studio.live.health.recordingReady"] : T("preparing"));
            explanation.SetVisible(!ready); watch.SetSensitive(ready);
        }
        vm.DeviceChanged += RenderDevice;
        vm.PropertyChanged += (_, _) => RenderDevice();
        _chat.PropertyChanged += (_, _) => RenderDevice();
        RenderDevice();
    }
}
