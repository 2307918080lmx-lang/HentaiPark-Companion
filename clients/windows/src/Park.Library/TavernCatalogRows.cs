using Park.Native.Bindings;

namespace Park.Library;

public sealed record TavernCatalogRow(TavernEntry Entry,int Depth)
{
    public string Id=>Entry.Id;
    public string Kind=>Entry.Kind;
    public bool Pinned=>Entry.Pinned;
    public string Title=>Entry.Title;
    public string Label=>Depth==0?Title:new string('\u2002',Math.Min(Depth,12))+"↳ "+Title;
}

public static class TavernCatalogRows
{
    public static TavernCatalogRow[] Build(IEnumerable<TavernEntry> all,string query,bool byName,bool tree)
    {
        var term=query.Trim();
        var rows=all.Where(x=>(x.Title+" "+x.SearchTerms).Contains(term,StringComparison.CurrentCultureIgnoreCase)).ToArray();
        var resources=rows.Where(x=>x.Kind!="session").OrderByDescending(x=>x.Pinned);
        var order=byName?resources.ThenBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase):resources.ThenByDescending(x=>x.UpdatedMs);
        var output=order.ThenBy(x=>x.Id,StringComparer.Ordinal).Select(x=>new TavernCatalogRow(x,0)).ToList();
        var sessions=rows.Where(x=>x.Kind=="session").OrderByDescending(x=>x.UpdatedMs).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray();
        if(!tree){output.AddRange(sessions.Select(x=>new TavernCatalogRow(x,0)));return output.ToArray();}
        var ids=sessions.Select(x=>x.Id).ToHashSet(StringComparer.Ordinal);
        var children=sessions.ToLookup(x=>x.ParentId,StringComparer.Ordinal);
        var seen=new HashSet<string>(StringComparer.Ordinal);var stack=new Stack<(TavernEntry Row,int Depth)>();
        foreach(var root in sessions.Where(x=>x.ParentId is null||!ids.Contains(x.ParentId)).Concat(sessions)){
            if(seen.Contains(root.Id))continue;
            stack.Push((root,0));
            while(stack.TryPop(out var row)){
                if(!seen.Add(row.Row.Id))continue;
                output.Add(new(row.Row,row.Depth));
                foreach(var child in children[row.Row.Id].Reverse())stack.Push((child,row.Depth+1));
            }
        }
        return output.ToArray();
    }
}