using System.Text.Json;
using System.Text.Json.Nodes;
using Park.Core.Configuration;
using Park.Core.Models;

namespace Park.Library;

// 手机 v0.16.1 同名 JSON 文件、(source,url) 主键与原始作品 ID；不另存播放秒数。
public sealed record AuthorPlaylist(string Source,string Url,string Author,JsonObject[] Items,string Current)
{
    public int Index => Array.FindIndex(Items,x=>(string?)x["id"]==Current);
    public AuthorPlaylist? Visible(Func<WorkItem,bool> blocked)
    {
        if (blocked(WorkItem.FromJson(Source,new JsonObject{["id"]="",["authors"]=new JsonArray(Author)},"video"))) return null;
        var allowed=Items.Where(x=>!blocked(WorkItem.FromJson(Source,x,"video"))).ToArray();
        return allowed.Length==0 ? null : this with {Items=allowed,Current=allowed.Any(x=>(string?)x["id"]==Current)?Current:(string)allowed[0]["id"]!};
    }
}

public sealed class AuthorPlaylistStore
{
    public static AuthorPlaylistStore Instance {get;}=new();
    private static readonly JsonSerializerOptions Options=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    private readonly SemaphoreSlim gate=new(1);
    private static string FilePath=>Path.Combine(AppPaths.DataRoot,"author_playlists.json");
    private static async Task<AuthorPlaylist[]> ReadAsync(CancellationToken ct)
    {
        if(!File.Exists(FilePath))return [];
        var rows=JsonSerializer.Deserialize<AuthorPlaylist[]>(await File.ReadAllTextAsync(FilePath,ct),Options)??throw new InvalidDataException();
        var keys=new HashSet<(string,string)>();
        foreach(var row in rows)
            if(row is null||string.IsNullOrWhiteSpace(row.Source)||string.IsNullOrWhiteSpace(row.Url)||string.IsNullOrWhiteSpace(row.Author)||row.Items is null||
                row.Items.Any(x=>x is null||string.IsNullOrWhiteSpace((string?)x["id"])||string.IsNullOrWhiteSpace((string?)x["title"]))||
                row.Index<0||!keys.Add((row.Source,row.Url)))throw new InvalidDataException();
        return rows;
    }
    public async Task<AuthorPlaylist[]> LoadAsync(CancellationToken ct=default)
    {
        await gate.WaitAsync(ct);
        try{return await ReadAsync(ct);}finally{gate.Release();}
    }
    public static async Task<AuthorPlaylist> CollectAsync(string source,string url,string author,string? previous,
        Func<int,string?,CancellationToken,Task<WorkPage>> fetch,CancellationToken ct)
    {
        var rows=new List<JsonObject>();var ids=new HashSet<string>(StringComparer.Ordinal);var cursors=new HashSet<string>(StringComparer.Ordinal);
        string? cursor=null;
        for(int page=1;;page=checked(page+1)){
            if(page>2048)throw new InvalidDataException();
            ct.ThrowIfCancellationRequested();var data=await fetch(page,cursor,ct);ct.ThrowIfCancellationRequested();
            var before=ids.Count;
            foreach(var work in data.Items){
                if(work.Source!=source||string.IsNullOrWhiteSpace(work.Id)||string.IsNullOrWhiteSpace(work.Title))throw new InvalidDataException();
                if(!ids.Add(work.Id))continue;
                if(ids.Count>65536)throw new InvalidDataException();
                var row=new JsonObject{["id"]=work.Id,["title"]=work.Title};
                if(work.Tags.Count>0)row["tags"]=JsonSerializer.SerializeToNode(work.Tags);
                if(work.Authors.Count>0)row["authors"]=JsonSerializer.SerializeToNode(work.Authors);
                rows.Add(row);
            }
            if(!data.HasNext)break;
            cursor=string.IsNullOrWhiteSpace(data.Cursor)?null:data.Cursor;
            if(cursor is null?ids.Count==before:!cursors.Add(cursor))throw new InvalidDataException();
        }
        if(rows.Count==0)throw new InvalidDataException();
        return new(source,url,author,rows.ToArray(),previous is not null&&ids.Contains(previous)?previous:(string)rows[0]["id"]!);
    }
    public async Task SaveAsync(AuthorPlaylist list,AppSettings.PlaybackHistoryScope scope,bool selectOnly,CancellationToken ct)
    {
        var prefs=AppSettings.Instance;
        if(!prefs.MaySavePlayback(scope))return;
        await gate.WaitAsync(ct);
        string? staging=null;
        try{
            var rows=(await ReadAsync(ct)).ToList();var i=rows.FindIndex(x=>x.Source==list.Source&&x.Url==list.Url);
            if(selectOnly){
                if(i<0||!rows[i].Items.Any(x=>(string?)x["id"]==list.Current))return;
                rows[i]=rows[i] with{Current=list.Current};
            } else if(i<0)rows.Add(list);else rows[i]=list;
            staging=FilePath+"."+Guid.NewGuid().ToString("N")+".tmp";
            using(var file=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough)){
                await JsonSerializer.SerializeAsync(file,rows,Options,ct);
                file.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            prefs.CommitPlaybackIfAllowed(scope,()=>{ct.ThrowIfCancellationRequested();File.Move(staging,FilePath,true);});
        }finally{try{if(staging is not null)File.Delete(staging);}finally{gate.Release();}}
    }
}
