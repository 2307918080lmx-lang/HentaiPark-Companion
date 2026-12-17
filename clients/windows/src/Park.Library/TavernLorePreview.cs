using Park.Native.Bindings;
using System.Text.Json;

namespace Park.Library;

public sealed record TavernLoreMatch(string Entry,string Reason,string Key,string Round);
public sealed record TavernLorePreview(int Count,TavernLoreMatch[] Rows)
{
    internal static TavernLorePreview Evaluate(string book,string message)
    {
        using var json=JsonDocument.Parse(ParkFfiMethods.PreviewTavernBook(book,message));
        var result=json.RootElement;
        static string Text(JsonElement row,string key)=>row.TryGetProperty(key,out var v)&&
            v.ValueKind is JsonValueKind.String or JsonValueKind.Number?v.ToString():"";
        return new(result.GetProperty("count").GetInt32(),result.GetProperty("explanations").EnumerateArray()
            .Select(e=>new TavernLoreMatch(Text(e,"entry"),Text(e,"reason"),Text(e,"key"),Text(e,"round"))).ToArray());
    }
}
