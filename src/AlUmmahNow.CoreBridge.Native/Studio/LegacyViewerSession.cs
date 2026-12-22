using System.Text;
using System.Text.Json;
using AlUmmahNow.CoreBridge.Logging;

namespace AlUmmahNow.CoreBridge.Native.Studio;

/// <summary>
/// The viewer apps kept one session of their own ("auth.session") before they used the core's accounts. This moves it
/// into the core's record once, so an update signs nobody out.
/// </summary>
public static class LegacyViewerSession
{
    private const string OldKey = "auth.session";

    /// <summary>What the old account id was, and the core's id for the same person.</summary>
    public sealed record Moved(string OldId, string UserId);

    /// <summary>Call before the accounts are first read. Null when there was nothing to move.</summary>
    public static Moved? MoveTo(ISecureStore store, string brandId)
    {
        try
        {
            if (store.Get(OldKey) is not { } data) return null;
            var prefix = (brandId == "default" ? "" : "aun-tenants/" + brandId + "/") + "aun/auth/";
            Moved? moved = null;
            // Accounts the core already holds are newer than this session
            if (store.List(prefix + "account/").Length == 0 && Read(data) is { } session)
            {
                var record = new Dictionary<string, object?> { ["info"] = session.Info, ["tokens"] = session.Tokens };
                if (brandId != "default") record["tenant"] = brandId;
                store.Set(prefix + "account/" + session.Moved.UserId, JsonSerializer.SerializeToUtf8Bytes(record));
                store.Set(prefix + "active", Encoding.UTF8.GetBytes(session.Moved.UserId));
                moved = session.Moved;
            }

            store.Delete(OldKey);
            return moved;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            Log.For("auth").Warn("the earlier session could not be moved", ex);
            return null;
        }
    }

    private static (Moved Moved, object Info, object Tokens)? Read(byte[] data)
    {
        using var doc = JsonDocument.Parse(data);
        var access = Text(doc.RootElement, "Access");
        var refresh = Text(doc.RootElement, "Refresh");
        if (access == null || refresh == null || Claims(access) is not { } claims) return null;
        var id = Text(doc.RootElement, "IdToken");
        var idClaims = id == null ? null : Claims(id);
        var props = claims.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object ? p : claims;
        // As the core names an account: properties.id, else the subject
        var userId = Text(props, "id") ?? Text(claims, "sub");
        if (userId == null) return null;
        var expires = doc.RootElement.TryGetProperty("ExpiresAt", out var e) && e.TryGetDateTimeOffset(out var at) ? at.ToUnixTimeMilliseconds() : 0;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var info = new
        {
            user_id = userId,
            email = Text(claims, "email") ?? Text(props, "email"),
            display_name = (idClaims is { } c ? Text(c, "name") : null) ?? Text(claims, "name") ?? Text(props, "name"),
            avatar_url = (string?)null,
            active_channel_id = (string?)null,
            needs_reauth = false,
            added_at_ms = now,
            last_used_at_ms = now,
        };
        var tokens = new { access_token = access, refresh_token = refresh, id_token = id, expires_at_ms = expires, scope = (string?)null };
        return (new Moved(Text(claims, "sub") ?? userId, userId), info, tokens);
    }

    private static JsonElement? Claims(string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=')));
            return doc.RootElement.Clone();
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
