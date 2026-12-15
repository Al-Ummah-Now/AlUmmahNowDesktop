using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Videos;

/// <summary>A video file of the searched folder, with how well it fits the video and the search.</summary>
/// <param name="Folder">Where it is, from the searched folder ("" when it is right in it).</param>
/// <param name="Reason">Why it is likely the video's file (same name, title or size), or null.</param>
public sealed record ReuploadFileHit(string Path, long Size, string Folder, int Score, ReuploadMatchReason? Reason);

/// <summary>
/// "Find the file" for a video that needs uploading again: the video files of a folder (its subfolders too), searched by
/// name. The search starts as the video's own name (the file name it was first uploaded with, else its title), and the
/// files are ranked: the same file name, the same title, the size the server kept, then how many of the searched words
/// and of the title's words the name has. Arabic is matched as people write it (diacritics, tatweel, the forms of alef,
/// ya and ta marbuta, Arabic and Persian digits aside).
/// </summary>
public sealed partial class ReuploadFileSearch : ObservableObject
{
    /// <summary>At most this many files are listed: the search narrows the rest.</summary>
    public const int MaxResults = 200;

    private IReadOnlyList<(string Path, long Size)> _files = Array.Empty<(string, long)>();

    public ReuploadFileSearch(StudioVideo video, string language)
    {
        Video = video;
        _query = InitialQuery(video, language);
    }

    public StudioVideo Video { get; }

    /// <summary>The folder searched, or null before one is chosen.</summary>
    [ObservableProperty] private string? _folder;

    [ObservableProperty] private string _query;

    [ObservableProperty] private bool _loading;

    [ObservableProperty] private IReadOnlyList<ReuploadFileHit> _results = Array.Empty<ReuploadFileHit>();

    /// <summary>How many video files the folder has (searched or not).</summary>
    public int FileCount => _files.Count;

    /// <summary>More files fit the search than are listed.</summary>
    [ObservableProperty] private bool _cut;

    /// <summary>How many files fit the search (listed or not).</summary>
    [ObservableProperty] private int _matchCount;

    partial void OnQueryChanged(string value) => Refresh();

    /// <summary>The files to search, already listed (the folder scan's own list).</summary>
    public void SetFiles(string folder, IReadOnlyList<(string Path, long Size)> files)
    {
        _files = files;
        Folder = folder;
        OnPropertyChanged(nameof(FileCount));
        Refresh();
    }

    /// <summary>Reads <paramref name="folder"/>'s video files (off the UI thread) and searches them.</summary>
    public async Task LoadAsync(string folder, CancellationToken cancellationToken = default)
    {
        Loading = true;
        Folder = folder;
        try
        {
            var files = await Task.Run(() => ReuploadFolderScanner.VideoFilesIn(folder)
                .Select(p => (Path: p, Size: ReuploadFolderScanner.SizeOf(p))).Where(f => f.Size > 0).ToList(), cancellationToken).ConfigureAwait(true);
            if (Folder != folder) return; // another folder was chosen meanwhile
            SetFiles(folder, files);
        }
        finally
        {
            Loading = false;
        }
    }

    private void Refresh()
    {
        var all = Rank(_files, Video, Query, Folder);
        Cut = all.Count > MaxResults;
        MatchCount = all.Count;
        Results = all.Count > MaxResults ? all.Take(MaxResults).ToList() : all;
    }

    /// <summary>
    /// What the search starts with: the name the video was first uploaded with (without its extension), else its title
    /// in <paramref name="language"/>.
    /// </summary>
    public static string InitialQuery(StudioVideo video, string language)
    {
        if (!string.IsNullOrWhiteSpace(video.OriginalFilename))
        {
            var stem = Path.GetFileNameWithoutExtension(video.OriginalFilename!.Trim());
            if (stem.Trim().Length > 0) return stem.Trim();
        }

        var title = video.TitleFor(language);
        if (string.IsNullOrWhiteSpace(title)) title = video.Title;
        return (title ?? "").Trim();
    }

    /// <summary>
    /// The files that fit <paramref name="query"/>, best first. An empty search lists every file. A file fits when its name
    /// (or, for half as much, its folder's) has half the searched words at least, or when it is likely the video's file
    /// (same name or size).
    /// </summary>
    public static IReadOnlyList<ReuploadFileHit> Rank(IReadOnlyList<(string Path, long Size)> files, StudioVideo video, string? query, string? root = null)
    {
        var words = Words(query);
        var original = string.IsNullOrWhiteSpace(video.OriginalFilename) ? "" : ReuploadFolderScanner.Key(Path.GetFileNameWithoutExtension(video.OriginalFilename!));
        var titles = ReuploadFolderScanner.TitlesOf(video);
        var titleWords = titles.Select(t => t.Split(' ')).ToList();
        var known = video.FileSize is long s && s > 0 ? s : (long?)null;

        var hits = new List<ReuploadFileHit>();
        foreach (var (path, size) in files)
        {
            var stem = ReuploadFolderScanner.Key(Path.GetFileNameWithoutExtension(path));
            var folder = RelativeFolder(root, path);
            var folderKey = ReuploadFolderScanner.Key(folder);
            var byFilename = original.Length > 0 && stem == original;
            var byTitle = stem.Length > 0 && titles.Contains(stem);
            var bySize = known == size;

            // The searched words found in the name (a folder's name counts for less)
            double found = 0;
            foreach (var w in words)
            {
                if (stem.Contains(w, StringComparison.Ordinal)) found += 1;
                else if (folderKey.Contains(w, StringComparison.Ordinal)) found += 0.5;
            }

            var coverage = words.Count == 0 ? 0 : found / words.Count;
            // Half the searched words at least, so each word typed narrows the list; a likely file always stays
            if (words.Count > 0 && coverage < 0.5 && !byFilename && !byTitle && !bySize) continue;

            // How much of a title the name has (its best language)
            var stemWords = new HashSet<string>(stem.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
            var titleShare = titleWords.Count == 0 ? 0 : titleWords.Max(t => t.Length == 0 ? 0 : t.Count(stemWords.Contains) / (double)t.Length);

            var score = (byFilename ? 2000 : 0) + (byTitle ? 1500 : 0) + (bySize ? 1000 : 0)
                + (int)Math.Round(400 * coverage) + (int)Math.Round(200 * titleShare)
                // A name that starts as searched comes before one that only has it
                + (words.Count > 0 && stem.StartsWith(words[0], StringComparison.Ordinal) ? 20 : 0);
            ReuploadMatchReason? reason = byFilename && bySize || byTitle && bySize ? ReuploadMatchReason.NameAndSize
                : byFilename ? ReuploadMatchReason.Filename
                : byTitle ? ReuploadMatchReason.Title
                : bySize ? ReuploadMatchReason.Size
                : null;
            hits.Add(new ReuploadFileHit(path, size, folder, score, reason));
        }

        hits.Sort((a, b) =>
        {
            var c = b.Score.CompareTo(a.Score);
            return c != 0 ? c : Upload.NaturalComparer.Instance.Compare(Path.GetFileName(a.Path), Path.GetFileName(b.Path));
        });
        return hits;
    }

    /// <summary>The searched words, as names are matched (<see cref="ReuploadFolderScanner.Key"/>), each once.</summary>
    public static IReadOnlyList<string> Words(string? query) =>
        ReuploadFolderScanner.Key(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The file's folder from <paramref name="root"/> ("" when it is right in it, the full folder when outside it).</summary>
    public static string RelativeFolder(string? root, string path)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        if (string.IsNullOrEmpty(root)) return dir;
        var rel = Path.GetRelativePath(root, dir);
        return rel == "." ? "" : rel.StartsWith("..", StringComparison.Ordinal) ? dir : rel;
    }
}
