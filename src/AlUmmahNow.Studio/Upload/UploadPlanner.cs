using AlUmmahNow.App.I18n;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Upload;

/// <summary>
/// How the videos are published (web upload form): listed, by link only (<c>visibility: unlisted</c>), the owner only, on a
/// schedule (private until then), or saved without publishing (<c>isDraft</c>, always private). New values go last: the
/// order is the pickers' and the CI scenes'.
/// </summary>
public enum UploadVisibility { Public, Private, Scheduled, Unlisted, Draft }

/// <summary>Upload as a Short or as a video; Auto lets the server decide from length and shape (web VideoFormatChoice).</summary>
public enum UploadFormat { Auto, Short, Video }

/// <summary>Comments on the new videos (web BatchSetValuesPanel "comments"): on, held for review, or off.</summary>
public enum UploadComments { On, Held, Off }

/// <summary>The wire values of the upload's choices.</summary>
public static class UploadWire
{
    public static string Format(UploadFormat format) => format switch
    {
        UploadFormat.Short => "short",
        UploadFormat.Video => "video",
        _ => "auto",
    };

    public static string Comments(UploadComments comments) => comments switch
    {
        UploadComments.Held => "held",
        UploadComments.Off => "off",
        _ => "on",
    };

    /// <summary>Initiate's <c>visibility</c>: a scheduled video and a draft are private until they are published.</summary>
    public static string Visibility(UploadVisibility visibility) => visibility switch
    {
        UploadVisibility.Public => "public",
        UploadVisibility.Unlisted => "unlisted",
        _ => "private",
    };

    /// <summary>A template's <c>visibility</c> (public, private or unlisted) as the picker's choice.</summary>
    public static UploadVisibility? FromTemplate(string? visibility) => visibility switch
    {
        "public" => UploadVisibility.Public,
        "unlisted" => UploadVisibility.Unlisted,
        "private" => UploadVisibility.Private,
        _ => null,
    };
}

/// <summary>"Set for all" values applied to every file in a batch.</summary>
public sealed class UploadDefaults
{
    /// <summary>Tokens: {filename} (name without extension), {n} (1-based, zero-padded), {date} (yyyy-MM-dd).</summary>
    public string TitlePattern { get; set; } = TitlePatterns.Default;

    /// <summary>The Arabic title, with the same tokens; empty leaves the Arabic title empty.</summary>
    public string TitlePatternAr { get; set; } = "";

    public string Description { get; set; } = "";

    public string DescriptionAr { get; set; } = "";

    /// <summary>A server category key, or null for none.</summary>
    public string? Category { get; set; }

    /// <summary>en, ar, ur or fr; null leaves it unset.</summary>
    public string? Language { get; set; }

    public UploadVisibility Visibility { get; set; } = UploadVisibility.Private;

    public UploadFormat Format { get; set; } = UploadFormat.Auto;

    /// <summary>Null leaves the channel's own setting.</summary>
    public UploadComments? Comments { get; set; }

    public List<string> PlaylistIds { get; set; } = new();
    public List<string> Tags { get; set; } = new();

    /// <summary>When the first video publishes (Scheduled only).</summary>
    public DateTimeOffset? ScheduleStart { get; set; }

    /// <summary>Time between consecutive scheduled videos; zero publishes them together.</summary>
    public TimeSpan ScheduleInterval { get; set; } = TimeSpan.FromDays(1);

    /// <summary>IANA zone sent with schedules, e.g. Asia/Riyadh.</summary>
    public string TimeZone { get; set; } = "UTC";
}

/// <summary>One file with the values it will be uploaded with.</summary>
public sealed class PlannedUpload
{
    public string FilePath { get; set; } = "";
    public long Size { get; set; }

    /// <summary>The English title.</summary>
    public string Title { get; set; } = "";

    public string TitleAr { get; set; } = "";

    /// <summary>The English description.</summary>
    public string Description { get; set; } = "";

    public string DescriptionAr { get; set; } = "";
    public string? Category { get; set; }
    public string? Language { get; set; }
    public bool IsPublic { get; set; }
    public UploadVisibility Visibility { get; set; } = UploadVisibility.Private;
    public UploadFormat Format { get; set; } = UploadFormat.Auto;
    public UploadComments? Comments { get; set; }

    /// <summary>A frame of the file or an image of the uploader's; null leaves the server's own.</summary>
    public UploadThumbnail? Thumbnail { get; set; }

    /// <summary>
    /// The title the server keeps as the video's title (web primaryText): English, else Arabic; the Arabic one when it came
    /// from a stronger file than the English one (<see cref="ImportMetadata.ArabicTitleFirst"/>).
    /// </summary>
    public string PrimaryTitle => Primary(Title, TitleAr, ArabicTitleFirst);

    /// <summary>The description, chosen the same way; empty when there is none.</summary>
    public string PrimaryDescription => Primary(Description, DescriptionAr, ArabicDescriptionFirst);

    public bool ArabicTitleFirst { get; set; }
    public bool ArabicDescriptionFirst { get; set; }

    /// <summary>The English title is the file's name (<c>{filename}</c>), not one somebody wrote.</summary>
    internal bool TitleIsFileName { get; init; }

    private static string Primary(string english, string arabic, bool arabicFirst)
    {
        var (first, second) = arabicFirst ? (arabic.Trim(), english.Trim()) : (english.Trim(), arabic.Trim());
        return first.Length > 0 ? first : second;
    }

    /// <summary>A title is over the cap: the file's row says so, and it is not uploaded until the title is shorter.</summary>
    public bool TitleIsTooLong => VideoTitle.IsTooLong(Title) || VideoTitle.IsTooLong(TitleAr);
    public List<string> Tags { get; set; } = new();
    public List<string> PlaylistIds { get; set; } = new();
    public DateTimeOffset? PublishAt { get; set; }
    public string TimeZone { get; set; } = "UTC";

    /// <summary>What sits beside the file (captions, chapters, thumbnail, metadata), with the caption languages chosen; null when not scanned.</summary>
    public VideoSidecars? Sidecars { get; set; }

    /// <summary>Values of the file's metadata that could not be used, and why.</summary>
    public List<MetadataIssue> Issues { get; set; } = new();

    /// <summary>Whether this file was uploaded before (<see cref="FileCheck"/>); null while it is not checked.</summary>
    public FileCheck? Check { get; set; }

    /// <summary>The file was uploaded before and is not sent again (unless the person asks).</summary>
    public bool IsAlreadyUploaded => Check is { State: FileCheckState.Uploaded, UploadAnyway: false };
}

/// <summary>A metadata value of a file that the upload does not use.</summary>
public enum MetadataIssueKind
{
    /// <summary>The category is not one of the server's.</summary>
    UnknownCategory,

    /// <summary>The publish date has passed (or is too soon to schedule): the file follows "Set for all".</summary>
    PublishPassed,

    /// <summary>No playlist of the channel has this id or title.</summary>
    PlaylistNotFound,

    /// <summary>The language is not one a video can have.</summary>
    UnknownLanguage,

    /// <summary>The thumbnail beside the file can't be used (its <see cref="MetadataIssue.Detail"/> is the <c>studio.upload.thumbnail.*</c> reason).</summary>
    ThumbnailRefused,

    /// <summary>A tag is too long: it is used up to its last whole word (<see cref="MetadataIssue.Used"/>).</summary>
    TagShortened,

    /// <summary>More tags than a video can have.</summary>
    TagsLeftOut,
}

public sealed record MetadataIssue(MetadataIssueKind Kind, string Detail)
{
    /// <summary>What is used instead.</summary>
    public string? Used { get; init; }
}

/// <summary>Where a staged file stands against the files this account uploaded before.</summary>
public enum FileCheckState
{
    /// <summary>Its fingerprint is being read, or the server is asked about its video.</summary>
    Checking,

    /// <summary>Never uploaded from here, or its video is gone.</summary>
    New,

    /// <summary>Already a video of the channel: not uploaded again.</summary>
    Uploaded,

    /// <summary>Its earlier upload never finished: it goes on in the same video.</summary>
    Unfinished,

    /// <summary>It could not be checked (the file could not be read, or the server did not answer): it is uploaded.</summary>
    Unknown,
}

public sealed record FileCheck(FileCheckState State, FileFingerprint? Fingerprint = null, string? VideoId = null)
{
    /// <summary>The person asked to upload it again all the same.</summary>
    public bool UploadAnyway { get; init; }

    internal string? GoneVideoId { get; init; }

    internal FileCheck Apply(UploadedFiles ledger, string channelId, string userId)
    {
        if (GoneVideoId == null) return this;
        var replacement = ledger.Forget(Fingerprint!.ClaimKey(channelId, userId), GoneVideoId);
        return replacement == null ? this with { GoneVideoId = null } : new FileCheck(FileCheckState.Uploaded, Fingerprint, replacement.VideoId);
    }
}

public static class TitlePatterns
{
    public const string Default = "{filename}";

    /// <summary>The pattern puts the file's name in the title.</summary>
    public static bool UsesFileName(string? pattern) =>
        string.IsNullOrWhiteSpace(pattern) || pattern.Contains(Default, StringComparison.OrdinalIgnoreCase);

    private static readonly Regex Token = new(@"\{(filename|n|date)\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Fills the tokens for file <paramref name="index"/> (0-based) of <paramref name="count"/>. An Arabic title has its
    /// number and date in ٠–٩, as on the website and in the phone apps; the file's name goes in as it is.
    /// </summary>
    public static string Apply(string pattern, string filePath, int index, int count, DateTimeOffset date, bool arabic = false)
    {
        string InTitle(string value) => arabic ? Localizer.EasternDigits(value) : value;
        if (string.IsNullOrWhiteSpace(pattern)) pattern = Default;
        var digits = Math.Max(1, count.ToString(CultureInfo.InvariantCulture).Length);
        var title = Token.Replace(pattern, m => m.Groups[1].Value.ToLowerInvariant() switch
        {
            "filename" => Path.GetFileNameWithoutExtension(filePath),
            "n" => InTitle((index + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0')),
            _ => InTitle(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        });
        title = Regex.Replace(title, @"\s+", " ").Trim();
        if (title.Length == 0) title = Path.GetFileNameWithoutExtension(filePath);
        return title;
    }
}

public static class UploadPlanner
{
    public static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v", ".mts", ".ts", ".wmv", ".flv", ".3gp", ".mpg", ".mpeg",
    };

    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));

    /// <summary>The video files in a folder, in natural name order ("2" before "10").</summary>
    public static IReadOnlyList<string> VideosIn(string folder, bool recursive)
    {
        if (!Directory.Exists(folder)) return Array.Empty<string>();
        return Directory.EnumerateFiles(folder, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
            .Where(IsVideo)
            .Where(p => !Path.GetFileName(p).StartsWith('.'))
            .OrderBy(p => p, NaturalComparer.Instance)
            .ToList();
    }

    /// <summary>
    /// Applies the defaults to each file in order. Scheduled times step by the interval when
    /// <paramref name="stepSchedule"/> (bulk scheduling, GET /api/me/features <c>bulkSchedule</c>); otherwise every
    /// scheduled file publishes at the chosen time. One that is too soon is as soon as it may be when
    /// <paramref name="movePast"/> (a watched folder, where nobody chooses another).
    /// </summary>
    public static IReadOnlyList<PlannedUpload> Plan(IReadOnlyList<string> files, UploadDefaults d, DateTimeOffset now, bool stepSchedule = true, bool movePast = false) =>
        Plan(files, d, now, null, null, stepSchedule, movePast);

    /// <summary>
    /// <see cref="Plan(IReadOnlyList{string}, UploadDefaults, DateTimeOffset, bool, bool)"/>, then each file's own metadata
    /// (<paramref name="sidecars"/>: its CSV row, <c>name.info.json</c>, <c>name.json</c> and <c>name.description</c>) on top of "Set for all".
    /// </summary>
    public static IReadOnlyList<PlannedUpload> Plan(IReadOnlyList<string> files, UploadDefaults d, DateTimeOffset now, IReadOnlyDictionary<string, VideoSidecars>? sidecars,
        IReadOnlyList<StudioPlaylist>? playlists, bool stepSchedule = true, bool movePast = false)
    {
        var step = stepSchedule ? d.ScheduleInterval : TimeSpan.Zero;
        var plans = new List<PlannedUpload>(files.Count);
        var start = d.ScheduleStart ?? now.AddHours(1);
        if (movePast && SchedulePick.IsSoon(start, now)) start = now + SchedulePick.Lead;
        for (var i = 0; i < files.Count; i++)
        {
            var f = files[i];
            long size = 0;
            try
            {
                size = new FileInfo(f).Length;
            }
            catch (IOException)
            {
            }

            var scheduled = d.Visibility == UploadVisibility.Scheduled;
            plans.Add(new PlannedUpload
            {
                FilePath = f,
                Size = size,
                Title = TitlePatterns.Apply(d.TitlePattern, f, i, files.Count, now),
                TitleIsFileName = TitlePatterns.UsesFileName(d.TitlePattern),
                TitleAr = string.IsNullOrWhiteSpace(d.TitlePatternAr) ? "" : TitlePatterns.Apply(d.TitlePatternAr, f, i, files.Count, now, arabic: true),
                Description = d.Description,
                DescriptionAr = d.DescriptionAr,
                Visibility = d.Visibility,
                Format = d.Format,
                Comments = d.Comments,
                Category = string.IsNullOrEmpty(d.Category) ? null : d.Category,
                Language = string.IsNullOrEmpty(d.Language) ? null : d.Language,
                IsPublic = d.Visibility == UploadVisibility.Public,
                Tags = TagRules.Fit(d.Tags).Tags.ToList(),
                PlaylistIds = d.PlaylistIds.Distinct().ToList(),
                PublishAt = scheduled ? start + TimeSpan.FromTicks(step.Ticks * i) : null,
                TimeZone = d.TimeZone,
            });
            if (sidecars != null && sidecars.TryGetValue(f, out var found)) ApplyMetadata(plans[^1], found, playlists ?? Array.Empty<StudioPlaylist>(), now);
        }

        return plans;
    }

    /// <summary>
    /// A file's own metadata over "Set for all": each value it gives replaces the batch's. A value the upload can't use is
    /// left out and noted (<see cref="PlannedUpload.Issues"/>). The file's own name is no English title beside an Arabic one
    /// it gives.
    /// </summary>
    public static void ApplyMetadata(PlannedUpload plan, VideoSidecars sidecars, IReadOnlyList<StudioPlaylist> playlists, DateTimeOffset now)
    {
        plan.Sidecars = sidecars;
        var m = sidecars.Metadata;
        if (m.TitleEn is { } titleEn) plan.Title = titleEn;
        else if (m.TitleAr != null && plan.TitleIsFileName) plan.Title = "";
        if (m.TitleAr is { } titleAr) plan.TitleAr = titleAr;
        plan.ArabicTitleFirst = m.TitleEn != null ? m.ArabicTitleFirst : m.TitleAr != null;
        if (m.DescriptionEn is { } descriptionEn) plan.Description = descriptionEn;
        if (m.DescriptionAr is { } descriptionAr) plan.DescriptionAr = descriptionAr;
        plan.ArabicDescriptionFirst = m.DescriptionEn != null ? m.ArabicDescriptionFirst : m.DescriptionAr != null;
        if (m.Tags.Count > 0)
        {
            var fit = TagRules.Fit(m.Tags);
            plan.Tags = fit.Tags.ToList();
            foreach (var tag in fit.Shortened) plan.Issues.Add(new MetadataIssue(MetadataIssueKind.TagShortened, tag.Key) { Used = tag.Value });
            if (fit.LeftOut.Count > 0) plan.Issues.Add(new MetadataIssue(MetadataIssueKind.TagsLeftOut, TagRules.Join(fit.LeftOut)));
        }

        if (m.Category is { } category)
        {
            var key = category.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
            if (StudioCatalog.Categories.Contains(key)) plan.Category = key;
            else plan.Issues.Add(new MetadataIssue(MetadataIssueKind.UnknownCategory, category));
        }

        if (m.Language is { } language)
        {
            // Every code is still the language of a caption named without one; a video takes only the server's
            if (StudioCatalog.Languages.Contains(language)) plan.Language = language;
            else plan.Issues.Add(new MetadataIssue(MetadataIssueKind.UnknownLanguage, language));
        }

        if (UploadWire.FromTemplate(m.Visibility) is { } visibility)
        {
            // The file's own visibility, also over a schedule set for all (its own publish date schedules it again below)
            plan.Visibility = visibility;
            plan.IsPublic = visibility == UploadVisibility.Public;
            plan.PublishAt = null;
        }

        if (m.PublishAt is { } publish && DateTimeOffset.TryParse(publish, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var at))
        {
            if (SchedulePick.IsSoon(at, now))
            {
                plan.Issues.Add(new MetadataIssue(MetadataIssueKind.PublishPassed, publish));
            }
            else
            {
                plan.Visibility = UploadVisibility.Scheduled;
                plan.IsPublic = false;
                plan.PublishAt = at;
            }
        }

        if (m.PlaylistId is { } playlist)
        {
            var match = playlists.FirstOrDefault(p => p.Id == playlist)
                ?? playlists.FirstOrDefault(p => string.Equals(p.Title.Trim(), playlist, StringComparison.OrdinalIgnoreCase)
                    || p.TitleLocalized.Values.Any(t => string.Equals(t.Trim(), playlist, StringComparison.OrdinalIgnoreCase)));
            if (match != null)
            {
                if (!plan.PlaylistIds.Contains(match.Id)) plan.PlaylistIds.Add(match.Id);
            }
            else
            {
                plan.Issues.Add(new MetadataIssue(MetadataIssueKind.PlaylistNotFound, playlist));
            }
        }
    }
}

/// <summary>Orders "lesson 2" before "lesson 10".</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (x == null || y == null) return string.CompareOrdinal(x, y);
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
            {
                var si = i;
                var sj = j;
                while (i < x.Length && char.IsDigit(x[i])) i++;
                while (j < y.Length && char.IsDigit(y[j])) j++;
                var a = x[si..i].TrimStart('0');
                var b = y[sj..j].TrimStart('0');
                var c = a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
                if (c != 0) return c;
            }
            else
            {
                var c = string.Compare(x[i].ToString(), y[j].ToString(), StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                i++;
                j++;
            }
        }

        return (x.Length - i).CompareTo(y.Length - j);
    }
}
