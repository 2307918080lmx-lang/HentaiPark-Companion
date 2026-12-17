using System.Text.Json;
namespace Park.Library;
public sealed record RecordingRow(string Id,string Source,string Work,string Title,string Started,string Status,long Bytes,double Seconds,uint[] Volumes,bool Unavailable)
{
    public bool CanDelete=>!Unavailable&&Status is "finished" or "interrupted" or "failed";
    public bool CanPlay=>CanDelete&&Volumes.Length>0;
    internal bool Matches(IEnumerable<RecordingRow> rows){
        var r=rows.SingleOrDefault(x=>x.Id==Id);return r!=null&&r.CanDelete&&r.Source==Source&&r.Work==Work&&r.Started==Started&&r.Status==Status&&r.Title==Title&&r.Bytes==Bytes&&r.Seconds==Seconds&&r.Volumes.SequenceEqual(Volumes);
    }
    internal static RecordingRow[] Parse(string raw){
        using var d=JsonDocument.Parse(raw);static string Text(JsonElement e,string key)=>e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
        var output=new List<RecordingRow>();
        foreach(var e in d.RootElement.EnumerateArray()){
            var id=Text(e,"id");if(!Guid.TryParseExact(id,"D",out _))continue;
            var parts=e.GetProperty("volumes").EnumerateArray().Select(v=>v.GetUInt32()).ToArray();
            output.Add(new(id,Text(e,"source"),Text(e,"work"),Text(e,"title"),Text(e,"startedAt"),Text(e,"status"),e.TryGetProperty("bytes",out var b)&&b.TryGetInt64(out var bytes)?bytes:0,
                e.TryGetProperty("seconds",out var t)&&t.TryGetDouble(out var sec)?sec:0,parts,e.TryGetProperty("unavailable",out var u)&&u.ValueKind==JsonValueKind.True));
        }return [..output];
    }
}
