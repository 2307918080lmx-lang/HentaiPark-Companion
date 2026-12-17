using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Park.Core.Models;

namespace Park.Engine.Network;

internal static class SiteRequests
{
    private static SourceError Invalid() => new("CONFIG", "站点设置无效");
    private static bool Token(string name) => Regex.IsMatch(name, @"\A[!#$%&'*+.^_\x60|~0-9a-zA-Z-]+\z");
    internal static Dictionary<string,string> Headers(JsonObject settings)
    {
        var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var raw = settings["siteRequestHeaders"]?.GetValue<string>()?.Trim() ?? "";
        if (raw.Length > 16384) throw Invalid();
        if (raw.Length > 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Invalid();
                foreach (var field in doc.RootElement.EnumerateObject())
                {
                    var key = field.Name.ToLowerInvariant();
                    if (!Token(key) || key.StartsWith("proxy-") || key.StartsWith("sec-") ||
                        key is "cookie" or "set-cookie" or "host" or "connection" or "content-length" or "transfer-encoding" or "upgrade" or "te" or "trailer" or "user-agent" or "accept-encoding" ||
                        field.Value.ValueKind != JsonValueKind.String || field.Value.GetString() is not string value ||
                        value.Any(c => c < 32 || c > 126) || !result.TryAdd(key,value) || result.Count > 32) throw Invalid();
                }
            }
            catch (JsonException) { throw Invalid(); }
        }
        var ua = settings["siteUserAgent"]?.GetValue<string>() ?? "";
        if (ua.Length > 1024 || ua.Any(c => c < 32 || c > 126)) throw Invalid();
        if (ua.Trim().Length > 0) result["User-Agent"] = ua.Trim();
        return result;
    }

    internal static Dictionary<string,string> Cookies(string text)
    {
        if (text.Length > 16384 || text.Any(char.IsControl)) throw Invalid();
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        text = text.Trim();
        if (text.StartsWith("Cookie:",StringComparison.OrdinalIgnoreCase)) text = text[7..];
        foreach (var part in text.Split(';'))
        {
            var pair = part.Trim().Split('=',2);
            if (pair.Length != 2 || !Token(pair[0]) || pair[1].Any(c => c <= 32 || c > 126 || c is '"' or ',' or '\\') ||
                !result.TryAdd(pair[0],pair[1]) || result.Count > 128) throw Invalid();
        }
        return result;
    }
}
