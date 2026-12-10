using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>
/// Files uploaded before: the upload fingerprint and claim key exactly as the server makes them, this account's record of
/// them, and what the resume endpoint says of the video each one became.
/// </summary>
public sealed class UploadedFilesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string File(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        System.IO.File.WriteAllBytes(path, bytes);
        return path;
    }

    // Expected values from Node: crypto.createHash("sha256") over the same bytes and JSON.stringify of the same array

    [Fact]
    public void A_small_file_is_hashed_whole()
    {
        var print = FileFingerprint.Compute(File("a.mp4", "hello"u8.ToArray()));
        Assert.Equal(("a.mp4", 5L), (print.Name, print.Size));
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", print.Hash);
    }

    [Fact]
    public void A_large_file_is_hashed_by_its_first_and_last_mib()
    {
        var bytes = new byte[3 * 1024 * 1024];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i % 251);
        var path = File("big.mp4", bytes);
        var at = new DateTime(2026, 12, 9, 10, 0, 0, 123, DateTimeKind.Utc);
        System.IO.File.SetLastWriteTimeUtc(path, at);

        var print = FileFingerprint.Compute(path);

        Assert.Equal("0efbae6959c070614f4f1ab44cc3786345f132f478fa3190e8415c74331144f1", print.Hash);
        Assert.Equal(new DateTimeOffset(at).ToUnixTimeMilliseconds(), print.LastModified);
    }

    [Fact]
    public void The_claim_key_is_the_servers()
    {
        var print = new FileFingerprint("درس \"1\"\\\n\u0001.mp4", 3145728, 1765276800123, "ab");
        Assert.Equal("cbf13a1bc77914c1ad0d36e0d63860c9af37ea40d86fec98b22222a8c70fa945", print.ClaimKey("ch-1", "user-1"));
        Assert.NotEqual(print.ClaimKey("ch-1", "user-1"), print.ClaimKey("ch-2", "user-1"));
    }

    [Theory]
    [InlineData("plain", "\"plain\"")]
    [InlineData("a\"b\\c", "\"a\\\"b\\\\c\"")]
    [InlineData("\b\f\n\r\t", "\"\\b\\f\\n\\r\\t\"")]
    [InlineData("\u0001\u001f", "\"\\u0001\\u001f\"")]
    [InlineData("\u2028é/", "\"\u2028é/\"")]
    [InlineData("😀", "\"😀\"")]
    public void Strings_are_written_as_json_stringify_writes_them(string value, string expected) =>
        Assert.Equal(expected, FileFingerprint.Js(value));

    /// <summary>A half of a surrogate pair alone is escaped (well-formed JSON.stringify); xUnit's data can't carry one.</summary>
    [Fact]
    public void A_lone_surrogate_is_escaped()
    {
        Assert.Equal("\"\\ud800x\"", FileFingerprint.Js("\ud800x"));
        Assert.Equal("\"x\\udc00\"", FileFingerprint.Js("x\udc00"));
    }

    [Fact]
    public void A_queued_file_is_recorded_once_its_upload_is_done_and_kept_on_disk()
    {
        var path = Path.Combine(_dir, "uploaded.json");
        var files = new UploadedFiles(path);
        files.Pending("up1", "key1", "c1", "a.mp4");
        files.Pending("up2", "key2", "c1", "b.mp4");
        Assert.Null(files.Find("key1"));
        Assert.True(files.IsPending("up1"));

        Assert.True(files.Done("up1", "v1", new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero)));
        Assert.False(files.Done("up1", "v1", DateTimeOffset.UtcNow));
        files.Drop("up2");

        var again = new UploadedFiles(path);
        Assert.Equal(("v1", "c1", "a.mp4"), (again.Find("key1")!.VideoId, again.Find("key1")!.ChannelId, again.Find("key1")!.FileName));
        Assert.False(again.IsPending("up2"));
        again.Forget("key1", "v1");
        Assert.Null(new UploadedFiles(path).Find("key1"));
    }

    [Fact]
    public async Task A_pending_fingerprint_save_cannot_overwrite_a_later_completion()
    {
        var path = Path.Combine(_dir, "uploaded.json");
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var files = new UploadedFiles(path)
        {
            WriteSnapshot = (temp, json) =>
            {
                if (!writing.IsSet)
                {
                    writing.Set();
                    Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
                }
                System.IO.File.WriteAllText(temp, json);
            }
        };
        var fingerprint = Task.Run(() => files.Pending("up", "key", "channel", "talk.mp4"));
        try
        {
            Assert.True(writing.Wait(TimeSpan.FromSeconds(5)));
            var completion = new Thread(() => files.Done("up", "video", DateTimeOffset.UtcNow));
            completion.Start();
            Assert.True(SpinWait.SpinUntil(() => files.Find("key") != null, TimeSpan.FromSeconds(5)));
            // Let the completion reach the blocked save (or finish, if writes race).
            Assert.True(SpinWait.SpinUntil(() => !completion.IsAlive ||
                completion.ThreadState.HasFlag(ThreadState.WaitSleepJoin), TimeSpan.FromSeconds(5)));
            release.Set();
            Assert.True(completion.Join(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            release.Set();
            await fingerprint;
        }
        var reopened = new UploadedFiles(path);
        Assert.Equal("video", reopened.Find("key")?.VideoId);
        Assert.False(reopened.IsPending("up"));
    }

    [Fact]
    public void An_unreadable_record_starts_empty_and_none_is_kept_without_a_path()
    {
        var path = Path.Combine(_dir, "uploaded.json");
        System.IO.File.WriteAllText(path, "{ broken");
        Assert.Null(new UploadedFiles(path).Find("key"));

        var memory = new UploadedFiles(null);
        memory.Pending("up1", "key", "c1", "a.mp4");
        memory.Done("up1", "v1", DateTimeOffset.UtcNow);
        Assert.Equal("v1", memory.Find("key")?.VideoId);
    }

    private sealed class Resumes : IImportUploadApi
    {
        public string Kind = "completed";
        public Exception? Throws;
        public readonly List<string> Asked = new();

        public Task<ImportResume> ResumeAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
        {
            Asked.Add(channelId + "/" + videoId);
            if (Throws != null) throw Throws;
            return Task.FromResult(new ImportResume { Kind = Kind });
        }

        public Task<ImportInitiated> InitiateAsync(string channelId, string importId, string itemId, string title, long size, string mimeType, ImportFingerprint fingerprint, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> CreateAsync(long size, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<long> OffsetAsync(string upload, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<long> PatchAsync(string upload, long offset, byte[] chunk, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CompleteAsync(string channelId, string videoId, long size, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ReportFailedAsync(string channelId, string videoId, string reason, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private (string Path, UploadedFiles Ledger) Uploaded()
    {
        var path = File("talk.mp4", "talk"u8.ToArray());
        var ledger = new UploadedFiles(null);
        ledger.Pending("up1", FileFingerprint.Compute(path).ClaimKey("c1", "u1"), "c1", "talk.mp4");
        ledger.Done("up1", "v1", DateTimeOffset.UtcNow);
        return (path, ledger);
    }

    [Fact]
    public async Task A_file_never_uploaded_is_new()
    {
        var path = File("new.mp4", "new"u8.ToArray());
        var api = new Resumes();
        var check = await UploadsViewModel.CheckAsync(path, "c1", "u1", new UploadedFiles(null), api);
        Assert.Equal(FileCheckState.New, check.State);
        Assert.NotNull(check.Fingerprint);
        Assert.Empty(api.Asked);
    }

    [Theory]
    [InlineData("completed", FileCheckState.Uploaded)]
    [InlineData("grant", FileCheckState.Unfinished)]
    [InlineData("gone", FileCheckState.New)]
    public async Task The_server_says_whether_the_earlier_video_is_finished_unfinished_or_gone(string kind, FileCheckState expected)
    {
        var (path, ledger) = Uploaded();
        var api = new Resumes { Kind = kind };

        var check = await UploadsViewModel.CheckAsync(path, "c1", "u1", ledger, api);

        check = check.Apply(ledger, "c1", "u1");
        Assert.Equal(expected, check.State);
        Assert.Equal(new[] { "c1/v1" }, api.Asked);
        Assert.Equal(expected == FileCheckState.New ? null : "v1", check.VideoId);
        // A gone video's file is new from now on
        Assert.Equal(kind == "gone", ledger.Find(check.Fingerprint!.ClaimKey("c1", "u1")) == null);
    }

    [Fact]
    public async Task A_gone_result_cannot_forget_a_replacement_video()
    {
        var (path, ledger) = Uploaded();
        var check = await UploadsViewModel.CheckAsync(path, "c1", "u1", ledger, new Resumes { Kind = "gone" });
        var key = check.Fingerprint!.ClaimKey("c1", "u1");
        ledger.Pending("up2", key, "c1", path);
        ledger.Done("up2", "v2", DateTimeOffset.UtcNow);

        var applied = check.Apply(ledger, "c1", "u1");
        Assert.Equal(FileCheckState.Uploaded, applied.State);
        Assert.Equal("v2", applied.VideoId);
        Assert.Equal("v2", ledger.Find(key)?.VideoId);
    }

    [Fact]
    public async Task Another_channel_or_uploader_has_not_uploaded_the_file()
    {
        var (path, ledger) = Uploaded();
        Assert.Equal(FileCheckState.New, (await UploadsViewModel.CheckAsync(path, "c2", "u1", ledger, new Resumes())).State);
        Assert.Equal(FileCheckState.New, (await UploadsViewModel.CheckAsync(path, "c1", "u2", ledger, new Resumes())).State);
    }

    [Fact]
    public async Task A_file_changed_since_is_new()
    {
        var (path, ledger) = Uploaded();
        System.IO.File.WriteAllText(path, "edited");
        Assert.Equal(FileCheckState.New, (await UploadsViewModel.CheckAsync(path, "c1", "u1", ledger, new Resumes())).State);
    }

    [Fact]
    public async Task Without_an_answer_the_record_is_believed_and_the_file_is_not_sent_twice()
    {
        var (path, ledger) = Uploaded();
        Assert.Equal(FileCheckState.Uploaded, (await UploadsViewModel.CheckAsync(path, "c1", "u1", ledger, null)).State);
        var down = new Resumes { Throws = new HttpRequestException("offline") };
        Assert.Equal(FileCheckState.Uploaded, (await UploadsViewModel.CheckAsync(path, "c1", "u1", ledger, down)).State);
        Assert.NotNull(ledger.Find(FileFingerprint.Compute(path).ClaimKey("c1", "u1")));
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_is_unknown()
    {
        var check = await UploadsViewModel.CheckAsync(Path.Combine(_dir, "missing.mp4"), "c1", "u1", new UploadedFiles(null), new Resumes());
        Assert.Equal(FileCheckState.Unknown, check.State);
    }
}
