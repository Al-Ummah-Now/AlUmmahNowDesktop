using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Services
{
    /// <summary>Sends the comment box's text on every desktop. The box keeps the text until it is posted.</summary>
    public sealed class CommentSender
    {
        private readonly IViewerCardActions _actions;
        private readonly SendPause _pause;

        public CommentSender(IViewerCardActions actions, SendPause? pause = null)
        {
            _actions = actions;
            _pause = pause ?? new SendPause();
        }

        /// <summary>Null once it is posted, or the key of the words that say why not. Signed out throws <see cref="AuthRequiredException"/>.</summary>
        public async Task<string?> SendAsync(string videoId, string text, CancellationToken token = default)
        {
            if (_pause.IsOn) return SendPause.TextKey;
            try
            {
                await _actions.PostCommentAsync(videoId, text, token);
                return null;
            }
            catch (CatalogException ex)
            {
                return _pause.Begins(ex) ? SendPause.TextKey : "viewer.comment.failed";
            }
        }
    }
}
