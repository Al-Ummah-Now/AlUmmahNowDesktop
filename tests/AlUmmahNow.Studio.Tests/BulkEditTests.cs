using System.Text.Json;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Web Studio's bulk edit: the rename engine, the panel's form, batches with one operation, Stop, retry and the 24-hour Undo.</summary>
public sealed class BulkEditTests
{
    private static BulkRename.Subject Subject(string id, string en, string? ar = null, string? filename = null)
    {
        var title = new Dictionary<string, string> { ["en"] = en };
        if (ar != null) title["ar"] = ar;
        return new BulkRename.Subject(id, title, filename);
    }

    [Fact]
    public void PatternNumbersTheIncludedRowsInOrder()
    {
        var s = new BulkRename.Settings { Start = 3, Step = 2, Pad = 2 };
        s.Rules["en"].Pattern = "Part {n} – {title}";
        var rows = BulkRename.Preview(new[] { Subject("a", "Intro"), Subject("b", "Next") }, s);
        Assert.Equal(new[] { "Part 03 – Intro", "Part 05 – Next" }, rows.Select(r => r.After));
        Assert.All(rows, r => Assert.True(r.Applies));
        Assert.Equal("Part 03 – Intro", BulkRename.Titles(rows)["a"]["en"]);
    }

    [Fact]
    public void ArabicDigitsOnlyInArabicTitles()
    {
        var s = new BulkRename.Settings { Languages = { "ar" } };
        s.Rules["en"].Pattern = "{n}. {title}";
        s.Rules["ar"].Pattern = "{n}. {title}";
        var rows = BulkRename.Preview(new[] { Subject("a", "One", "الأول") }, s);
        Assert.Equal("1. One", rows.Single(r => r.Language == "en").After);
        Assert.Equal("١. الأول", rows.Single(r => r.Language == "ar").After);
        s.ArabicIndicDigits = false;
        Assert.Equal("1. الأول", BulkRename.Preview(new[] { Subject("a", "One", "الأول") }, s).Single(r => r.Language == "ar").After);
        Assert.Equal("-٠٥", BulkRename.Number(0, -5, 1, 2, arabicIndic: true));
    }

    [Fact]
    public void AnEmptyTokenTakesItsSeparatorWithIt()
    {
        var s = new BulkRename.Settings();
        s.Rules["en"].Pattern = "{title} – {filename}";
        var row = Assert.Single(BulkRename.Preview(new[] { Subject("a", "Friday talk") }, s));
        Assert.Equal("Friday talk", row.After);
        Assert.Equal("Episode 2", BulkRename.RenameOne(Subject("b", "x", filename: "Episode 2.mp4"), "en", new BulkRename.Rule { Pattern = "{filename}" }, 0, s));
    }

    [Fact]
    public void DuplicatesEmptyAndTooLongAreProblems()
    {
        var s = new BulkRename.Settings();
        s.Rules["en"].Pattern = "Same";
        var rows = BulkRename.Preview(new[] { Subject("a", "One"), Subject("b", "Two") }, s);
        Assert.All(rows, r => Assert.Contains(BulkRename.Problem.Duplicate, r.Problems));
        // A duplicate is a warning; it still applies
        Assert.All(rows, r => Assert.True(r.Applies));

        s.Rules["en"].Pattern = new string('x', VideoTitle.Max + 1);
        Assert.All(BulkRename.Preview(new[] { Subject("a", "One") }, s), r => Assert.True(r.Blocked));
        s.Rules["en"].Mode = BulkRename.Mode.Replace;
        s.Rules["en"].Find = "One";
        s.Rules["en"].Replace = "";
        var empty = Assert.Single(BulkRename.Preview(new[] { Subject("a", "One") }, s));
        Assert.Contains(BulkRename.Problem.Empty, empty.Problems);
        Assert.Empty(BulkRename.Titles(new[] { empty }));
    }

    [Theory]
    [InlineData(101)]
    [InlineData(VideoTitle.Max)]
    public void ALongTitleIsRenamedWhole(int length)
    {
        var s = new BulkRename.Settings { Languages = { "ar" } };
        s.Rules["en"].Pattern = new string('x', length);
        s.Rules["ar"].Pattern = new string('ع', length);
        var rows = BulkRename.Preview(new[] { Subject("a", "One", "الأول") }, s);
        Assert.All(rows, r => Assert.True(r.Applies));
        Assert.All(rows, r => Assert.DoesNotContain(BulkRename.Problem.TooLong, r.Problems));
        var titles = BulkRename.Titles(rows)["a"];
        Assert.Equal(new string('x', length), titles["en"]);
        Assert.Equal(new string('ع', length), titles["ar"]);
    }

    [Fact]
    public void NoTitleInALanguageIsSkippedButKeepsItsNumber()
    {
        var s = new BulkRename.Settings { Languages = { "ar" } };
        s.Rules["ar"].Pattern = "{n} {title}";
        s.Rules["en"].Pattern = "{n} {title}";
        var rows = BulkRename.Preview(new[] { Subject("a", "One"), Subject("b", "Two", "اثنان") }, s);
        var skipped = rows.Single(r => r.Id == "a" && r.Language == "ar");
        Assert.True(skipped.SkippedNoTitle);
        Assert.Equal("٢ اثنان", rows.Single(r => r.Id == "b" && r.Language == "ar").After);
        Assert.Equal(1, BulkRename.Summary(rows).Skipped);
    }

    [Fact]
    public void ExcludedVideosAreLeftAndNotNumbered()
    {
        var s = new BulkRename.Settings();
        s.Rules["en"].Pattern = "#{n}";
        s.Excluded.Add("a");
        var rows = BulkRename.Preview(new[] { Subject("a", "One"), Subject("b", "Two") }, s);
        Assert.True(rows[0].Excluded);
        Assert.Equal("#1", rows[1].After);
        Assert.Equal(14, BulkRename.HighestNumber("Part {n}", new[] { "Part 3", "part 14", "Other 99" }));
    }

    [Theory]
    [InlineData(BulkRename.CaseMode.Upper, "HELLO WORLD")]
    [InlineData(BulkRename.CaseMode.Lower, "hello world")]
    [InlineData(BulkRename.CaseMode.Title, "Hello World")]
    [InlineData(BulkRename.CaseMode.Sentence, "Hello world")]
    public void ChangesCase(BulkRename.CaseMode mode, string expected) => Assert.Equal(expected, BulkRename.ChangeCase("hELLO wORLD", mode, "en"));

    // ---- The panel -----------------------------------------------------------------------------------------------------

    private static List<StudioVideo> Videos(int n) => Enumerable.Range(1, n).Select(i => new StudioVideo { Id = "v" + i, Title = "Video " + i, ChannelId = "c1" }).ToList();

    [Fact]
    public void ATickedFieldNeedsAValueBeforeReview()
    {
        var vm = new BulkEditViewModel(new FakeBulk(), "c1", Videos(2));
        Assert.False(vm.CanReview);
        vm.Tick(BulkField.Category, true);
        Assert.Equal("studio.bulk.fieldIncomplete", vm.ProblemOf(BulkField.Category));
        Assert.False(vm.CanReview);
        vm.Category = "fiqh";
        vm.Changed();
        Assert.True(vm.CanReview);
        vm.Tick(BulkField.Tags, true);
        // An incomplete field is left out, not blocking the others
        Assert.Equal(new[] { BulkField.Category }, vm.Ready);
        vm.TagsMode = "replace";
        Assert.Equal(new[] { BulkField.Category, BulkField.Tags }, vm.Ready);
        var c = vm.BuildChanges();
        Assert.Equal("fiqh", c.Category);
        Assert.Empty(c.ReplaceTags!);
        Assert.Null(c.AddTags);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("replace")]
    public void TagsFollowTheSharedRulesAndNoneIsLostOnReview(string mode)
    {
        var vm = new BulkEditViewModel(new FakeBulk(), "c1", Videos(2)) { TagsMode = mode };
        vm.Tick(BulkField.Tags, true);
        vm.TagField.Type("#fiqh #salah, C#");
        vm.TagField.Type("Friday   sermon ");
        Assert.True(vm.CanReview);
        vm.ReviewChanges();
        var c = vm.BuildChanges();
        Assert.Equal(new[] { "fiqh", "salah", "C#", "Friday sermon" }, mode == "add" ? c.AddTags : mode == "remove" ? c.RemoveTags : c.ReplaceTags);
    }

    [Fact]
    public void ReviewStopsAtATagThatCantBeAdded()
    {
        var vm = new BulkEditViewModel(new FakeBulk(), "c1", Videos(2)) { Category = "fiqh" };
        vm.Tick(BulkField.Category, true);
        vm.Tick(BulkField.Tags, true);
        vm.TagField.Type("salah, " + new string('x', 60));
        Assert.Equal("studio.tags.tooLong", vm.ProblemOf(BulkField.Tags));
        vm.ReviewChanges();
        Assert.Equal(BulkStep.Form, vm.Step);
        Assert.Equal("studio.tags.tooLong", vm.ErrorKey);
    }

    [Fact]
    public async Task TheEditIsSentWithWebsNames()
    {
        var t = new FakeTransport();
        t.Responses["PATCH /api/videos/bulk"] = _ => FakeTransport.Json(new
        {
            success = true,
            results = new object[] { new { videoId = "v1", success = true, changed = true }, new { videoId = "v2", success = false, code = "too_many_tags" } },
        });
        var outcomes = await new StudioApiClient(t).BulkEditAsync("c1", new[] { "v1", "v2", "v3" }, "op1", new BulkEditChanges
        {
            Visibility = "unlisted",
            Category = "",
            AddTags = new[] { "a" },
            CommentSettings = "held",
            Description = new Dictionary<string, DescriptionEdit> { ["ar"] = new("append", "نص") },
        }, new Dictionary<string, IReadOnlyDictionary<string, string>> { ["v1"] = new Dictionary<string, string> { ["en"] = "New" } });
        var call = Assert.Single(t.Calls("PATCH /api/videos/bulk"));
        Assert.Equal("c1", call.Headers["channelId"]);
        Assert.NotNull(call.IdempotencyKey);
        using var doc = JsonDocument.Parse(call.BodyJson!);
        var body = doc.RootElement;
        Assert.Equal("op1", body.GetProperty("operationId").GetString());
        Assert.Equal(3, body.GetProperty("ids").GetArrayLength());
        Assert.Equal("New", body.GetProperty("perVideo").GetProperty("v1").GetProperty("title").GetProperty("en").GetString());
        var r = body.GetProperty("changes");
        Assert.Equal("unlisted", r.GetProperty("visibility").GetString());
        Assert.False(r.GetProperty("isPublic").GetBoolean());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("category").ValueKind);
        Assert.Equal("held", r.GetProperty("commentSettings").GetString());
        Assert.Equal("append", r.GetProperty("description").GetProperty("ar").GetProperty("mode").GetString());
        Assert.False(r.TryGetProperty("language", out _));
        Assert.True(outcomes[0].Changed);
        Assert.Equal("too_many_tags", outcomes[1].Code);
        // Left out of the answer: not changed
        Assert.False(outcomes[2].Success);
    }

    [Fact]
    public async Task RunsInBatchesOf25WithOneOperation()
    {
        var api = new FakeBulk();
        var vm = new BulkEditViewModel(api, "c1", Videos(60), newOperationId: () => "op1");
        vm.Tick(BulkField.Visibility, true);
        vm.Visibility = "public";
        vm.ReviewChanges();
        Assert.Equal(BulkStep.Confirm, vm.Step);
        Assert.Equal(60, vm.ConfirmCount);
        await vm.ApplyAsync();
        Assert.Equal(new[] { 25, 25, 10 }, api.Edits.Select(e => e.Ids.Count));
        Assert.All(api.Edits, e => Assert.Equal("op1", e.OperationId));
        Assert.Equal(BulkStep.Result, vm.Step);
        Assert.Equal(60, vm.Succeeded);
        Assert.True(vm.CanUndo);
    }

    [Fact]
    public async Task OnlyRenamedVideosAreSentWhenOnlyTitlesChange()
    {
        var api = new FakeBulk();
        var vm = new BulkEditViewModel(api, "c1", Videos(3));
        vm.Tick(BulkField.Title, true);
        vm.Rename.Rules["en"].Mode = BulkRename.Mode.Replace;
        vm.Rename.Rules["en"].Find = "Video 2";
        vm.Rename.Rules["en"].Replace = "Second";
        vm.Changed();
        Assert.Equal(1, vm.ConfirmCount);
        await vm.ApplyAsync();
        var edit = Assert.Single(api.Edits);
        Assert.Equal(new[] { "v2" }, edit.Ids);
        Assert.Equal("Second", edit.Titles!["v2"]["en"]);
    }

    [Fact]
    public async Task FailuresAreCountedByReasonAndRetried()
    {
        var api = new FakeBulk { Fail = id => id is "v1" or "v2" ? "too_many_tags" : id == "v3" ? "terms_required" : null };
        var vm = new BulkEditViewModel(api, "c1", Videos(4));
        vm.Tick(BulkField.Comments, true);
        await vm.ApplyAsync();
        Assert.Equal(1, vm.Succeeded);
        Assert.Equal(3, vm.Failed);
        Assert.Equal(("too_many_tags", 2), vm.Reasons[0]);
        Assert.True(vm.TermsRequired);
        Assert.Equal(3, vm.RetryCount);
        api.Fail = _ => null;
        await vm.RetryFailedAsync();
        Assert.Equal(new[] { "v1", "v2", "v3" }, api.Edits.Last().Ids);
        Assert.Equal(4, vm.Succeeded);
        Assert.False(vm.TermsRequired);
    }

    [Fact]
    public async Task AFailedBatchFailsEachOfItsVideos()
    {
        var api = new FakeBulk { Throw = StudioApiException.FromServer("busy", 429, "rate_limited") };
        var vm = new BulkEditViewModel(api, "c1", Videos(3));
        vm.Tick(BulkField.Comments, true);
        await vm.ApplyAsync();
        Assert.Equal(3, vm.Failed);
        Assert.All(vm.FailedOutcomes, o => Assert.Equal("rate_limited", o.Code));
    }

    [Fact]
    public async Task StopEndsAfterTheBatchInFlight()
    {
        var api = new FakeBulk();
        var vm = new BulkEditViewModel(api, "c1", Videos(60));
        vm.Tick(BulkField.Comments, true);
        api.OnEdit = () => vm.Stop();
        await vm.ApplyAsync();
        Assert.Single(api.Edits);
        Assert.True(vm.Cancelled);
        Assert.Equal(25, vm.Done);
        // The 35 not sent are offered again
        Assert.Equal(35, vm.RetryCount);
        api.OnEdit = null;
        await vm.RetryFailedAsync();
        Assert.Equal(35, api.Edits.Skip(1).Sum(e => e.Ids.Count));
        Assert.Equal(60, vm.Succeeded);
    }

    [Fact]
    public async Task UndoPutsBackWhatChangedAndKeepsWhatChangedSince()
    {
        var api = new FakeBulk { UndoCode = id => id == "v2" ? "changed_since" : null };
        var vm = new BulkEditViewModel(api, "c1", Videos(3), newOperationId: () => "op9");
        vm.Tick(BulkField.Comments, true);
        await vm.ApplyAsync();
        var applied = new List<string>();
        vm.Applied += (_, ids) => applied.AddRange(ids);
        await vm.UndoAsync();
        Assert.Equal("op9", api.UndoOperation);
        Assert.Equal((2, 1, 0), vm.Undone);
        Assert.False(vm.CanUndo);
        Assert.Equal(3, applied.Count);
    }

    [Fact]
    public async Task UndoRefusedForTheTermsStaysOffered()
    {
        var api = new FakeBulk { UndoCode = _ => "terms_required" };
        var vm = new BulkEditViewModel(api, "c1", Videos(1));
        vm.Tick(BulkField.Comments, true);
        await vm.ApplyAsync();
        await vm.UndoAsync();
        Assert.True(vm.TermsRequired);
        Assert.Null(vm.Undone);
        Assert.True(vm.CanUndo);
    }

    [Fact]
    public void MovingAVideoRenumbers()
    {
        var vm = new BulkEditViewModel(new FakeBulk(), "c1", Videos(3));
        vm.Tick(BulkField.Title, true);
        vm.Rename.Rules["en"].Pattern = "{n}";
        vm.Move("v3", -1);
        Assert.Equal(new[] { "v1", "v3", "v2" }, vm.Order);
        Assert.Equal("2", vm.Preview.Single(r => r.Id == "v3").After);
        vm.Move("v1", -1);
        Assert.Equal("v1", vm.Order[0]);
    }
}

/// <summary>An <see cref="IStudioBulkApi"/> that records calls and answers as told.</summary>
internal sealed class FakeBulk : IStudioBulkApi
{
    public readonly List<(IReadOnlyList<string> Ids, string OperationId, BulkEditChanges Changes, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? Titles)> Edits = new();
    public Func<string, string?> Fail = _ => null;
    public Func<string, string?> UndoCode = _ => null;
    public Exception? Throw;
    public Action? OnEdit;
    public string? UndoOperation;
    public IReadOnlyList<CaptionTitlePreview> Previews = Array.Empty<CaptionTitlePreview>();
    public readonly Queue<CaptionTitleJob> Jobs = new();
    public readonly List<IReadOnlyList<CaptionTitleChoice>> Applied = new();
    public readonly List<string> Retries = new();
    public Exception? UndoTitleError;
    public readonly List<(string? VideoId, string? Cursor)> Reprocessed = new();
    public Func<string?, string?, ReprocessPage> Reprocess = (_, _) => new ReprocessPage(Array.Empty<KeyValuePair<string, string>>(), null);

    public Task<IReadOnlyList<BulkEditOutcome>> BulkEditAsync(string channelId, IReadOnlyList<string> videoIds, string operationId, BulkEditChanges changes,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? titles, CancellationToken cancellationToken = default)
    {
        Edits.Add((videoIds.ToList(), operationId, changes, titles));
        OnEdit?.Invoke();
        if (Throw != null) throw Throw;
        return Task.FromResult<IReadOnlyList<BulkEditOutcome>>(videoIds.Select(id => Fail(id) is { } code ? new BulkEditOutcome(id, false, code) : new BulkEditOutcome(id, true, changed: true)).ToList());
    }

    public Task<IReadOnlyList<BulkEditOutcome>> UndoBulkEditAsync(string channelId, string operationId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default)
    {
        UndoOperation = operationId;
        return Task.FromResult<IReadOnlyList<BulkEditOutcome>>(videoIds.Select(id => UndoCode(id) switch
        {
            "terms_required" => new BulkEditOutcome(id, false, "terms_required"),
            { } code => new BulkEditOutcome(id, true, code),
            _ => new BulkEditOutcome(id, true),
        }).ToList());
    }

    public Task<BulkSummary> BulkScheduleAsync(string channelId, IReadOnlyList<string> videoIds, DateTimeOffset startAt, int intervalMinutes, string timeZone, CancellationToken cancellationToken = default) =>
        Task.FromResult(new BulkSummary(videoIds.Count, videoIds.Count, 0));

    public Task<IReadOnlyList<CaptionTitlePreview>> PreviewCaptionTitlesAsync(string channelId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default) => Task.FromResult(Previews);

    public Task<CaptionTitleJob> ApplyCaptionTitlesAsync(string channelId, string operationId, IReadOnlyList<CaptionTitleChoice> items, CancellationToken cancellationToken = default)
    {
        Applied.Add(items);
        return Task.FromResult(Jobs.Dequeue());
    }

    public Exception? JobError;

    public int JobReads;

    public Task<CaptionTitleJob> CaptionTitleJobAsync(string channelId, string jobId, CancellationToken cancellationToken = default)
    {
        JobReads++;
        return JobError != null ? Task.FromException<CaptionTitleJob>(JobError) : Task.FromResult(Jobs.Dequeue());
    }

    public Task<CaptionTitleJob> RetryCaptionTitlesAsync(string channelId, string jobId, string operationId, CancellationToken cancellationToken = default)
    {
        Retries.Add(operationId);
        return Task.FromResult(Jobs.Dequeue());
    }

    public Task UndoCaptionTitleAsync(string channelId, string jobId, string videoId, CancellationToken cancellationToken = default) =>
        UndoTitleError != null ? Task.FromException(UndoTitleError) : Task.CompletedTask;

    public Task PublishNowAsync(string channelId, string videoId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task CancelScheduleAsync(string channelId, string videoId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RescheduleAsync(string channelId, string videoId, DateTimeOffset at, string timeZone, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ReprocessPage> ReprocessAsync(string channelId, string? videoId, string? cursor, CancellationToken cancellationToken = default)
    {
        Reprocessed.Add((videoId, cursor));
        return Task.FromResult(Reprocess(videoId, cursor));
    }

    public Task AppealReviewAsync(string channelId, string videoId, string message, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ResubmitReviewAsync(string channelId, string videoId, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
