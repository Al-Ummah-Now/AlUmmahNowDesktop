using AlUmmahNow.Core;
using Xunit;

namespace AlUmmahNow.CoreBridge.Native.Tests;

/// <summary>What the core does with a brand: Al Ummah Now's data stays where it is, another's is apart, and the two never mix.</summary>
public class BrandTenantTests
{
    /// <summary>Al Ummah Now on a test's own server.</summary>
    internal static BrandTenant Local(string server, string id = BrandInfo.DefaultId) => new(id, new Uri(server), new Uri(server));

    [Fact]
    public void Al_Ummah_Nows_files_and_hosts_are_the_ones_it_had()
    {
        foreach (var hosts in new[] { AppBrand.Current.Production, AppBrand.Current.Qa })
        {
            var tenant = new BrandTenant(AppBrand.Current, hosts);
            Assert.True(tenant.Core.IsDefault());
            Assert.Equal(hosts.Auth.AbsoluteUri.TrimEnd('/'), tenant.Core.AuthUrl());
            Assert.Equal(hosts.VideosApi.AbsoluteUri.TrimEnd('/'), tenant.Core.ApiUrl());
            Assert.Equal("/data/studio/uploads", tenant.Core.Path("/data/studio/uploads"));
            Assert.Equal("aun/auth/active", tenant.Core.StorageKey("aun/auth/active"));
        }
    }

    [Fact]
    public void Another_brands_files_and_clients_are_its_own()
    {
        var other = Local("http://127.0.0.1:9", "other");
        Assert.EndsWith("aun-tenants/other/uploads", other.Core.Path("/data/studio/uploads").Replace('\\', '/'));
        var wrong = Assert.Throws<AunException.Unauthorized>(() =>
            ApiClient.ForTenant(other.Core, new ApiClientConfig("https://api.example.org", "test", null, 1_000, 0, AunClient.FromUserAgent("TestWindows/1.0.0")), null));
        Assert.Equal("wrong_tenant", wrong.@code);
    }
}
