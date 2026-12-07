using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    public enum UploadPhase { Queued, Waiting, Hashing, Starting, Uploading, Finishing, Paused, Done, Failed, Cancelled }

    /// <summary>A file to upload and the metadata sent when the upload starts.</summary>
    public sealed class UploadSpec
    {
        public string FilePath { get; set; } = "";
        public string Title { get; set; } = "";
        public string? Description { get; set; }
        public string ChannelId { get; set; } = "";
        public bool IsPublic { get; set; }
        public IReadOnlyList<string> Tags { get; set; } = Array.Empty<string>();
        public string? Category { get; set; }

        /// <summary>Initiate's <c>titleLocalized</c>: <c>en</c> and <c>ar</c> titles (an empty one is left out).</summary>
        public IReadOnlyDictionary<string, string> TitleLocalized { get; set; } = new Dictionary<string, string>();

        /// <summary>Initiate's <c>descriptionLocalized</c>.</summary>
        public IReadOnlyDictionary<string, string> DescriptionLocalized { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Initiate's <c>visibility</c>: <c>public</c>, <c>unlisted</c> or <c>private</c> (it wins over <see cref="IsPublic"/>);
        /// null sends <see cref="IsPublic"/> alone.
        /// </summary>
        public string? Visibility { get; set; }

        /// <summary>Initiate's <c>isDraft</c> ("Save as draft"): saved without publishing; a draft is always private.</summary>
        public bool IsDraft { get; set; }

        /// <summary>Higher uploads first.</summary>
        public int Priority { get; set; }

        /// <summary>
        /// The failed video (<c>upload_again</c>) this file is sent again for. The API takes a file into the same video
        /// through <c>GET /api/videos/upload/resume/{videoId}</c>; the pinned upload engine (AlUmmahNow.Core 0.4.0-rc.14)
        /// can only start new videos (AlUmmahNowCore#85), so until its UploadRequest carries this id the upload starts a
        /// new video with the failed one's details.
        /// </summary>
        public string? ReuploadVideoId { get; set; }
    }

    /// <summary>One upload's state (no secrets).</summary>
    public sealed class UploadSnapshot
    {
        public UploadSnapshot(string id, string filePath, string title, UploadPhase phase, long sentBytes, long totalBytes, string? videoId, string? error)
        {
            Id = id;
            FilePath = filePath;
            Title = title;
            Phase = phase;
            SentBytes = sentBytes;
            TotalBytes = totalBytes;
            VideoId = videoId;
            Error = error;
        }

        public string Id { get; }
        public string FilePath { get; }
        public string Title { get; }
        public UploadPhase Phase { get; }
        public long SentBytes { get; }
        public long TotalBytes { get; }

        /// <summary>Set once the server created the video.</summary>
        public string? VideoId { get; }

        public string? Error { get; }

        public double Fraction => TotalBytes > 0 ? Math.Min(1, (double)SentBytes / TotalBytes) : 0;

        public bool IsActive => Phase != UploadPhase.Done && Phase != UploadPhase.Failed && Phase != UploadPhase.Cancelled && Phase != UploadPhase.Paused;
    }

    /// <summary>
    /// The resumable upload queue of one account (aun-upload). Uploads survive app restarts: a new
    /// service for the same account and store continues where they stopped. <see cref="Changed"/>
    /// fires on a background thread with the upload id.
    /// </summary>
    public interface IUploadService : IDisposable
    {
        event EventHandler<string>? Changed;

        string AccountId { get; }

        IReadOnlyList<UploadSnapshot> List();

        /// <returns>The upload id.</returns>
        string Enqueue(UploadSpec spec);

        void Pause(string id);
        void Resume(string id);
        void Retry(string id);

        /// <summary>Stops the upload and discards the partial upload on the server.</summary>
        Task CancelAsync(string id);

        /// <summary>
        /// Stops every upload (they go on at the next start) and waits until nothing of them is written any more and the store
        /// is free. The service is of no use after it.
        /// </summary>
        Task StopAsync(CancellationToken cancellationToken = default);

        /// <summary>Forgets a finished, failed or cancelled upload.</summary>
        void Remove(string id);
    }
}
