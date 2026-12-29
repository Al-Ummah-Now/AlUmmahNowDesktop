using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    public enum UploadPhase { Queued, Waiting, Hashing, Starting, Uploading, Finishing, Paused, Done, Failed, Cancelled }

    /// <summary>What an upload in <see cref="UploadPhase.Waiting"/> waits for.</summary>
    public enum UploadWaiting
    {
        /// <summary>The connection. It goes on by itself.</summary>
        Internet,

        /// <summary>The person: their sign-in ended.</summary>
        SignIn,

        /// <summary>The channel can take no more videos until <see cref="UploadSnapshot.RetryAt"/>.</summary>
        Later,
    }

    /// <summary>Why a failed upload stopped, when it is one of the reasons the person is told.</summary>
    public enum UploadStop { Terms, Deleted, Plan, TooLarge, Account, FileGone }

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
        /// The failed video (<c>upload_again</c>) this file is sent again for: the upload engine takes the file into that
        /// same video through <c>GET /api/videos/upload/resume/{videoId}</c> instead of creating a new one. Null starts a new
        /// video.
        /// </summary>
        public string? ReuploadVideoId { get; set; }

        /// <summary>
        /// The original file name the server kept for that video. Without the content's hash, the engine goes on in the
        /// video's earlier upload only with a file of this name and the same size.
        /// </summary>
        public string? ReuploadFileName { get; set; }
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

        /// <summary>What the server has saved; never bytes that are still on their way.</summary>
        public long SentBytes { get; }
        public long TotalBytes { get; }

        /// <summary>Set once the server created the video.</summary>
        public string? VideoId { get; }

        /// <summary>Why it failed; null while it goes on, also after a break.</summary>
        public string? Error { get; }

        /// <summary>Set while <see cref="Phase"/> is <see cref="UploadPhase.Waiting"/>.</summary>
        public UploadWaiting? Waiting { get; set; }

        /// <summary>Set when it failed for a known reason.</summary>
        public UploadStop? Stop { get; set; }

        /// <summary>The internet is slow; uploads then go one at a time.</summary>
        public bool IsSlow { get; set; }

        /// <summary>How long it still takes; null while that can't be told.</summary>
        public long? SecondsLeft { get; set; }

        /// <summary>For <see cref="UploadWaiting.Later"/>.</summary>
        public DateTimeOffset? RetryAt { get; set; }

        /// <summary>The last day to finish it, a calendar day in no time zone: after it the server removes it. Null when it names no day.</summary>
        public DateTime? FinishBy { get; set; }

        public double Fraction => TotalBytes > 0 ? Math.Min(1, (double)SentBytes / TotalBytes) : 0;

        public bool IsActive => Phase != UploadPhase.Done && Phase != UploadPhase.Failed && Phase != UploadPhase.Cancelled && Phase != UploadPhase.Paused;

        /// <summary>Nothing happens until the person or time does something.</summary>
        public bool Rests => Phase == UploadPhase.Waiting && (Waiting == UploadWaiting.SignIn || Waiting == UploadWaiting.Later);
    }

    /// <summary>
    /// A queue whose number of uploads at once can be changed while it runs (Settings → Upload speed). Apart from
    /// <see cref="IUploadService"/>, so queues that can't need not say so.
    /// </summary>
    public interface IUploadParallelism
    {
        /// <summary>Uploads at once, 1–5 (the server allows five sessions at a time).</summary>
        void SetMaxParallel(int uploads);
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

        /// <summary>
        /// The person chose the file of an upload again because its own was gone (<see cref="UploadStop.FileGone"/>). The same
        /// video goes on from the saved place; false when it is another file.
        /// </summary>
        Task<bool> ChooseFileAsync(string id, string filePath);

        /// <summary>The person signed in: what waits tries again now.</summary>
        void GoOn();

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
