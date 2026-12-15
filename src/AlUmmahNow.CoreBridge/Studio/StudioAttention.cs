using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// Why a video needs the creator (api-videos, shared-types studio-attention.ts), in the order a row lists them: the
    /// most blocking first. Every Studio list sends each row's reasons; the Needs attention list holds only rows with one.
    /// </summary>
    public enum StudioAttentionReason { Failed, NotApproved, Stuck, Delivery, CaptionFailed, PlaceholderTitle, MissingThumbnail, ThumbnailMismatch, Duplicate }

    public static class StudioAttention
    {
        public static readonly IReadOnlyList<StudioAttentionReason> Reasons = new[]
        {
            StudioAttentionReason.Failed, StudioAttentionReason.NotApproved, StudioAttentionReason.Stuck, StudioAttentionReason.Delivery,
            StudioAttentionReason.CaptionFailed, StudioAttentionReason.PlaceholderTitle, StudioAttentionReason.MissingThumbnail,
            StudioAttentionReason.ThumbnailMismatch, StudioAttentionReason.Duplicate,
        };

        /// <summary>The API's name ("caption_failed"), also the end of the reason's i18n key.</summary>
        public static string Wire(StudioAttentionReason reason) => reason switch
        {
            StudioAttentionReason.Failed => "failed",
            StudioAttentionReason.NotApproved => "not_approved",
            StudioAttentionReason.Stuck => "stuck",
            StudioAttentionReason.Delivery => "delivery",
            StudioAttentionReason.CaptionFailed => "caption_failed",
            StudioAttentionReason.PlaceholderTitle => "placeholder_title",
            StudioAttentionReason.MissingThumbnail => "missing_thumbnail",
            StudioAttentionReason.ThumbnailMismatch => "thumbnail_mismatch",
            _ => "duplicate",
        };

        /// <summary>A reason the server sent; null for one this app does not know yet (a newer server's), which is left out.</summary>
        public static StudioAttentionReason? Parse(string? wire)
        {
            foreach (var r in Reasons)
            {
                if (string.Equals(Wire(r), wire, StringComparison.Ordinal)) return r;
            }

            return null;
        }
    }

    /// <summary>
    /// GET /api/channels/{id}/content/summary: videos per status, and from the server release with Needs attention also
    /// <see cref="StudioContentStatus.NeedsAttention"/> and <see cref="Duplicates"/> (both across every status). An older
    /// server sends neither: <see cref="KnowsAttention"/> is false and the app offers neither list nor the filters that
    /// came with them, rather than a filter the server would ignore.
    /// </summary>
    public sealed class StudioContentCounts : ReadOnlyDictionary<StudioContentStatus, int>
    {
        public StudioContentCounts(IDictionary<StudioContentStatus, int> byStatus, int? duplicates = null)
            : base(byStatus)
        {
            Duplicates = duplicates;
        }

        /// <summary>Videos with an open duplicate group, or null when the server does not count them.</summary>
        public int? Duplicates { get; }

        /// <summary>The server counts Needs attention, so it also takes needs_attention, uploaded and duplicates.</summary>
        public bool KnowsAttention => ContainsKey(StudioContentStatus.NeedsAttention);

        /// <summary>The server counts All, so it lists status=all (the default view).</summary>
        public bool KnowsAll => ContainsKey(StudioContentStatus.All);
    }
}
