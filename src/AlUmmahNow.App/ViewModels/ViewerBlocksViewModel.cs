using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>
    /// The channels the viewer blocked for themselves (wiki AUN-VIEWER-BLOCKS): on the account when signed in, else on
    /// this device, whose list goes to the account at the next sign-in. The account's is also kept here, so that the
    /// first page after a start is without them.
    /// </summary>
    public sealed class ViewerBlocksViewModel
    {
        /// <summary>The most a device keeps for someone who is not signed in.</summary>
        public const int MostOnDevice = 50;

        /// <summary>What a video can be reported for, the most urgent first.</summary>
        public static readonly IReadOnlyList<string> Reasons = new[] { "child_safety", "inappropriate", "spam", "harassment", "copyright", "misinformation", "other" };

        /// <summary>As the server allows.</summary>
        public const int MostDetails = 500;

        private const string Device = "";

        private readonly IViewerBlocksClient _client;
        private readonly AuthViewModel _auth;
        private readonly AppSettings _settings;
        private readonly SettingsStore _store;
        private readonly Localizer _localizer;
        private string _of;
        private int _changes;
        private bool _isBusy;
        private (BlockedEntry Entry, string Of, IReadOnlyList<string> Unsubscribed)? _last;

        /// <summary>Read from any thread: a request asks for it.</summary>
        private volatile BlockedEntry[] _entries;

        public ViewerBlocksViewModel(IViewerBlocksClient client, AuthViewModel auth, AppSettings settings, SettingsStore store, Localizer localizer)
        {
            _client = client;
            _auth = auth;
            _settings = settings;
            _store = store;
            _localizer = localizer;
            _of = Key;
            _entries = Kept(_of);
            auth.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(AuthViewModel.Subject) || _of == Key) return;
                _of = Key;
                _entries = Kept(_of);
                Dismiss();
                Replaced?.Invoke();
                _ = RefreshAsync();
            };
        }

        /// <summary>Newest first.</summary>
        public IReadOnlyList<BlockedEntry> Entries => _entries;

        /// <summary>A channel was blocked: it leaves what is shown at once, with the video it was blocked from (its id), which may not say whose it is.</summary>
        public event Action<string?>? Blocked;

        /// <summary>One may be back, or the list is another account's: the pages are asked for again.</summary>
        public event Action? Replaced;

        /// <summary>What the last block, unblock or report came to, in words; empty for nothing.</summary>
        public string Notice { get; private set; } = "";

        public bool CanUndo => _last != null;

        public event Action? NoticeChanged;

        private string Key => _auth.Subject ?? Device;

        public bool IsBlocked(string? channelId) => channelId != null && _entries.Any(e => e.Kind == "channel" && e.Id == channelId);

        /// <summary>A blocked channel's own, or one it is credited on.</summary>
        public bool Hides(ViewerSearchItem item) => Hides(item.ChannelId, item.Collaborators) || item.Type == "channel" && IsBlocked(item.Id);

        public bool Hides(Video video) => Hides(video.ChannelId, video.Collaborators);

        private bool Hides(string? channelId, IReadOnlyList<Collaborator>? credited) =>
            IsBlocked(channelId) || credited?.Any(channel => IsBlocked(channel.Id)) == true;

        /// <summary>The account's list as it is on the server, with this device's own in it. What is here stays when it cannot be read.</summary>
        public async Task RefreshAsync()
        {
            for (var again = 0; again < 2 && _auth.IsSignedIn; again++)
            {
                var (of, changes) = (Key, _changes);
                var device = Kept(Device);
                IReadOnlyList<BlockedEntry> list;
                try
                {
                    list = device.Length > 0 ? await _client.MergeAsync(device, CancellationToken.None) : await _client.ListAsync(false, CancellationToken.None);
                }
                catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
                {
                    return;
                }

                if (device.Length > 0) LeaveMerged(device);
                if (of != Key) return;
                // Blocked or unblocked meanwhile: this answer may be from before it
                if (changes != _changes) continue;
                var same = Codes(list).SequenceEqual(Codes(_entries));
                if (same) return;
                Use(list);
                Replaced?.Invoke();
                return;
            }
        }

        /// <summary>They are the account's now. One blocked on the device since then, after signing out again, stays there.</summary>
        private void LeaveMerged(IEnumerable<BlockedEntry> merged)
        {
            var codes = new HashSet<string>(Codes(merged));
            var rest = Kept(Device).Where(entry => !codes.Contains(Code(entry))).ToArray();
            Keep(Device, rest);
            if (_of != Device) return;
            _entries = _entries.Where(entry => !codes.Contains(Code(entry))).ToArray();
            Replaced?.Invoke();
        }

        /// <summary>With the names and pictures of today.</summary>
        public async Task<IReadOnlyList<BlockedEntry>> DetailsAsync(CancellationToken cancellationToken) =>
            _auth.IsSignedIn ? await _client.ListAsync(true, cancellationToken)
            : _entries.Length == 0 ? Array.Empty<BlockedEntry>()
            : await _client.DetailsAsync(_entries, cancellationToken);

        public string NameOf(BlockedEntry entry) =>
            entry.Name?.For(_localizer.Language) is { Length: > 0 } name ? name : _localizer["viewer.blocks.unknownName"];

        /// <summary>The question before a block: signed in, it also ends a subscription.</summary>
        public string Question => _localizer[_auth.IsSignedIn ? "viewer.blocks.askSignedIn" : "viewer.blocks.ask"];

        /// <summary>False when it is not blocked; <see cref="Notice"/> says why.</summary>
        /// <param name="videoId">The video it is blocked from.</param>
        public async Task<bool> BlockAsync(string channelId, LocalizedText name, string? videoId = null)
        {
            if (_isBusy || IsBlocked(channelId)) return false;
            var entry = new BlockedEntry("channel", channelId, name);
            var of = Key;
            IReadOnlyList<string> unsubscribed = Array.Empty<string>();
            if (!_auth.IsSignedIn)
            {
                if (_entries.Length >= MostOnDevice)
                {
                    Say(_localizer.Format("viewer.blocks.deviceFull", MostOnDevice));
                    return false;
                }
            }
            else
            {
                _isBusy = true;
                try { unsubscribed = await _client.BlockAsync(channelId, CancellationToken.None); }
                catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
                {
                    Say(_localizer[e is CatalogException { IsConflict: true } ? "viewer.blocks.full" : "viewer.blocks.failed"]);
                    return false;
                }
                finally { _isBusy = false; }

                // Another account's by now
                if (of != Key) return false;
            }

            _changes++;
            Use(new[] { entry }.Concat(_entries));
            Blocked?.Invoke(videoId);
            Say(_localizer[unsubscribed.Count > 0 ? "viewer.blocks.doneUnsubscribed" : "viewer.blocks.done"], (entry, of, unsubscribed));
            return true;
        }

        /// <summary>Takes the last block back, with the subscriptions that it ended.</summary>
        public async Task UndoAsync()
        {
            if (_last is not { } last || last.Of != Key) return;
            await UnblockAsync(last.Entry, last.Unsubscribed);
        }

        public Task<bool> UnblockAsync(BlockedEntry entry) => UnblockAsync(entry, null);

        private async Task<bool> UnblockAsync(BlockedEntry entry, IReadOnlyList<string>? resubscribe)
        {
            if (_isBusy) return false;
            var of = Key;
            if (_auth.IsSignedIn)
            {
                _isBusy = true;
                try { await _client.UnblockAsync(entry.Kind, entry.Id, resubscribe, CancellationToken.None); }
                catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
                {
                    Say(_localizer["viewer.blocks.unblockFailed"], resubscribe != null ? _last : null);
                    return false;
                }
                finally { _isBusy = false; }

                if (of != Key) return false;
            }

            _changes++;
            Use(_entries.Where(e => e.Kind != entry.Kind || e.Id != entry.Id));
            Replaced?.Invoke();
            Say(_localizer.Format("viewer.blocks.unblocked", Localizer.Isolate(NameOf(entry))));
            return true;
        }

        public void Dismiss()
        {
            if (Notice.Length > 0) Say("");
        }

        /// <summary><see cref="Notice"/> says what came of it, wherever the person is by then.</summary>
        public async Task ReportAsync(string videoId, string reason, string description)
        {
            try
            {
                await _client.ReportVideoAsync(videoId, reason, description.Length > MostDetails ? description.Substring(0, MostDetails) : description, CancellationToken.None);
                Say(_localizer["studio.report.thankYou"]);
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
            {
                Say(_localizer[e is CatalogException { IsConflict: true } ? "studio.report.alreadyReported" : "studio.report.failed"]);
            }

        }

        private void Say(string notice, (BlockedEntry, string, IReadOnlyList<string>)? undo = null)
        {
            Notice = notice;
            _last = undo;
            NoticeChanged?.Invoke();
        }

        private void Use(IEnumerable<BlockedEntry> entries)
        {
            _entries = entries.ToArray();
            Keep(_of, _entries);
        }

        private static IEnumerable<string> Codes(IEnumerable<BlockedEntry> entries) => entries.Select(Code);

        private static string Code(BlockedEntry entry) => (entry.Kind == "user" ? "u" : "c") + entry.Id;

        private BlockedEntry[] Kept(string of) =>
            _settings.ViewerBlocks?.TryGetValue(of, out var codes) == true && codes != null
                ? codes.Where(code => code is { Length: > 1 }).Select(code => new BlockedEntry(code[0] == 'u' ? "user" : "channel", code.Substring(1))).ToArray()
                : Array.Empty<BlockedEntry>();

        private void Keep(string of, IReadOnlyCollection<BlockedEntry> entries)
        {
            var all = _settings.ViewerBlocks ??= new Dictionary<string, List<string>>();
            if (entries.Count == 0) all.Remove(of);
            else all[of] = Codes(entries).ToList();
            try { _store.Save(_settings); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Kept until the app closes
            }
        }
    }
}
