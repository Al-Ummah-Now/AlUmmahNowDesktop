using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Tags;

namespace AlUmmahNow.Studio.Videos;

/// <summary>The edit form's values; <see cref="ChangesFrom"/> sends only what the user changed.</summary>
public sealed class VideoEdit
{
    private string _title = "";
    private string _description = "";

    public VideoEdit(StudioVideo v, ITagsApi? tags = null, string? channelId = null)
    {
        Original = v;
        TagField = new TagFieldViewModel(tags, () => channelId);
        TagField.Set(v.Tags);
        Title = v.Title;
        Description = v.Description;
        Category = v.Category;
        Language = v.Language;
        IsPublic = v.IsPublic;
    }

    public StudioVideo Original { get; }
    public string Title
    {
        get => _title;
        set
        {
            _title = value;
            TellTagField();
        }
    }

    public string Description
    {
        get => _description;
        set
        {
            _description = value;
            TellTagField();
        }
    }

    public string? Category { get; set; }
    public string? Language { get; set; }
    public bool IsPublic { get; set; }
    public TagFieldViewModel TagField { get; }

    /// <summary>An i18n key when the form can't be saved, else null.</summary>
    public string? Problem => string.IsNullOrWhiteSpace(Title) ? "studio.videos.titleRequired"
        : TitleIsTooLong ? VideoTitleText.TooLongKey
        : TagField.IsChanged ? TagField.ProblemKey : null;

    /// <summary>A changed title is over the cap (an imported one keeps its whole title until someone edits it).</summary>
    public bool TitleIsTooLong => Title.Trim() != Original.Title && VideoTitle.IsTooLong(Title);

    /// <summary>What is typed can be saved. A field that can't be says why under itself.</summary>
    public bool CanSave => !TitleIsTooLong && (!TagField.IsChanged || TagField.ProblemKey == null);

    private void TellTagField() => TagField.SetVideo(VideoTagText.Of(Original.Id, _title, _description));

    public VideoChanges ChangesFrom()
    {
        var o = Original;
        TagField.CommitForSave();
        return new VideoChanges
        {
            Title = Title.Trim() != o.Title ? Title.Trim() : null,
            Description = Description != o.Description ? Description : null,
            Category = Category != o.Category ? Category ?? "" : null,
            Language = Language != o.Language && Language != null ? Language : null,
            IsPublic = IsPublic != o.IsPublic ? IsPublic : null,
            Tags = TagField.IsChanged ? TagField.Tags : null,
        };
    }
}
