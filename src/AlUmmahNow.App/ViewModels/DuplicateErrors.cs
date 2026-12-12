using System;
using System.Collections.Generic;
using System.Linq;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Duplicates;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>Localized display strings and friendly error mapping for AUN-DUPLICATES.</summary>
    public static class DuplicateText
    {
        public static string ErrorKey(string? code, bool isNetwork = false)
        {
            if (isNetwork) return "duplicates.error.network";
            return code switch
            {
                "invalid_request" => "duplicates.error.invalid_request",
                "invalid_cursor" => "duplicates.error.invalid_cursor",
                "authentication_required" => "duplicates.error.authentication_required",
                "unauthorized" => "duplicates.error.unauthorized",
                "forbidden" => "duplicates.error.forbidden",
                "deleted_by_admin" => "duplicates.error.deleted_by_admin",
                "feature_off" => "duplicates.error.feature_off",
                "not_found" => "duplicates.error.not_found",
                "stale_revision" => "duplicates.error.stale_revision",
                "idempotency_conflict" => "duplicates.error.idempotency_conflict",
                "ineligible_selection" => "duplicates.error.ineligible_selection",
                "job_in_progress" => "duplicates.error.job_in_progress",
                "not_deleted" => "duplicates.error.not_deleted",
                "preview_expired" => "duplicates.error.preview_expired",
                "restore_window_expired" => "duplicates.error.restore_window_expired",
                "rate_limited" => "duplicates.error.rate_limited",
                "service_unavailable" => "duplicates.error.service_unavailable",
                _ => "duplicates.error.unknown",
            };
        }

        public static string ErrorMessage(Localizer l, DuplicateApiException ex) =>
            l[ErrorKey(ex.Code, ex.IsNetwork)];

        public static string JobErrorMessage(Localizer l, DuplicateJob job)
        {
            if (job.Error == null) return l["duplicates.job.failed"];
            if (!string.IsNullOrWhiteSpace(job.Error.Code))
            {
                var key = ErrorKey(job.Error.Code);
                if (key != "duplicates.error.unknown") return l[key];
            }

            return !string.IsNullOrWhiteSpace(job.Error.Message) ? job.Error.Message : l["duplicates.job.failed"];
        }

        public static string Confidence(Localizer l, DuplicateConfidence confidence) => confidence switch
        {
            DuplicateConfidence.Exact => l["duplicates.confidence.exact"],
            DuplicateConfidence.Likely => l["duplicates.confidence.likely"],
            _ => l["duplicates.confidence.possible"],
        };

        public static string Signal(Localizer l, DuplicateSignal signal) => signal switch
        {
            DuplicateSignal.ContentHash => l["duplicates.signal.content_hash"],
            DuplicateSignal.ImportSource => l["duplicates.signal.import_source"],
            DuplicateSignal.UploadFingerprint => l["duplicates.signal.upload_fingerprint"],
            DuplicateSignal.TitleDuration => l["duplicates.signal.title_duration"],
            DuplicateSignal.ThumbnailDuration => l["duplicates.signal.thumbnail_duration"],
            DuplicateSignal.KeyframeDuration => l["duplicates.signal.keyframe_duration"],
            DuplicateSignal.RenditionDuration => l["duplicates.signal.rendition_duration"],
            _ => "",
        };

        public static string SignalsSummary(Localizer l, IReadOnlyList<DuplicateSignal> signals) =>
            l.Join(signals.Select(s => Signal(l, s)).Where(s => s.Length > 0));

        /// <summary>
        /// Single flat metadata line for a duplicate group card (video count, channel names, match reasons).
        /// Joining in one call avoids nested FSI isolates that cause UAX #9 to resolve the outer isolate as LTR.
        /// </summary>
        public static string GroupMeta(Localizer l, DuplicateGroupSummary group)
        {
            var parts = new List<string> { VideosCount(l, group.MemberCount) };
            foreach (var ch in group.Channels)
            {
                var name = ch.NameFor(l.Language);
                if (!string.IsNullOrEmpty(name)) parts.Add(name);
            }

            foreach (var s in group.Signals)
            {
                var label = Signal(l, s);
                if (!string.IsNullOrEmpty(label)) parts.Add(label);
            }

            return l.Join(parts);
        }

        public static string Visibility(Localizer l, string? visibility) => visibility switch
        {
            "public" => l["duplicates.visibility.public"],
            "unlisted" => l["duplicates.visibility.unlisted"],
            "private" => l["duplicates.visibility.private"],
            _ => l["duplicates.compare.unavailable"],
        };

        public static string JobKind(Localizer l, DuplicateJobKind kind, bool active = true) => kind switch
        {
            DuplicateJobKind.Scan => l[active ? "duplicates.job.kind.scan.active" : "duplicates.job.kind.scan"],
            DuplicateJobKind.Remove => l["duplicates.job.kind.remove"],
            DuplicateJobKind.BulkRemove => l["duplicates.job.kind.bulk_remove"],
            DuplicateJobKind.PlaylistRemove => l["duplicates.job.kind.playlist_remove"],
            DuplicateJobKind.Restore => l["duplicates.job.kind.restore"],
            _ => l[active ? "duplicates.job.kind.scan.active" : "duplicates.job.kind.scan"],
        };

        public static string VideosCount(Localizer l, int count) =>
            l.Plural("duplicates.videosCount", Math.Max(0, count));

        public static string DuplicateVideosCount(Localizer l, int count) =>
            l.Plural("duplicates.duplicateVideosCount", Math.Max(0, count));

        public static string ExactGroupsCount(Localizer l, int count) =>
            l.Plural("duplicates.exactGroupsCount", Math.Max(0, count));

        public static string RepeatedEntriesCount(Localizer l, int count) =>
            l.Plural("duplicates.repeatedEntriesCount", Math.Max(0, count));

        public static string BulkSummary(Localizer l, DuplicateBulkPreview preview)
        {
            var videos = DuplicateVideosCount(l, preview.VideoCount);
            var groups = ExactGroupsCount(l, preview.GroupCount);
            var mod = preview.VideoCount % 100;
            var isFew = mod >= 3 && mod <= 10;
            var key = preview.GroupCount == 1
                ? (isFew ? "duplicates.bulk.summaryOneGroupFew" : "duplicates.bulk.summaryOneGroup")
                : (isFew ? "duplicates.bulk.summaryFew" : "duplicates.bulk.summary");
            return l.Format(key, videos, groups);
        }

        public static string RemoveConfirmHeading(Localizer l, int count) =>
            count == 1
                ? l["duplicates.removeConfirmOne.heading"]
                : l.Format("duplicates.removeConfirm.heading", l.Plural("duplicates.videosCountGenitive", Math.Max(0, count)));

        public static string PlaylistRemoveConfirmHeading(Localizer l, int count) =>
            count == 1
                ? l["duplicates.playlist.removeConfirmOne.heading"]
                : l.Format("duplicates.playlist.removeConfirm.heading", RepeatedEntriesCount(l, count));

        public static string ConfirmHeading(Localizer l, string key, object[] args)
        {
            if (args.Length == 1 && args[0] is int n)
            {
                if (key == "duplicates.removeConfirm") return RemoveConfirmHeading(l, n);
                if (key == "duplicates.playlist.removeConfirm") return PlaylistRemoveConfirmHeading(l, n);
            }

            return args.Length == 0 ? l[key + ".heading"] : l.Format(key + ".heading", args);
        }

        public static string JobStatus(Localizer l, DuplicateJob job) => job.Status switch
        {
            DuplicateJobStatus.Queued => l["duplicates.job.queued"],
            DuplicateJobStatus.Running => job.Total is int total && total > 0
                ? l.Format("duplicates.job.runningProgress", job.Processed, total)
                : l["duplicates.job.running"],
            DuplicateJobStatus.Retrying => l["duplicates.job.retrying"],
            DuplicateJobStatus.Succeeded => l["duplicates.job.succeeded"],
            DuplicateJobStatus.Failed => JobErrorMessage(l, job),
            DuplicateJobStatus.Cancelled => l["duplicates.job.cancelled"],
            _ => l["duplicates.job.queued"],
        };

        /// <summary>Language-labeled display text for caption language codes without leaking Latin words into Arabic.</summary>
        public static string CaptionLanguages(Localizer l, IReadOnlyList<string> codes)
        {
            if (codes == null || codes.Count == 0) return l["duplicates.compare.none"];
            return l.Join(codes.Select(c => LanguageLabel(l, c)));
        }

        public static string LanguageLabel(Localizer l, string code)
        {
            var norm = (code ?? "").Trim().ToLowerInvariant();
            if (norm.StartsWith("ar", StringComparison.Ordinal)) return l["duplicates.lang.ar"];
            if (norm.StartsWith("en", StringComparison.Ordinal)) return l["duplicates.lang.en"];
            var key = "language." + norm;
            var found = l[key];
            return found == key ? Localizer.IsolateLtr(code ?? "") : found;
        }
    }
}
