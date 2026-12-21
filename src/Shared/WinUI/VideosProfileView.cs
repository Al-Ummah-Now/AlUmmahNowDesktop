using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace AlUmmahNow.Updates.Views;

/// <summary>
/// Bilingual (EN + AR, RTL-safe) "Create your profile" dialog shown on Windows (Viewer and Studio)
/// when <c>GET /api/profile</c> returns 404 for the signed-in account. Only Display name is required.
/// </summary>
internal sealed class VideosProfileView : IDisposable
{
    private readonly VideosProfileSession _session;
    private readonly Localizer _localizer;
    private readonly Func<FrameworkElement?> _host;
    private readonly Action _signOut;
    private readonly Func<ContentDialog, ContentDialog>? _style;

    private VideosProfilePrompt? _showing;
    private FrameworkElement? _waitingHost;
    private RoutedEventHandler? _onHostLoaded;
    private Action? _dismissActive;
    private bool _disposed;

    public VideosProfileView(
        VideosProfileSession session,
        Localizer localizer,
        Func<FrameworkElement?> host,
        Action signOut,
        Func<ContentDialog, ContentDialog>? style = null)
    {
        _session = session;
        _localizer = localizer;
        _host = host;
        _signOut = signOut;
        _style = style;
        _session.Changed += Sync;
        Sync();
    }

    private void Sync()
    {
        if (_disposed) return;
        var prompt = _session.Prompt;
        if (prompt == null)
        {
            DetachHostLoad();
            _dismissActive?.Invoke();
            return;
        }

        if (ReferenceEquals(_showing, prompt)) return;
        _dismissActive?.Invoke();

        var host = _host();
        if (host == null || !host.IsLoaded || host.XamlRoot?.Content == null)
        {
            WaitForHost(host);
            return;
        }

        DetachHostLoad();
        _showing = prompt;
        CrashLog.Observe(ShowPromptAsync(prompt), "show videos profile dialog");
    }

    private void WaitForHost(FrameworkElement? host)
    {
        if (host == null || ReferenceEquals(_waitingHost, host)) return;
        DetachHostLoad();
        _waitingHost = host;
        _onHostLoaded = (_, _) =>
        {
            DetachHostLoad();
            Sync();
        };
        host.Loaded += _onHostLoaded;
    }

    private void DetachHostLoad()
    {
        if (_waitingHost != null && _onHostLoaded != null)
        {
            _waitingHost.Loaded -= _onHostLoaded;
        }

        _waitingHost = null;
        _onHostLoaded = null;
    }

    private async Task ShowPromptAsync(VideosProfilePrompt prompt)
    {
        for (var attempt = 0; attempt < 10 && !_disposed && ReferenceEquals(_session.Prompt, prompt) && !prompt.IsCompleted; attempt++)
        {
            var host = _host();
            if (host?.XamlRoot?.Content == null)
            {
                await Task.Delay(250);
                continue;
            }

            var shown = await RunDialogOnceAsync(prompt, host.XamlRoot);
            if (shown || _disposed || !ReferenceEquals(_session.Prompt, prompt) || prompt.IsCompleted) break;
            await Task.Delay(400);
        }

        if (ReferenceEquals(_showing, prompt)) _showing = null;
        if (!_disposed && _session.Prompt != null && !ReferenceEquals(_session.Prompt, prompt)) Sync();
    }

    private async Task<bool> RunDialogOnceAsync(VideosProfilePrompt prompt, XamlRoot root)
    {
        var allowClose = false;
        var subtitle = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextReadingOrder = TextReadingOrder.UseFlowDirection,
            Opacity = 0.85,
        };
        var nameBox = new TextBox
        {
            Text = prompt.DisplayName,
            MaxLength = VideosProfile.MaxDisplayNameLength,
            AcceptsReturn = false,
            TextReadingOrder = TextReadingOrder.DetectFromContent,
            MinWidth = 340,
        };
        AutomationProperties.SetAutomationId(nameBox, "VideosProfileDisplayName");
        var errorBar = new InfoBar
        {
            Severity = InfoBarSeverity.Error,
            IsClosable = false,
            IsOpen = false,
        };
        AutomationProperties.SetAutomationId(errorBar, "VideosProfileError");

        var form = new StackPanel { Spacing = 12 };
        form.Children.Add(subtitle);
        form.Children.Add(nameBox);
        form.Children.Add(errorBar);

        var dialog = new ContentDialog
        {
            Content = form,
            DefaultButton = ContentDialogButton.Primary,
        };
        AutomationProperties.SetAutomationId(dialog, "VideosProfileCreateDialog");
        if (_style != null) dialog = _style(dialog);

        void ApplyState()
        {
            dialog.FlowDirection = _localizer.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            dialog.Title = _localizer["profile.create.title"];
            subtitle.Text = _localizer["profile.create.subtitle"];
            var label = _localizer["profile.create.displayNameLabel"];
            nameBox.Header = label;
            nameBox.PlaceholderText = _localizer["profile.create.displayNamePlaceholder"];
            AutomationProperties.SetName(nameBox, label);
            dialog.PrimaryButtonText = _localizer[prompt.IsSubmitting ? "profile.create.saving" : "profile.create.submit"];
            dialog.SecondaryButtonText = _localizer["auth.signOut"];
            dialog.IsPrimaryButtonEnabled = !prompt.IsSubmitting;
            dialog.IsSecondaryButtonEnabled = !prompt.IsSubmitting;
            nameBox.IsEnabled = !prompt.IsSubmitting && !prompt.IsCompleted;
            if (nameBox.Text != prompt.DisplayName) nameBox.Text = prompt.DisplayName;
            var err = prompt.ErrorText(_localizer);
            errorBar.Message = err ?? "";
            errorBar.IsOpen = !string.IsNullOrEmpty(err);
            errorBar.Visibility = errorBar.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnLanguageChanged(object? s, EventArgs e) => ApplyState();
        void OnPromptChanged(object? s, PropertyChangedEventArgs e) => ApplyState();

        void Dismiss()
        {
            allowClose = true;
            try
            {
                dialog.Hide();
            }
            catch (Exception)
            {
            }
        }

        nameBox.TextChanged += (_, _) =>
        {
            if (prompt.DisplayName != nameBox.Text) prompt.DisplayName = nameBox.Text;
        };
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || prompt.IsSubmitting) return;
            e.Handled = true;
            CrashLog.Observe(SubmitFromEnterAsync(prompt, Dismiss), "submit videos profile on enter");
        };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            var deferral = e.GetDeferral();
            e.Cancel = true;
            CrashLog.Observe(SubmitFromPrimaryAsync(prompt, deferral, e, () => allowClose = true), "create videos profile");
        };
        dialog.SecondaryButtonClick += (_, e) =>
        {
            if (prompt.IsSubmitting)
            {
                e.Cancel = true;
                return;
            }

            allowClose = true;
            _signOut();
        };
        dialog.Closing += (_, e) =>
        {
            if (!allowClose && !prompt.IsCompleted && !_disposed && ReferenceEquals(_session.Prompt, prompt))
            {
                e.Cancel = true;
            }
        };

        _localizer.LanguageChanged += OnLanguageChanged;
        prompt.PropertyChanged += OnPromptChanged;
        _dismissActive = Dismiss;
        ApplyState();
        try
        {
            return await DialogAvailability.WasShownAsync(dialog, root);
        }
        finally
        {
            if (ReferenceEquals(_dismissActive, (Action)Dismiss)) _dismissActive = null;
            _localizer.LanguageChanged -= OnLanguageChanged;
            prompt.PropertyChanged -= OnPromptChanged;
        }
    }

    private static async Task SubmitFromEnterAsync(VideosProfilePrompt prompt, Action dismiss)
    {
        if (await prompt.SubmitAsync()) dismiss();
    }

    private static async Task SubmitFromPrimaryAsync(
        VideosProfilePrompt prompt,
        ContentDialogButtonClickDeferral deferral,
        ContentDialogButtonClickEventArgs args,
        Action markAllowClose)
    {
        try
        {
            if (await prompt.SubmitAsync())
            {
                markAllowClose();
                args.Cancel = false;
            }
        }
        finally
        {
            deferral.Complete();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.Changed -= Sync;
        DetachHostLoad();
        _dismissActive?.Invoke();
        _dismissActive = null;
    }
}
