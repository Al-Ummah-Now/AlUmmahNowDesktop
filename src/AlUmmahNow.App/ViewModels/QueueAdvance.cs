using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>
    /// Next in a player: one at a time, and only for the player it was pressed in. An answer that comes after that one was
    /// left does nothing, and keeps nobody from going on in the next (wiki AUN-FEED-RANKING, SH22 and SH23).
    /// </summary>
    public sealed class QueueAdvance
    {
        private readonly Navigator _navigator;
        private CancellationTokenSource? _going;

        public QueueAdvance(Navigator navigator) => _navigator = navigator;

        /// <summary>Goes on. What to say when it stays: the text's key, or null when there is nothing to say.</summary>
        public async Task<string?> GoOnAsync(ViewerSearchViewModel search, Route.PlaybackQueue queue)
        {
            if (_going != null) return null;
            var going = _going = new CancellationTokenSource();
            bool IsLeft() => going.IsCancellationRequested || !ReferenceEquals(_navigator.Current, queue);
            try
            {
                return await search.AdvanceAsync(queue, going.Token) || IsLeft() ? null : search.StoppedKey(queue);
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or JsonException or OperationCanceledException or ArgumentException)
            {
                return IsLeft() ? null : "viewer.explore.error";
            }
            finally
            {
                if (ReferenceEquals(_going, going)) _going = null;
            }
        }

        /// <summary>The player is closed, or another video opens in it.</summary>
        public void Leave()
        {
            _going?.Cancel();
            _going = null;
        }
    }
}
