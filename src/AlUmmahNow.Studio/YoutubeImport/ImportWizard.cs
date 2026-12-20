using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.YoutubeImport;

public enum ImportStep { Connect, Pick, Files, Review, Import }

/// <summary>What happens to an item on this computer, over the server's state. Paused: waiting for the creator Terms.</summary>
/// <summary>An item's upload from this computer. <see cref="Paused"/> waits for the creator Terms; <see cref="Held"/> for "Resume uploads".</summary>
public enum LivePhase { Waiting, Paused, Preparing, Uploading, Processing, Ready, Failed, NeedsFile, Held }

/// <summary>An item's upload from this computer: its phase, percent, a reconnect, and why it failed (a key of studio.youtube.progress.errors).</summary>
public sealed record LiveState(LivePhase Phase, int? Percent = null, bool Reconnecting = false, string? ErrorCode = null);

public sealed record ProgressCounts(int Ready, int Active, int Failed, int Waiting, int Total);

/// <summary>The Move from YouTube wizard's rules (web lib/youtube-import/wizard.ts): no I/O, unit-tested directly.</summary>
public static class ImportWizard
{
    public static readonly IReadOnlyList<ImportStep> Steps = new[] { ImportStep.Connect, ImportStep.Pick, ImportStep.Files, ImportStep.Review, ImportStep.Import };

    public static string StepKey(ImportStep step) => "studio.youtube.steps." + step.ToString().ToLowerInvariant();

    /// <summary>Where the wizard opens for the creator's latest import.</summary>
    public static ImportStep InitialStep(YtImport? current) => current?.Status switch
    {
        "ready" => ImportStep.Pick,
        "importing" or "finished" => ImportStep.Import,
        // listing shows "Reading your channel" on Connect; cancelled and failed start again
        _ => ImportStep.Connect,
    };

    /// <summary>An earlier import already brought <c>imported</c> items.</summary>
    public static bool Pickable(YtImportItem item) => item.State != "imported";

    /// <summary>The selected items, in YouTube order, never an imported one.</summary>
    public static List<string> SelectedIds(IReadOnlyList<YtImportItem> items, IReadOnlySet<string> selected) =>
        items.Where(i => Pickable(i) && selected.Contains(i.Id)).Select(i => i.Id).ToList();

    public static List<string> SelectedPlaylistIds(IReadOnlyList<YtImportPlaylist> playlists, IReadOnlySet<string> selected) =>
        playlists.Where(p => selected.Contains(p.YtPlaylistId)).Select(p => p.YtPlaylistId).ToList();

    /// <summary>A playlist's pickable items (its YouTube ids that are in this import).</summary>
    public static List<string> PlaylistItemIds(YtImportPlaylist playlist, IReadOnlyList<YtImportItem> items)
    {
        var byYt = new Dictionary<string, YtImportItem>(StringComparer.Ordinal);
        foreach (var i in items) byYt.TryAdd(i.YtVideoId, i);
        return playlist.YtVideoIds.Select(id => byYt.GetValueOrDefault(id)).Where(i => i != null && Pickable(i)).Select(i => i!.Id).ToList();
    }

    /// <summary>Search by title (accents, case and punctuation ignored, as file matching), or a YouTube id.</summary>
    public static List<YtImportItem> Filter(IReadOnlyList<YtImportItem> items, string query)
    {
        var q = Takeout.NormalizeTitle(query);
        if (q.Length == 0) return items.ToList();
        return items.Where(i => Takeout.NormalizeTitle(i.Title).Contains(q, StringComparison.Ordinal) || i.YtVideoId == query.Trim()).ToList();
    }

    /// <summary>
    /// Matches for the selected items. The creator's own choice (manual, or one already saved) stays while its file is
    /// still picked; the rest is matched by id, videos.csv, then title.
    /// </summary>
    public static Dictionary<string, YtFileMatch?> ComputeMatches(IReadOnlyList<YtImportItem> selected, TakeoutSet takeout, IReadOnlyDictionary<string, YtFileMatch?>? kept = null)
    {
        kept ??= new Dictionary<string, YtFileMatch?>();
        var present = new HashSet<string>(takeout.Files.Select(f => f.Key), StringComparer.Ordinal);
        var result = new Dictionary<string, YtFileMatch?>(StringComparer.Ordinal);
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in selected)
        {
            var isKept = kept.TryGetValue(item.Id, out var keptMatch);
            var own = isKept ? keptMatch : item.Match;
            if (isKept && own == null)
            {
                // Left out on purpose
                result[item.Id] = null;
                continue;
            }

            if (own != null && present.Contains(own.Key) && (own.By == "manual" || isKept))
            {
                result[item.Id] = own;
                claimed.Add(own.Key);
            }
        }

        var open = selected.Where(i => !result.ContainsKey(i.Id)).ToList();
        var auto = Takeout.MatchFiles(open, takeout.Files.Where(f => !claimed.Contains(f.Key)).ToList(), takeout.Csv);
        foreach (var item in open) result[item.Id] = auto.TryGetValue(item.Id, out var hit) ? hit.File.ToMatch(hit.By) : null;
        return result;
    }

    /// <summary>The PUT matches body: one entry per selected item (null: no file).</summary>
    public static List<KeyValuePair<string, YtFileMatch?>> MatchesPayload(IReadOnlyList<YtImportItem> selected, IReadOnlyDictionary<string, YtFileMatch?> matches) =>
        selected.Select(i => new KeyValuePair<string, YtFileMatch?>(i.Id, matches.GetValueOrDefault(i.Id))).ToList();

    /// <summary>The review groups, in their order: titles to check first, then videos without a file, the creator's own choices, exact matches.</summary>
    public static readonly IReadOnlyList<string> ReviewGroups = new[] { "byTitle", "noFile", "manual", "byId" };

    /// <summary>Exact matches start folded when there are many.</summary>
    public const int OpenByIdUpTo = 12;

    public static string ReviewGroup(YtFileMatch? match) => match == null ? "noFile" : match.By == "id" ? "byId" : match.By == "title" ? "byTitle" : "manual";

    /// <summary>Files no other item uses: what the review picker offers for <paramref name="itemId"/>.</summary>
    public static List<TakeoutFile> FreeFiles(IReadOnlyList<TakeoutFile> files, IReadOnlyDictionary<string, YtFileMatch?> matches, string itemId)
    {
        var used = new HashSet<string>(matches.Where(m => m.Value != null && m.Key != itemId).Select(m => m.Value!.Key), StringComparer.Ordinal);
        return files.Where(f => !used.Contains(f.Key)).ToList();
    }

    /// <summary>The phase a row shows: this computer's upload wins while the server still says selected or uploading.</summary>
    public static LivePhase RowPhase(YtImportItem item, LiveState? live)
    {
        if (item.State == "ready") return LivePhase.Ready;
        if (item.State == "processing") return LivePhase.Processing;
        if (item.State == "failed" && live?.Phase is not (LivePhase.Preparing or LivePhase.Uploading)) return LivePhase.Failed;
        if (live != null) return live.Phase;
        return item.Match == null ? LivePhase.NeedsFile : LivePhase.Waiting;
    }

    public static ProgressCounts Counts(IReadOnlyList<YtImportItem> items, IReadOnlyDictionary<string, LiveState> live)
    {
        int ready = 0, active = 0, failed = 0, waiting = 0;
        foreach (var item in items)
        {
            switch (RowPhase(item, live.GetValueOrDefault(item.Id)))
            {
                case LivePhase.Ready: ready++; break;
                case LivePhase.Failed: failed++; break;
                case LivePhase.Preparing or LivePhase.Uploading or LivePhase.Processing: active++; break;
                default: waiting++; break;
            }
        }

        return new ProgressCounts(ready, active, failed, waiting, items.Count);
    }

    /// <summary>The items the Import step follows: the selected ones that have a file (or moved on without one).</summary>
    public static List<YtImportItem> ImportItems(IReadOnlyList<YtImportItem> items) =>
        items.Where(i => i.Selected && Pickable(i) && (i.Match != null || i.State != "selected")).ToList();

    /// <summary>Items whose bytes still have to go up from this computer.</summary>
    public static bool NeedsUpload(YtImportItem item) => item.Selected && item.Match != null && item.State is "selected" or "uploading";

    /// <summary>Every followed item is ready or failed, and nothing uploads.</summary>
    public static bool IsSettled(IReadOnlyList<YtImportItem> items, IReadOnlyDictionary<string, LiveState> live) =>
        ImportItems(items).All(i => RowPhase(i, live.GetValueOrDefault(i.Id)) is LivePhase.Ready or LivePhase.Failed);

    /// <summary>A long file name with its start and end kept ("…[videoId].mp4"), counted in characters.</summary>
    public static string ShortFileName(string name, int max = 26)
    {
        var chars = System.Globalization.StringInfo.GetTextElementEnumerator(name);
        var list = new List<string>();
        while (chars.MoveNext()) list.Add((string)chars.Current);
        if (list.Count <= max) return name;
        var tail = Math.Min(12, (max - 1) / 2);
        return string.Concat(list.Take(max - 1 - tail)).TrimEnd() + "…" + string.Concat(list.Skip(list.Count - tail));
    }

    /// <summary>The server's reason for a failed item as a key of studio.youtube.progress.errors.</summary>
    public static string ItemErrorKey(string? code) => code is "video_removed" or "upload_failed" ? code : "generic";

    /// <summary>Why the server gave up on the whole import, shown on Connect.</summary>
    public static string ImportErrorKey(string? code) => code == "youtube_not_connected" ? "import_disconnected" : "import_failed";

    /// <summary>The line a creator pastes into a YouTube description (shared linkBackLine).</summary>
    public static string LinkBackLine(string url, string language) => language == "ar" ? "شاهده أيضًا على " + AppBrand.Current.NameAr + ": " + url : "Also on " + AppBrand.Current.NameEn + ": " + url;

    /// <summary>?error= of Google's redirect, as a key of studio.youtube.errors (unknown codes read as failed).</summary>
    public static string? ConnectErrorKey(string? code) => string.IsNullOrEmpty(code) ? null : code is "youtube_denied" or "youtube_no_channel" ? code : "failed";

    /// <summary>The overall bar: ready of followed, in whole percent.</summary>
    public static int OverallPercent(ProgressCounts counts) => counts.Total > 0 ? (int)Math.Round(counts.Ready * 100.0 / counts.Total) : 0;

    /// <summary>A row's upload bar: bytes sent are not bytes stored, so 100 only once the server has it (then Processing).</summary>
    public static int RowPercent(LiveState? live) => Math.Min(live?.Percent ?? 0, 99);

    /// <summary>A video scheduled on YouTube: private, with a publish time still ahead.</summary>
    public static bool IsScheduled(YtImportItem item, DateTimeOffset now) => item.YtVisibility == "private" && item.PublishAt is { } at && at > now;
}
