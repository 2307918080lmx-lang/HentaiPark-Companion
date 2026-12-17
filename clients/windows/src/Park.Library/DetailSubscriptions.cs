using System.Text.Json.Nodes;

namespace Park.Library;

/// <summary>One normalized source/dimension/target identity, shared by work and tag controls.</summary>
public static class DetailSubscriptions
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ParkDatabase,SemaphoreSlim> gates=new();
    public static async Task<(string Id,bool Added)> SaveAsync(ParkDatabase database, string source,
        string dimension,string input,string label,Func<string,string,string,CancellationToken,Task<string>> normalize,CancellationToken ct)
    {
        if (dimension is not ("work" or "filter")) throw new ArgumentException(nameof(dimension));
        var target=await normalize(source,dimension,input,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var gate=gates.GetValue(database,_=>new SemaphoreSlim(1,1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try {
            var current=JsonNode.Parse(await database.SubscriptionTargetsAsync(ct).ConfigureAwait(false))!.AsArray();
            var existing=current.OfType<JsonObject>().FirstOrDefault(row=>row["source"]?.ToString()==source &&
            row["dimension"]?.ToString()==dimension && row["target"]?.ToString()==target);
            if(existing?["id"]?.ToString() is {Length:>0} id)return(id,false);
            return(await database.SaveSubscriptionAsync(source,dimension,target,label,ct).ConfigureAwait(false),true);
        } finally {gate.Release();}
    }
}
