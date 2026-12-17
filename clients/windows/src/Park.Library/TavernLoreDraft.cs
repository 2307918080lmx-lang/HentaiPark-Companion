using System.Text.Json;
using Park.Core.Configuration;
using Park.Native;
using Park.Native.Bindings;

namespace Park.Library;
public sealed record LoreEntryField(string Id,string Label,string Keywords,string Text);
public sealed class TavernLoreDraft
{
    readonly string? id;readonly AppSettings.PlaybackHistoryScope scope;readonly WindowProgress store;
    readonly string key;readonly SemaphoreSlim gate=new(1,1);string? previous;string initial;
    public string Content{get;private set;}public bool Recovered{get;}public bool Private=>!scope.Enabled;
    internal TavernLoreDraft(string? id,AppSettings.PlaybackHistoryScope scope,TavernEditor editor,WindowProgress store){
        this.id=id;this.scope=scope;this.store=store;key=editor.Key;initial=Content=editor.Content;
        Recovered=editor.Recovered;previous=Recovered?Content:null;
    }
    static string Text(JsonElement obj,string key)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
    static JsonElement Fields(JsonElement root)=>root.TryGetProperty("data",out var sub)&&sub.ValueKind==JsonValueKind.Object?sub:root;
    static string[] Prefix(JsonElement root)=>root.TryGetProperty("data",out var sub)&&sub.ValueKind==JsonValueKind.Object?["data"]:[];
    public string Name{get{using var doc=JsonDocument.Parse(Content);return Text(Fields(doc.RootElement),"name");}}
    public LoreEntryField[] Entries(){
        using var d=JsonDocument.Parse(Content);if(!Fields(d.RootElement).TryGetProperty("entries",out var all))return [];
        var result=new List<LoreEntryField>();void Add(string id,JsonElement e){
            if(e.ValueKind!=JsonValueKind.Object)return;var keys=e.TryGetProperty("keys",out var k)?k:e.TryGetProperty("key",out k)?k:default;
            string kw=keys.ValueKind==JsonValueKind.Array?string.Join("\n",keys.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString())):"";
            var title=Text(e,"comment");if(title.Length==0)title=Text(e,"name");if(title.Length==0)title=kw.Split('\n')[0];if(title.Length==0)title=id;
            result.Add(new(id,title,kw,Text(e,"content")));
        }
        if(all.ValueKind==JsonValueKind.Array){int i=0;foreach(var e in all.EnumerateArray())Add((i++).ToString(),e);}
        if(all.ValueKind==JsonValueKind.Object)foreach(var kv in all.EnumerateObject())Add(kv.Name,kv.Value);return [..result];
    }
    void Set(string[] path,string value){
        using var d=JsonDocument.Parse(Content);Content=ParkFfiMethods.EditTavernField(Content,[..Prefix(d.RootElement),..path],value);
    }
    public async Task<string?> AppendEntriesAsync(Stream? input,CancellationToken ct=default){
        if(input==null)return null;
        var original=Content;var before=Entries().Select(e=>e.Id).ToHashSet(StringComparer.Ordinal);
        var bytes=await ParkDatabase.ReadTavernFileAsync(input,12*1024*1024,ct);
        var merged=await Task.Run(()=>ParkFfiMethods.ImportTavernEntries(original,bytes),ct);
        ct.ThrowIfCancellationRequested();
        if(System.Text.Encoding.UTF8.GetByteCount(merged)>12*1024*1024)throw new InvalidDataException("resource too large");
        if(Content!=original)throw new InvalidOperationException("stale editor");
        Content=merged;return Entries().FirstOrDefault(e=>!before.Contains(e.Id))?.Id;
    }
    public void NameBook(string name){if(name!=Name)Set(["name"],JsonSerializer.Serialize(name));}
    public string AddEntry(){
        using var d=JsonDocument.Parse(Content);var fields=Fields(d.RootElement);
        const string empty="""{"keys":[],"content":"","enabled":true}""";
        if(fields.TryGetProperty("entries",out var all)&&all.ValueKind==JsonValueKind.Array){var id=all.GetArrayLength().ToString();Set(["entries","-"],empty);return id;}
        if(all.ValueKind==JsonValueKind.Object){int n=0;while(all.TryGetProperty(n.ToString(),out _))n++;Set(["entries",n.ToString()],empty);return n.ToString();}
        Set(["entries"],"["+empty+"]");return "0";
    }
    public void UpdateEntry(string entry,string keywords,string body){
        var before=Entries().Single(x=>x.Id==entry);
        if(body!=before.Text)Set(["entries",entry,"content"],JsonSerializer.Serialize(body));
        if(keywords!=before.Keywords){
            var tokens=keywords.Split(['\r','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            string serialized=JsonSerializer.Serialize(tokens);
            using var d=JsonDocument.Parse(Content);var all=Fields(d.RootElement).GetProperty("entries");
            var e=all.ValueKind==JsonValueKind.Object?all.GetProperty(entry):all[int.Parse(entry)];
            var legacy=e.TryGetProperty("key",out _);if(!legacy||e.TryGetProperty("keys",out _))Set(["entries",entry,"keys"],serialized);
            if(legacy)Set(["entries",entry,"key"],serialized);
        }
    }
    public void RemoveEntry(string entry){
        using var d=JsonDocument.Parse(Content);Content=ParkFfiMethods.RemoveTavernField(Content,[..Prefix(d.RootElement),"entries",entry]);
    }
    void Auth(Action op)=>AppSettings.Instance.CommitPlaybackIfAllowed(scope,op);
    async Task Draft(string value,CancellationToken ct){
        if(Private||value==(previous??initial))return;
        if(!await store.WriteLoreDraftAsync(key,value,previous,Auth,ct).ConfigureAwait(false))throw new InvalidOperationException("privacy_changed");
        previous=value;
    }
    public async Task SaveDraftAsync(CancellationToken ct=default){
        string snapshot=Content;await gate.WaitAsync(ct).ConfigureAwait(false);try{await Draft(snapshot,ct).ConfigureAwait(false);}finally{gate.Release();}
    }
    public async Task<string> PublishAsync(bool copy,CancellationToken ct=default){
        string snapshot=Content;await gate.WaitAsync(ct).ConfigureAwait(false);try{
            await Draft(snapshot,ct).ConfigureAwait(false);
            Action<Action> auth=Private?op=>op():Auth;
            return await store.PublishLoreAsync(id,key,snapshot,Private,copy,auth,ct).ConfigureAwait(false);
        }finally{gate.Release();}
    }
}
