#if DEMO_HOOKS
using System.Globalization;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Canned community posts for CI frames (AUN_DEMO=1): every type, published and scheduled, in the frame's language.
/// Creating, editing, deleting, restoring and uploading happen in memory; an upload is written to a temporary file
/// so its preview shows. Nothing is sent to a server.
/// </summary>
public sealed class DemoStudioPosts : IStudioPostsApi
{
    private readonly object _gate = new();
    private readonly List<StudioPost> _posts;
    private readonly HashSet<string> _deleted = new();
    private readonly Func<DateTimeOffset> _now;
    private int _seq;

    public DemoStudioPosts(string language = "en", Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow);
        var ar = language == "ar";
        var t = _now();
        var logo = new PostMedia { Url = Write("demo-post-logo.png", DemoStudioServices.LogoBytes()), Alt = ar ? "شعار قناة النور" : "Noor Channel's lantern", Width = 512, Height = 512 };
        _posts = new List<StudioPost>
        {
            new()
            {
                Id = "post-1", Kind = PostKind.Text, Pinned = true, CreatedAt = t.AddHours(-3), Views = 1840, Likes = 212, Comments = 37, Locale = ar ? "ar" : "en",
                Content = ar ? "تذكير الجمعة: اقرؤوا سورة الكهف اليوم، وأكثروا من الصلاة على النبي ﷺ." : "Jumu'ah reminder: read Surat al-Kahf today and send abundant blessings upon the Prophet ﷺ.",
            },
            new()
            {
                Id = "post-2", Kind = PostKind.Poll, CreatedAt = t.AddDays(-1), Views = 960, Likes = 48, Comments = 12, Locale = ar ? "ar" : "en",
                Content = ar ? "ما موضوع الحلقة القادمة؟" : "Which topic should the next halaqa cover?",
                Poll = new PostPoll
                {
                    Question = ar ? "ما موضوع الحلقة القادمة؟" : "Which topic should the next halaqa cover?",
                    Options = new[]
                    {
                        new PostChoice { Id = "opt-1", Text = ar ? "آداب طلب العلم" : "Etiquette of seeking knowledge", Votes = 120 },
                        new PostChoice { Id = "opt-2", Text = ar ? "سيرة الصحابة" : "Lives of the Companions", Votes = 86 },
                    },
                    TotalVotes = 206, VotingEndsAt = t.AddDays(2),
                },
            },
            new()
            {
                Id = "post-3", Kind = PostKind.Image, CreatedAt = t.AddDays(-2), Views = 2310, Likes = 301, Comments = 22, Locale = ar ? "ar" : "en",
                Content = ar ? "صور من ليلة الأمس في المسجد." : "Photos from last night at the masjid.",
                Images = new[] { new PostImage { Url = logo.Url, Width = 512, Height = 512, MimeType = "image/png", Size = 40_000 } },
            },
            new()
            {
                Id = "post-4", Kind = PostKind.Quiz, CreatedAt = t.AddDays(-4), Views = 1205, Likes = 64, Comments = 9, Locale = ar ? "ar" : "en",
                Content = ar ? "كم عدد آيات سورة الكهف؟" : "How many verses are in Surat al-Kahf?",
                Quiz = new PostQuiz
                {
                    Question = ar ? "كم عدد آيات سورة الكهف؟" : "How many verses are in Surat al-Kahf?",
                    Options = new[] { new PostChoice { Id = "opt-1", Text = ar ? "١١٠" : "110" }, new PostChoice { Id = "opt-2", Text = ar ? "٩٨" : "98" } },
                    CorrectOptionId = "opt-1",
                },
            },
            new()
            {
                Id = "post-5", Kind = PostKind.Article, CreatedAt = t.AddDays(-6), Views = 3022, Likes = 188, Comments = 41, Locale = ar ? "ar" : "en",
                Content = ar ? "خلاصة مرئي الأسبوع." : "This week's video, in brief.",
                Article = new PostArticle
                {
                    Title = ar ? "آداب طلب العلم" : "The etiquette of seeking knowledge",
                    Excerpt = ar ? "خلاصة مرئي الأسبوع." : "This week's video, in brief.",
                    Body = ar ? "## النية\n\nأول ما يبدأ به طالب العلم تصحيح النية.\n\n## الصبر\n\nالعلم لا يُنال إلا بالصبر." : "## Intention\n\nA student of knowledge begins by setting the intention right.\n\n## Patience\n\nKnowledge is reached only with patience.",
                    Cover = logo,
                },
            },
            new()
            {
                Id = "post-6", Kind = PostKind.Link, CreatedAt = t.AddDays(-8), Views = 540, Likes = 19, Comments = 3, Locale = ar ? "ar" : "en",
                Content = ar ? "جدول البث المباشر في رمضان." : "Our Ramadan live stream schedule.",
                Link = new PostLink { Url = "https://example.org/ramadan", Title = ar ? "البث المباشر في رمضان" : "Ramadan live streams", SiteName = "example.org", Description = ar ? "المواعيد والأماكن." : "Times and places." },
            },
            new()
            {
                Id = "post-7", Kind = PostKind.Video, CreatedAt = t.AddDays(-10), Views = 4410, Likes = 356, Comments = 58, Locale = ar ? "ar" : "en",
                VideoId = "demo-v1", Content = ar ? "الحلقة الجديدة متاحة الآن." : "The new episode is out now.",
            },
            new()
            {
                Id = "post-8", Kind = PostKind.Cards, CreatedAt = t.AddDays(-12), Views = 2760, Likes = 240, Comments = 17, Locale = ar ? "ar" : "en",
                Title = ar ? "خمس سنن ليوم الجمعة" : "Five sunnahs of Jumu'ah",
                Slides = new[]
                {
                    new PostSlide { Id = "card-1", Image = logo, Heading = ar ? "الاغتسال" : "Take a bath", Body = ar ? "قبل الذهاب إلى الصلاة." : "Before going to the prayer.", Position = "bottom" },
                    new PostSlide { Id = "card-2", Image = logo, Heading = ar ? "التبكير" : "Go early", Body = ar ? "إلى المسجد." : "To the masjid.", Position = "top" },
                },
            },
            new()
            {
                Id = "post-9", Kind = PostKind.Text, State = PostState.Scheduled, CreatedAt = t.AddHours(-1), ScheduledAt = Hour(t.AddDays(2)), Locale = ar ? "ar" : "en",
                Content = ar ? "بث الليلة المباشر بعد صلاة العشاء بإذن الله." : "Tonight's live stream is after Isha, in sha Allah.",
            },
            new()
            {
                Id = "post-10", Kind = PostKind.Gif, State = PostState.Scheduled, CreatedAt = t.AddHours(-2), ScheduledAt = Hour(t.AddDays(5)), Locale = ar ? "ar" : "en",
                Content = ar ? "عيد مبارك!" : "Eid Mubarak!",
                Gif = new PostGif { Url = logo.Url, Width = 512, Height = 512 },
            },
        };
    }

    private static DateTimeOffset Hour(DateTimeOffset at) => new(at.Year, at.Month, at.Day, at.Hour, 0, 0, at.Offset);

    public IReadOnlyList<StudioPost> Posts
    {
        get
        {
            lock (_gate) return _posts.ToList();
        }
    }

    public IReadOnlyList<string> Deleted
    {
        get
        {
            lock (_gate) return _deleted.ToList();
        }
    }

    /// <summary>A post's last update body (tests).</summary>
    public PostDraft? LastUpdate { get; private set; }

    /// <summary>Uploads fail with this status (tests: 413).</summary>
    public int? FailUploads { get; set; }

    public Task<StudioPostPage> ListAsync(string channelId, PostState status, int page, int limit = 50, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var all = _posts.Where(p => p.State == status && !_deleted.Contains(p.Id)).ToList();
            var items = all.Skip((Math.Max(1, page) - 1) * limit).Take(limit).ToList();
            return Task.FromResult(new StudioPostPage { Items = items, HasMore = page * limit < all.Count });
        }
    }

    public Task<StudioPost> CreateAsync(string channelId, PostDraft draft, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var post = new StudioPost
            {
                Id = "post-new-" + (++_seq).ToString(CultureInfo.InvariantCulture), ChannelId = channelId, Kind = draft.Kind, Content = draft.Content ?? "",
                State = draft.ScheduledAt != null ? PostState.Scheduled : PostState.Published, ScheduledAt = draft.ScheduledAt, CreatedAt = _now(),
                Audience = draft.Audience, CommentsEnabled = draft.CommentsEnabled, Locale = draft.Locale ?? "en", Images = draft.Images.ToList(), VideoId = draft.VideoId,
                Gif = draft.Gif, Poll = draft.Poll, Quiz = draft.Quiz, Article = draft.Article, Link = draft.Link,
            };
            _posts.Insert(0, post);
            return Task.FromResult(post);
        }
    }

    public Task UpdateAsync(string channelId, string postId, PostDraft changes, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            LastUpdate = changes;
            var post = _posts.FirstOrDefault(p => p.Id == postId) ?? throw StudioApiException.FromServer("Post not found", 404, "not_found");
            post.Audience = changes.Audience;
            post.CommentsEnabled = changes.CommentsEnabled;
            if (changes.Locale != null) post.Locale = changes.Locale;
            if (changes.Content != null) post.Content = changes.Content;
            if (changes.Article != null) post.Article = changes.Article;
            if (changes.Link != null) post.Link = changes.Link;
            if (changes.Title != null) post.Title = changes.Title;
            if (changes.Slides != null) post.Slides = changes.Slides.ToList();
            if (changes.ScheduledAt != null) post.ScheduledAt = changes.ScheduledAt;
            if (changes.PublishNow)
            {
                post.State = PostState.Published;
                post.ScheduledAt = null;
                post.CreatedAt = _now();
            }
            return Task.CompletedTask;
        }
    }

    public Task DeleteAsync(string channelId, string postId, CancellationToken cancellationToken = default)
    {
        lock (_gate) _deleted.Add(postId);
        return Task.CompletedTask;
    }

    public Task RestoreAsync(string channelId, string postId, CancellationToken cancellationToken = default)
    {
        lock (_gate) _deleted.Remove(postId);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PostImage>> UploadImagesAsync(string channelId, IReadOnlyList<PostFile> files, CancellationToken cancellationToken = default)
    {
        if (FailUploads is int status) throw StudioApiException.FromServer("upload refused", status, status == 413 ? "file_too_large" : null);
        IReadOnlyList<PostImage> images = files.Select(f => new PostImage { Url = Write(f.Name, f.Data), Width = 1200, Height = 800, MimeType = f.MimeType, Size = f.Data.LongLength }).ToList();
        return Task.FromResult(images);
    }

    public Task<PostGif> UploadGifAsync(string channelId, PostFile file, CancellationToken cancellationToken = default)
    {
        if (FailUploads is int status) throw StudioApiException.FromServer("upload refused", status, status == 413 ? "file_too_large" : null);
        return Task.FromResult(new PostGif { Url = Write(file.Name, file.Data), Width = 480, Height = 270, Duration = 2.5 });
    }

    public Task<LinkPreview?> LinkPreviewAsync(string channelId, string url, CancellationToken cancellationToken = default) =>
        Task.FromResult<LinkPreview?>(url.Contains("fail") ? null : new LinkPreview
        {
            Url = url, Title = "Ramadan live streams", SiteName = new Uri(url).Host, Description = "Times for this year's live streams.",
        });

    /// <summary>An upload's bytes as a temporary file, so its preview shows (file: addresses load from disk).</summary>
    private static string Write(string name, byte[] data)
    {
        var dir = Path.Combine(Path.GetTempPath(), "aun-demo-posts");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Guid.NewGuid().ToString("N") + Path.GetExtension(name));
        File.WriteAllBytes(path, data);
        return new Uri(path).AbsoluteUri;
    }
}
#endif
