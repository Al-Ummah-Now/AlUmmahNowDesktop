using System.Text.Json;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;

namespace AlUmmahNow.Admin.Brands;

/// <summary>
/// Admin is one app for every brand: staff pick the brand and the app remembers it (wiki AUN-TENANTS 3.5). Each brand has its
/// own folder with its own sign-in, settings, push registration and log, so nothing of one is read while another is open.
/// Al Ummah Now's is the app's folder itself, as it was before there were others.
/// </summary>
public sealed class AdminBrands
{
    /// <summary>
    /// Choosing a brand waits for the approved design. Until this is on, the app opens Al Ummah Now only and looks as it did,
    /// however many brands the list has (as in Tools).
    /// </summary>
    public static bool ChooserApproved => false;

    /// <summary>What the app offers now.</summary>
    public static IReadOnlyList<BrandInfo> Offered => ChooserApproved ? AdminBrandList.All : AdminBrandList.All.Where(b => b.Id == BrandInfo.DefaultId).ToList();

    private static readonly Logger Logger = Log.For("brands");

    private readonly string _root;

    /// <param name="root">The app's data folder (%LOCALAPPDATA%\AlUmmahNowAdmin).</param>
    /// <param name="all">The brands to choose from: <see cref="Offered"/>.</param>
    public AdminBrands(string root, IReadOnlyList<BrandInfo> all)
    {
        if (all.Count == 0) throw new ArgumentException("no brands", nameof(all));
        _root = root;
        All = all;
        Current = all.FirstOrDefault(b => b.Id == Saved()) ?? all.FirstOrDefault(b => b.Id == BrandInfo.DefaultId) ?? all[0];
    }

    public IReadOnlyList<BrandInfo> All { get; }

    /// <summary>The open brand, for as long as this process runs.</summary>
    public BrandInfo Current { get; }

    /// <summary>With one brand there is nothing to choose, and nothing says so.</summary>
    public bool ShowsChooser => All.Count > 1;

    /// <summary>The open brand's folder.</summary>
    public string Folder => FolderOf(_root, Current);

    /// <summary>The layout of aun-core: another brand's is <c>aun-tenants/&lt;id&gt;/</c> in the same folder.</summary>
    public static string FolderOf(string root, BrandInfo brand) => brand.Id == BrandInfo.DefaultId ? root : Path.Combine(root, "aun-tenants", brand.Id);

    /// <summary>
    /// The brand the next start opens; false for the open one. The caller ends this one's push registration first and starts the
    /// app again: no session, service or cache of a brand lives on into another.
    /// </summary>
    public bool Choose(string id)
    {
        var brand = All.FirstOrDefault(b => b.Id == id) ?? throw new ArgumentException("not a brand of this app: " + id, nameof(id));
        if (brand.Id == Current.Id) return false;
        Directory.CreateDirectory(_root);
        var temp = ChoicePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(new Choice { Brand = brand.Id }));
            File.Move(temp, ChoicePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }

        return true;
    }

    private string ChoicePath => Path.Combine(_root, "brand.json");

    private string? Saved()
    {
        try
        {
            return File.Exists(ChoicePath) ? JsonSerializer.Deserialize<Choice>(File.ReadAllText(ChoicePath))?.Brand : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Logger.Warn("the chosen brand is unreadable: " + ex.GetType().Name);
            return null;
        }
    }

    private sealed class Choice
    {
        public string? Brand { get; set; }
    }
}
