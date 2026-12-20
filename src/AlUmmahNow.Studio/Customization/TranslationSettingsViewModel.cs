using System.Collections.ObjectModel;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Customization;

/// <summary>
/// One language's Quran translation (web EditionRow): the editions to pick from, stored as one is picked (the page's Save is
/// for the profile), and Use the default when the channel chose its own.
/// </summary>
public sealed partial class QuranEditionRow : ObservableObject
{
    private static readonly Logger Logger = Log.For("translation");
    private readonly TranslationSettingsViewModel _owner;

    internal QuranEditionRow(TranslationSettingsViewModel owner, ChannelQuranEdition edition)
    {
        _owner = owner;
        Language = edition.Language;
        Apply(edition);
        _picked = edition.Id;
    }

    public string Language { get; }

    [ObservableProperty] private long _id;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private QuranEditionSource _source;
    [ObservableProperty] private IReadOnlyList<QuranEdition>? _editions;

    /// <summary>The editions could not be read: the current one is shown with studio.translation.unavailable.</summary>
    [ObservableProperty] private bool _unavailable;

    [ObservableProperty] private long _picked;
    [ObservableProperty] private bool _busy;

    /// <summary>Saved, or why it was not.</summary>
    [ObservableProperty] private string? _noteKey;

    [ObservableProperty] private bool _noteIsError;

    public string LanguageKey => "studio.language." + Language;

    public string SourceKey => Source switch
    {
        QuranEditionSource.Channel => "studio.translation.sourceChannel",
        QuranEditionSource.Platform => "studio.translation.sourcePlatform",
        _ => "studio.translation.sourceDefault",
    };

    /// <summary>The editions are read and nothing is being stored.</summary>
    public bool CanPick => !Busy && Editions != null;

    public bool CanReset => !Busy && Source == QuranEditionSource.Channel;

    internal void Apply(ChannelQuranEdition edition)
    {
        Id = edition.Id;
        Name = edition.Name;
        Source = edition.Source;
        if (edition.Id != 0) Picked = edition.Id;
    }

    public async Task LoadEditionsAsync()
    {
        try
        {
            // A newly added language has none chosen until the creator picks one
            Editions = await _owner.Api.QuranEditionsAsync(Language);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            Logger.Warn("quran editions did not load", ex);
            Unavailable = true;
        }
    }

    /// <summary>Stores the picked edition at once; when that fails the row goes back to the stored one and says why.</summary>
    public Task PickAsync(long id)
    {
        if (!CanPick || id == Id || Editions!.All(e => e.Id != id)) return Task.CompletedTask;
        Picked = id;
        return RunAsync(channel => _owner.Api.SetQuranEditionAsync(channel, Language, id));
    }

    public Task ResetAsync() => CanReset ? RunAsync(channel => _owner.Api.ResetQuranEditionAsync(channel, Language)) : Task.CompletedTask;

    private async Task RunAsync(Func<string, Task<IReadOnlyList<ChannelQuranEdition>>> action)
    {
        if (_owner.ChannelId is not { } channel) return;
        Busy = true;
        NoteKey = null;
        try
        {
            var rows = await action(channel);
            _owner.Merge(rows);
            NoteIsError = false;
            NoteKey = "studio.translation.saved";
        }
        catch (StudioApiException ex) when (ex.Code == "quran_unavailable")
        {
            Picked = Id;
            NoteIsError = true;
            NoteKey = "studio.translation.unavailable";
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            if (ex is AuthRequiredException) _owner.ReportAuthRequired();
            Logger.Warn("quran edition not saved", ex);
            Picked = Id;
            NoteIsError = true;
            NoteKey = "studio.translation.failed";
        }
        finally
        {
            Busy = false;
        }
    }

    partial void OnEditionsChanged(IReadOnlyList<QuranEdition>? value) => OnPropertyChanged(nameof(CanPick));

    partial void OnBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanPick));
        OnPropertyChanged(nameof(CanReset));
    }

    partial void OnSourceChanged(QuranEditionSource value)
    {
        OnPropertyChanged(nameof(SourceKey));
        OnPropertyChanged(nameof(CanReset));
    }
}

/// <summary>
/// The channel's translation settings (web ChannelTranslationSettings): machine-translated titles for viewers
/// (viewerTranslatedTitles) and the Quran translation per language in translated captions (quranEditions). Each part
/// shows only while its feature is on; with neither there is no card.
/// </summary>
public sealed partial class TranslationSettingsViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("translation");

    /// <summary>The caption languages (web SUPPORTED_LANGUAGES); Arabic tracks show the Arabic text, so it is never listed.</summary>
    public static readonly IReadOnlyList<string> Languages = new[] { "en", "ur", "fr", "id", "tr", "ms", "bn", "de", "es" };

    private readonly StudioShellViewModel _shell;
    private int _generation;

    public TranslationSettingsViewModel(StudioShellViewModel shell, IStudioProfileApi api)
    {
        _shell = shell;
        Api = api;
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(StudioShellViewModel.Features)) return;
            var was = (TitlesOn, QuranOn);
            OnPropertyChanged(nameof(TitlesOn));
            OnPropertyChanged(nameof(QuranOn));
            OnPropertyChanged(nameof(IsVisible));
            if (was != (TitlesOn, QuranOn)) _ = LoadAsync();
        };
    }

    internal IStudioProfileApi Api { get; }

    internal string? ChannelId => _shell.ActiveChannel?.Id;

    /// <summary>The session ended: the shell asks to sign in again.</summary>
    internal void ReportAuthRequired() => _shell.ReportAuthRequired();

    public bool TitlesOn => _shell.Features.IsOn(UserFeatures.ViewerTranslatedTitles);

    public bool QuranOn => _shell.Features.IsOn(UserFeatures.QuranEditions);

    public bool IsVisible => TitlesOn || QuranOn;

    [ObservableProperty] private ChannelTranslationSettings? _settings;
    [ObservableProperty] private bool _failed;
    [ObservableProperty] private bool _savingTitles;
    [ObservableProperty] private string? _titleNoteKey;
    [ObservableProperty] private bool _titleNoteIsError;

    /// <summary>Null until read (and while the Quran part is off).</summary>
    [ObservableProperty] private ObservableCollection<QuranEditionRow>? _rows;

    /// <summary>The languages that can still be added.</summary>
    public IReadOnlyList<string> Addable => Rows == null ? Array.Empty<string>() : Languages.Where(l => Rows.All(r => r.Language != l)).ToList();

    public async Task LoadAsync()
    {
        var gen = Interlocked.Increment(ref _generation);
        Failed = false;
        TitleNoteKey = null;
        if (!TitlesOn) Settings = null;
        if (!QuranOn) Rows = null;
        if (ChannelId is not { } channel || !IsVisible) return;
        var settings = TitlesOn ? Read(() => Api.TranslationSettingsAsync(channel)) : null;
        var rows = QuranOn ? Read(() => Api.ChannelQuranEditionsAsync(channel)) : null;
        var s = settings == null ? null : await settings;
        var q = rows == null ? null : await rows;
        if (gen != _generation) return;
        if (s != null) Settings = s;
        if (q != null)
        {
            var list = new ObservableCollection<QuranEditionRow>(q.Where(e => e.Language != "ar").Select(e => new QuranEditionRow(this, e)));
            Rows = list;
            foreach (var row in list) _ = row.LoadEditionsAsync();
        }

        if ((settings != null && s == null) || (rows != null && q == null)) Failed = true;
    }

    private static async Task<T?> Read<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            Logger.Warn("translation settings did not load", ex);
            return null;
        }
    }

    public async Task SetViewerTitlesAsync(bool on)
    {
        if (Settings == null || ChannelId is not { } channel || SavingTitles || Settings.ViewerTitles == on) return;
        SavingTitles = true;
        TitleNoteKey = null;
        try
        {
            Settings = await Api.SetViewerTitlesAsync(channel, on);
            TitleNoteIsError = false;
            TitleNoteKey = "studio.translation.saved";
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            if (ex is AuthRequiredException) ReportAuthRequired();
            Logger.Warn("viewer titles not saved", ex);
            TitleNoteIsError = true;
            TitleNoteKey = "studio.translation.failed";
            // The switch goes back to what is saved
            OnPropertyChanged(nameof(Settings));
        }
        finally
        {
            SavingTitles = false;
        }
    }

    /// <summary>Add a language: its row starts on the default until a translation is saved for it.</summary>
    public void AddLanguage(string code)
    {
        if (Rows == null || !Addable.Contains(code)) return;
        var row = new QuranEditionRow(this, new ChannelQuranEdition { Language = code, Source = QuranEditionSource.Default });
        Rows.Add(row);
        OnPropertyChanged(nameof(Addable));
        _ = row.LoadEditionsAsync();
    }

    /// <summary>The channel's editions as saved: rows update in place, a new language gets its row.</summary>
    internal void Merge(IReadOnlyList<ChannelQuranEdition> editions)
    {
        if (Rows == null) return;
        foreach (var e in editions.Where(e => e.Language != "ar"))
        {
            if (Rows.FirstOrDefault(r => r.Language == e.Language) is { } row) row.Apply(e);
            else
            {
                var added = new QuranEditionRow(this, e);
                Rows.Add(added);
                _ = added.LoadEditionsAsync();
            }
        }

        OnPropertyChanged(nameof(Addable));
    }

    partial void OnRowsChanged(ObservableCollection<QuranEditionRow>? value) => OnPropertyChanged(nameof(Addable));
}
