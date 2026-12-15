using System.Globalization;
using System.IO.Enumeration;
using System.Text;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Videos;

/// <summary>Why a local file was matched to a video that needs uploading again, strongest first.</summary>
public enum ReuploadMatchReason
{
    /// <summary>The name and the file size the server kept are the same.</summary>
    NameAndSize,

    /// <summary>The file has the name the video was first uploaded with.</summary>
    Filename,

    /// <summary>The file's name is the video's title (in any of its languages).</summary>
    Title,

    /// <summary>Only the file size the server kept is the same.</summary>
    Size,

    /// <summary>The person chose the file themselves (searching the folder by name).</summary>
    Chosen,
}

/// <summary>A local file found for a video that needs uploading again.</summary>
public sealed record ReuploadMatch(StudioVideo Video, string FilePath, long FileSize, ReuploadMatchReason Reason);

/// <summary>What a scanned folder holds for the channel's videos that need uploading again.</summary>
public sealed class ReuploadScanResult
{
    public ReuploadScanResult(string folder, IReadOnlyList<ReuploadMatch> matched, IReadOnlyList<ReuploadMatch> ambiguous, IReadOnlyList<StudioVideo> unmatched, int scannedFileCount, string channelId = "")
    {
        Folder = folder;
        ChannelId = channelId;
        Matched = matched;
        Ambiguous = ambiguous;
        Unmatched = unmatched;
        ScannedFileCount = scannedFileCount;
    }

    public string Folder { get; }

    /// <summary>The channel whose videos were looked for: the files are queued on it only.</summary>
    public string ChannelId { get; }

    /// <summary>One file for one video, and that file for no other video.</summary>
    public IReadOnlyList<ReuploadMatch> Matched { get; }

    /// <summary>
    /// Every possible pairing of a video with more than one equally good file, or of a file that fits more than one video
    /// equally well: nothing of them is chosen for the person.
    /// </summary>
    public IReadOnlyList<ReuploadMatch> Ambiguous { get; }

    /// <summary>Videos that need uploading again with no file in the folder.</summary>
    public IReadOnlyList<StudioVideo> Unmatched { get; }

    public int ScannedFileCount { get; }

    /// <summary>Every video file of the folder with its size: what "Find file" searches without reading the folder again.</summary>
    public IReadOnlyList<(string Path, long Size)> Files { get; init; } = Array.Empty<(string, long)>();

    /// <summary>The videos that need uploading again (found, unsure or not found).</summary>
    public int VideoCount => Matched.Count + Ambiguous.Select(a => a.Video.Id).Distinct().Count() + Unmatched.Count;
}

/// <summary>
/// Finds, in a folder and its subfolders, the files of the channel's failed videos that can only be fixed by uploading
/// them again (<c>upload_again</c>). A file is paired with a video by its name: the name the video was first uploaded
/// with, or the video's title in any language (case, spacing, punctuation and Arabic diacritics aside). A file size the
/// server kept decides between names and must agree when known. Pairings that are not one-to-one are left for the
/// person to choose.
/// </summary>
public static class ReuploadFolderScanner
{
    /// <summary>A failed upload whose only fix is sending the file again (the row's "Upload again").</summary>
    public static bool NeedsUploadAgain(StudioVideo v) =>
        v.FailureKind == "upload" && v.FailureRecovery == "upload_again"
        && (v.StudioStatus ?? StudioContentStatus.Failed) == StudioContentStatus.Failed;

    /// <summary>How deep subfolders are read.</summary>
    public const int MaxDepth = 32;

    /// <summary>
    /// The folder's video files, its subfolders' too. A folder that cannot be read is passed over, and so are hidden
    /// (dot) folders such as <c>.git</c> or <c>.Trash-1000</c>, and folder links (junctions, symbolic links), which can
    /// lead back up the tree. A linked file (a cloud placeholder) is still a file.
    /// </summary>
    public static IReadOnlyList<string> VideoFilesIn(string folder)
    {
        if (!Directory.Exists(folder)) return Array.Empty<string>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System,
            ReturnSpecialDirectories = false,
            MaxRecursionDepth = MaxDepth,
        };
        var entries = new FileSystemEnumerable<string>(folder, (ref FileSystemEntry e) => e.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && !e.FileName.StartsWith(".") && UploadPlanner.IsVideo(e.FileName.ToString()),
            ShouldRecursePredicate = (ref FileSystemEntry e) => EntersFolder(e.FileName, e.Attributes),
        };
        var files = new List<string>();
        try
        {
            files.AddRange(entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder went away or stopped being readable meanwhile: what was found so far is the answer
        }

        files.Sort(NaturalComparer.Instance);
        return files;
    }

    /// <summary>Whether a subfolder is read: not hidden (dot), not a link to another folder.</summary>
    public static bool EntersFolder(ReadOnlySpan<char> name, FileAttributes attributes) =>
        !name.StartsWith(".") && (attributes & FileAttributes.ReparsePoint) == 0;

    /// <summary>Scans <paramref name="folder"/> for <paramref name="videos"/> (those that do not need uploading again are left out).</summary>
    public static ReuploadScanResult Scan(string folder, IEnumerable<StudioVideo> videos, string channelId = "")
    {
        var files = VideoFilesIn(folder).Select(p => (Path: p, Size: SizeOf(p))).Where(f => f.Size > 0).ToList();
        return Match(folder, files, videos, channelId);
    }

    /// <summary>The pairing on its own, for files already listed with their sizes.</summary>
    public static ReuploadScanResult Match(string folder, IReadOnlyList<(string Path, long Size)> files, IEnumerable<StudioVideo> videos, string channelId = "")
    {
        var wanted = videos.Where(NeedsUploadAgain).GroupBy(v => v.Id).Select(g => g.First()).ToList();
        var stems = files.Select(f => Key(Path.GetFileNameWithoutExtension(f.Path))).ToList();

        // Every candidate pairing with its strength
        var candidates = new List<(StudioVideo Video, int File, int Score, ReuploadMatchReason Reason)>();
        foreach (var v in wanted)
        {
            var original = string.IsNullOrWhiteSpace(v.OriginalFilename) ? "" : Key(Path.GetFileNameWithoutExtension(v.OriginalFilename!));
            var titles = TitlesOf(v);
            var named = false;
            for (var i = 0; i < files.Count; i++)
            {
                var stem = stems[i];
                if (stem.Length == 0) continue;
                var byFilename = original.Length > 0 && stem == original;
                var byTitle = titles.Contains(stem);
                if (!byFilename && !byTitle) continue;
                // A size the server kept must agree: a file of the same name and another size is another file
                if (v.FileSize is long known && known > 0 && known != files[i].Size) continue;
                named = true;
                var sized = v.FileSize is long s && s > 0;
                var score = (sized ? 10 : 0) + (byFilename ? 3 : 2);
                candidates.Add((v, i, score, sized ? ReuploadMatchReason.NameAndSize : byFilename ? ReuploadMatchReason.Filename : ReuploadMatchReason.Title));
            }

            // No name fits: a file of exactly the kept size
            if (!named && v.FileSize is long size && size > 0)
            {
                for (var i = 0; i < files.Count; i++)
                {
                    if (files[i].Size == size) candidates.Add((v, i, 1, ReuploadMatchReason.Size));
                }
            }
        }

        // Each video's best files, and each file's best videos
        var bestOfVideo = candidates.GroupBy(c => c.Video.Id).ToDictionary(g => g.Key, g => g.Where(c => c.Score == g.Max(x => x.Score)).ToList());
        var bestOfFile = candidates.GroupBy(c => c.File).ToDictionary(g => g.Key, g => g.Max(x => x.Score));

        var matched = new List<ReuploadMatch>();
        var ambiguous = new List<ReuploadMatch>();
        var unmatched = new List<StudioVideo>();
        var pairs = new List<(StudioVideo Video, int File, ReuploadMatchReason Reason)>();
        foreach (var v in wanted)
        {
            if (!bestOfVideo.TryGetValue(v.Id, out var best) || best.Count == 0)
            {
                unmatched.Add(v);
                continue;
            }

            // A file another video fits better is that video's
            var mine = best.Where(c => c.Score >= bestOfFile[c.File]).ToList();
            if (mine.Count == 0)
            {
                unmatched.Add(v);
                continue;
            }

            foreach (var c in mine) pairs.Add((v, c.File, c.Reason));
        }

        // One-to-one pairings are found; any other is the person's to choose
        var perVideo = pairs.GroupBy(p => p.Video.Id).ToDictionary(g => g.Key, g => g.Count());
        var perFile = pairs.GroupBy(p => p.File).ToDictionary(g => g.Key, g => g.Count());
        foreach (var p in pairs)
        {
            var match = new ReuploadMatch(p.Video, files[p.File].Path, files[p.File].Size, p.Reason);
            if (perVideo[p.Video.Id] == 1 && perFile[p.File] == 1) matched.Add(match);
            else ambiguous.Add(match);
        }

        return new ReuploadScanResult(folder, matched, ambiguous, unmatched, files.Count, channelId) { Files = files };
    }

    /// <summary>
    /// A name as it is compared: compatibility-normalized, lower case, without Arabic diacritics or tatweel, Arabic and
    /// Persian digits as 0–9, every run of punctuation, symbols and spaces as one space, trimmed.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = text.Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(s.Length);
        var space = false;
        foreach (var ch in s)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            // Harakat, Quranic marks and tatweel
            if (cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark || ch == 'ـ') continue;
            char c = ch;
            if (ch is >= '٠' and <= '٩') c = (char)('0' + (ch - '٠'));
            else if (ch is >= '۰' and <= '۹') c = (char)('0' + (ch - '۰'));
            if (char.IsLetterOrDigit(c))
            {
                if (space && sb.Length > 0) sb.Append(' ');
                space = false;
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                space = true;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// A name as it is matched: <see cref="Normalize"/>, then the Arabic letters people write either way folded into one
    /// (أ إ آ ٱ as ا, ى and ی as ي, ة as ه, ؤ as و, ئ as ي, ک as ك), so "خطبة" finds "خطبه" and "إيمان" finds "ايمان".
    /// </summary>
    public static string Key(string? text)
    {
        var s = Normalize(text);
        if (s.Length == 0) return s;
        var chars = s.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ى' or 'ی' or 'ئ' => 'ي',
                'ة' => 'ه',
                'ؤ' => 'و',
                'ک' => 'ك',
                var c => c,
            };
        }

        return new string(chars);
    }

    internal static HashSet<string> TitlesOf(StudioVideo v)
    {
        var titles = new HashSet<string>(StringComparer.Ordinal) { Key(v.Title) };
        foreach (var t in v.TitleLocalized.Values) titles.Add(Key(t));
        titles.Remove("");
        return titles;
    }

    internal static long SizeOf(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
