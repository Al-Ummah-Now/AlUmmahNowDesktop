using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.YoutubeImport;

/// <summary>A video file of the creator's Takeout: a zip part's entry, or a loose (already extracted) file.</summary>
public sealed record TakeoutFile(string Key, string ZipName, string EntryName, string FileName, long Size)
{
    public YtFileMatch ToMatch(string by) => new() { ZipName = ZipName, EntryName = EntryName, FileName = FileName, Size = Size, By = by };
}

/// <summary>A row of Takeout's "video metadata/videos.csv".</summary>
public sealed record TakeoutRow(string VideoId, string Title, double? DurationMs);

/// <summary>A picked file that couldn't be read: unreadable (not a zip, or cut off) or encrypted (password-protected).</summary>
public sealed record TakeoutProblem(string FileName, string Code);

/// <summary>Where a Takeout file's bytes are: the zip part's path and the entry, or the loose file's path.</summary>
public sealed record TakeoutSource(string Path, string? Entry, long Size, DateTimeOffset Modified);

/// <summary>
/// The creator's Google Takeout files (web lib/youtube-import/takeout.ts). A zip part is never loaded: only its index
/// and videos.csv are read. Every video file is keyed "zipName/entryName" (or the loose file's name), as the server
/// stores the match, so the same files picked again after a restart continue the same uploads.
/// </summary>
public sealed class TakeoutSet
{
    public static readonly TakeoutSet Empty = new(Array.Empty<TakeoutFile>(), new Dictionary<string, TakeoutSource>(), Array.Empty<TakeoutRow>(), Array.Empty<string>(), Array.Empty<TakeoutProblem>());

    public TakeoutSet(IReadOnlyList<TakeoutFile> files, IReadOnlyDictionary<string, TakeoutSource> sources, IReadOnlyList<TakeoutRow> csv, IReadOnlyList<string> picked, IReadOnlyList<TakeoutProblem> problems)
    {
        Files = files;
        Sources = sources;
        Csv = csv;
        Picked = picked;
        Problems = problems;
    }

    public IReadOnlyList<TakeoutFile> Files { get; }
    public IReadOnlyDictionary<string, TakeoutSource> Sources { get; }
    public IReadOnlyList<TakeoutRow> Csv { get; }

    /// <summary>The picked files (zip parts, videos.csv and loose videos), by name.</summary>
    public IReadOnlyList<string> Picked { get; }
    public IReadOnlyList<TakeoutProblem> Problems { get; }

    /// <summary>How many video files a picked zip part holds (0 for a loose file).</summary>
    public int InZip(string name) => Files.Count(f => f.ZipName == name);

    public bool IsZip(string name) => Takeout.IsZip(name);
}

public static class Takeout
{
    /// <summary>Video files Takeout exports (YouTube keeps the uploaded container).</summary>
    public static readonly IReadOnlyList<string> VideoExtensions = new[] { "mp4", "mov", "mkv", "webm", "avi", "flv", "m4v", "3gp", "mpg", "mpeg", "wmv", "ts" };

    /// <summary>What the file picker offers.</summary>
    public static readonly IReadOnlyList<string> PickExtensions = new[] { ".zip", ".csv" }.Concat(VideoExtensions.Select(e => "." + e)).ToList();

    public const string TakeoutUrl = "https://takeout.google.com/";

    private static readonly Regex Extension = new(@"\.([a-z0-9]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ShortExtension = new(@"\.[a-z0-9]{2,5}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CopyMarker = new(@"\(\d+\)$", RegexOptions.CultureInvariant);
    private static readonly Regex NotLetterOrDigit = new(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant);
    private static readonly Regex VideosCsv = new(@"(^|/)videos\.csv$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex YoutubeId = new("^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant);
    private static readonly Regex IdToken = new("[^A-Za-z0-9_-]+", RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, string> Mime = new(StringComparer.Ordinal)
    {
        ["mp4"] = "video/mp4", ["m4v"] = "video/mp4", ["mov"] = "video/quicktime", ["mkv"] = "video/x-matroska", ["webm"] = "video/webm", ["avi"] = "video/x-msvideo",
        ["flv"] = "video/x-flv", ["3gp"] = "video/3gpp", ["mpg"] = "video/mpeg", ["mpeg"] = "video/mpeg", ["wmv"] = "video/x-ms-wmv", ["ts"] = "video/mp2t",
    };

    public static bool IsVideoFileName(string name) => Extension.Match(name) is { Success: true } m && VideoExtensions.Contains(m.Groups[1].Value.ToLowerInvariant());

    public static bool IsVideosCsv(string path) => VideosCsv.IsMatch(path.Replace('\\', '/'));

    public static bool IsZip(string name) => name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>"Takeout/YouTube and YouTube Music/videos/My talk.mp4" → "My talk.mp4".</summary>
    public static string BaseName(string path)
    {
        var parts = path.Split('/', '\\');
        return parts[^1];
    }

    public static string MimeTypeOf(string fileName) =>
        Extension.Match(fileName) is { Success: true } m && Mime.TryGetValue(m.Groups[1].Value.ToLowerInvariant(), out var type) ? type : "video/mp4";

    public static bool IsYoutubeId(string value) => YoutubeId.IsMatch(value);

    /// <summary>
    /// A title or file name reduced to what survives Takeout's file naming: no extension, no " (1)" copy marker,
    /// letters and digits only, case and width folded.
    /// </summary>
    public static string NormalizeTitle(string value)
    {
        var s = value.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        s = ShortExtension.Replace(s, "");
        s = CopyMarker.Replace(s.Trim(), "");
        return NotLetterOrDigit.Replace(s, "");
    }

    /// <summary>RFC 4180 CSV: quoted fields, doubled quotes, CRLF or LF, a BOM.</summary>
    public static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var s = text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < s.Length && s[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else quoted = false;
                }
                else field.Append(ch);
                continue;
            }

            if (ch == '"') quoted = true;
            else if (ch == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (ch is '\n' or '\r')
            {
                if (ch == '\r' && i + 1 < s.Length && s[i + 1] == '\n') i++;
                row.Add(field.ToString());
                rows.Add(row);
                row = new List<string>();
                field.Clear();
            }
            else field.Append(ch);
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows.Where(r => r.Any(f => f.Trim().Length > 0)).ToList();
    }

    /// <summary>
    /// Takeout's videos.csv, its columns found by name (Google names and orders them by export version): the id is
    /// "Video ID", the title "Video Title (Original)" or "Video Title", the length "Approx Duration (ms)".
    /// </summary>
    public static List<TakeoutRow> ParseVideosCsv(string text)
    {
        var rows = ParseCsv(text);
        if (rows.Count < 2) return new List<TakeoutRow>();
        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        var idCol = header.FindIndex(h => h is "video id" or "videoid" or "video_id");
        var titleCol = header.FindIndex(h => h.StartsWith("video title", StringComparison.Ordinal) && h.Contains("original", StringComparison.Ordinal));
        if (titleCol < 0) titleCol = header.FindIndex(h => h == "video title" || h == "title" || h.StartsWith("video title", StringComparison.Ordinal));
        var durationCol = header.FindIndex(h => h.Contains("duration", StringComparison.Ordinal) && h.Contains("ms", StringComparison.Ordinal));
        if (idCol < 0 || titleCol < 0) return new List<TakeoutRow>();
        var result = new List<TakeoutRow>();
        foreach (var r in rows.Skip(1))
        {
            var id = (idCol < r.Count ? r[idCol] : "").Trim();
            if (!YoutubeId.IsMatch(id)) continue;
            double? ms = durationCol >= 0 && durationCol < r.Count && double.TryParse(r[durationCol].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0 ? d : null;
            result.Add(new TakeoutRow(id, (titleCol < r.Count ? r[titleCol] : "").Trim(), ms));
        }

        return result;
    }

    /// <summary>
    /// Files matched to videos: the YouTube id in the file name; the id's title in videos.csv; the video's own title.
    /// A title shared by several files or videos is left for the creator (never guessed). By: "id" or "title".
    /// </summary>
    public static Dictionary<string, (TakeoutFile File, string By)> MatchFiles(IReadOnlyList<YtImportItem> items, IReadOnlyList<TakeoutFile> files, IReadOnlyList<TakeoutRow> csv)
    {
        var result = new Dictionary<string, (TakeoutFile, string)>(StringComparer.Ordinal);
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        var byStem = new Dictionary<string, List<TakeoutFile>>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            var stem = NormalizeTitle(f.FileName);
            if (stem.Length == 0) continue;
            if (!byStem.TryGetValue(stem, out var list)) byStem[stem] = list = new List<TakeoutFile>();
            list.Add(f);
        }

        void Take(string itemId, TakeoutFile file, string by)
        {
            result[itemId] = (file, by);
            claimed.Add(file.Key);
        }

        // 1. The id written in the file name ("Title [dQw4w9WgXcQ].mp4", "dQw4w9WgXcQ.mp4"), as a whole token
        foreach (var item in items)
        {
            var file = files.FirstOrDefault(f => !claimed.Contains(f.Key) && IdToken.Split(ShortExtension.Replace(f.FileName, "")).Contains(item.YtVideoId));
            if (file != null) Take(item.Id, file, "id");
        }

        // 2. videos.csv: id → title → the one file with that title
        var csvById = new Dictionary<string, TakeoutRow>(StringComparer.Ordinal);
        foreach (var r in csv) csvById[r.VideoId] = r;
        foreach (var item in items)
        {
            if (result.ContainsKey(item.Id) || !csvById.TryGetValue(item.YtVideoId, out var row) || row.Title.Length == 0) continue;
            var stem = NormalizeTitle(row.Title);
            var candidates = byStem.TryGetValue(stem, out var l) ? l.Where(f => !claimed.Contains(f.Key)).ToList() : new List<TakeoutFile>();
            if (candidates.Count == 1 && csv.Count(x => NormalizeTitle(x.Title) == stem) == 1) Take(item.Id, candidates[0], "id");
        }

        // 3. The video's own title, when exactly one file and one video share it
        foreach (var item in items)
        {
            if (result.ContainsKey(item.Id)) continue;
            var stem = NormalizeTitle(item.Title);
            if (stem.Length == 0) continue;
            var candidates = byStem.TryGetValue(stem, out var l) ? l.Where(f => !claimed.Contains(f.Key)).ToList() : new List<TakeoutFile>();
            if (candidates.Count == 1 && items.Count(x => NormalizeTitle(x.Title) == stem) == 1) Take(item.Id, candidates[0], "title");
        }

        return result;
    }

    /// <summary>
    /// Adds picked files (paths) to a set; a new set, the old one is not changed. A name picked twice is read once.
    /// <paramref name="onReading"/> names the file being read.
    /// </summary>
    public static async Task<TakeoutSet> AddAsync(TakeoutSet set, IEnumerable<string> paths, Action<string>? onReading = null, CancellationToken cancellationToken = default)
    {
        var files = set.Files.ToList();
        var sources = new Dictionary<string, TakeoutSource>(set.Sources, StringComparer.Ordinal);
        var csv = set.Csv.ToList();
        var picked = set.Picked.ToList();
        var problems = set.Problems.ToList();
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            if (picked.Contains(name)) continue;
            onReading?.Invoke(name);
            if (IsZip(name))
            {
                try
                {
                    var (zipFiles, zipCsv) = await Task.Run(() => ReadZip(path, name), cancellationToken).ConfigureAwait(true);
                    foreach (var (file, source) in zipFiles)
                    {
                        files.Add(file);
                        sources[file.Key] = source;
                    }

                    csv.AddRange(zipCsv);
                    picked.Add(name);
                    problems.RemoveAll(p => p.FileName == name);
                }
                catch (ZipEncryptedException)
                {
                    problems.RemoveAll(p => p.FileName == name);
                    problems.Add(new TakeoutProblem(name, "encrypted"));
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    problems.RemoveAll(p => p.FileName == name);
                    problems.Add(new TakeoutProblem(name, "unreadable"));
                }
            }
            else if (IsVideosCsv(name))
            {
                try
                {
                    csv.AddRange(ParseVideosCsv(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(true)));
                    picked.Add(name);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    problems.Add(new TakeoutProblem(name, "unreadable"));
                }
            }
            else if (IsVideoFileName(name))
            {
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                var file = new TakeoutFile(name, "", name, name, info.Length);
                files.Add(file);
                sources[name] = new TakeoutSource(path, null, info.Length, info.LastWriteTimeUtc);
                picked.Add(name);
            }
        }

        return new TakeoutSet(files, sources, csv, picked, problems);
    }

    private sealed class ZipEncryptedException : Exception
    {
    }

    /// <summary>A zip part's index: its video entries and its videos.csv rows. The videos themselves are not read.</summary>
    private static (List<(TakeoutFile, TakeoutSource)> Files, List<TakeoutRow> Csv) ReadZip(string path, string name)
    {
        var files = new List<(TakeoutFile, TakeoutSource)>();
        var csv = new List<TakeoutRow>();
        var modified = File.GetLastWriteTimeUtc(path);
        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/')) continue;
            if (IsVideosCsv(entry.FullName))
            {
                if (entry.IsEncrypted) throw new ZipEncryptedException();
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                csv.AddRange(ParseVideosCsv(reader.ReadToEnd()));
            }
            else if (IsVideoFileName(entry.FullName))
            {
                if (entry.IsEncrypted) throw new ZipEncryptedException();
                var key = name + "/" + entry.FullName;
                files.Add((new TakeoutFile(key, name, entry.FullName, BaseName(entry.FullName), entry.Length), new TakeoutSource(path, entry.FullName, entry.Length, modified)));
            }
        }

        return (files, csv);
    }

    /// <summary>Removes one picked file: a zip part with all its videos, or a loose file.</summary>
    public static TakeoutSet Remove(TakeoutSet set, string name)
    {
        var files = set.Files.Where(f => (f.ZipName.Length > 0 ? f.ZipName : f.FileName) != name).ToList();
        var keep = new HashSet<string>(files.Select(f => f.Key), StringComparer.Ordinal);
        var sources = set.Sources.Where(s => keep.Contains(s.Key)).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
        return new TakeoutSet(files, sources, set.Csv, set.Picked.Where(p => p != name).ToList(), set.Problems.Where(p => p.FileName != name).ToList());
    }

    /// <summary>A file's bytes from <paramref name="offset"/> on: a zip entry is inflated and skipped to it, a loose file sought.</summary>
    public static Stream Open(TakeoutSource source, long offset)
    {
        if (source.Entry == null)
        {
            var file = new FileStream(source.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            file.Seek(offset, SeekOrigin.Begin);
            return file;
        }

        var zip = ZipFile.OpenRead(source.Path);
        try
        {
            var entry = zip.GetEntry(source.Entry) ?? throw new IOException("The zip part no longer holds " + source.Entry);
            var stream = new ZipEntryStream(zip, entry.Open());
            var buffer = new byte[1 << 16];
            for (var left = offset; left > 0;)
            {
                var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (read <= 0) throw new IOException("The zip entry ended early");
                left -= read;
            }

            return stream;
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    /// <summary>The initiate fingerprint: the same zip entry (or file) again finds the same unfinished video.</summary>
    public static ImportFingerprint Fingerprint(TakeoutFile file, TakeoutSource source)
    {
        var identity = file.ZipName + "|" + file.EntryName + "|" + file.Size.ToString(CultureInfo.InvariantCulture);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
        return new ImportFingerprint { Name = file.FileName, Size = file.Size, LastModified = source.Modified.ToUnixTimeMilliseconds(), Hash = hash };
    }

    /// <summary>An entry's stream that closes its zip with it.</summary>
    private sealed class ZipEntryStream : Stream
    {
        private readonly ZipArchive _zip;
        private readonly Stream _inner;

        public ZipEntryStream(ZipArchive zip, Stream inner)
        {
            _zip = zip;
            _inner = inner;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
                _zip.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
