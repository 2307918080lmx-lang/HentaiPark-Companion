using System.Text.Json;

namespace Park.Library;

/// <summary>世界书只读展示，不把规范化字段写回导入原件；保留数组与具名词条顺序。</summary>
public sealed record TavernBookLine(string Label,string Text)
{
    public static TavernBookLine[] Read(string json)
    {
        using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
        static bool Entries(JsonElement e,out JsonElement v){
            v=default;return e.ValueKind==JsonValueKind.Object&&e.TryGetProperty("entries",out v)&&
                v.ValueKind is JsonValueKind.Array or JsonValueKind.Object;
        }
        if(!Entries(root,out var entries)&&(!root.TryGetProperty("data",out var data)||!Entries(data,out entries)))return [];
        var output=new List<TavernBookLine>();
        void Add(JsonElement item,string key){
            if(item.ValueKind!=JsonValueKind.Object)return;
            string? String(string k)=>item.TryGetProperty(k,out var val)&&val.ValueKind==JsonValueKind.String?val.GetString():null;
            var title=String("name")??String("comment");
            if(string.IsNullOrWhiteSpace(title)&&item.TryGetProperty("keys",out var keys)&&keys.ValueKind==JsonValueKind.Array)
                title=string.Join(", ",keys.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()));
            output.Add(new(string.IsNullOrWhiteSpace(title)?key:title,String("content")??""));
        }
        if(entries.ValueKind==JsonValueKind.Object)foreach(var el in entries.EnumerateObject())Add(el.Value,el.Name);
        else foreach(var e in entries.EnumerateArray())Add(e,(output.Count+1).ToString());
        return output.ToArray();
    }
}