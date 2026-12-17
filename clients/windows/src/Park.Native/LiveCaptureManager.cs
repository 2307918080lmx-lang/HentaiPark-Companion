using Park.Native.Bindings;

namespace Park.Native;

/// <summary>Explicitly started captures outlive the player; room/source and stable recording IDs are never interchangeable.</summary>
public sealed class LiveCaptureManager
{
    private readonly SemaphoreSlim changes=new(1,1);
    private sealed record Job(string Id,string Source,string Work,Request Stop,Task Finished);
    private Job[] active=[];
    private string[] failures=[];
    private bool suspended;
    public string? FindRoom(string source,string work)=>Volatile.Read(ref active).FirstOrDefault(j=>!j.Finished.IsCompleted&&j.Source==source&&j.Work==work)?.Id;
    public bool IsActive(string id)=>Volatile.Read(ref active).Any(j=>j.Id==id&&!j.Finished.IsCompleted);
    public bool Failed(string id)=>Volatile.Read(ref failures).Contains(id,StringComparer.Ordinal);

    public async Task<string> StartAsync(string source,string work,Func<CancellationToken,Task<HostLiveRecording>> create,CancellationToken ui){
        await changes.WaitAsync(ui).ConfigureAwait(false);
        try{
            if(suspended||FindRoom(source,work)!=null)throw new InvalidOperationException("Recording busy");
            ui.ThrowIfCancellationRequested();
            var recording=await create(ui).ConfigureAwait(false);
            // Once Rust publishes the row, a disappearing page must not leave it unfinished.
            var id=recording.Id();var stop=new Request();
            var run=Task.Run(()=>{try{recording.Capture(stop);}finally{recording.Dispose();}});
            var job=new Job(id,source,work,stop,run);Volatile.Write(ref active,[..active,job]);_=CleanAsync(job);return id;
        }finally{changes.Release();}
    }
    private async Task CleanAsync(Job job){
        bool failed=false;try{await job.Finished.ConfigureAwait(false);}catch{failed=true;}
        await changes.WaitAsync().ConfigureAwait(false);
        try{
            if(failed)Volatile.Write(ref failures,[..failures.TakeLast(31),job.Id]);
            Volatile.Write(ref active,active.Where(j=>!ReferenceEquals(j,job)).ToArray());job.Stop.Dispose();
        }finally{changes.Release();}
    }
    public async Task<bool> StopAsync(string expectedId){
        await changes.WaitAsync().ConfigureAwait(false);
        try{var j=active.FirstOrDefault(j=>j.Id==expectedId&&!j.Finished.IsCompleted);if(j==null)return false;
            j.Stop.Cancel();await j.Finished.ConfigureAwait(false);return true;
        }finally{changes.Release();}
    }
    public async Task SuspendAsync(){
        await changes.WaitAsync().ConfigureAwait(false);
        try{suspended=true;foreach(var j in active)if(!j.Finished.IsCompleted)j.Stop.Cancel();
            try{await Task.WhenAll(active.Select(j=>j.Finished)).ConfigureAwait(false);}catch{/* each failure persists in Rust */}
        }finally{changes.Release();}
    }
    public void Resume(){changes.Wait();try{suspended=false;}finally{changes.Release();}}
}
