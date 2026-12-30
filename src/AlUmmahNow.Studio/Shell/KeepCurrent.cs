using System.Diagnostics;
using System.Text.Json;
using AlUmmahNow.Studio.Dashboard;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Shell;

/// <summary>A page whose content changes on the server while it is open: it can be read again behind what it shows.</summary>
public interface IRefreshable
{
    /// <summary>It is being read now, by a load or a refresh.</summary>
    bool IsBusy { get; }

    /// <summary>A video it shows is still being processed: it changes by itself.</summary>
    bool IsProcessing { get; }

    /// <summary>
    /// Reads it again. What is shown stays until the answer is there, and also when the read fails; what is the same is
    /// not drawn again.
    /// </summary>
    /// <returns>False when what is shown changed meanwhile, so the answer was not used: read again.</returns>
    Task<bool> RefreshAsync();
}

/// <summary>
/// Keeps the Dashboard, Videos and the upload rows current: the page on screen is read again when it is opened, when
/// Studio's window comes to the front, after an upload, and every <see cref="WhileProcessing"/> while a video is being
/// processed. No other page is read from here: on Comments a comment's text must not change under someone who is about
/// to approve it.
/// Call <see cref="Tick"/> from the UI timer.
/// </summary>
public sealed class KeepCurrent
{
    public static readonly TimeSpan WhileProcessing = TimeSpan.FromSeconds(15);

    /// <summary>The window can come to the front many times in a row: a page is not read more often than this.</summary>
    public static readonly TimeSpan Shortest = TimeSpan.FromSeconds(3);

    private readonly StudioPages _pages;
    private readonly Func<TimeSpan> _clock;
    private readonly Func<bool> _isOnScreen;
    private readonly Dictionary<string, IRefreshable> _kept;
    private readonly Dictionary<string, TimeSpan> _readAt = new(StringComparer.Ordinal);
    private readonly HashSet<string> _wanted = new(StringComparer.Ordinal);
    private string _page;

    /// <param name="isOnScreen">False while the window is minimized or closed to the tray: nothing is read then.</param>
    /// <param name="clock">Time that only goes on (tests pass their own).</param>
    public KeepCurrent(StudioPages pages, DashboardViewModel dashboard, VideosViewModel videos, UploadsViewModel uploads, Func<bool>? isOnScreen = null, Func<TimeSpan>? clock = null)
    {
        _pages = pages;
        _isOnScreen = isOnScreen ?? (() => true);
        var watch = Stopwatch.StartNew();
        _clock = clock ?? (() => watch.Elapsed);
        _kept = new(StringComparer.Ordinal)
        {
            [StudioPages.Dashboard] = dashboard, [StudioPages.Videos] = videos, [StudioPages.Uploads] = uploads,
        };
        _page = pages.Current;
        pages.Changed += (_, _) =>
        {
            if (_page == pages.Current) return;
            _page = pages.Current;
            Show();
        };
        uploads.VideosChanged += (_, _) =>
        {
            // Also when it is being read now: that read may have begun before
            _wanted.Add(StudioPages.Dashboard);
            _wanted.Add(StudioPages.Videos);
        };
    }

    /// <summary>Studio's window is in front again.</summary>
    public void CameBack() => Show();

    /// <summary>Reads the page on screen when it is due.</summary>
    public void Tick()
    {
        if (!_isOnScreen() || !_kept.TryGetValue(_pages.Current, out var kept) || kept.IsBusy) return;
        var page = _pages.Current;
        var since = _readAt.TryGetValue(page, out var at) ? _clock() - at : TimeSpan.MaxValue;
        if (since < Shortest) return;
        if (!_wanted.Contains(page) && !(kept.IsProcessing && since >= WhileProcessing)) return;
        _wanted.Remove(page);
        _readAt[page] = _clock();
        _ = ReadAsync(page, kept);
    }

    private void Show()
    {
        // It is being read already: that is what is asked for
        if (!_kept.TryGetValue(_pages.Current, out var kept) || kept.IsBusy) return;
        _wanted.Add(_pages.Current);
        Tick();
    }

    private async Task ReadAsync(string page, IRefreshable kept)
    {
        if (!await kept.RefreshAsync()) _wanted.Add(page);
    }

    /// <summary>The same answer as is shown: drawing it again would only take the focus away.</summary>
    internal static bool IsSame<T>(T shown, T fresh) => ReferenceEquals(shown, fresh) || JsonSerializer.Serialize(shown) == JsonSerializer.Serialize(fresh);
}
