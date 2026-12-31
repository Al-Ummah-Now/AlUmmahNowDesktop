using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.Credits;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Media;
using AlUmmahNow.CoreBridge;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AlUmmahNow.App.ViewModels
{
    public sealed class QualityOption
    {
        public QualityOption(string label, string url)
        {
            Label = label;
            Url = url;
        }

        public string Label { get; }
        public string Url { get; }
    }

    public sealed partial class WatchViewModel : ObservableObject, IDisposable
    {
        public PictureInPicture Pip { get; } = new();
        public void TogglePictureInPicture()
        {
            if (!_isDisposed && (Pip.Active || State == LoadState.Content)) Pip.Toggle(_player.State);
        }

        // Close releases the source but leaves this page, its track selection and Play available.
        // Return, in contrast, keeps the current playback running.
        public bool ClosePictureInPicture()
        {
            if (_isDisposed || !Pip.Active) return false;
            // The next video of a queue may still be on its way: it must not start by itself afterwards.
            _closedWhileLoading = State == LoadState.Loading;
            _player.Stop();
            Position = 0;
            Pip.Return();
            return true;
        }

        public const double SkipSeconds = 10;
        public static readonly IReadOnlyList<double> Speeds = new[] { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 };

        private readonly ICatalogClient _catalog;
        private readonly IMediaPlayer _player;
        private readonly IMediaSession _session;
        private readonly Localizer _localizer;
        private IReadOnlyList<Cue> _cues = Array.Empty<Cue>();
        private Cue? _activeCue;
        // No caption over a video that has not opened yet: a line of text over the starting ring looks broken.
        private bool _showsCaptions;
        private int _subtitleRequest;
        private int _loadRequest;
        private bool _isDisposed;
        private bool _closedWhileLoading;

        [ObservableProperty] private LoadState _state = LoadState.Loading;
        [ObservableProperty] private Video? _video;
        [ObservableProperty] private QualityOption? _quality;
        [ObservableProperty] private SubtitleTrack? _subtitle;
        [ObservableProperty] private string _caption = "";
        [ObservableProperty] private QuranCaptionCredit? _captionCredit;
        /// <summary>Arabic subtitles in the font that adds vowel marks: the viewer's choice, never on by itself.</summary>
        [ObservableProperty, NotifyPropertyChangedFor(nameof(CaptionParts))] private bool _addsVowelMarks;
        [ObservableProperty] private Chapter? _currentChapter;
        [ObservableProperty] private double _position;
        [ObservableProperty] private double _duration;
        [ObservableProperty] private double _speed = 1.0;
        [ObservableProperty] private bool _isPlaying;
        [ObservableProperty] private bool _playbackFailed;
        /// <summary>The player is opening the video: the page shows that it is on its way.</summary>
        [ObservableProperty] private bool _isStarting;

        public WatchViewModel(ICatalogClient catalog, IMediaPlayer player, IMediaSession session, Localizer localizer)
        {
            _catalog = catalog;
            _player = player;
            _session = session;
            _localizer = localizer;
            _player.StateChanged += OnPlayerState;
            _player.PositionChanged += OnPlayerPosition;
            _session.Command += OnSessionCommand;
        }

        public ObservableCollection<QualityOption> Qualities { get; } = new();
        public ObservableCollection<SubtitleTrack> SubtitleTracks { get; } = new();

        /// <summary>Asked when the video is known, before it plays: true when another page takes it (a Short opened as a video).</summary>
        public Func<Video, bool>? TakenElsewhere { get; set; }

        public string PlainCaption => _activeCue?.Text ?? "";

        /// <summary><see cref="Caption"/> in the pieces to draw: with the vowel marks font chosen, its own are marked.</summary>
        public IReadOnlyList<CaptionPart> CaptionParts =>
            CaptionVowelMarks.Parts(Caption, AddsVowelMarks && _activeCue != null ? _activeCue.VowelMarkRuns : Array.Empty<TextRun>());

        /// <summary>The video has Arabic subtitles, the only ones the vowel marks font draws.</summary>
        public bool HasArabicSubtitles => SubtitleTracks.Any(t => CaptionVowelMarks.IsArabic(t.Language));
        public string? CaptionCreditAccessibleName => CaptionCredit?.Language is { } language
            ? _localizer.Bundle(language)["player.caption.quranCredit.browser"]
            : null;

        public void OpenCaptionCredit(IBrowserLauncher browser)
        {
            if (CaptionCredit != null) browser.Open(QuranCaptionCredit.Url);
        }

        // The small window shows videos only: what cannot be shown is said in the app.
        partial void OnStateChanged(LoadState value)
        {
            if (value is LoadState.Error or LoadState.Empty) Pip.Return();
        }

        public string Stats => Video == null || IsLive ? "" : VideoCardViewModel.Metadata(_localizer, Video.Views, Video.PublishedAt);
        public string Title => Video?.Title.For(_localizer.Language) ?? "";
        public string Description => Video?.Description.For(_localizer.Language) ?? "";
        public string Channel => Video?.ChannelName.For(_localizer.Language) ?? "";

        /// <summary>What stands under the description as on the website (WatchSources.tsx): the sources this app knows.</summary>
        public IReadOnlyList<(string Name, Uri Url)> Sources => Video?.CaptionSources.Contains("quranFoundation") == true
            ? new[] { (_localizer["watch.source.quranFoundation"], QuranCaptionCredit.Url) } : Array.Empty<(string, Uri)>();
        public ChannelCredit? Credit => Video == null ? null : ChannelCredit.Of(Video);
        public string ShareAtPositionLabel => _localizer.Format("watch.shareAtTime", _localizer.Duration(Position));

        /// <summary>Builds the canonical <c>alummahnow.link</c> short URL for the loaded video (#39).</summary>
        public string? ShareUrl(string shortLinkHost = ShortLinks.ProdHost, bool atCurrentPosition = false)
        {
            if (Video == null || string.IsNullOrEmpty(Video.Id)) return null;
            var secs = atCurrentPosition && Position >= 1 ? (long?)Math.Floor(Position) : null;
            var lang = _localizer.Language == "ar" ? "ar" : null;
            return ShortLinks.Video(Video.Id, shortLinkHost, startSeconds: secs, lang: lang);
        }

        /// <summary>A live stream: nothing to seek in, and no speed to choose.</summary>
        public bool IsLive { get; private set; }

        /// <summary>Plays an address that is not a video of the catalog: a live stream, or its recording.</summary>
        public void LoadStream(string url, string title, string channel, string? thumbnailUrl, bool isLive)
        {
            IsLive = isLive;
            if (isLive)
            {
                Speed = 1;
                _player.Rate = 1;
            }

            Video = new Video { Title = new LocalizedText(title), ChannelName = new LocalizedText(channel), ThumbnailUrl = thumbnailUrl, PlayUrl = url };
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Channel));
            Qualities.Clear();
            var auto = new QualityOption(_localizer["player.quality.auto"], url);
            Qualities.Add(auto);
            Quality = auto;
            PlaybackFailed = false;
            State = LoadState.Content;
            _session.SetMetadata(title, channel, thumbnailUrl, 0);
            _player.Open(url, 0, autoPlay: true);
        }

        /// <summary>Opens a live stream again, at its newest moment.</summary>
        public void Reopen()
        {
            if (Quality is { } quality) _player.Open(quality.Url, 0, autoPlay: true);
        }

        public async Task LoadAsync(string videoId, CancellationToken cancellationToken = default, double startSeconds = 0)
        {
            var request = ++_loadRequest;
            // Left, or asked again: this answer is not waited for any more
            bool IsLate() => _isDisposed || request != _loadRequest;
            State = LoadState.Loading;
            PlaybackFailed = false;
            try
            {
                var video = await _catalog.GetVideoAsync(videoId, cancellationToken);
                if (IsLate() || TakenElsewhere?.Invoke(video) == true) return;
                if (IsBeingMade(video) || video.UploadStatus == "failed")
                {
                    // It has no picture yet, though an address may be there: the player would only fail
                    Video = video;
                    OnPropertyChanged(nameof(Title));
                    OnPropertyChanged(nameof(Description));
                    OnPropertyChanged(nameof(Channel));
                    State = LoadState.Empty;
                    return;
                }

                await ShowAsync(video, () => startSeconds, cancellationToken);
            }
            catch (Exception ex) when (ex is CatalogException or AuthRequiredException or System.Text.Json.JsonException
                || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                if (!IsLate()) State = LoadState.Error;
            }
        }

        private static bool IsBeingMade(Video video) => video.UploadStatus is "initiated" or "uploading" or "processing";

        /// <summary>Uploaded, and not ready to play yet. Only its owner and the channel's team can open such a video.</summary>
        public bool IsProcessing => State == LoadState.Empty && Video is { } video && IsBeingMade(video);

        /// <summary>Why nothing plays: the text's key. Null when the video did not load, which each page says in its own words.</summary>
        public string? NotReadyKey => IsProcessing ? "watch.processing" : State == LoadState.Empty && Video?.UploadStatus == "failed" ? "watch.processingFailed" : null;

        /// <summary>How often a video that is processed is asked for again; the website's time.</summary>
        public TimeSpan ProcessingPause { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>Waits while the video is processed. True when it is over, false when the page was left or loads again.</summary>
        public async Task<bool> ProcessedAsync()
        {
            var request = _loadRequest;
            while (IsProcessing && Video is { } video)
            {
                await Task.Delay(ProcessingPause);
                if (_isDisposed || request != _loadRequest) return false;
                try
                {
                    var now = await _catalog.GetVideoAsync(video.Id);
                    if (_isDisposed || request != _loadRequest) return false;
                    if (!IsBeingMade(now)) return true;
                }
                catch (Exception ex) when (ex is CatalogException or AuthRequiredException or System.Text.Json.JsonException or OperationCanceledException)
                {
                    // Asked again after the next pause
                }
            }

            return false;
        }

        /// <summary>Plays a video that has been read already.</summary>
        /// <param name="start">Where playback begins, asked when it does; null for the beginning.</param>
        public async Task ShowAsync(Video video, Func<double>? start, CancellationToken cancellationToken = default)
        {
            var request = _loadRequest;
            Video = video;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Description));
            OnPropertyChanged(nameof(Channel));
            if (string.IsNullOrEmpty(video.PlayUrl))
            {
                State = LoadState.Empty;
                return;
            }

            await LoadQualitiesAsync(video.PlayUrl!, cancellationToken);
            await LoadSubtitlesAsync(video.Id, cancellationToken);
            // Left while it loaded: the player is another page's. Asked again: the newer one opens it
            if (_isDisposed || request != _loadRequest) return;

            State = LoadState.Content;
            _session.SetMetadata(Title, Credit?.Text(_localizer).Line ?? Channel, video.ThumbnailUrl, video.DurationSeconds ?? 0);
            if (_closedWhileLoading)
            {
                _closedWhileLoading = false;
                return;
            }

            _player.Open(Quality!.Url, start?.Invoke() ?? 0, autoPlay: true);
        }

        /// <summary>Switches rendition, resuming at the current position and play state.</summary>
        public void SelectQuality(QualityOption option)
        {
            if (ReferenceEquals(option, Quality)) return;
            var resume = PlaybackPosition;
            var wasPlaying = _player.State == PlayerState.Playing;
            Quality = option;
            _player.Open(option.Url, resume, wasPlaying);
        }

        public void SelectSpeed(double speed)
        {
            if (IsLive) return;
            Speed = speed;
            _player.Rate = speed;
        }

        public async Task SelectSubtitleAsync(SubtitleTrack? track, CancellationToken cancellationToken = default)
        {
            var request = ++_subtitleRequest;
            Subtitle = track;
            _cues = Array.Empty<Cue>();
            SetActiveCue(null);
            if (track == null) return;
            try
            {
                var text = await _catalog.GetTextAsync(track.Url, cancellationToken);
                if (request != _subtitleRequest) return;
                _cues = CaptionVowelMarks.Mark(WebVtt.Parse(text), track.Language);
                UpdateTimedText(_player.Position);
            }
            catch (CatalogException)
            {
                // Playback continues without captions.
            }
        }

        [RelayCommand]
        public void TogglePlay()
        {
            if (_player.State == PlayerState.Playing) _player.Pause();
            else Play();
        }

        private void Play()
        {
            if (_player.State == PlayerState.Idle && Quality is { } quality && !_isDisposed)
                _player.Open(quality.Url, IsLive ? 0 : Position, autoPlay: true);
            else _player.Play();
        }

        // After Stop the native player still reports its last sample until the next Open.
        private double PlaybackPosition => _player.State == PlayerState.Idle ? Position : _player.Position;

        [RelayCommand]
        public void SkipForward() => Seek(PlaybackPosition + SkipSeconds);

        [RelayCommand]
        public void SkipBack() => Seek(PlaybackPosition - SkipSeconds);

        /// <summary>
        /// The left or right arrow key. The seek bar runs left to right in every language, so the right arrow always
        /// seeks forward and the left one back: each moves the handle its way (the web player's rule).
        /// </summary>
        public void SkipByArrow(bool right)
        {
            if (right) SkipForward();
            else SkipBack();
        }

        public void Seek(double position)
        {
            if (IsLive) return;
            var max = _player.Duration > 0 ? _player.Duration : double.MaxValue;
            var target = Math.Max(0, Math.Min(position, max));
            if (_player.State == PlayerState.Idle) Position = target;
            else _player.Seek(target);
        }

        public void Dispose()
        {
            _isDisposed = true;
            Pip.Return();
            _player.StateChanged -= OnPlayerState;
            _player.PositionChanged -= OnPlayerPosition;
            _session.Command -= OnSessionCommand;
            _player.Stop();
            _session.Clear();
        }

        private async Task LoadQualitiesAsync(string playUrl, CancellationToken cancellationToken)
        {
            Qualities.Clear();
            var auto = new QualityOption(_localizer["player.quality.auto"], playUrl);
            Qualities.Add(auto);
            Quality = auto;
            try
            {
                var master = await _catalog.GetTextAsync(playUrl, cancellationToken);
                foreach (var v in HlsPlaylist.ParseVariants(master, playUrl)) Qualities.Add(new QualityOption(_localizer.Quality(v.Height, v.Bandwidth), v.Url));
            }
            catch (CatalogException)
            {
                // The player can still try the master playlist; manual quality is just unavailable.
            }
        }

        private async Task LoadSubtitlesAsync(string videoId, CancellationToken cancellationToken)
        {
            SubtitleTracks.Clear();
            IReadOnlyList<SubtitleTrack> tracks;
            try
            {
                tracks = await _catalog.GetSubtitleTracksAsync(videoId, cancellationToken);
            }
            catch (CatalogException)
            {
                return;
            }

            foreach (var t in tracks) SubtitleTracks.Add(t);
            var preferred = tracks.FirstOrDefault(t => t.Language == _localizer.Language) ?? tracks.FirstOrDefault(t => t.IsDefault);
            if (preferred != null) await SelectSubtitleAsync(preferred, cancellationToken);
        }

        private void OnPlayerState(object? sender, EventArgs e)
        {
            Pip.PlaybackChanged(_player.State);
            IsPlaying = _player.State == PlayerState.Playing;
            PlaybackFailed = _player.State == PlayerState.Failed;
            IsStarting = _player.State == PlayerState.Loading;
            var showsCaptions = _player.State is PlayerState.Playing or PlayerState.Paused or PlayerState.Ended;
            if (showsCaptions != _showsCaptions)
            {
                _showsCaptions = showsCaptions;
                UpdateTimedText(_player.Position);
            }
            _session.SetPlayback(_player.State, _player.Position, _player.Rate);
        }

        private void OnPlayerPosition(object? sender, EventArgs e)
        {
            Position = _player.Position;
            Duration = _player.Duration;
            UpdateTimedText(Position);
        }

        private void UpdateTimedText(double position)
        {
            SetActiveCue(_showsCaptions ? WebVtt.At(_cues, position) : null);
            CurrentChapter = Video?.Chapters.FirstOrDefault(c => position >= c.Start && position < c.End);
        }

        private void SetActiveCue(Cue? cue)
        {
            if (ReferenceEquals(_activeCue, cue)) return;
            _activeCue = cue;
            var result = QuranCaptionCredit.SplitQuranCredit(PlainCaption);
            Caption = result.Text;
            CaptionCredit = result.Credited ? result : null;
            OnPropertyChanged(nameof(PlainCaption));
            OnPropertyChanged(nameof(CaptionParts));
        }

        private void OnSessionCommand(object? sender, MediaCommand command)
        {
            switch (command)
            {
                case MediaCommand.Play: Play(); break;
                case MediaCommand.Pause: _player.Pause(); break;
                case MediaCommand.Toggle: TogglePlay(); break;
                case MediaCommand.SkipForward:
                case MediaCommand.Next: SkipForward(); break;
                case MediaCommand.SkipBack:
                case MediaCommand.Previous: SkipBack(); break;
            }
        }
    }
}
