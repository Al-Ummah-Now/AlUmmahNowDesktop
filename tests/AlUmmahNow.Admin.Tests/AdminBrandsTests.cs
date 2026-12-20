using AlUmmahNow.Admin.Auth;
using AlUmmahNow.Admin.Brands;
using AlUmmahNow.CoreBridge;
using Xunit;

namespace AlUmmahNow.Admin.Tests;

/// <summary>Admin is one app for every brand, and nothing of one is read while another is open (wiki AUN-TENANTS 3.5).</summary>
[Trait("Brand", "any")]
public sealed class AdminBrandsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "aun-brands-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static BrandInfo Brand(string id) => new(id, id, id, true, id + ".test", Hosts(id + ".test"), Hosts("qa." + id + ".test"));

    private static BrandHosts Hosts(string d) => new("api." + d, "auth." + d, "admin-api." + d, d, "go." + d, d, "https://" + d, "v", "s", "a");

    private AdminBrands Open(params string[] ids) => new(_root, ids.Select(Brand).ToList());

    [Fact]
    public void Al_Ummah_Now_keeps_the_apps_own_folder()
    {
        // Where its sign-in (secure) and settings.json have always been: an update signs nobody out
        Assert.Equal("AlUmmahNowAdmin", AdminApp.DataFolder);
        Assert.Equal("alummahnow-admin://auth/callback", AdminRedirect.Uri);
        Assert.Equal("al-ummah-now-admin", AdminApp.InstanceKey);
        var brands = new AdminBrands(_root, AdminBrandList.All);
        Assert.Equal(BrandInfo.DefaultId, brands.Current.Id);
        Assert.Equal(_root, brands.Folder);
        Assert.Equal("288b80b9-ecc6-4927-8b5a-bded5aa00e55", brands.Current.Production.AdminClient);
        Assert.False(Directory.Exists(_root), "opening the app with nothing chosen writes nothing");
    }

    [Fact]
    public void Each_brand_has_a_folder_of_its_own_and_the_choice_is_remembered()
    {
        var first = Open("default", "other");
        Assert.True(first.Choose("other"));
        Assert.Equal("default", first.Current.Id); // until the app starts again

        var second = Open("default", "other");
        Assert.Equal("other", second.Current.Id);
        Assert.Equal(Path.Combine(_root, "aun-tenants", "other"), second.Folder);
        Assert.Equal("https://admin-api.other.test/", second.Current.Production.AdminApi.AbsoluteUri);

        Assert.True(second.Choose("default"));
        Assert.Equal(_root, Open("default", "other").Folder);
    }

    [Fact]
    public void Choosing_the_open_brand_does_nothing_and_an_unknown_one_is_refused()
    {
        var brands = Open("default", "other");
        Assert.False(brands.Choose("default"));
        Assert.Throws<ArgumentException>(() => brands.Choose("../other"));
        Assert.False(Directory.Exists(_root));
    }

    [Theory]
    [InlineData("{\"Brand\":\"gone\"}")]
    [InlineData("not json")]
    [InlineData("null")]
    public void A_choice_that_cannot_be_opened_opens_Al_Ummah_Now(string saved)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "brand.json"), saved);
        Assert.Equal("default", Open("default", "other").Current.Id);
    }

    [Fact]
    public void No_chooser_is_shown_before_its_design_is_approved_nor_with_one_brand()
    {
        Assert.False(AdminBrands.ChooserApproved);
        Assert.Equal("default", Assert.Single(AdminBrands.Offered).Id);
        Assert.False(new AdminBrands(_root, AdminBrands.Offered).ShowsChooser);
        Assert.True(Open("default", "other").ShowsChooser);
    }

    [Theory]
    [InlineData("default", "{\"sub\":\"u\"}", true)]
    [InlineData("other", "{\"sub\":\"u\"}", false)]
    [InlineData("other", "{\"tenant_id\":\"other\"}", true)]
    [InlineData("default", "{\"tenant_id\":\"other\"}", false)]
    [InlineData("default", "{\"tenant_id\":\"default\",\"properties\":{\"tenantId\":\"other\"}}", false)]
    [InlineData("default", "{\"tenant_id\":7}", false)]
    public void A_token_is_the_brands_it_names(string brand, string claims, bool own) =>
        Assert.Equal(own, BrandToken.Belongs(brand, "h." + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(claims)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".s"));

    [Fact]
    public void A_token_that_cannot_be_read_names_no_brand()
    {
        Assert.True(BrandToken.Belongs("default", "opaque"));
        Assert.False(BrandToken.Belongs("other", "opaque"));
    }

    [Fact]
    public void Released_builds_list_no_made_up_brand()
    {
        var built = AppBrand.Current.Id;
        Assert.Contains(AdminBrandList.All, b => b.Id == built);
        if (built == BrandInfo.DefaultId) Assert.DoesNotContain(AdminBrandList.All, b => b.Id == "testbrand");
    }
}
