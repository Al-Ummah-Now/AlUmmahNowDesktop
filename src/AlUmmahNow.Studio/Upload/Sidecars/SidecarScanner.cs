using System.Text;
using AlUmmahNow.CoreBridge.Logging;

namespace AlUmmahNow.Studio.Upload;

/// <summary>Something the scan noticed about a staged file's sidecars, shown on its row in the app's words.</summary>
public enum SidecarNoteCode
{
    /// <summary>A caption file named without a language, whose metadata and text did not tell it either: the person chooses.</summary>
    CaptionLanguageUnknown,

    /// <summary>Two caption files for one language have different cues: the one named with its language (or first by name) is used.</summary>
    CaptionLanguageTwice,

    /// <summary>The video's <c>name.json</c>, <c>name.info.json</c> or <c>name.description</c> could not be read.</summary>
    MetadataUnreadable,

    /// <summary>The folder's CSV could not be read.</summary>
    CsvUnreadable,

    /// <summary>A caption file could not be read.</summary>
    CaptionUnreadable,
    ChaptersUnreadable,
    DubOriginalLanguage,
    DubDuplicate,
    DubWithoutVideo,
}

public sealed record SidecarNote(SidecarNoteCode Code, string Detail)
{
    /// <summary>For <see cref="SidecarNoteCode.CaptionLanguageTwice"/>: the file used instead.</summary>
    public string? UsedFile { get; init; }
}

/// <summary>A caption file of a video and its language.</summary>
public sealed record CaptionSidecar(string Language, string Path)
{
    /// <summary>The language was read from the file's text (<see cref="CaptionLanguageDetector"/>), not its name or the metadata.</summary>
    public bool Detected { get; init; }

    /// <summary>The person chose the language of a file the scan could not place.</summary>
    public bool Chosen { get; init; }
}

public sealed record DubSidecar(string Language, string Path);

/// <summary>What sits beside one video: its captions, chapters, thumbnail and metadata.</summary>
public sealed record VideoSidecars(
    string VideoPath,
    IReadOnlyList<CaptionSidecar> Captions,
    string? ChaptersPath,
    string? ThumbnailPath,
    ImportMetadata Metadata,
    IReadOnlyList<SidecarNote> Notes)
{
    public static VideoSidecars None(string videoPath) =>
        new(videoPath, Array.Empty<CaptionSidecar>(), null, null, new ImportMetadata { FallbackTitle = System.IO.Path.GetFileNameWithoutExtension(videoPath) }, Array.Empty<SidecarNote>());

    /// <summary>Caption files whose language is still unknown (<see cref="SidecarNoteCode.CaptionLanguageUnknown"/>).</summary>
    public IReadOnlyList<string> UnknownCaptions { get; init; } = Array.Empty<string>();

    public IReadOnlyList<DubSidecar> Dubs { get; init; } = Array.Empty<DubSidecar>();

    public string? FileChapters { get; init; }

    /// <summary>Chapter lines from yt-dlp's <c>name.info.json</c>, used when the video has no chapters file.</summary>
    public string? InfoChapters { get; init; }

    /// <summary>The metadata files the values came from, by name: <c>metadata.csv</c>, <c>name.info.json</c>, <c>name.json</c>, <c>name.description</c>.</summary>
    public IReadOnlyList<string> MetadataFiles { get; init; } = Array.Empty<string>();

    /// <summary>The metadata gave at least one value the upload uses.</summary>
    public bool HasMetadata => Metadata.TitleEn != null || Metadata.TitleAr != null || Metadata.DescriptionEn != null || Metadata.DescriptionAr != null
        || Metadata.Tags.Count > 0 || Metadata.Category != null || Metadata.Visibility != null || Metadata.PublishAt != null
        || Metadata.PlaylistId != null || Metadata.Language != null;

    public bool HasChapters => ChaptersPath != null || InfoChapters != null;

    /// <summary>Nothing beside the video.</summary>
    public bool IsEmpty => Dubs.Count == 0 && Captions.Count == 0 && UnknownCaptions.Count == 0 && !HasChapters && ThumbnailPath == null && !HasMetadata && Notes.Count == 0;
}

/// <summary>
/// Finds the sidecars of staged videos, named after the video (<c>lesson-01.mp4</c>), exactly as the Tools importer does
/// (AlUmmahNowTools ToolsCore/Import/FolderScanner.cs), so the same folder works in both apps:
/// <list type="bullet">
/// <item>captions <c>lesson-01.ar.srt</c>, <c>lesson-01.en.vtt</c>, <c>lesson-01.sbv</c>: a file without a language takes the
/// video's language from its metadata, else the one its text is in (<see cref="CaptionLanguageDetector"/>), else the person
/// chooses Arabic, English or to leave it out;</item>
/// <item>chapters <c>lesson-01.chapters.txt</c> (lines such as <c>0:00 Introduction</c>) or <c>lesson-01.chapters.json</c>;</item>
/// <item>a thumbnail <c>lesson-01.jpg</c> (with an optional <c>.thumbnail</c>, <c>.thumb</c> or <c>.cover</c> before the
/// <c>.jpg</c>, <c>.jpeg</c>, <c>.png</c> or <c>.webp</c>), or the same names in the folder's <c>.thumbs</c> folder;</item>
/// <item>metadata from the folder's CSV (<see cref="MetadataCsv"/>), then yt-dlp's <c>lesson-01.info.json</c>, then
/// <c>lesson-01.json</c>, later ones winning for the fields they give. A title or description without a language goes into
/// the Arabic or English field by its letters. yt-dlp's <c>lesson-01.description</c> is read only when none of them has a
/// description.</item>
/// </list>
/// </summary>
public static class SidecarScanner
{
    private static readonly Logger Logger = Log.For("upload");

    private const FileAttributes Skipped = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;
    private static readonly string[] CaptionTypes = { ".vtt", ".srt", ".sbv" };

    public static readonly IReadOnlyDictionary<string, string> ImageTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
    };

    private static readonly string[] ThumbnailWords = { "", "thumbnail", "thumb", "cover" };
    private const string ThumbnailsFolder = ".thumbs";

    /// <summary>The sidecars of each video, by its path. A video in no folder that can be read has none.</summary>
    public static IReadOnlyDictionary<string, VideoSidecars> Scan(IEnumerable<string> videoPaths, CancellationToken ct = default)
    {
        var result = new Dictionary<string, VideoSidecars>(StringComparer.Ordinal);
        foreach (var folder in videoPaths.Distinct(StringComparer.Ordinal).GroupBy(p => Path.GetDirectoryName(p) ?? ""))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var found in ScanFolder(folder.Key, folder.ToList(), ct)) result[found.VideoPath] = found;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warn("a folder's sidecars could not be read", ex);
                foreach (var path in folder) result[path] = VideoSidecars.None(path);
            }
        }

        return result;
    }

    private static IEnumerable<string> VisibleFiles(string dir) =>
        Directory.EnumerateFiles(dir, "*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = Skipped })
            .Where(f => !Path.GetFileName(f).StartsWith('.'));

    private static IReadOnlyList<string> ThumbnailFiles(string dir)
    {
        try
        {
            // Only the .thumbs folder itself may be hidden
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = Skipped & ~FileAttributes.Hidden, MatchCasing = MatchCasing.CaseInsensitive };
            return Directory.EnumerateDirectories(dir, ThumbnailsFolder, options)
                .SelectMany(VisibleFiles)
                .Where(f => ImageTypes.ContainsKey(Path.GetExtension(f)))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private static string Why(Exception ex) => ex.Message;

    private static IEnumerable<VideoSidecars> ScanFolder(string dir, IReadOnlyList<string> wanted, CancellationToken ct)
    {
        if (dir.Length == 0 || !Directory.Exists(dir))
        {
            foreach (var path in wanted) yield return VideoSidecars.None(path);
            yield break;
        }
        var files = VisibleFiles(dir).Concat(wanted.Where(File.Exists)).Distinct(StringComparer.Ordinal)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ThenBy(f => f, StringComparer.Ordinal).ToList();
        var csvNotes = new List<SidecarNote>();
        string? metadataCsv = null, firstCsv = null;
        var csvCount = 0;
        // Every video of the folder owns its sidecars, staged or not: talk.part2.ar.srt is never talk.mp4's.
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var videos = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            if (UploadPlanner.IsVideo(file))
            {
                owners.TryAdd(Path.GetFileNameWithoutExtension(name), file);
                videos.Add(file);
            }
            else if (Path.GetExtension(name).Equals(".csv", StringComparison.OrdinalIgnoreCase))
            {
                csvCount++;
                firstCsv ??= file;
                if (name.Equals("metadata.csv", StringComparison.OrdinalIgnoreCase)) metadataCsv ??= file;
            }
        }

        var dubs = new Dictionary<string, List<DubSidecar>>(StringComparer.Ordinal);
        var consumed = new HashSet<string>(StringComparer.Ordinal);
        var orphans = new HashSet<string>(StringComparer.Ordinal);
        // Shorter stems resolve first. A consumed video cannot own a second video or its captions.
        foreach (var file in files.OrderBy(f => Path.GetFileNameWithoutExtension(f).Length))
        {
            if (!videos.Contains(file) && !DubMedia.IsAudio(file)) continue;
            if (DubMedia.Split(file) is not { } candidate) continue;
            if (!owners.TryGetValue(candidate.Stem, out var owner))
            {
                if (videos.Contains(file)) orphans.Add(file);
                continue;
            }

            consumed.Add(file);
            var stem = Path.GetFileNameWithoutExtension(file);
            if (owners.GetValueOrDefault(stem) == file) owners.Remove(stem);
            if (!dubs.TryGetValue(owner, out var list)) dubs[owner] = list = new();
            list.Add(new DubSidecar(candidate.Language, file));
        }

        MetadataCsv? csv = null;
        var csvPath = metadataCsv ?? (csvCount == 1 ? firstCsv : null);
        if (csvPath is not null)
        {
            try
            {
                csv = MetadataCsv.Parse(File.ReadAllText(csvPath, Encoding.UTF8));
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            {
                csvNotes.Add(new SidecarNote(SidecarNoteCode.CsvUnreadable, $"{Path.GetFileName(csvPath)}: {Why(ex)}"));
            }
        }

        var sidecars = new Dictionary<string, List<(string Path, string Remainder, bool ThumbnailOnly)>>(StringComparer.Ordinal);
        void AddSidecar(string file, bool thumbnailOnly)
        {
            var name = Path.GetFileName(file);
            var extension = Path.GetExtension(name);
            if (!ImageTypes.ContainsKey(extension) && !extension.Equals(".json", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".description", StringComparison.OrdinalIgnoreCase)
                && !CaptionTypes.Contains(extension, StringComparer.OrdinalIgnoreCase))
                return;
            // The longest stem first: talk.part2.ar.srt belongs to talk.part2.mp4 ahead of talk.mp4
            var dot = name.LastIndexOf('.', name.Length - 2);
            while (dot >= 0)
            {
                if (owners.TryGetValue(name[..dot], out var owner))
                {
                    if (!sidecars.TryGetValue(owner, out var entries)) sidecars[owner] = entries = new();
                    entries.Add((file, name[(dot + 1)..], thumbnailOnly));
                    return;
                }

                dot = dot == 0 ? -1 : name.LastIndexOf('.', dot - 1);
            }
        }

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (!videos.Contains(file)) AddSidecar(file, thumbnailOnly: false);
        }

        foreach (var file in ThumbnailFiles(dir)) AddSidecar(file, thumbnailOnly: true);

        foreach (var video in wanted)
        {
            ct.ThrowIfCancellationRequested();
            if (consumed.Contains(video)) continue;
            var scanned = ScanVideo(video, sidecars.GetValueOrDefault(video), csv, csvPath, csvNotes);
            var notes = scanned.Notes.ToList();
            if (orphans.Contains(video)) notes.Add(new SidecarNote(SidecarNoteCode.DubWithoutVideo, ""));
            var accepted = new List<DubSidecar>();
            var languages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dub in dubs.GetValueOrDefault(video) ?? new())
            {
                if (string.Equals(ImportMetadata.LanguageCode(dub.Language), scanned.Metadata.Language, StringComparison.OrdinalIgnoreCase))
                    notes.Add(new SidecarNote(SidecarNoteCode.DubOriginalLanguage, dub.Language));
                else if (!languages.Add(dub.Language))
                    notes.Add(new SidecarNote(SidecarNoteCode.DubDuplicate, dub.Language));
                else
                    accepted.Add(dub);
            }
            yield return scanned with { Dubs = accepted, Notes = notes };
        }
    }

    private static VideoSidecars ScanVideo(string video, List<(string Path, string Remainder, bool ThumbnailOnly)>? entries, MetadataCsv? csv, string? csvPath, List<SidecarNote> csvNotes)
    {
        var own = new List<SidecarNote>(csvNotes);
        string? chaptersPath = null, thumbnailPath = null, jsonPath = null, infoPath = null, descriptionPath = null;
        ImportMetadata? fromJson = null;
        YtDlpInfo? fromInfo = null;
        var captionFiles = new List<(string Path, string? Named)>();
        foreach (var (path, rest, thumbnailOnly) in (entries ?? new()).OrderBy(e => e.ThumbnailOnly).ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
        {
            // "ar.srt" → ".srt" and "ar"; "jpg" → ".jpg" and ""
            var dot = rest.LastIndexOf('.');
            var ext = "." + rest[(dot + 1)..].ToLowerInvariant();
            var middle = dot < 0 ? "" : rest[..dot];
            if (ImageTypes.ContainsKey(ext) && ThumbnailWords.Contains(middle, StringComparer.OrdinalIgnoreCase))
            {
                thumbnailPath ??= path;
            }
            else if (thumbnailOnly)
            {
                continue;
            }
            else if (rest.Equals("json", StringComparison.OrdinalIgnoreCase))
            {
                jsonPath = path;
                try
                {
                    fromJson = MetadataJson.Parse(File.ReadAllText(path, Encoding.UTF8));
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
                {
                    own.Add(new SidecarNote(SidecarNoteCode.MetadataUnreadable, $"{Path.GetFileName(path)}: {Why(ex)}"));
                }
            }
            else if (rest.Equals("info.json", StringComparison.OrdinalIgnoreCase))
            {
                infoPath = path;
                try
                {
                    fromInfo = YtDlpInfo.Read(path);
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
                {
                    own.Add(new SidecarNote(SidecarNoteCode.MetadataUnreadable, $"{Path.GetFileName(path)}: {Why(ex)}"));
                }
            }
            else if (rest.Equals("description", StringComparison.OrdinalIgnoreCase))
            {
                descriptionPath = path;
            }
            else if (middle.Equals("chapters", StringComparison.OrdinalIgnoreCase) && ext is ".txt" or ".json")
            {
                chaptersPath ??= path;
            }
            else if (CaptionTypes.Contains(ext))
            {
                var suffix = middle.EndsWith(".forced", StringComparison.OrdinalIgnoreCase) ? middle[..^7] : middle;
                var language = ImportMetadata.LanguageCode(suffix);
                if (suffix.Length > 0 && language is null) continue;
                captionFiles.Add((path, language));
            }
        }

        var fromCsv = csv?.For(Path.GetFileName(video));
        var metadata = new ImportMetadata { FallbackTitle = Path.GetFileNameWithoutExtension(video) }
            .Merge(fromCsv)
            .Merge(fromInfo?.Metadata)
            .Merge(fromJson);
        string? descriptionFile = null;
        if (descriptionPath != null && metadata.Description is null)
        {
            try
            {
                var (en, ar) = ImportMetadata.ByLanguage(YtDlpDescription.Read(descriptionPath), metadata.Language);
                metadata = metadata with { DescriptionEn = en, DescriptionAr = ar };
                if (metadata.Description != null) descriptionFile = Path.GetFileName(descriptionPath);
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            {
                own.Add(new SidecarNote(SidecarNoteCode.MetadataUnreadable, $"{Path.GetFileName(descriptionPath)}: {Why(ex)}"));
            }
        }

        // The name, then the metadata, then the text; null: unknown, the person chooses
        var resolved = captionFiles.Select(file => file.Named is { } named
                ? new Candidate(file.Path, named, Named: true, Detected: false)
                : metadata.Language is { } language
                    ? new Candidate(file.Path, language, Named: false, Detected: false)
                    : Detect(file.Path) is { } detected
                        ? new Candidate(file.Path, detected, Named: false, Detected: true)
                        : new Candidate(file.Path, null, Named: false, Detected: false))
            .ToList();
        var captions = SelectCaptions(resolved, own);
        var metadataFiles = new List<string>();
        if (fromCsv != null && csvPath != null) metadataFiles.Add(Path.GetFileName(csvPath));
        if (fromInfo != null && infoPath != null) metadataFiles.Add(Path.GetFileName(infoPath));
        if (fromJson != null && jsonPath != null) metadataFiles.Add(Path.GetFileName(jsonPath));
        if (descriptionFile != null) metadataFiles.Add(descriptionFile);
        string? fileChapters = null;
        if (chaptersPath != null)
        {
            try
            {
                fileChapters = ChapterFile.Read(chaptersPath);
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            {
                own.Add(new SidecarNote(SidecarNoteCode.ChaptersUnreadable, Path.GetFileName(chaptersPath)));
                chaptersPath = null;
            }
        }

        return new VideoSidecars(video, captions, chaptersPath, thumbnailPath, metadata, own)
        {
            UnknownCaptions = resolved.Where(c => c.Language is null).Select(c => c.Path).ToArray(),
            FileChapters = fileChapters,
            InfoChapters = chaptersPath is null ? fromInfo?.Chapters : null,
            MetadataFiles = metadataFiles,
        };
    }

    private sealed record Candidate(string Path, string? Language, bool Named, bool Detected);

    /// <summary>The language of a caption file's text, or null when unsure or unreadable.</summary>
    private static string? Detect(string path)
    {
        try
        {
            return CaptionLanguageDetector.Detect(path);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static List<CaptionSidecar> SelectCaptions(List<Candidate> files, List<SidecarNote> notes)
    {
        var captions = new List<CaptionSidecar>();
        foreach (var group in files.GroupBy(f => f.Language))
        {
            if (group.Key is null)
            {
                foreach (var file in group) notes.Add(new SidecarNote(SidecarNoteCode.CaptionLanguageUnknown, Path.GetFileName(file.Path)));
                continue;
            }

            // A file named with its language comes first
            var ordered = group.OrderBy(f => !f.Named).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Path, StringComparer.Ordinal).ToArray();
            var used = ordered[0];
            if (ordered.Length > 1)
            {
                var compared = ordered.Select(file => (File: file, Text: ReadForComparison(file.Path, notes))).ToList();
                var winner = compared.Where(c => c.Text is not null).OrderByDescending(c => c.Text!.Value.Timed).FirstOrDefault();
                if (winner.File is null) continue;
                used = winner.File;
                foreach (var other in compared.Where(c => c.Text is not null && c.Text != winner.Text))
                    notes.Add(new SidecarNote(SidecarNoteCode.CaptionLanguageTwice, Path.GetFileName(other.File.Path)) { UsedFile = Path.GetFileName(used.Path) });
            }
            captions.Add(new CaptionSidecar(group.Key, used.Path) { Detected = used.Detected });
        }

        return captions;
    }

    private static (bool Timed, string Cues)? ReadForComparison(string path, List<SidecarNote> notes)
    {
        try
        {
            var text = CaptionText.Read(path);
            return (CaptionComparison.HasTimedCue(text), CaptionComparison.Normalize(path, text));
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            notes.Add(new SidecarNote(SidecarNoteCode.CaptionUnreadable, Path.GetFileName(path)));
            return null;
        }
    }

    /// <summary>
    /// The video's sidecars with the languages a person chose for files the scan could not place (Tools CaptionChoices):
    /// each chosen file joins the captions, in the order chosen, unless the video already has that language. Null leaves the
    /// file out.
    /// </summary>
    public static VideoSidecars WithChoices(VideoSidecars video, IReadOnlyList<(string Path, string? Language)> chosen)
    {
        var added = new List<CaptionSidecar>();
        foreach (var (path, language) in chosen)
        {
            if (language is null || !CaptionChoices.Languages.Contains(language) || !video.UnknownCaptions.Contains(path)) continue;
            if (!CaptionChoices.IsFree(video, chosen, path, language)) continue;
            added.Add(new CaptionSidecar(language, path) { Chosen = true });
        }

        if (added.Count == 0) return video;
        var paths = added.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        var names = paths.Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        return video with
        {
            Captions = video.Captions.Concat(added).ToArray(),
            Notes = video.Notes.Where(n => !(n.Code == SidecarNoteCode.CaptionLanguageUnknown && names.Contains(n.Detail))).ToArray(),
            UnknownCaptions = video.UnknownCaptions.Where(p => !paths.Contains(p)).ToArray(),
        };
    }
}

/// <summary>The languages a person can choose for a caption file the scan could not place (Tools CaptionChoices).</summary>
public static class CaptionChoices
{
    public static readonly IReadOnlyList<string> Languages = new[] { "ar", "en" };

    /// <summary>
    /// Whether <paramref name="path"/> can take <paramref name="language"/>: no caption of the video has it, nor a file before
    /// it in <paramref name="chosen"/>. A file that cannot is left out.
    /// </summary>
    public static bool IsFree(VideoSidecars video, IReadOnlyList<(string Path, string? Language)> chosen, string path, string language)
    {
        if (video.Captions.Any(c => c.Language == language)) return false;
        foreach (var (other, otherLanguage) in chosen)
        {
            if (other == path) return true;
            if (otherLanguage == language) return false;
        }

        return true;
    }
}
