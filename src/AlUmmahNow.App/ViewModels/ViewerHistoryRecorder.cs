using System;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>Saves periodic playback checkpoints for the active signed-in viewer.</summary>
    public sealed class ViewerHistoryRecorder
    {
        private readonly IViewerCollectionsClient _client;
        private readonly string _account;
        private DateTimeOffset _lastAttempt;
        private double _lastPosition = -1;
        private Task _pending = Task.CompletedTask;
        private bool _sampled;

        public ViewerHistoryRecorder(IViewerCollectionsClient client, string account)
        {
            _client = client;
            _account = account;
        }

        public void Sample(string id, double position, double duration, bool flush = false)
        {
            if (double.IsNaN(position) || double.IsInfinity(position) || double.IsNaN(duration) || double.IsInfinity(duration)
                || duration <= 0 || position < 3 || Math.Abs(position - _lastPosition) < 1) return;
            var now = DateTimeOffset.UtcNow;
            if (!flush && _sampled && now - _lastAttempt < TimeSpan.FromSeconds(15)) return;
            if (flush && !_sampled) return;
            _sampled = true;
            _lastPosition = position;
            _lastAttempt = now;
            _pending = SaveAfterAsync(_pending, id, position, duration);
        }

        private async Task SaveAfterAsync(Task prior, string id, double position, double duration)
        {
            await prior;
            try { await _client.RecordProgressAsync(_account, id, position, duration, default); }
            catch (Exception ex) when (ex is CatalogException or AuthRequiredException or OperationCanceledException) { }
        }
    }
}
