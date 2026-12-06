using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Site;

/// <summary>
/// Studio → Site → a page, as on the web (<c>components/studio/site/SitePageEditor.tsx</c>, wiki AUN-SCHOLAR-SITES §7.1
/// Pages): title, address and search description per language, and the page's blocks per language (text, image, video,
/// button, quote, divider, latest posts, latest videos) to add, edit, move and remove. Save is ETag-guarded and keeps the
/// previous version (the last ten, with Restore); Publish / Back to draft save the page too; Preview opens the saved page
/// on the real site in the browser; Delete asks first.
/// </summary>
public sealed partial class SitePageViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("site");

    private readonly SiteViewModel _site;
    private readonly IStudioSiteApi _api;
    private readonly string _channelId;
    private string _savedKey = "";

    [ObservableProperty] private SitePage _page;
    [ObservableProperty] private string _etag;

    /// <summary>The language whose blocks are shown (a two-language site has a tab for each).</summary>
    [ObservableProperty] private string _tab;

    /// <summary>The block type Add block adds.</summary>
    [ObservableProperty] private string _addType = "markdown";

    [ObservableProperty] private int _draftVersion;
    [ObservableProperty] private string? _problem;
    [ObservableProperty] private bool _isDirty;

    /// <summary>"save", "publish", "preview", "restore", "delete" or "img:&lt;index&gt;".</summary>
    [ObservableProperty] private string? _busy;

    [ObservableProperty] private SiteNotice? _notice;

    public SitePageViewModel(SiteViewModel site, IStudioSiteApi api, string channelId, SitePageResult initial, IReadOnlyList<string> siteLocales)
    {
        _site = site;
        _api = api;
        _channelId = channelId;
        Locales = siteLocales.Where(l => SiteRules.Locales.Contains(l)).Distinct().ToList();
        if (Locales.Count == 0) Locales = SiteRules.Locales.ToList();
        _page = initial.Page;
        _etag = initial.Etag;
        _tab = Locales.Contains(site.Lang) ? site.Lang : Locales[0];
        Draft = initial.Page.Values.Copy();
        _savedKey = Draft.Key();
        Edited(structural: true);
    }

    /// <summary>The site's languages, in its order: a field per language and a blocks tab each.</summary>
    public IReadOnlyList<string> Locales { get; }

    public SitePageDraft Draft { get; private set; }

    public List<SiteBlock> Blocks => Draft.BlocksFor(Tab);

    public bool IsPublished => Page.Summary.IsPublished;

    public bool CanSave => IsDirty && Problem == null && Busy == null;

    public bool CanPublish => Problem == null && Busy == null;

    public bool CanAddBlock => Blocks.Count < SiteRules.BlocksMax;

    public string Heading => Page.Summary.Title(_site.Lang);

    public bool IsBusyWith(string what) => Busy == what;

    partial void OnBusyChanged(string? value)
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanPublish));
    }

    partial void OnProblemChanged(string? value)
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanPublish));
    }

    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(CanSave));

    partial void OnTabChanged(string value)
    {
        OnPropertyChanged(nameof(Blocks));
        OnPropertyChanged(nameof(CanAddBlock));
        DraftVersion++;
    }

    partial void OnPageChanged(SitePage value)
    {
        OnPropertyChanged(nameof(IsPublished));
        OnPropertyChanged(nameof(Heading));
    }

    public void Edited(bool structural = false)
    {
        Problem = SiteRules.PageProblem(Draft);
        IsDirty = Draft.Key() != _savedKey;
        OnPropertyChanged(nameof(CanAddBlock));
        if (structural) DraftVersion++;
    }

    private void Apply(SitePageResult result)
    {
        Page = result.Page;
        Etag = result.Etag;
        Draft = result.Page.Values.Copy();
        _savedKey = Draft.Key();
        Edited(structural: true);
    }

    public void SetTitle(string lang, string value)
    {
        if (lang == "ar") Draft.TitleAr = value;
        else Draft.TitleEn = value;
        Edited();
    }

    public void SetSlug(string value)
    {
        Draft.Slug = value.ToLowerInvariant();
        Edited();
    }

    public void SetDescription(string lang, string value)
    {
        if (lang == "ar") Draft.DescriptionAr = value;
        else Draft.DescriptionEn = value;
        Edited();
    }

    public void AddBlock()
    {
        if (!CanAddBlock) return;
        Blocks.Add(SiteRules.NewBlock(AddType, Blocks));
        Edited(structural: true);
    }

    public void MoveBlock(int index, int by)
    {
        var list = Blocks;
        var to = index + by;
        if (index < 0 || index >= list.Count || to < 0 || to >= list.Count) return;
        var block = list[index];
        list.RemoveAt(index);
        list.Insert(to, block);
        Edited(structural: true);
    }

    public void RemoveBlock(int index)
    {
        var list = Blocks;
        if (index < 0 || index >= list.Count) return;
        list.RemoveAt(index);
        Edited(structural: true);
    }

    /// <summary>Changes one field of a block as the person types (no rebuild).</summary>
    public void EditBlock(int index, Action<SiteBlock> change)
    {
        if (index < 0 || index >= Blocks.Count) return;
        change(Blocks[index]);
        Edited();
    }

    /// <summary>A watch address or a bare id, kept as the id (the web's videoIdFrom).</summary>
    public void SetVideo(int index, string value) => EditBlock(index, b => b.VideoId = SiteRules.VideoIdFrom(value));

    /// <summary>How many: within 1 and the type's maximum; anything else is 1, as the web's number field.</summary>
    public void SetCount(int index, int value) => EditBlock(index, b => b.Count = value < 1 ? 1 : Math.Min(value, SiteRules.CountMax(b.Type)));

    public async Task UploadImageAsync(int index, string path)
    {
        if (Busy != null || index < 0 || index >= Blocks.Count) return;
        var block = Blocks[index];
        Busy = "img:" + index;
        try
        {
            var url = await _site.UploadAsync(_channelId, path, Busy, _ => Notice = new SiteNotice("studio.site.pages.errors.blocks_invalid", true));
            if (url == null) return;
            block.Url = url;
            Edited(structural: true);
        }
        finally
        {
            Busy = null;
        }
    }

    private string ErrorKey(Exception e) =>
        e is StudioApiException { Status: 412 } ? "studio.site.pages.errors.changed_elsewhere" : SiteViewModel.PageErrorKey((e as StudioApiException)?.Code);

    /// <summary>Saves the page; with <paramref name="status"/>, publishes it or puts it back to draft at the same time.</summary>
    public async Task SaveAsync(string? status = null)
    {
        if (status == null ? !CanSave : !CanPublish) return;
        Busy = status == null ? "save" : "publish";
        Notice = null;
        try
        {
            Apply(await _api.SavePageAsync(_channelId, Page.Id, Draft, status, Etag));
            Notice = new SiteNotice("studio.site.pages.saved", false);
        }
        catch (Exception e)
        {
            Logger.Warn("Site page save failed", e);
            Notice = new SiteNotice(ErrorKey(e), true);
        }
        finally
        {
            Busy = null;
        }
    }

    public Task TogglePublishAsync() => SaveAsync(IsPublished ? "draft" : "published");

    /// <summary>The saved page in the blocks tab's language on the real site (drafts show only with the preview's token).</summary>
    public async Task PreviewAsync()
    {
        if (Busy != null) return;
        Busy = "preview";
        try
        {
            var url = await _api.PreviewAsync(_channelId, null);
            var u = new UriBuilder(url) { Path = "/" + Tab + "/" + Uri.EscapeDataString(Page.Summary.Slug) + "/" };
            _site.OpenUrl(u.Uri.ToString());
            Notice = new SiteNotice("studio.site.pages.previewOpened", false);
        }
        catch (Exception e)
        {
            Logger.Warn("Site page preview failed", e);
            Notice = new SiteNotice("studio.site.pages.errors.generic", true);
        }
        finally
        {
            Busy = null;
        }
    }

    /// <summary>Restore: version <paramref name="index"/> (newest first) becomes the page again; the current one is kept.</summary>
    public async Task RestoreAsync(int index)
    {
        if (Busy != null) return;
        Busy = "restore";
        Notice = null;
        try
        {
            Apply(await _api.RestorePageAsync(_channelId, Page.Id, index));
            Notice = new SiteNotice("studio.site.pages.saved", false);
        }
        catch (Exception e)
        {
            Logger.Warn("Site page restore failed", e);
            Notice = new SiteNotice(ErrorKey(e), true);
        }
        finally
        {
            Busy = null;
        }
    }

    public async Task DeleteAsync()
    {
        if (Busy != null) return;
        if (!await _site.Confirm("studio.site.pages.deleteConfirm", Array.Empty<object>())) return;
        Busy = "delete";
        try
        {
            await _api.DeletePageAsync(_channelId, Page.Id);
            Busy = null;
            _site.CloseEditor();
        }
        catch (Exception e)
        {
            Logger.Warn("Site page delete failed", e);
            Notice = new SiteNotice(ErrorKey(e), true);
        }
        finally
        {
            Busy = null;
        }
    }
}
