using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Upload;

/// <summary>A line under a staged file: what was found beside it, a value of its metadata, or a problem.</summary>
public sealed record StagedLine(string Text, StagedLineKind Kind);

public enum StagedLineKind { Found, Note, Problem }

/// <summary>
/// What a staged file's row says about its sidecars, metadata and earlier upload, the same on Windows and Linux, so the
/// person can check each file's values before uploading.
/// </summary>
public static class StagedText
{
    /// <summary>A language's name ("Arabic", «العربية»), or its code when the app has no name for it.</summary>
    public static string Language(Localizer l, string code)
    {
        var key = "studio.language." + code;
        var name = l[key];
        return name == key ? code : name;
    }

    public static string DubSummary(Localizer l, int videos, int dubs) =>
        l.Format("studio.upload.dub.summary", l.Plural("studio.upload.dub.videos", videos), l.Plural("studio.upload.dub.dubs", dubs));

    public static string DubChip(Localizer l, string language, string state) =>
        l.JoinWrapped(l.Format("studio.upload.dub.chip", DubLanguage(l, language)),
            l["studio.upload.dub.state." + state]);

    public static string DubChip(Localizer l, DubPart part) => part.State == "uploading"
        ? l.JoinWrapped(l.Format("studio.upload.dub.chip", DubLanguage(l, part.Language)),
            l.Format("studio.upload.dub.uploadingPercent", l.Percent(part.UploadPercent / 100.0)))
        : DubChip(l, part.Language, part.State);

    private static string DubLanguage(Localizer l, string tag)
    {
        var code = tag.ToLowerInvariant();
        var name = Language(l, code);
        if (name != code) return name;
        var primary = ImportMetadata.BaseLanguage(code);
        name = Language(l, primary);
        return name != primary ? name : l["studio.upload.dub.language.unknown"];
    }

    public static string? DubProblem(Localizer l, DubPart part)
    {
        if (part.Problem == null) return null;
        var problem = l["studio.upload.dub.problem." + part.Problem];
        return part.Attempts == 0 ? problem : problem + "\n" + l.Format("studio.upload.dub.attempt", part.Attempts);
    }

    /// <summary>The lines under a staged file, in order: its earlier upload, what was found, the metadata's values, problems.</summary>
    public static IReadOnlyList<StagedLine> Lines(Localizer l, PlannedUpload plan, IReadOnlyList<StudioPlaylist> playlists)
    {
        var lines = new List<StagedLine>();
        switch (plan.Check)
        {
            case { State: FileCheckState.Checking }:
                lines.Add(new StagedLine(l["studio.upload.check.checking"], StagedLineKind.Note));
                break;
            case { State: FileCheckState.Uploaded, UploadAnyway: false }:
                lines.Add(new StagedLine(l["studio.upload.check.uploaded"], StagedLineKind.Note));
                break;
            case { State: FileCheckState.Uploaded, UploadAnyway: true }:
                lines.Add(new StagedLine(l["studio.upload.check.uploadingAgain"], StagedLineKind.Note));
                break;
            case { State: FileCheckState.Unfinished }:
                lines.Add(new StagedLine(l["studio.upload.check.unfinished"], StagedLineKind.Note));
                break;
            case { State: FileCheckState.Unknown }:
                lines.Add(new StagedLine(l["studio.upload.check.unknown"], StagedLineKind.Note));
                break;
        }

        if (plan.Sidecars is not { } s) return lines;
        if (s.MetadataFiles.Count > 0) lines.Add(new StagedLine(l.Format("studio.upload.sidecar.metadata", string.Join(l.Separator, s.MetadataFiles.Select(Localizer.IsolateFileName))), StagedLineKind.Found));
        if (Values(l, plan, playlists) is { Length: > 0 } values) lines.Add(new StagedLine(l.Format("studio.upload.sidecar.values", values), StagedLineKind.Found));
        if (s.Captions.Count > 0)
        {
            var names = s.Captions.Select(c =>
            {
                var name = Language(l, c.Language);
                return c.Detected ? l.Format("studio.upload.sidecar.detected", name) : c.Chosen ? l.Format("studio.upload.sidecar.chosen", name) : name;
            });
            lines.Add(new StagedLine(l.Format("studio.upload.sidecar.captions", l.Join(names)), StagedLineKind.Found));
        }

        if (s.ChaptersPath is { } chapters) lines.Add(new StagedLine(l.Format("studio.upload.sidecar.chapters", Localizer.IsolateFileName(Path.GetFileName(chapters))), StagedLineKind.Found));
        else if (s.InfoChapters != null && s.MetadataFiles.FirstOrDefault(f => f.EndsWith(".info.json", StringComparison.OrdinalIgnoreCase)) is { } info)
            lines.Add(new StagedLine(l.Format("studio.upload.sidecar.chapters", Localizer.IsolateFileName(info)), StagedLineKind.Found));
        if (s.ThumbnailPath is { } thumbnail && plan.Issues.All(i => i.Kind != MetadataIssueKind.ThumbnailRefused))
            lines.Add(new StagedLine(l.Format("studio.upload.sidecar.thumbnail", Localizer.IsolateFileName(Path.GetFileName(thumbnail))), StagedLineKind.Found));

        foreach (var note in s.Notes)
        {
            switch (note.Code)
            {
                case SidecarNoteCode.DubDuplicate:
                case SidecarNoteCode.DubOriginalLanguage:
                    var reason = note.Code == SidecarNoteCode.DubDuplicate ? "duplicate" : "original";
                    lines.Add(new StagedLine(l.JoinWrapped(
                        l.Format("studio.upload.dub.chip", DubLanguage(l, note.Detail)), l["studio.upload.dub.problem." + reason]), StagedLineKind.Note));
                    break;
                case SidecarNoteCode.DubWithoutVideo:
                    lines.Add(new StagedLine(l["studio.upload.dub.problem.orphan"], StagedLineKind.Note));
                    break;
                case SidecarNoteCode.CaptionLanguageTwice:
                    lines.Add(new StagedLine(l.Format("studio.upload.sidecar.twice", Localizer.IsolateFileName(note.Detail), Localizer.IsolateFileName(note.UsedFile ?? "")), StagedLineKind.Problem));
                    break;
                case SidecarNoteCode.MetadataUnreadable:
                case SidecarNoteCode.CsvUnreadable:
                case SidecarNoteCode.ChaptersUnreadable:
                case SidecarNoteCode.CaptionUnreadable:
                    // The detail starts with the file's name; what the reader said stays in the log
                    var file = note.Detail.Split(':')[0];
                    lines.Add(new StagedLine(l.Format("studio.upload.sidecar.unreadable", Localizer.IsolateFileName(file)), StagedLineKind.Problem));
                    break;
            }
        }

        foreach (var issue in plan.Issues)
        {
            var text = issue.Kind switch
            {
                MetadataIssueKind.UnknownCategory => l.Format("studio.upload.sidecar.issue.unknownCategory", Localizer.Isolate(issue.Detail)),
                MetadataIssueKind.PublishPassed => l["studio.upload.sidecar.issue.publishPassed"],
                MetadataIssueKind.PlaylistNotFound => l.Format("studio.upload.sidecar.issue.playlistNotFound", Localizer.Isolate(issue.Detail)),
                MetadataIssueKind.UnknownLanguage => l.Format("studio.upload.sidecar.issue.unknownLanguage", Localizer.Isolate(issue.Detail)),
                MetadataIssueKind.TagShortened => l.Format("studio.upload.sidecar.issue.tagShortened", Localizer.Isolate(issue.Detail), Localizer.Isolate(issue.Used ?? "")),
                MetadataIssueKind.TagsLeftOut => l.Format("studio.upload.sidecar.issue.tagsLeftOut", Localizer.Isolate(issue.Detail)),
                _ => l.Format("studio.upload.sidecar.issue.thumbnailRefused", Localizer.IsolateFileName(Path.GetFileName(s.ThumbnailPath ?? "")), l[issue.Detail]),
            };
            lines.Add(new StagedLine(text, StagedLineKind.Problem));
        }

        return lines;
    }

    /// <summary>
    /// The values the file's own metadata gave, apart from its titles and descriptions (shown in their fields). An Arabic
    /// title is named when it is the video's own title: its field is under Details, and the one in sight is empty or has the
    /// title written for all the files.
    /// </summary>
    private static string Values(Localizer l, PlannedUpload plan, IReadOnlyList<StudioPlaylist> playlists)
    {
        var m = plan.Sidecars!.Metadata;
        var parts = new List<string?>();
        if (m.TitleAr != null && (plan.ArabicTitleFirst || plan.Title.Trim().Length == 0) && plan.TitleAr.Trim().Length > 0)
            parts.Add(l.Format("studio.upload.sidecar.titleAr", Localizer.Isolate(plan.TitleAr.Trim())));
        if (m.PublishAt != null && plan.PublishAt is { } at && plan.Issues.All(i => i.Kind != MetadataIssueKind.PublishPassed))
            parts.Add(l.Format("studio.upload.sidecar.publishes", l.DateTime(at)));
        else if (m.Visibility != null) parts.Add(l["studio.upload.visibility." + plan.Visibility.ToString().ToLowerInvariant()]);
        if (m.Category != null && plan.Category is { } category && plan.Issues.All(i => i.Kind != MetadataIssueKind.UnknownCategory)) parts.Add(l["studio.category." + category]);
        if (m.Language != null && plan.Language is { } language && plan.Issues.All(i => i.Kind != MetadataIssueKind.UnknownLanguage)) parts.Add(Language(l, language));
        if (m.PlaylistId != null && plan.Issues.All(i => i.Kind != MetadataIssueKind.PlaylistNotFound))
        {
            var playlist = playlists.FirstOrDefault(p => plan.PlaylistIds.Contains(p.Id) && (p.Id == m.PlaylistId
                || string.Equals(p.Title.Trim(), m.PlaylistId, StringComparison.OrdinalIgnoreCase)
                || p.TitleLocalized.Values.Any(t => string.Equals(t.Trim(), m.PlaylistId, StringComparison.OrdinalIgnoreCase))));
            if (playlist != null) parts.Add(l.Format("studio.upload.sidecar.playlist", Localizer.Isolate(PlaylistTitle(l, playlist))));
        }

        if (m.Tags.Count > 0)
        {
            // Each tag in its own direction, so its # stays in front ("#patience" in Arabic, «#الصبر» in English). The list
            // runs in the interface's direction: a first-strong isolate around it would find no letter outside the tags'
            // own isolates (only commas) and fall back to left to right, putting Arabic tags in reverse order.
            var tags = string.Join(l.IsRtl ? "، " : ", ", plan.Tags.Select(t => Localizer.Isolate("#" + t)));
            parts.Add((l.IsRtl ? "\u2067" : "\u2066") + tags + "\u2069");
        }
        return l.Join(parts);
    }

    private static string PlaylistTitle(Localizer l, StudioPlaylist p) =>
        p.TitleLocalized.TryGetValue(l.Language, out var own) && own.Trim().Length > 0 ? own : p.Title;

    /// <summary>The button and count above the staged files: "Upload 3 videos", and how many were uploaded before.</summary>
    public static string StartLabel(Localizer l, int count) =>
        count == 1 ? l["studio.upload.startOne"] : l.Format("studio.upload.start", count);
}
