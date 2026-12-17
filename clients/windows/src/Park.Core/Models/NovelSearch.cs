namespace Park.Core.Models;

public static class NovelSearch
{
    public sealed record Hit(int Offset,string Preview);
    public static IEnumerable<Hit> Find(string text,string query)
    {
        if (string.IsNullOrWhiteSpace(query)) yield break;
        int from=0;
        for (var count=0;count<500 && from<text.Length;count++)
        {
            int at=text.IndexOf(query,from,StringComparison.OrdinalIgnoreCase);
            if (at<0) yield break;
            int first=Math.Max(0,at-24), last=(int)Math.Min(text.Length,(long)at+query.Length+70);
            if (first>0 && char.IsLowSurrogate(text[first])) first--;
            if (last<text.Length && char.IsLowSurrogate(text[last])) last--;
            yield return new(at,text[first..last]);
            from=at+query.Length;
        }
    }
}
