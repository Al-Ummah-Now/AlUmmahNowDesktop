using System.Text;
using System.Text.Json;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.Admin.Brands;

/// <summary>
/// Whose a token is, by aun-core's rule: every tenant it names must be the brand's. One that names none is Al Ummah Now's, as all
/// were before there were brands. Only keeps brands apart on this computer: the servers check the signature. Goes away when the
/// core does this itself (docs/BRANDS.md, "The core").
/// </summary>
public static class BrandToken
{
    public static bool Belongs(string brandId, string token)
    {
        var named = Tenants(token);
        return named.Count == 0 ? brandId == BrandInfo.DefaultId : named.All(t => t == brandId);
    }

    private static List<string> Tenants(string token)
    {
        var named = new List<string>();
        if (token.Split('.') is not [_, var payload, ..]) return named;
        try
        {
            var base64 = payload.Replace('-', '+').Replace('_', '/');
            using var claims = JsonDocument.Parse(Convert.FromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '=')));
            Read(claims.RootElement);
            if (claims.RootElement.ValueKind == JsonValueKind.Object && claims.RootElement.TryGetProperty("properties", out var properties)) Read(properties);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or DecoderFallbackException)
        {
            // Not a JWT: it names none
        }

        return named;

        void Read(JsonElement from)
        {
            if (from.ValueKind != JsonValueKind.Object) return;
            foreach (var key in new[] { "tenant_id", "tenantId" })
            {
                // One that is not text can be no brand's
                if (from.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null)
                    named.Add(value.ValueKind == JsonValueKind.String ? value.GetString()! : "?");
            }
        }
    }
}
