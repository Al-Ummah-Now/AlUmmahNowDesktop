using AlUmmahNow.App.Media;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Collaborations;

public enum PreviewPhase { Loading, Ready, NotReady, Failed }

/// <summary>
/// Watching the video of an invitation before answering. Its address to play is only for this channel's team and does not
/// last, so every opening asks for a new one; nothing here shares or copies it.
/// </summary>
public sealed partial class CollaborationPreviewViewModel : ObservableObject, IDisposable
{
    private static readonly Logger Logger = Log.For("collaboration-preview");

    private readonly CollaborationsViewModel _list;
    private readonly IMediaPlayer _player;
    private IReadOnlyList<Cue> _cues = Array.Empty<Cue>();
    private double _known;
    private bool _closed;

    [ObservableProperty] private PreviewPhase _phase;
    [ObservableProperty] private IReadOnlyList<CollaborationPreview.Caption> _captions = Array.Empty<CollaborationPreview.Caption>();

    /// <summary>The captions that show; null: off.</summary>
    [ObservableProperty] private CollaborationPreview.Caption? _caption;

    /// <summary>What is said now, or null.</summary>
    [ObservableProperty] private string? _captionText;

    public CollaborationPreviewViewModel(CollaborationsViewModel list, Collaboration row, IMediaPlayer player)
    {
        _list = list;
        Row = row;
        _player = player;
        player.StateChanged += OnState;
        player.PositionChanged += OnPosition;
    }

    public Collaboration Row { get; }
    public double Position => _player.Position;
    public double Duration => _player.Duration > 0 ? _player.Duration : _known;

    /// <summary>It runs, or will as soon as it can.</summary>
    public bool IsPlaying => _player.State is PlayerState.Playing or PlayerState.Loading;

    public async Task LoadAsync()
    {
        Phase = PreviewPhase.Loading;
        var preview = await _list.PreviewAsync(Row, fresh: true);
        if (_closed) return;
        if (preview == null)
        {
            Phase = PreviewPhase.Failed;
            return;
        }

        _known = preview.Duration ?? 0;
        if (preview.PlayUrl is not { } url)
        {
            Phase = PreviewPhase.NotReady;
            return;
        }

        Captions = preview.Captions;
        Phase = PreviewPhase.Ready;
        _player.Open(url, 0, autoPlay: true);
        OnPropertyChanged(nameof(IsPlaying));
        if (Captions.FirstOrDefault(c => c.IsDefault) is { } usual) await ChooseAsync(usual);
    }

    public void Toggle()
    {
        if (Phase != PreviewPhase.Ready) return;
        if (_player.State == PlayerState.Ended)
        {
            _player.Seek(0);
            _player.Play();
        }
        else if (IsPlaying)
        {
            _player.Pause();
        }
        else
        {
            _player.Play();
        }

        OnPropertyChanged(nameof(IsPlaying));
    }

    public void Seek(double position)
    {
        if (Phase == PreviewPhase.Ready) _player.Seek(Math.Clamp(position, 0, Math.Max(0, Duration)));
    }

    public async Task ChooseAsync(CollaborationPreview.Caption? caption)
    {
        Caption = caption;
        _cues = Array.Empty<Cue>();
        CaptionText = null;
        if (caption == null) return;
        try
        {
            var cues = WebVtt.Parse(await _list.Api.CollaborationCaptionAsync(caption));
            if (Caption != caption || _closed) return;
            _cues = cues;
            CaptionText = WebVtt.At(_cues, Position)?.Text;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            Logger.Warn("the captions of a preview did not load", ex);
            // Shown as off, which they are
            if (Caption == caption) Caption = null;
        }
    }

    private void OnState(object? sender, EventArgs e)
    {
        if (_player.State == PlayerState.Failed && Phase == PreviewPhase.Ready) Phase = PreviewPhase.Failed;
        OnPropertyChanged(nameof(IsPlaying));
        OnPropertyChanged(nameof(Duration));
    }

    private void OnPosition(object? sender, EventArgs e)
    {
        CaptionText = WebVtt.At(_cues, Position)?.Text;
        OnPropertyChanged(nameof(Position));
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _player.StateChanged -= OnState;
        _player.PositionChanged -= OnPosition;
        _player.Stop();
    }
}
