using Xunit;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Tags;

namespace AlUmmahNow.Studio.Tests;

public class TagFieldTests
{
    private static readonly string Sixty = new('x', 60);

    /// <summary>Answers what a test sets, and counts what was asked.</summary>
    private sealed class FakeTags : ITagsApi
    {
        public List<string> Queries { get; } = new();
        public List<(string Body, int Tags)> Videos { get; } = new();
        public List<string> Asked { get; } = new();
        public Exception? Fails { get; set; }
        public Dictionary<string, string[]> Found { get; } = new() { [""] = new[] { "fiqh", "صلاة", "Friday sermon" } };
        public HashSet<string> Terms { get; } = new();
        public Queue<VideoTags> OfVideo { get; } = new();
        public Dictionary<string, string> Other { get; } = new() { ["Prayer"] = "صلاة", ["Fasting"] = "صيام", ["زكاة"] = "Zakat" };

        public Task<IReadOnlyList<TagSuggestion>> TagSuggestionsAsync(string channelId, string query, int limit, CancellationToken cancellationToken = default)
        {
            Queries.Add(channelId + ":" + query);
            if (Fails != null) throw Fails;
            return Task.FromResult<IReadOnlyList<TagSuggestion>>(Found.TryGetValue(query, out var f) ? f.Select(t => new TagSuggestion(t, null, Terms.Contains(t) ? "glossary" : "channel")).ToList() : new List<TagSuggestion>());
        }

        public Task<VideoTags> VideoTagsAsync(string channelId, VideoTagText video, IReadOnlyList<string> tags, CancellationToken cancellationToken = default)
        {
            Videos.Add((video.Body(tags), tags.Count));
            if (Fails != null) throw Fails;
            return Task.FromResult(OfVideo.Count > 1 ? OfVideo.Dequeue() : OfVideo.Count == 1 ? OfVideo.Peek() : new VideoTags(Array.Empty<TagSuggestion>(), false));
        }

        public Task<IReadOnlyList<TagCounterpart>> TagCounterpartsAsync(string channelId, IReadOnlyList<string> tags, CancellationToken cancellationToken = default)
        {
            Asked.Add(string.Join("|", tags));
            if (Fails != null) throw Fails;
            return Task.FromResult<IReadOnlyList<TagCounterpart>>(tags.Where(Other.ContainsKey).Select(t => new TagCounterpart(t, Other[t], TagRules.IsRightToLeft(Other[t]) ? "ar" : "en")).ToList());
        }
    }

    /// <summary>Pauses that end when the test says so.</summary>
    private sealed class Pauses
    {
        private readonly List<(TimeSpan For, TaskCompletionSource Done)> _waiting = new();
        public List<TimeSpan> Asked { get; } = new();

        public Task Wait(TimeSpan time, CancellationToken cancel)
        {
            Asked.Add(time);
            var done = new TaskCompletionSource();
            cancel.Register(() => done.TrySetCanceled(cancel));
            _waiting.Add((time, done));
            return done.Task;
        }

        public void End(TimeSpan time)
        {
            // What it wakes may wait again
            var ended = _waiting.Where(w => w.For == time).ToList();
            _waiting.RemoveAll(w => w.For == time);
            foreach (var (_, done) in ended) done.TrySetResult();
        }
    }

    private static TagFieldViewModel Field(ITagsApi? api = null, Pauses? pauses = null, params string[] tags)
    {
        var field = new TagFieldViewModel(api, () => "c1", pauses == null ? (_, _) => Task.CompletedTask : pauses.Wait);
        field.Set(tags);
        return field;
    }

    private static VideoTags Of(bool pending, params (string Tag, string Source)[] tags) => new(tags.Select(t => new TagSuggestion(t.Tag, null, t.Source)).ToList(), pending);

    /// <summary>One key at a time, as a person does.</summary>
    private static void Key(TagFieldViewModel field, string keys)
    {
        foreach (var k in keys) field.Type(field.Text + k);
    }

    // Typing

    [Fact]
    public void ASeparatorAddsWhatIsBeforeIt()
    {
        var field = Field();
        Key(field, "fiqh, Friday sermon؛صلا");
        Assert.Equal(new[] { "fiqh", "Friday sermon" }, field.Tags);
        Assert.Equal("صلا", field.Text);
        Assert.True(field.Commit());
        Assert.Equal(new[] { "fiqh", "Friday sermon", "صلا" }, field.Tags);
        Assert.Equal("", field.Text);
    }

    [Fact]
    public void TheNextHashAddsTheTagBeforeIt()
    {
        var field = Field();
        Key(field, "#صلاة_الفجر #fi");
        Assert.Equal(new[] { "صلاة الفجر" }, field.Tags);
        Assert.Equal("#fi", field.Text);
        field.Commit();
        Assert.Equal(new[] { "صلاة الفجر", "fi" }, field.Tags);
    }

    [Fact]
    public void AHashInsideAWordStays()
    {
        var field = Field();
        Key(field, "C#,");
        Assert.Equal(new[] { "C#" }, field.Tags);
    }

    [Fact]
    public void APasteOfSeveralAddsThemAll()
    {
        var field = Field();
        field.Type("#fiqh #salah, prayer");
        Assert.Equal(new[] { "fiqh", "salah", "prayer" }, field.Tags);
        Assert.Equal("", field.Text);
        field.Paste("a\r\nb\rc", 0, 0);
        Assert.Equal(new[] { "fiqh", "salah", "prayer", "a", "b", "c" }, field.Tags);
    }

    [Fact]
    public void APastedWordWaitsForTheRest()
    {
        var field = Field();
        field.Type("Friday sermon");
        Assert.Empty(field.Tags);
        Assert.Equal("Friday sermon", field.Text);
    }

    [Fact]
    public void ALongTagStaysInTheBoxWithItsMessage()
    {
        var field = Field();
        field.Type($"fiqh, {Sixty}, salah");
        Assert.Equal(new[] { "fiqh", "salah" }, field.Tags);
        Assert.Equal(Sixty + ", ", field.Text);
        Assert.Equal("studio.tags.tooLong", field.ProblemKey);
        Assert.False(field.Commit());
        Assert.Equal(Sixty + ", ", field.Text);

        // More is typed after it: the new tag goes in, the long one stays, and what is being typed is not touched
        Key(field, "pra");
        Assert.Equal(Sixty + ", pra", field.Text);
        Key(field, "yer,");
        Assert.Equal(new[] { "fiqh", "salah", "prayer" }, field.Tags);
        Assert.Equal(Sixty + ", ", field.Text);

        field.Type(Sixty.Substring(0, 50));
        Assert.Null(field.ProblemKey);
        Assert.True(field.Commit());
        Assert.Equal(4, field.Tags.Count);
    }

    [Fact]
    public void WhatHasNoRoomStaysInTheBoxWithItsMessage()
    {
        var field = Field();
        field.Type(string.Join("\n", Enumerable.Range(1, 32).Select(i => "t" + i)));
        Assert.Equal(30, field.Tags.Count);
        Assert.Equal("t31, t32, ", field.Text);
        Assert.Equal("studio.tags.tooMany", field.ProblemKey);
        field.Remove("t1");
        Assert.False(field.Commit());
        Assert.Equal("t32, ", field.Text);
        field.Remove("t2");
        Assert.True(field.Commit());
        Assert.Equal(30, field.Tags.Count);
    }

    /// <summary>What can't be added keeps its separator, so the next tags never run into it.</summary>
    [Theory]
    [InlineData(",")]
    [InlineData("،")]
    [InlineData("\n")]
    public void TagsTypedAfterOneThatIsTooLongStayApart(string separator)
    {
        var field = Field();
        Key(field, Sixty);
        End(field, separator);
        Key(field, "fiqh");
        End(field, separator);
        Key(field, "صلاة");
        End(field, separator);
        Assert.Equal(new[] { "fiqh", "صلاة" }, field.Tags);
        Assert.Equal(new[] { Sixty }, TagRules.Split(field.Text));

        // Made shorter: nothing goes in while it is being changed
        while (TagRules.Split(field.Text)[0].Length > 10) field.Type(field.Text.Remove(9, 1));
        Assert.Equal(2, field.Tags.Count);
        Assert.Null(field.ProblemKey);
        Assert.True(field.Commit());
        Assert.Equal(3, field.Tags.Count);
        Assert.Equal("", field.Text);
    }

    [Theory]
    [InlineData(",")]
    [InlineData("،")]
    [InlineData("\n")]
    public void TagsTypedAfterOneWithNoRoomStayApart(string separator)
    {
        var field = Field(null, null, Enumerable.Range(1, 30).Select(i => "t" + i).ToArray());
        foreach (var tag in new[] { "fiqh", "صلاة", "hajj" })
        {
            Key(field, tag);
            End(field, separator);
        }

        Assert.Equal(30, field.Tags.Count);
        Assert.Equal(new[] { "fiqh", "صلاة", "hajj" }, TagRules.Split(field.Text));
        field.Remove("t1");
        field.Remove("t2");
        field.Enter();
        Key(field, "zakah");
        End(field, separator);
        Assert.Equal(new[] { "fiqh", "صلاة" }, field.Tags.Skip(28));
        Assert.Equal(new[] { "hajj", "zakah" }, TagRules.Split(field.Text));
    }

    /// <summary>A separator typed, or the Enter key for a line break.</summary>
    private static void End(TagFieldViewModel field, string separator)
    {
        if (separator == "\n") field.Enter();
        else Key(field, separator);
    }

    [Fact]
    public void BackspaceInAnEmptyBoxRemovesTheLast()
    {
        var field = Field(null, null, "a", "b");
        field.Type("x");
        field.RemoveLast();
        Assert.Equal(2, field.Tags.Count);
        field.Type("");
        field.RemoveLast();
        Assert.Equal(new[] { "a" }, field.Tags);
    }

    [Fact]
    public void AStoredTagThatIsTooLongIsNotLostAndDoesNotStopAnUntouchedForm()
    {
        var field = Field(null, null, "a", Sixty);
        Assert.Equal(new[] { "a" }, field.Tags);
        Assert.Equal(Sixty + ", ", field.Text);
        Assert.False(field.IsChanged);
        Assert.True(field.CommitForSave());
        field.Remove("a");
        Assert.True(field.IsChanged);
        Assert.False(field.CommitForSave());
    }

    [Fact]
    public void TextInTheBoxIsAChange()
    {
        var field = Field(null, null, "a");
        var edits = 0;
        field.Edited += (_, _) => edits++;
        field.Type("b");
        Assert.True(field.IsChanged);
        Assert.Equal(1, edits);
        field.Type("");
        Assert.False(field.IsChanged);
    }

    // The channel's tags and Islamic terms

    [Fact]
    public void SuggestionsAreThereBeforeTypingAndFilterWhileTyping()
    {
        var api = new FakeTags { Found = { ["pra"] = new[] { "prayer", "Friday prayer" } } };
        var pauses = new Pauses();
        var field = Field(api, pauses, "fiqh");
        Assert.Empty(api.Queries);
        field.Show();
        Assert.Equal(new[] { "c1:" }, api.Queries);
        Assert.Equal(new[] { "صلاة", "Friday sermon" }, field.Suggestions.Select(s => s.Tag));

        // What is known already, until the server answers for the last of the keys
        Key(field, "صَلا");
        Assert.Equal(new[] { "صلاة" }, field.Suggestions.Select(s => s.Tag));
        field.Type("");
        Key(field, "pra");
        Assert.Empty(field.Suggestions);
        pauses.End(TagFieldViewModel.SearchAfter);
        Assert.Equal(new[] { "c1:", "c1:pra" }, api.Queries);
        Assert.Equal(new[] { "prayer", "Friday prayer" }, field.Suggestions.Select(s => s.Tag));

        field.Add(field.Suggestions[0]);
        Assert.Equal(new[] { "fiqh", "prayer" }, field.Tags);
        Assert.Equal("", field.Text);
    }

    [Fact]
    public void WithNothingTypedOnlyTheChannelsOwnTagsAreOffered()
    {
        var api = new FakeTags { Terms = { "صلاة", "Friday sermon" }, Found = { ["Fri"] = new[] { "Friday sermon" } } };
        var field = Field(api);
        field.Show();
        Assert.False(field.IsTyping);
        Assert.Equal("studio.tags.channel", field.SuggestionsKey);
        Assert.Equal(new[] { "fiqh" }, field.Suggestions.Select(s => s.Tag));
        Key(field, "Fri");
        Assert.True(field.IsTyping);
        Assert.Equal("studio.tags.suggestions", field.SuggestionsKey);
        Assert.Equal(new[] { "Friday sermon" }, field.Suggestions.Select(s => s.Tag));
    }

    [Theory]
    [InlineData(false, "From this video", "من هذا المرئي")]
    [InlineData(true, "From the title and description", "من العنوان والوصف")]
    public void ALiveStreamsTagsComeFromWhatIsWrittenAboutIt(bool isLive, string english, string arabic)
    {
        var field = new TagFieldViewModel(null, () => "c1") { IsLive = isLive };
        Assert.Equal(english, new Localizer("en")[field.FromVideoKey]);
        Assert.Equal(arabic, new Localizer("ar")[field.FromVideoKey]);
        Assert.NotEqual(field.AddAllFromVideoKey, new Localizer("en")[field.AddAllFromVideoKey]);
    }

    [Theory]
    [InlineData("en", "صيام", "ar", "· Arabic")]
    [InlineData("en", "Fasting", "en", "· English")]
    [InlineData("ar", "صيام", "ar", "العربية")]
    public void AnOfferNamesItsLanguage(string app, string word, string language, string expected) =>
        Assert.Equal(expected, TagFieldText.OfferLanguage(new Localizer(app), new TagCounterpart("x", word, language)));

    [Fact]
    public void PickingOneLeavesTheTagThatWaitsInTheBox()
    {
        var api = new FakeTags { Found = { ["Fri"] = new[] { "Friday sermon" } } };
        var field = Field(api);
        field.Show();
        field.Type(Sixty);
        field.Add(field.Suggestions[0]);
        Assert.Equal(Sixty + ", ", field.Text);
        Key(field, ", Fri");
        field.Add(field.Suggestions.Single(s => s.Tag == "Friday sermon"));
        Assert.Equal(Sixty + ", ", field.Text);
        Assert.Equal(new[] { "fiqh", "Friday sermon" }, field.Tags);
    }

    [Fact]
    public void AServerWithoutSuggestionsIsAskedOnceAndTheFieldWorks()
    {
        var api = new FakeTags { Fails = new StudioApiException("not found", 404) };
        var field = Field(api);
        field.SetVideo(new VideoTagText { VideoId = "v1" });
        field.Show();
        field.Type("a,");
        field.Type("b,");
        Assert.Equal(new[] { "a", "b" }, field.Tags);
        Assert.Single(api.Queries);
        Assert.Single(api.Videos);
        Assert.Single(api.Asked);
        Assert.False(field.IsFinding);

        // Another failure is quiet too, and asked again
        api.Fails = new StudioApiException("down", 503);
        field.ChannelChanged();
        field.Type("c");
        Assert.Equal(3, api.Queries.Count);
        Assert.Empty(field.Suggestions);
    }

    [Fact]
    public void AChannelThisPersonMayNotEditIsAskedOnceAndAnotherOneAgain()
    {
        var api = new FakeTags { Fails = new StudioApiException("forbidden", 403) };
        var field = Field(api);
        field.Show();
        field.Type("a,");
        Assert.Single(api.Queries);
        api.Fails = null;
        field.ChannelChanged();
        Assert.Equal(2, api.Queries.Count);
        Assert.NotEmpty(field.Suggestions);
    }

    [Fact]
    public void AnAnswerForTheChannelBeforeIsNotShown()
    {
        var channel = "c1";
        var pauses = new Pauses();
        var api = new FakeTags();
        var field = new TagFieldViewModel(api, () => channel, pauses.Wait);
        api.Found["a"] = new[] { "aqidah" };
        field.Show();
        field.Type("a");
        // Changed under the field, before anyone told it
        channel = "c2";
        pauses.End(TagFieldViewModel.SearchAfter);
        Assert.DoesNotContain("aqidah", field.Suggestions.Select(t => t.Tag));
    }

    // From this video

    [Fact]
    public void LaterFindsGoAfterTheOnesThatAreShown()
    {
        var api = new FakeTags();
        api.OfVideo.Enqueue(Of(true, ("fiqh", "title"), ("wudu", "title")));
        api.OfVideo.Enqueue(Of(false, ("salah", "transcript"), ("Wudu", "transcript"), ("hajj", "translation")));
        var pauses = new Pauses();
        var field = Field(api, pauses);
        field.SetVideo(new VideoTagText { VideoId = "v1", TitleEn = "Fiqh" });
        field.Show();
        pauses.End(TagFieldViewModel.VideoPoll);
        Assert.Equal(new[] { "fiqh", "wudu", "salah", "hajj" }, field.FromVideo.Select(s => s.Tag));
    }

    [Fact]
    public void AStoredVideosEmptiedTextIsSentAsEmpty()
    {
        Assert.Equal("""{"videoId":"v1","title":{},"description":{}}""", VideoTagText.Of("v1", " ", "").Body(Array.Empty<string>()));
        Assert.Equal("""{"videoId":"v1","title":{"ar":"الصيام"},"description":{}}""", VideoTagText.Of("v1", "الصيام", "").Body(Array.Empty<string>()));
        Assert.Equal("""{"title":{"en":"Fasting"}}""", VideoTagText.Of(null, "Fasting", "").Body(Array.Empty<string>()));
    }

    [Fact]
    public void NothingOfTheOldTextStaysAfterItIsRewritten()
    {
        var api = new FakeTags();
        api.OfVideo.Enqueue(Of(false, ("fiqh", "title"), ("wudu", "title")));
        api.OfVideo.Enqueue(Of(false, ("صيام", "title")));
        var pauses = new Pauses();
        var field = Field(api, pauses);
        field.SetVideo(VideoTagText.Of("v1", "Fiqh of wudu", ""));
        field.Show();
        Assert.Equal(new[] { "fiqh", "wudu" }, field.FromVideo.Select(s => s.Tag));
        field.SetVideo(VideoTagText.Of("v1", "الصيام", ""));
        pauses.End(TagFieldViewModel.VideoAfter);
        Assert.Equal(new[] { "صيام" }, field.FromVideo.Select(s => s.Tag));
    }

    [Fact]
    public void TenTagsOfTheVideoAreShownAndTheNextFollow()
    {
        var api = new FakeTags();
        api.OfVideo.Enqueue(Of(false, Enumerable.Range(1, 12).Select(i => ("t" + i, "title")).ToArray()));
        var field = Field(api, new Pauses());
        field.SetVideo(new VideoTagText { VideoId = "v1", TitleEn = "Fiqh" });
        field.Show();
        Assert.Equal(Enumerable.Range(1, 10).Select(i => "t" + i), field.FromVideo.Select(s => s.Tag));
        field.Dismiss("t3");
        Assert.Equal("t11", field.FromVideo[^1].Tag);
        // All that is shown, never one that was not
        field.AddAllFromVideo();
        Assert.Equal(10, field.Tags.Count);
        Assert.Equal(new[] { "t12" }, field.FromVideo.Select(s => s.Tag));
    }

    [Fact]
    public void TagsOfTheVideoAreAskedForUntilTheServerIsDone()
    {
        var api = new FakeTags();
        api.OfVideo.Enqueue(Of(true, ("fiqh", "title")));
        api.OfVideo.Enqueue(Of(true, ("fiqh", "title")));
        api.OfVideo.Enqueue(Of(false, ("fiqh", "title"), ("wudu", "transcript"), ("الوضوء", "translation")));
        var pauses = new Pauses();
        var field = Field(api, pauses, "a");
        field.SetVideo(new VideoTagText { VideoId = "v1", TitleEn = "Fiqh" });
        Assert.Empty(api.Videos);
        field.Show();
        Assert.True(field.IsFinding);
        Assert.Equal(new[] { "fiqh" }, field.FromVideo.Select(s => s.Tag));
        // In one group only
        Assert.DoesNotContain("fiqh", field.Suggestions.Select(s => s.Tag));

        field.Type("b,");
        pauses.End(TagFieldViewModel.VideoPoll);
        pauses.End(TagFieldViewModel.VideoPoll);
        Assert.False(field.IsFinding);
        Assert.Equal(3, api.Videos.Count);
        Assert.Single(api.Videos.Select(v => v.Body).Distinct());
        Assert.Equal(new[] { "fiqh", "wudu", "الوضوء" }, field.FromVideo.Select(s => s.Tag));

        field.Dismiss("wudu");
        field.AddAllFromVideo();
        Assert.Equal(new[] { "a", "b", "fiqh", "الوضوء" }, field.Tags);
        Assert.Empty(field.FromVideo);
    }

    [Fact]
    public void TheSearchStopsQuietlyAfterAMinute()
    {
        var api = new FakeTags();
        api.OfVideo.Enqueue(Of(true, ("fiqh", "title")));
        var field = Field(api);
        field.SetVideo(new VideoTagText { VideoId = "v1" });
        field.Show();
        Assert.Equal(TagFieldViewModel.VideoMaxPolls + 1, api.Videos.Count);
        Assert.False(field.IsFinding);
        Assert.Single(field.FromVideo);
    }

    [Fact]
    public void ChangedWordsAskAgainAfterAPauseNotAtEveryLetter()
    {
        var api = new FakeTags();
        var pauses = new Pauses();
        var field = Field(api, pauses);
        field.Show();
        field.SetVideo(new VideoTagText());
        foreach (var title in new[] { "F", "Fi", "Fiqh" }) field.SetVideo(new VideoTagText { TitleEn = title });
        Assert.Empty(api.Videos);
        pauses.End(TagFieldViewModel.VideoAfter);
        Assert.Equal("""{"title":{"en":"Fiqh"}}""", Assert.Single(api.Videos).Body);
        field.SetVideo(new VideoTagText { TitleEn = "Fiqh " });
        pauses.End(TagFieldViewModel.VideoAfter);
        Assert.Single(api.Videos);
    }

    [Fact]
    public void AClosedPageAsksNothingMoreAndAsksAgainWhenItIsBack()
    {
        var api = new FakeTags();
        api.OfVideo.Enqueue(Of(true, ("fiqh", "title")));
        var pauses = new Pauses();
        var field = Field(api, pauses);
        field.SetVideo(new VideoTagText { VideoId = "v1" });
        field.Show();
        field.Hide();
        pauses.End(TagFieldViewModel.VideoPoll);
        Assert.Single(api.Videos);
        field.Show();
        Assert.Equal(2, api.Videos.Count);
        field.Dispose();
        pauses.End(TagFieldViewModel.VideoPoll);
        Assert.Equal(2, api.Videos.Count);
    }

    // The other language

    [Fact]
    public void AnAddedTagOffersItsCounterpart()
    {
        var api = new FakeTags();
        var field = Field(api, null, "Fasting");
        field.Show();
        Assert.Empty(api.Asked);
        field.Type("Prayer,");
        var offer = Assert.Single(field.Offers);
        Assert.Equal("صلاة", offer.Counterpart);
        // Never by itself
        Assert.Equal(new[] { "Fasting", "Prayer" }, field.Tags);
        field.Add(offer);
        Assert.Equal(new[] { "Fasting", "Prayer", "صلاة" }, field.Tags);
        Assert.Empty(field.Offers);
        Assert.Equal(new[] { "Prayer" }, api.Asked);
    }

    [Fact]
    public void SeveralAtOnceOfferEachAndAll()
    {
        var api = new FakeTags();
        var field = Field(api);
        field.Show();
        field.Type("Prayer, Fasting, زكاة, other");
        Assert.Equal(new[] { "صلاة", "صيام", "Zakat" }, field.Offers.Select(o => o.Counterpart));
        field.Dismiss("صيام");
        // Its tag is gone, so is the offer
        field.Remove("زكاة");
        field.AddAllOffers();
        Assert.Equal(new[] { "Prayer", "Fasting", "other", "صلاة" }, field.Tags);
        Assert.Empty(field.Offers);
        field.Type("صلاة,");
        Assert.Equal(4, field.Tags.Count);
    }

    [Fact]
    public void AllIsAsManyAsThereIsRoomFor()
    {
        var api = new FakeTags();
        api.OfVideo.Enqueue(Of(false, ("x1", "title"), ("x2", "title"), ("x3", "title")));
        var field = Field(api, null, Enumerable.Range(1, 28).Select(i => "t" + i).ToArray());
        field.SetVideo(new VideoTagText { VideoId = "v1" });
        field.Show();
        field.AddAllFromVideo();
        Assert.Equal(30, field.Tags.Count);
        Assert.Equal("", field.Text);
        Assert.Empty(field.FromVideo);
        Assert.Empty(field.Suggestions);
    }

    [Fact]
    public void AWordTheVideoHasIsNotOfferedTwice()
    {
        var api = new FakeTags();
        api.OfVideo.Enqueue(new VideoTags(new[] { new TagSuggestion("صَلاة", "ar", "title") }, false));
        var field = Field(api);
        field.SetVideo(new VideoTagText { VideoId = "v1", TitleEn = "Prayer" });
        field.Show();
        field.Type("Prayer, Fasting,");
        Assert.Equal(new[] { "صَلاة" }, field.FromVideo.Select(s => s.Tag));
        Assert.Equal(new[] { "صيام" }, field.Offers.Select(o => o.Counterpart));
    }

    [Fact]
    public void DismissedStaysAwayUntilTheFormIsNew()
    {
        var api = new FakeTags();
        var field = Field(api);
        field.Show();
        field.Dismiss("صَلاة");
        Assert.Equal(new[] { "fiqh", "Friday sermon" }, field.Suggestions.Select(s => s.Tag));
        field.Type("Prayer,");
        Assert.Empty(field.Offers);
        field.Reset();
        Assert.Contains("صلاة", field.Suggestions.Select(s => s.Tag));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void ChipsSayWhereATagComesFrom(string language)
    {
        var l = new Localizer(language);
        foreach (var source in new[] { "title", "description", "transcript", "translation", "channel", "glossary" })
        {
            var suggestion = new TagSuggestion("fiqh", "en", source);
            Assert.Contains("fiqh", TagFieldText.About(l, suggestion));
            Assert.Contains(l["studio.tags.from." + source], TagFieldText.AddName(l, suggestion));
            Assert.DoesNotContain("studio.tags", TagFieldText.AddName(l, suggestion));
        }

        Assert.Equal(l.Join("صلاة", language == "en" ? "Arabic" : "العربية"), TagFieldText.About(l, new TagCounterpart("Prayer", "صلاة", "ar")));
    }
}
