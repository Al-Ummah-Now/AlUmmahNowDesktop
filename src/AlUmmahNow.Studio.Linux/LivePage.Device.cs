using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Linux;

public sealed partial class LivePage
{
    /// <summary>CI: nothing on the camera page is past the window's edge, also in the smallest window.</summary>
    public bool DeviceFits => Root.GetHadjustment() is { } across && across.GetPageSize() > 0 && across.GetUpper() <= across.GetPageSize();

    private void BuildDevice(Gtk.Box page, Gtk.Box encoder, GstLiveSource? source)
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
        var choose = Row();
        choose.Append(Button(l.Join(l["studio.live.goLive"], T("this")), () => _ = vm.PreviewDeviceAsync(), "suggested-action"));
        choose.Append(Button(T("encoder"), () => _titleEntry.GrabFocus()));
        page.Append(choose);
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
        var notice = Ui.Label("");
        notice.AddCssClass("warning");
        left.Append(notice);
        var inputs = Row();
        inputs.SetHomogeneous(true);
        left.Append(inputs);
        var meter = Name(Gtk.ProgressBar.New(), T("level"));
        meter.AddCssClass("device-meter");
        left.Append(meter);
        void Picture(byte[] bytes)
        {
            using var data = GLib.Bytes.New(bytes);
            using var texture = Gdk.Texture.NewFromBytes(data);
            picture.SetPaintable(texture);
        }
        if (source != null)
        {
            var ui = SynchronizationContext.Current!;
            double level = 0;
            source.MicrophonePeak += value => Interlocked.Exchange(ref level, value);
            source.PreviewJpeg += bytes => ui.Post(_ =>
            {
                if (!vm.DeviceOpen || vm.DeviceEnded) return;
                try { Picture(bytes); }
                catch (GLib.GException) { return; }
                meter.SetFraction(Interlocked.Exchange(ref level, 0));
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
        left.Append(controls);
        var retry = Button(T("retry"), () => _ = vm.RetryEnd ? vm.EndDeviceAsync() : vm.PreviewDeviceAsync(), "suggested-action");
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
        var tabs = Row(2);
        tabs.SetHomogeneous(true);
        tabs.Append(Button(T("this"), () => { }, "suggested-action"));
        tabs.Append(Name(Button(T("obs"), () => _ = vm.LeaveDeviceAsync()), T("encoder")));
        setup.Append(tabs);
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
        var who = Picker(fields, T("who"), [T("public"), T("private")], i => vm.DraftIsPrivate = i == 1);
        var chatRow = Row();
        var chatLabel = Ui.Label(l["studio.live.chat.title"]);
        chatLabel.SetHexpand(true);
        chatRow.Append(chatLabel);
        var chat = Name(Gtk.Switch.New(), l["studio.live.chat.title"]);
        chat.OnNotify += (_, e) => { if (!syncing && e.Pspec.GetName() == "active") vm.SetDraftChat(c => c.AllowChat = chat.GetActive()); };
        chatRow.Append(chat); fields.Append(chatRow);
        var extras = Column();
        var more = new Disclosure(l, T("more"), extras).Root;
        more.SetSpacing(2);
        more.InsertChildAfter(Ui.Label(T("details"), dim: true), more.GetFirstChild());
        extras.SetMarginTop(10);
        fields.Append(more);
        var description = Field(l["studio.live.description"], s => vm.DraftDescription = s, extras);
        description.SetMaxLength(StudioLiveStream.MaxDescriptionChars);
        var start = new LiveStartField(l, () => vm.Now, true, () => vm.DraftStart, v => vm.DraftStart = v);
        extras.Append(start.Root);
        var slow = Picker(extras, l["studio.live.chat.slowMode"], SlowModes.Select(sec => sec == 0 ? l["studio.live.chat.slowModeOff"] : l.Plural("studio.live.chat.slowModeEvery", sec)).ToArray(),
            i => vm.SetDraftChat(c => c.SlowModeSeconds = SlowModes[i]));
        var go = Button(l["studio.live.goLive"], () => _ = vm.StartDeviceAsync(), "suggested-action");
        go.SetSizeRequest(-1, 44);
        setup.Append(go);

        var discussion = Column();
        var chatCard = Ui.Card(discussion);
        side.Append(chatCard);
        var chatHeading = Ui.CardTitle(l["studio.live.chat.title"]);
        discussion.Append(chatHeading);
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetSizeRequest(-1, 450);
        var messages = Column(18);
        scroll.SetChild(messages);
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
        IReadOnlyList<StudioLiveChatMessage>? shown = null;
        byte[]? frame = null;
        void RenderDevice()
        {
            if (syncing) return;
            choose.SetVisible(vm.HasDevice && vm.ShowsStreamForm && !vm.DeviceOpen);
            columns.SetVisible(vm.DeviceOpen);
            encoder.SetVisible(!vm.DeviceOpen);
            _plan.KindChoice.SetSensitive(!vm.DeviceOpen);
            if (!vm.DeviceOpen) { picture.SetPaintable(null); meter.SetFraction(0); return; }
            syncing = true;
            if (vm.SceneFrame is { } bytes && frame != bytes) { Picture(frame = bytes); meter.SetFraction(.58); }
            var preview = vm.DeviceSetup;
            var ended = vm.DeviceEnded;
            var onAir = vm.DeviceOnAir;
            badges.SetVisible(!ended && !vm.RetryEnd);
            badge.SetText(vm.DeviceBadge(l));
            if (onAir) badge.AddCssClass("on-air"); else badge.RemoveCssClass("on-air");
            audience.SetVisible(onAir);
            viewers.SetText(vm.DeviceViewers(l));
            Ui.Status(notice, vm.DeviceNotice(l));
            inputs.SetVisible(preview); meter.SetVisible(preview);
            if (devices != vm.Cameras)
            {
                devices = vm.Cameras;
                Ui.Clear(inputs);
                if (devices.Count > 0)
                {
                    Picker(inputs, T("camera"), devices.Select(d => d.Name).ToArray(), i => vm.SelectInput(true, i));
                    Picker(inputs, T("mic"), vm.Microphones.Select(d => d.Name).ToArray(), i => vm.SelectInput(false, i));
                }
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
            retry.SetVisible(vm.DeviceFailure != null);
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
            syncing = false;
        }
        vm.DeviceChanged += RenderDevice;
        vm.PropertyChanged += (_, _) => RenderDevice();
        _chat.PropertyChanged += (_, _) => RenderDevice();
        RenderDevice();
    }
}
