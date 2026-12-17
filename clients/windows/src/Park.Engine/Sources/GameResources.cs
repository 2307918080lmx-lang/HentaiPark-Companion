using System.Text.Json.Nodes;
using Park.Core.Configuration;
using Park.Core.Models;
using Park.Engine.Runtime;
using Park.Native;
using Park.Native.Bindings;

namespace Park.Engine.Sources;

public sealed record GameMenu(string Source, string Work, string Script, HostGameOffers Offers) : IDisposable
{
    public void Dispose() => Offers.Dispose();
}

public sealed partial class SourceManager
{
    public async Task<GameMenu> GameMenuAsync(string source, string work, CancellationToken token, ReviewSitePage? review = null)
    {
        var installed = RequireSource(source);
        var digest = installed.ScriptSha256;
        SourceManifest? manifest = null;
        var entries = await InvokeRawAsync(installed, "gameResources", [work], token, value => manifest = value, review, digest);
        if (entries is not JsonArray || manifest is null) throw new SourceError("PARSE", "资源列表无效");
        var offers = await Task.Run(() => ParkFfiMethods.OpenHostGameOffers(source, work, manifest.RawManifest.ToJsonString(),
            entries.ToJsonString(), AppPaths.CacheDir, AppSettings.Instance.Proxy, WindowsTrust.Roots()), token);
        return new GameMenu(source, work, digest, offers);
    }

    public async Task<GameLinks> ResolveGameAsync(GameMenu menu, string edition, string channel, string? confirmedReply,
        CancellationToken token, ReviewSitePage? review = null)
    {
        var installed = RequireSource(menu.Source);
        var current = await InvokeRawAsync(installed, "gameResources", [menu.Work], token, review: review, expectedScript: menu.Script);
        if (current is not JsonArray) throw new SourceError("PARSE", "资源列表无效");
        using var choice = menu.Offers.Authorize(edition, channel, confirmedReply, current.ToJsonString());
        JsonObject envelope;
        try
        {
            // 获取渠道可能回复原站。该调用只运行一次，任何确认链接都交回用户。
            var value = await InvokeRawAsync(installed, "resolveGameResource", [menu.Work, edition, channel], token, expectedScript: menu.Script);
            envelope = new JsonObject { ["ok"] = true, ["value"] = value?.DeepClone() };
        }
        catch (SourceError error) when (error.Code == "CONFIRM_REQUIRED")
        {
            envelope = new JsonObject { ["ok"] = false, ["error"] = new JsonObject { ["code"] = error.Code, ["url"] = error.Url } };
        }
        return choice.Resolved(envelope.ToJsonString());
    }
}
