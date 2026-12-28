using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Tags;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Settings;

/// <summary>
/// The account's upload defaults, as on the web (<c>app/[locale]/settings/upload-defaults</c> and
/// <c>components/settings/TemplateEditorModal.tsx</c>; docs/features/02-upload-defaults.md): the templates with their
/// default, Create, Edit (names, title and description per language with the variable guide, tags, category, visibility,
/// language, default), Set as default and Delete. The web links to them from Settings → General; Studio shows them there.
/// Hidden while <c>upload</c> is off, as the web's page is.
/// </summary>
public sealed partial class UploadDefaultsViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("upload-defaults");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioChannelSettingsApi _api;
    private int _generation;
    private string? _loadedFor;

    [ObservableProperty] private IReadOnlyList<UploadTemplate> _templates = Array.Empty<UploadTemplate>();
    [ObservableProperty] private string? _defaultId;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _loaded;
    [ObservableProperty] private bool _loadFailed;

    /// <summary>A failed Set as default or Delete.</summary>
    [ObservableProperty] private SettingsNotice? _notice;

    /// <summary>The template being created or edited (a copy), or null.</summary>
    [ObservableProperty] private UploadTemplate? _editing;

    /// <summary>studio.uploadDefaults.nameRequired, .titleRequired or .saveFailed.</summary>
    [ObservableProperty] private string? _editorErrorKey;

    [ObservableProperty] private bool _saving;

    /// <summary>The template whose Set as default or Delete is running.</summary>
    [ObservableProperty] private string? _busy;

    public UploadDefaultsViewModel(StudioShellViewModel shell, IStudioChannelSettingsApi api)
    {
        _shell = shell;
        _api = api;
        TagField = new TagFieldViewModel(null, () => _shell.ActiveChannel?.Id);
        TagField.Edited += (_, _) => EditorErrorKey = null;
        _shell.ChannelChanged += (_, _) => TagField.ChannelChanged();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioShellViewModel.Features)) OnPropertyChanged(nameof(IsAvailable));
            if (e.PropertyName == nameof(StudioShellViewModel.ActiveAccount) && _shell.ActiveAccount?.UserId != _loadedFor)
            {
                // Templates belong to the account
                Interlocked.Increment(ref _generation);
                Templates = Array.Empty<UploadTemplate>();
                DefaultId = null;
                Loaded = false;
                Editing = null;
                TagField.ChannelChanged();
            }
        };
    }

    /// <summary>The tags of the template being edited.</summary>
    public TagFieldViewModel TagField { get; }

    /// <summary>The server's tag suggestions; without them the field has none.</summary>
    public ITagsApi? TagsApi
    {
        get => TagField.Api;
        set => TagField.Api = value;
    }

    /// <summary>Asks before Delete ("studio.uploadDefaults.deleteConfirm").</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>The page language, for a template's name.</summary>
    public Func<string> Language { get; set; } = () => "ar";

    /// <summary>Shown while uploads are on (the web's page is not found otherwise).</summary>
    public bool IsAvailable => _shell.Features.IsOn(UserFeatures.Upload);

    public bool IsNew => Editing is { Id.Length: 0 };

    public bool IsDefault(UploadTemplate template) => template.Id == DefaultId;

    partial void OnEditingChanged(UploadTemplate? value)
    {
        EditorErrorKey = null;
        TagField.Reset(value?.Tags);
        OnPropertyChanged(nameof(IsNew));
    }

    /// <summary>Reads the account's templates (once per account, or again after a change).</summary>
    public async Task LoadAsync(bool force = false)
    {
        if (_shell.ActiveAccount is not { } account || (!force && Loaded && _loadedFor == account.UserId)) return;
        var generation = Interlocked.Increment(ref _generation);
        IsLoading = true;
        LoadFailed = false;
        try
        {
            var list = await _api.TemplatesAsync();
            if (generation != _generation) return;
            Templates = list.Templates;
            DefaultId = list.DefaultId;
            Loaded = true;
            _loadedFor = account.UserId;
        }
        catch (Exception ex) when (Failure(ex))
        {
            if (generation != _generation) return;
            Logger.Warn("upload defaults did not load", ex);
            Templates = Array.Empty<UploadTemplate>();
            LoadFailed = true;
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    /// <summary>Create New Template.</summary>
    public void New()
    {
        Notice = null;
        Editing = new UploadTemplate();
    }

    public void Edit(UploadTemplate template)
    {
        Notice = null;
        var copy = template.Clone();
        copy.IsDefault = IsDefault(template);
        Editing = copy;
    }

    public void CancelEdit()
    {
        if (!Saving) Editing = null;
    }

    /// <summary>Saves the template being edited: one language is enough for the name and the title.</summary>
    public async Task SaveAsync()
    {
        if (Editing is not { } draft || Saving) return;
        if (draft.Problem() is { } problem)
        {
            EditorErrorKey = "studio.uploadDefaults." + problem;
            return;
        }

        if (!TagField.Commit())
        {
            EditorErrorKey = TagField.ProblemKey;
            return;
        }

        draft.Tags = TagField.Tags;
        Saving = true;
        EditorErrorKey = null;
        try
        {
            await _api.SaveTemplateAsync(draft);
            Editing = null;
            await LoadAsync(force: true);
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("upload default was not saved", ex);
            EditorErrorKey = "studio.uploadDefaults.saveFailed";
        }
        finally
        {
            Saving = false;
        }
    }

    public async Task SetDefaultAsync(UploadTemplate template)
    {
        if (Busy != null || IsDefault(template)) return;
        Busy = template.Id;
        Notice = null;
        try
        {
            await _api.SetDefaultTemplateAsync(template.Id);
            // Shown at once; the reload confirms it
            DefaultId = template.Id;
            await LoadAsync(force: true);
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("default upload template was not set", ex);
            Notice = new SettingsNotice("studio.uploadDefaults.setDefaultFailed", true);
        }
        finally
        {
            Busy = null;
        }
    }

    public async Task DeleteAsync(UploadTemplate template)
    {
        if (Busy != null) return;
        Notice = null;
        if (!await Confirm("studio.uploadDefaults.deleteConfirm", new object[] { template.NameIn(Language()) })) return;
        Busy = template.Id;
        try
        {
            await _api.DeleteTemplateAsync(template.Id);
            await LoadAsync(force: true);
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("upload template was not deleted", ex);
            Notice = new SettingsNotice("studio.uploadDefaults.deleteFailed", true);
        }
        finally
        {
            Busy = null;
        }
    }

    private bool Failure(Exception ex)
    {
        if (ex is AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return true;
        }

        return ex is StudioApiException or RateLimitedException or OperationCanceledException or HttpRequestException;
    }
}
