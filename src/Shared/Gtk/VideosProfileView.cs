using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.Updates.Views;

/// <summary>
/// Bilingual (EN + AR, RTL-safe) "Create your profile" dialog shown on Linux (Viewer and Studio)
/// when <c>GET /api/profile</c> returns 404 for the signed-in account. Only Display name is required.
/// </summary>
internal sealed class VideosProfileView : IDisposable
{
    private readonly VideosProfileSession _session;
    private readonly Localizer _localizer;
    private readonly Gtk.Widget _parent;
    private readonly Action _signOut;

    private VideosProfilePrompt? _showing;
    private Action? _dismissActive;
    private bool _waitingMap;
    private GObject.SignalHandler<Gtk.Widget>? _onMapped;
    private bool _disposed;

    public VideosProfileView(VideosProfileSession session, Localizer localizer, Gtk.Widget parent, Action signOut)
    {
        _session = session;
        _localizer = localizer;
        _parent = parent;
        _signOut = signOut;
        _session.Changed += Sync;
        Sync();
    }

    private void Sync()
    {
        if (_disposed) return;
        var prompt = _session.Prompt;
        if (prompt == null)
        {
            DetachMap();
            _dismissActive?.Invoke();
            return;
        }

        if (ReferenceEquals(_showing, prompt)) return;
        _dismissActive?.Invoke();

        if (!_parent.GetMapped())
        {
            WaitForMap();
            return;
        }

        DetachMap();
        PresentPrompt(prompt);
    }

    private void WaitForMap()
    {
        if (_waitingMap) return;
        _waitingMap = true;
        _onMapped = (_, _) =>
        {
            DetachMap();
            Sync();
        };
        _parent.OnMap += _onMapped;
    }

    private void DetachMap()
    {
        if (_waitingMap && _onMapped != null)
        {
            _parent.OnMap -= _onMapped;
        }

        _waitingMap = false;
        _onMapped = null;
    }

    private void PresentPrompt(VideosProfilePrompt prompt)
    {
        _showing = prompt;
        var dialog = Adw.Dialog.New();
        dialog.SetContentWidth(440);
        dialog.SetCanClose(false);

        var header = Adw.HeaderBar.New();
        header.SetShowStartTitleButtons(false);
        header.SetShowEndTitleButtons(false);

        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        body.SetMarginStart(20);
        body.SetMarginEnd(20);
        body.SetMarginTop(12);
        body.SetMarginBottom(16);

        var subtitle = Gtk.Label.New("");
        subtitle.SetWrap(true);
        subtitle.SetXalign(0);
        subtitle.AddCssClass("dim-label");
        body.Append(subtitle);

        var fieldBox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var fieldLabel = Gtk.Label.New("");
        fieldLabel.SetXalign(0);
        fieldLabel.AddCssClass("heading");
        var entry = Gtk.Entry.New();
        entry.SetMaxLength(VideosProfile.MaxDisplayNameLength);
        entry.SetHexpand(true);
        entry.SetText(prompt.DisplayName);
        fieldBox.Append(fieldLabel);
        fieldBox.Append(entry);
        body.Append(fieldBox);

        var errorLabel = Gtk.Label.New("");
        errorLabel.SetWrap(true);
        errorLabel.SetXalign(0);
        errorLabel.AddCssClass("error");
        errorLabel.SetVisible(false);
        body.Append(errorLabel);

        var footer = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        footer.SetHalign(Gtk.Align.End);
        footer.SetMarginTop(4);
        var signOutButton = Gtk.Button.New();
        signOutButton.AddCssClass("flat");
        var submitButton = Gtk.Button.New();
        submitButton.AddCssClass("suggested-action");
        footer.Append(signOutButton);
        footer.Append(submitButton);
        body.Append(footer);

        var toolbar = Adw.ToolbarView.New();
        toolbar.AddTopBar(header);
        toolbar.SetContent(body);
        dialog.SetChild(toolbar);

        var closed = false;
        void ApplyState()
        {
            if (closed) return;
            dialog.SetDirection(_localizer.IsRtl ? Gtk.TextDirection.Rtl : Gtk.TextDirection.Ltr);
            dialog.SetTitle(_localizer["profile.create.title"]);
            subtitle.SetText(_localizer["profile.create.subtitle"]);
            var label = _localizer["profile.create.displayNameLabel"];
            fieldLabel.SetText(label);
            entry.SetPlaceholderText(_localizer["profile.create.displayNamePlaceholder"]);
            SetAccessibleLabel(entry, label);
            submitButton.SetLabel(_localizer[prompt.IsSubmitting ? "profile.create.saving" : "profile.create.submit"]);
            signOutButton.SetLabel(_localizer["auth.signOut"]);
            var interactive = !prompt.IsSubmitting && !prompt.IsCompleted;
            entry.SetSensitive(interactive);
            submitButton.SetSensitive(interactive);
            signOutButton.SetSensitive(!prompt.IsSubmitting);
            if (entry.GetText() != prompt.DisplayName) entry.SetText(prompt.DisplayName);
            var err = prompt.ErrorText(_localizer);
            errorLabel.SetText(err ?? "");
            errorLabel.SetVisible(!string.IsNullOrEmpty(err));
        }

        void OnLanguageChanged(object? s, EventArgs e) => ApplyState();
        void OnPromptChanged(object? s, PropertyChangedEventArgs e) => ApplyState();

        void CloseDialog()
        {
            if (closed) return;
            closed = true;
            _localizer.LanguageChanged -= OnLanguageChanged;
            prompt.PropertyChanged -= OnPromptChanged;
            if (ReferenceEquals(_dismissActive, (Action)CloseDialog)) _dismissActive = null;
            if (ReferenceEquals(_showing, prompt)) _showing = null;
            dialog.ForceClose();
        }

        async Task SubmitAsync()
        {
            if (prompt.IsSubmitting || closed) return;
            if (await prompt.SubmitAsync()) CloseDialog();
        }

        entry.OnChanged += (_, _) =>
        {
            var text = entry.GetText();
            if (prompt.DisplayName != text) prompt.DisplayName = text;
        };
        entry.OnActivate += (_, _) => _ = SubmitAsync();
        submitButton.OnClicked += (_, _) => _ = SubmitAsync();
        signOutButton.OnClicked += (_, _) =>
        {
            if (prompt.IsSubmitting) return;
            CloseDialog();
            _signOut();
        };
        dialog.OnClosed += (_, _) =>
        {
            if (!closed)
            {
                closed = true;
                _localizer.LanguageChanged -= OnLanguageChanged;
                prompt.PropertyChanged -= OnPromptChanged;
                if (ReferenceEquals(_dismissActive, (Action)CloseDialog)) _dismissActive = null;
                if (ReferenceEquals(_showing, prompt)) _showing = null;
            }
        };

        _localizer.LanguageChanged += OnLanguageChanged;
        prompt.PropertyChanged += OnPromptChanged;
        _dismissActive = CloseDialog;
        ApplyState();
        dialog.Present(_parent);
    }

    private static void SetAccessibleLabel(Gtk.Widget widget, string label)
    {
        var values = new[] { new GObject.Value(label) };
        using var handle = GObject.Internal.ValueArray2OwnedHandle.Create(values);
        Gtk.Internal.Accessible.UpdateProperty(widget.Handle.DangerousGetHandle(), 1, new[] { Gtk.AccessibleProperty.Label }, handle);
        GC.KeepAlive(values);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.Changed -= Sync;
        DetachMap();
        _dismissActive?.Invoke();
        _dismissActive = null;
    }
}
