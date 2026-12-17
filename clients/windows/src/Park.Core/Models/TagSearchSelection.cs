using System.Text.Json.Nodes;

namespace Park.Core.Models;

/// <summary>Keep untranslated terms, first term's original filters, and selection order.</summary>
public sealed class TagSearchSelection
{
    private readonly Dictionary<string,TagEntry> terms=new(StringComparer.Ordinal);
    private readonly List<string> order=[];
    private readonly HashSet<string> chosen=new(StringComparer.Ordinal);
    private readonly int maxTerms,maxLength;
    private long length;
    public TagSearchSelection(IEnumerable<TagGroup> groups,JsonObject source)
    {
        foreach(var tag in groups.SelectMany(g=>g.Tags))if(tag.SearchTerm is {Length:>0} term)terms.TryAdd(term,tag);
        static int Bound(JsonNode? node)=>node is JsonValue v&&v.TryGetValue<int>(out var n)?n:int.MaxValue;
        maxTerms=Bound(source["tagSearchMaxTerms"]);maxLength=Bound(source["tagSearchMaxLength"]);
    }
    public IEnumerable<TagEntry> Candidates=>terms.Values;
    public bool Available=>terms.Count>=2;
    public int Count=>order.Count;
    public bool IsSelected(string term)=>chosen.Contains(term);
    public bool CanToggle(string term)=>terms.ContainsKey(term)&&(chosen.Contains(term)||
        (order.Count<maxTerms&&length+(order.Count==0?0:1)+term.Length<=maxLength));
    public bool Toggle(string term)
    {
        if(!CanToggle(term))return false;
        if(chosen.Remove(term)){order.Remove(term);length-=term.Length+(order.Count==0?0:1);}
        else{length+=term.Length+(order.Count==0?0:1);order.Add(term);chosen.Add(term);}
        return true;
    }
    public (string Keyword,JsonObject? Filters)? Result(bool confirmed)=>!confirmed||order.Count<2?null:
        (string.Join(" ",order),terms[order[0]].Filters?.DeepClone() as JsonObject);
}