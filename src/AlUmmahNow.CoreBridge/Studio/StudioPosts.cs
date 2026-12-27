using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>A community post's kind (shared-types PostType).</summary>
    public enum PostKind { Text, Image, Poll, Quiz, Video, Gif, Article, Cards, Link }

    public enum PostState { Published, Scheduled }

    /// <summary>Who sees a post: everyone or subscribers. Members is no longer offered: an older post stored with it is seen by the channel's team only.</summary>
    public enum PostAudience { Public, Subscribers, Members }

    /// <summary>An image, cover or preview stored by the API (post-schema PostMedia).</summary>
    public sealed class PostMedia
    {
        public string Url { get; set; } = "";
        public string? Alt { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }

        internal static PostMedia? Read(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var m) && m.ValueKind == JsonValueKind.Object && J.Str(m, "url") is { Length: > 0 } url
                ? new PostMedia { Url = url, Alt = J.Str(m, "alt"), Width = (int?)J.LongOrNull(m, "width"), Height = (int?)J.LongOrNull(m, "height") }
                : null;

        internal void Write(Utf8JsonWriter w)
        {
            w.WriteStartObject();
            w.WriteString("url", Url);
            if (Alt != null) w.WriteString("alt", Alt); else w.WriteNull("alt");
            if (Width is int width) w.WriteNumber("width", width); else w.WriteNull("width");
            if (Height is int height) w.WriteNumber("height", height); else w.WriteNull("height");
            w.WriteEndObject();
        }
    }

    /// <summary>An uploaded post image (POST /api/community/media/upload/images).</summary>
    public sealed class PostImage
    {
        public string Url { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public string? Caption { get; set; }
        public string MimeType { get; set; } = "image/jpeg";
        public long Size { get; set; }

        internal static PostImage Read(JsonElement e) => new PostImage
        {
            Url = J.Str(e, "url") ?? "",
            Width = (int)J.Long(e, "width"),
            Height = (int)J.Long(e, "height"),
            Caption = J.Str(e, "caption"),
            MimeType = J.Str(e, "mimeType") ?? "image/jpeg",
            Size = J.Long(e, "size"),
        };
    }

    public sealed class PostGif
    {
        public string Url { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public double Duration { get; set; }

        internal static PostGif? Read(JsonElement e, string name) =>
            e.TryGetProperty(name, out var g) && g.ValueKind == JsonValueKind.Object
                ? new PostGif { Url = J.Str(g, "url") ?? "", Width = (int)J.Long(g, "width"), Height = (int)J.Long(g, "height"), Duration = J.Num(g, "duration") }
                : null;
    }

    public sealed class PostChoice
    {
        public string Id { get; set; } = "";
        public string Text { get; set; } = "";
        public long Votes { get; set; }
        public double Percentage { get; set; }
    }

    public sealed class PostPoll
    {
        public string Question { get; set; } = "";
        public IReadOnlyList<PostChoice> Options { get; set; } = Array.Empty<PostChoice>();
        public bool MultipleChoice { get; set; }
        public long TotalVotes { get; set; }
        public DateTimeOffset? VotingEndsAt { get; set; }
    }

    public sealed class PostQuiz
    {
        public string Question { get; set; } = "";
        public IReadOnlyList<PostChoice> Options { get; set; } = Array.Empty<PostChoice>();
        public string CorrectOptionId { get; set; } = "";
        public string? Explanation { get; set; }
        public long TotalAttempts { get; set; }
        public long CorrectAttempts { get; set; }
    }

    public sealed class PostArticle
    {
        public string Title { get; set; } = "";
        public string? Excerpt { get; set; }

        /// <summary>The markdown body; null for a CMS article's link-only mirror (edited in the CMS).</summary>
        public string? Body { get; set; }

        public PostMedia? Cover { get; set; }
    }

    public sealed class PostLink
    {
        public string Url { get; set; } = "";
        public string? Title { get; set; }
        public string? Description { get; set; }
        public string? SiteName { get; set; }
        public PostMedia? Image { get; set; }
    }

    public sealed class PostSlide
    {
        public string Id { get; set; } = "";
        public PostMedia? Image { get; set; }
        public string? Heading { get; set; }
        public string? Body { get; set; }
        public string Position { get; set; } = "bottom";
    }

    /// <summary>A channel's community post as Content → Posts lists it.</summary>
    public sealed class StudioPost
    {
        public string Id { get; set; } = "";
        public string ChannelId { get; set; } = "";
        public PostKind Kind { get; set; }
        public string Content { get; set; } = "";
        public PostState State { get; set; }
        public PostAudience Audience { get; set; }
        public bool CommentsEnabled { get; set; } = true;
        public string Locale { get; set; } = "en";
        public DateTimeOffset? CreatedAt { get; set; }
        public DateTimeOffset? ScheduledAt { get; set; }
        public long Likes { get; set; }
        public long Comments { get; set; }
        public long Views { get; set; }
        public IReadOnlyList<PostImage> Images { get; set; } = Array.Empty<PostImage>();
        public string? VideoId { get; set; }
        public PostGif? Gif { get; set; }
        public PostPoll? Poll { get; set; }
        public PostQuiz? Quiz { get; set; }
        public PostArticle? Article { get; set; }
        public PostLink? Link { get; set; }
        public string? Title { get; set; }
        public IReadOnlyList<PostSlide> Slides { get; set; } = Array.Empty<PostSlide>();

        public bool Pinned { get; set; }

        /// <summary>Image, poll, quiz and GIF content can't change after publishing (the API's update takes their text only).</summary>
        public bool IsContentLocked => Kind is PostKind.Image or PostKind.Poll or PostKind.Quiz or PostKind.Gif || IsCmsArticle;

        /// <summary>A CMS article's mirror (no body here): edited in the CMS.</summary>
        public bool IsCmsArticle => Kind == PostKind.Article && Article?.Body == null;

        /// <summary>The line a list shows: the text, or the poll or quiz question, or the article or cards title.</summary>
        public string Summary =>
            Kind == PostKind.Poll && Poll != null ? Poll.Question
            : Kind == PostKind.Quiz && Quiz != null ? Quiz.Question
            : Kind == PostKind.Article && Article != null ? Article.Title
            : Kind == PostKind.Cards && !string.IsNullOrWhiteSpace(Title) ? Title!
            : Kind == PostKind.Link && string.IsNullOrWhiteSpace(Content) ? Link?.Title ?? Link?.Url ?? ""
            : Content;

        internal static StudioPost Read(JsonElement p)
        {
            var post = new StudioPost
            {
                Id = J.Str(p, "id") ?? "",
                ChannelId = J.Str(p, "channelId") ?? "",
                Kind = StudioPosts.Parse(J.Str(p, "type"), PostKind.Text),
                Content = J.Str(p, "content") ?? "",
                State = J.Str(p, "status") == "scheduled" ? PostState.Scheduled : PostState.Published,
                Audience = StudioPosts.Parse(J.Str(p, "visibility"), PostAudience.Public),
                CommentsEnabled = J.BoolOr(p, "commentsEnabled", true),
                Locale = J.Str(p, "locale") == "ar" ? "ar" : "en",
                CreatedAt = J.Date(p, "createdAt"),
                ScheduledAt = J.Date(p, "scheduledAt"),
                Likes = J.Long(p, "likes"),
                Comments = J.Long(p, "comments"),
                Views = J.Long(p, "views"),
                Images = J.Array(p, "images").Select(PostImage.Read).Where(i => i.Url.Length > 0).ToList(),
                VideoId = J.Str(p, "videoId"),
                Gif = PostGif.Read(p, "gif"),
                Title = J.Str(p, "title"),
                Pinned = J.Bool(p, "pinned"),
            };
            if (p.TryGetProperty("poll", out var poll) && poll.ValueKind == JsonValueKind.Object)
            {
                post.Poll = new PostPoll
                {
                    Question = J.Str(poll, "question") ?? "",
                    Options = Choices(poll),
                    MultipleChoice = J.Bool(poll, "multipleChoice"),
                    TotalVotes = J.Long(poll, "totalVotes"),
                    VotingEndsAt = J.Date(poll, "votingEndsAt"),
                };
            }
            if (p.TryGetProperty("quiz", out var quiz) && quiz.ValueKind == JsonValueKind.Object)
            {
                post.Quiz = new PostQuiz
                {
                    Question = J.Str(quiz, "question") ?? "",
                    Options = Choices(quiz),
                    CorrectOptionId = J.Str(quiz, "correctOptionId") ?? "",
                    Explanation = J.Str(quiz, "explanation"),
                    TotalAttempts = J.Long(quiz, "totalAttempts"),
                    CorrectAttempts = J.Long(quiz, "correctAttempts"),
                };
            }
            if (p.TryGetProperty("article", out var a) && a.ValueKind == JsonValueKind.Object)
            {
                post.Article = new PostArticle { Title = J.Str(a, "title") ?? "", Excerpt = J.Str(a, "excerpt"), Body = J.Str(a, "body"), Cover = PostMedia.Read(a, "cover") };
            }
            if (p.TryGetProperty("link", out var l) && l.ValueKind == JsonValueKind.Object)
            {
                post.Link = new PostLink { Url = J.Str(l, "url") ?? "", Title = J.Str(l, "title"), Description = J.Str(l, "description"), SiteName = J.Str(l, "siteName"), Image = PostMedia.Read(l, "image") };
            }
            post.Slides = J.Array(p, "slides").Select(s => new PostSlide
            {
                Id = J.Str(s, "id") ?? "",
                Image = PostMedia.Read(s, "image"),
                Heading = J.Str(s, "heading"),
                Body = J.Str(s, "body"),
                Position = J.Str(s, "position") ?? "bottom",
            }).ToList();
            return post;
        }

        private static IReadOnlyList<PostChoice> Choices(JsonElement e) => J.Array(e, "options").Select(o => new PostChoice
        {
            Id = J.Str(o, "id") ?? "",
            Text = J.Str(o, "text") ?? "",
            Votes = J.Long(o, "votes"),
            Percentage = J.Num(o, "percentage"),
        }).ToList();
    }

    public sealed class StudioPostPage
    {
        public IReadOnlyList<StudioPost> Items { get; set; } = Array.Empty<StudioPost>();
        public bool HasMore { get; set; }
    }

    /// <summary>A new post (POST …/posts), or the changes to one (PUT …/posts/:id): only set fields are sent.</summary>
    public sealed class PostDraft
    {
        public PostKind Kind { get; set; }
        public PostAudience Audience { get; set; }
        public bool CommentsEnabled { get; set; } = true;
        public string? Locale { get; set; }
        public DateTimeOffset? ScheduledAt { get; set; }
        public bool PublishNow { get; set; }
        public string? Content { get; set; }
        public IList<PostImage> Images { get; } = new List<PostImage>();
        public string? VideoId { get; set; }
        public PostGif? Gif { get; set; }
        public PostPoll? Poll { get; set; }
        public PostQuiz? Quiz { get; set; }
        public PostArticle? Article { get; set; }
        public PostLink? Link { get; set; }

        /// <summary>Cards: the title and the cards with an image (edit only; new cards are designed cards).</summary>
        public string? Title { get; set; }

        public IList<PostSlide>? Slides { get; set; }
    }

    /// <summary>A link post's preview (POST /api/community/media/link-preview).</summary>
    public sealed class LinkPreview
    {
        public string Url { get; set; } = "";
        public string? Title { get; set; }
        public string? Description { get; set; }
        public string? SiteName { get; set; }
        public PostMedia? Image { get; set; }
    }

    /// <summary>A file chosen on this computer for a post.</summary>
    public sealed class PostFile
    {
        public PostFile(string name, string mimeType, byte[] data)
            : this(name, mimeType, data, data.LongLength)
        {
        }

        /// <param name="size">The file's size; a file over every limit is not read (<paramref name="data"/> empty).</param>
        public PostFile(string name, string mimeType, byte[] data, long size)
        {
            Name = name;
            MimeType = mimeType;
            Data = data;
            Size = size;
        }

        public string Name { get; }
        public string MimeType { get; }
        public byte[] Data { get; }
        public long Size { get; }
    }

    /// <summary>Content → Posts (web PostsTab, PostForm), with the channelId header.</summary>
    public interface IStudioPostsApi
    {
        /// <summary>GET /api/community/channels/:id/posts?status&amp;page&amp;limit</summary>
        Task<StudioPostPage> ListAsync(string channelId, PostState status, int page, int limit = 50, CancellationToken cancellationToken = default);

        /// <summary>POST /api/community/channels/:id/posts</summary>
        Task<StudioPost> CreateAsync(string channelId, PostDraft draft, CancellationToken cancellationToken = default);

        /// <summary>PUT /api/community/channels/:id/posts/:postId</summary>
        Task UpdateAsync(string channelId, string postId, PostDraft changes, CancellationToken cancellationToken = default);

        /// <summary>DELETE …/posts/:postId: a 30-day soft delete, undone by <see cref="RestoreAsync"/>.</summary>
        Task DeleteAsync(string channelId, string postId, CancellationToken cancellationToken = default);

        /// <summary>POST …/posts/:postId/restore</summary>
        Task RestoreAsync(string channelId, string postId, CancellationToken cancellationToken = default);

        /// <summary>POST /api/community/media/upload/images (up to 10).</summary>
        Task<IReadOnlyList<PostImage>> UploadImagesAsync(string channelId, IReadOnlyList<PostFile> files, CancellationToken cancellationToken = default);

        /// <summary>POST /api/community/media/upload/gif</summary>
        Task<PostGif> UploadGifAsync(string channelId, PostFile file, CancellationToken cancellationToken = default);

        /// <summary>POST /api/community/media/link-preview; null when the page gives none (422).</summary>
        Task<LinkPreview?> LinkPreviewAsync(string channelId, string url, CancellationToken cancellationToken = default);
    }

    public static class StudioPosts
    {
        /// <summary>Limits the web composer and the API share.</summary>
        public const int MaxText = 5000, MaxImages = 10, MaxPollOptions = 5, MaxQuizOptions = 4, MaxPollOptionChars = 65,
            MaxQuizOptionChars = 80, MaxExplanation = 500;

        public const long MaxImageBytes = 5L * 1024 * 1024, MaxGifBytes = 10L * 1024 * 1024;

        /// <summary>A scheduled post goes out at least 5 minutes and at most a year ahead.</summary>
        public static readonly TimeSpan ScheduleLead = TimeSpan.FromMinutes(5), ScheduleLongest = TimeSpan.FromDays(365);

        /// <summary>The kinds a new post can be (web PostTypeSelector, in order).</summary>
        public static readonly IReadOnlyList<PostKind> Kinds = new[]
        {
            PostKind.Text, PostKind.Image, PostKind.Poll, PostKind.Quiz, PostKind.Video, PostKind.Gif, PostKind.Article, PostKind.Cards, PostKind.Link,
        };

        /// <summary>The list's type filter (web PostsTab TYPE_OPTIONS).</summary>
        public static readonly IReadOnlyList<PostKind> FilterKinds = new[] { PostKind.Text, PostKind.Image, PostKind.Poll, PostKind.Quiz, PostKind.Video, PostKind.Gif };

        public static string Key(PostKind kind) => kind.ToString().ToLowerInvariant();

        public static string Key(PostAudience audience) => audience.ToString().ToLowerInvariant();

        /// <summary>The audiences to choose from: everyone and subscribers, and for an older members post its own state too.</summary>
        public static IReadOnlyList<PostAudience> Audiences(StudioPost? editing) => editing?.Audience == PostAudience.Members
            ? new[] { PostAudience.Members, PostAudience.Public, PostAudience.Subscribers }
            : new[] { PostAudience.Public, PostAudience.Subscribers };

        /// <summary>The audience's text key (web PostForm).</summary>
        public static string LabelKey(PostAudience audience) => "studio.postForm." + (audience == PostAudience.Members ? "teamOnly" : Key(audience));

        internal static T Parse<T>(string? value, T fallback) where T : struct =>
            value != null && Enum.TryParse<T>(value, true, out var parsed) ? parsed : fallback;

        /// <summary>The JSON body of a create (<paramref name="create"/>) or an update.</summary>
        public static string Body(PostDraft d, bool create)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                if (create) w.WriteString("type", Key(d.Kind));
                if (d.Audience != PostAudience.Members) w.WriteString("visibility", Key(d.Audience));
                w.WriteBoolean("commentsEnabled", d.CommentsEnabled);
                if (d.Locale != null) w.WriteString("locale", d.Locale);
                if (d.ScheduledAt is DateTimeOffset at) w.WriteString("scheduledAt", at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
                if (d.PublishNow) w.WriteBoolean("publishNow", true);
                if (d.Content != null) w.WriteString("content", d.Content);
                if (create && d.Kind == PostKind.Image)
                {
                    w.WriteStartArray("images");
                    foreach (var i in d.Images)
                    {
                        w.WriteStartObject();
                        w.WriteString("url", i.Url);
                        w.WriteNumber("width", i.Width);
                        w.WriteNumber("height", i.Height);
                        if (!string.IsNullOrWhiteSpace(i.Caption)) w.WriteString("caption", i.Caption!.Trim());
                        w.WriteString("mimeType", i.MimeType);
                        w.WriteNumber("size", i.Size);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                if (create && d.VideoId != null) w.WriteString("videoId", d.VideoId);
                if (create && d.Gif is { } gif)
                {
                    w.WriteStartObject("gif");
                    w.WriteString("url", gif.Url);
                    w.WriteNumber("width", gif.Width);
                    w.WriteNumber("height", gif.Height);
                    w.WriteNumber("duration", gif.Duration);
                    w.WriteEndObject();
                }
                if (create && d.Poll is { } poll)
                {
                    w.WriteStartObject("poll");
                    w.WriteString("question", poll.Question.Trim());
                    w.WriteStartArray("options");
                    foreach (var o in poll.Options)
                    {
                        w.WriteStartObject();
                        w.WriteString("text", o.Text.Trim());
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteBoolean("multipleChoice", poll.MultipleChoice);
                    if (poll.VotingEndsAt is DateTimeOffset ends) w.WriteString("votingEndsAt", ends.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
                    w.WriteEndObject();
                }
                if (create && d.Quiz is { } quiz)
                {
                    w.WriteStartObject("quiz");
                    w.WriteString("question", quiz.Question.Trim());
                    w.WriteStartArray("options");
                    foreach (var o in quiz.Options)
                    {
                        w.WriteStartObject();
                        w.WriteString("id", o.Id);
                        w.WriteString("text", o.Text.Trim());
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteString("correctOptionId", quiz.CorrectOptionId);
                    if (!string.IsNullOrWhiteSpace(quiz.Explanation)) w.WriteString("explanation", quiz.Explanation!.Trim());
                    w.WriteEndObject();
                }
                if (d.Article is { } a)
                {
                    w.WriteStartObject("article");
                    w.WriteString("title", a.Title.Trim());
                    if (string.IsNullOrWhiteSpace(a.Excerpt)) w.WriteNull("excerpt"); else w.WriteString("excerpt", a.Excerpt!.Trim());
                    w.WriteString("body", a.Body ?? "");
                    if (a.Cover is { } cover) { w.WritePropertyName("cover"); cover.Write(w); } else w.WriteNull("cover");
                    w.WriteEndObject();
                }
                if (d.Link is { } l)
                {
                    w.WriteStartObject("link");
                    w.WriteString("url", l.Url.Trim());
                    WriteText(w, "title", l.Title);
                    WriteText(w, "siteName", l.SiteName);
                    WriteText(w, "description", l.Description);
                    if (l.Image is { } image) { w.WritePropertyName("image"); image.Write(w); } else w.WriteNull("image");
                    w.WriteEndObject();
                }
                if (d.Title != null) w.WriteString("title", d.Title.Trim());
                if (d.Slides != null)
                {
                    w.WriteStartArray("slides");
                    foreach (var s in d.Slides.Where(s => s.Image != null))
                    {
                        w.WriteStartObject();
                        w.WriteString("id", s.Id);
                        w.WritePropertyName("image");
                        s.Image!.Write(w);
                        WriteText(w, "heading", s.Heading);
                        WriteText(w, "body", s.Body);
                        w.WriteString("position", s.Position);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void WriteText(Utf8JsonWriter w, string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) w.WriteNull(name);
            else w.WriteString(name, value!.Trim());
        }

        /// <summary>A link post's address: http or https, no spaces (web errorLink).</summary>
        public static bool IsWebAddress(string url) =>
            Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") && !url.Trim().Any(char.IsWhiteSpace);
    }

    public sealed class StudioPostsClient : IStudioPostsApi
    {
        private readonly StudioHttpClient _http;

        public StudioPostsClient(StudioHttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

        private static string Posts(string channelId) => "/api/community/channels/" + StudioHttpClient.Segment(channelId) + "/posts";

        private static string Post(string channelId, string postId) => Posts(channelId) + "/" + StudioHttpClient.Segment(postId);

        public async Task<StudioPostPage> ListAsync(string channelId, PostState status, int page, int limit = 50, CancellationToken cancellationToken = default)
        {
            var query = new Dictionary<string, string>
            {
                ["status"] = status == PostState.Scheduled ? "scheduled" : "published",
                ["page"] = Math.Max(1, page).ToString(CultureInfo.InvariantCulture),
                ["limit"] = Math.Max(1, Math.Min(50, limit)).ToString(CultureInfo.InvariantCulture),
            };
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Posts(channelId), channelId, null, query, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var hasMore = root.TryGetProperty("pagination", out var p) && J.Bool(p, "hasNext");
            // The published list also carries scheduled posts: each tab shows its own (as the web does).
            return new StudioPostPage
            {
                Items = J.Array(root, "posts").Select(StudioPost.Read).Where(x => x.Id.Length > 0 && x.State == status).ToList(),
                HasMore = hasMore,
            };
        }

        public async Task<StudioPost> CreateAsync(string channelId, PostDraft draft, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, Posts(channelId), channelId, StudioPosts.Body(draft, create: true), null, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            return root.TryGetProperty("post", out var post) ? StudioPost.Read(post) : StudioPost.Read(J.Result(root));
        }

        public async Task UpdateAsync(string channelId, string postId, PostDraft changes, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Put, Post(channelId, postId), channelId, StudioPosts.Body(changes, create: false), null, cancellationToken).ConfigureAwait(false)).Dispose();

        public async Task DeleteAsync(string channelId, string postId, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Delete, Post(channelId, postId), channelId, null, null, cancellationToken).ConfigureAwait(false)).Dispose();

        public async Task RestoreAsync(string channelId, string postId, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Post, Post(channelId, postId) + "/restore", channelId, null, null, cancellationToken).ConfigureAwait(false)).Dispose();

        public async Task<IReadOnlyList<PostImage>> UploadImagesAsync(string channelId, IReadOnlyList<PostFile> files, CancellationToken cancellationToken = default)
        {
            if (files.Count == 0 || files.Count > StudioPosts.MaxImages) throw new ArgumentOutOfRangeException(nameof(files), "1 to 10 images");
            var parts = files.Select(f => new StudioFormFile("images", f.Name, f.MimeType, f.Data)).ToList();
            using var doc = await _http.SendFormAsync("/api/community/media/upload/images", parts, null, channelId, cancellationToken).ConfigureAwait(false);
            return J.Array(doc.RootElement, "images").Select(PostImage.Read).ToList();
        }

        public async Task<PostGif> UploadGifAsync(string channelId, PostFile file, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendFormAsync("/api/community/media/upload/gif", new[] { new StudioFormFile("gif", file.Name, file.MimeType, file.Data) }, null, channelId, cancellationToken).ConfigureAwait(false);
            return PostGif.Read(doc.RootElement, "gif") ?? throw StudioApiException.FromServer("No GIF in the answer", 500, null);
        }

        public async Task<LinkPreview?> LinkPreviewAsync(string channelId, string url, CancellationToken cancellationToken = default)
        {
            try
            {
                using var stream = new MemoryStream();
                using (var w = new Utf8JsonWriter(stream))
                {
                    w.WriteStartObject();
                    w.WriteString("url", url.Trim());
                    w.WriteEndObject();
                }
                using var doc = await _http.SendJsonAsync(HttpMethod.Post, "/api/community/media/link-preview", channelId, Encoding.UTF8.GetString(stream.ToArray()), null, cancellationToken).ConfigureAwait(false);
                if (!doc.RootElement.TryGetProperty("preview", out var p) || p.ValueKind != JsonValueKind.Object) return null;
                return new LinkPreview { Url = J.Str(p, "url") ?? url, Title = J.Str(p, "title"), Description = J.Str(p, "description"), SiteName = J.Str(p, "siteName"), Image = PostMedia.Read(p, "image") };
            }
            catch (StudioApiException ex) when (ex.Status == 422)
            {
                return null;
            }
        }
    }
}
