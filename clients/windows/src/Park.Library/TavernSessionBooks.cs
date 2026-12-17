using Park.Native.Bindings;

namespace Park.Library;
public sealed class TavernSessionBooks
{
    readonly string[] original;readonly List<string> chosen;
    HashSet<string> available=[];
    public bool Ready{get;private set;}
    public IReadOnlyList<string> Original=>Array.AsReadOnly(original);
    public TavernSessionBooks(IEnumerable<string> current){original=current.ToArray();chosen=[..original];}
    public bool Selected(string id)=>chosen.Contains(id,StringComparer.Ordinal);
    public void Set(string id,bool value){if(value){if(!Selected(id))chosen.Add(id);}else chosen.Remove(id);}
    public async Task<TavernEntry[]> RefreshAsync(Func<CancellationToken,Task<TavernEntry[]>> catalog,CancellationToken ct)
    {
        Ready=false;var all=(await catalog(ct).ConfigureAwait(false)).Where(x=>x.Kind=="lorebook").ToArray();
        ct.ThrowIfCancellationRequested();available=all.Select(x=>x.Id).ToHashSet(StringComparer.Ordinal);Ready=true;return all;
    }
    public string[] Selection()=>Ready?chosen.Where(available.Contains).ToArray():throw new InvalidOperationException("catalog_unavailable");
}
