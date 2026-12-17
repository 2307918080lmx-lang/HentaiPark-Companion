using System.Text.Json;
using System.Text.Json.Nodes;
using Park.Core;
using Park.Core.Localization;

namespace Park.App.Services;

internal static class ContentTranslation
{
    internal static async Task<string> TranslateAsync(string text, CancellationToken ct)
    {
        var language = PublicContract.Languages.First(language => language.Id == L.CurrentLocale).TranslationId;
        var url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&dt=t&tl=" +
            Uri.EscapeDataString(language) + "&q=" + Uri.EscapeDataString(text);
        var options = JsonSerializer.SerializeToElement(new { url, followRedirects = false, timeout = 12000 });
        var response = await AppHost.Instance.Http.SendSourceRequestAsync("_translation", ["translate.googleapis.com"], "native", options, ct);
        if (response.Status is < 200 or >= 300 || response.Body.Length > 512000 ||
            JsonNode.Parse(response.Body) is not JsonArray rows || rows.FirstOrDefault() is not JsonArray sentences)
            throw new InvalidDataException();
        var translated = string.Concat(sentences.OfType<JsonArray>().Select(row => row.FirstOrDefault()?.GetValue<string>())).Trim();
        if (translated.Length == 0) throw new InvalidDataException();
        return translated;
    }
}
