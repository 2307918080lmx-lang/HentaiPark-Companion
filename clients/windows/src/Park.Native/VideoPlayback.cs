using System.Security.Cryptography.X509Certificates;
using Park.Native.Bindings;

namespace Park.Native;

/// <summary>播放器持有此对象直到离页。撤销会同时取消上游请求并注销回环地址。</summary>
public sealed class VideoPlayback : IDisposable
{
    private PlaybackSession? session;
    public Uri Address { get; }

    private VideoPlayback(PlaybackSession session)
    {
        this.session = session;
        Address = new Uri(session.LocalUrl());
    }

    private readonly object grantGate=new();
    private HostLiveGrant? liveGrant;
    private uint selectedLiveLine;
    private bool captureCreated;
    public bool HasUnusedCaptureGrant {get{lock(grantGate)return liveGrant!=null&&!captureCreated;}}
    public bool OffersRecording {get{lock(grantGate)return liveGrant!=null;}}

    public static Task<VideoPlayback> OpenLiveAsync(string source,string work,string manifest,string entries,
        string cacheDirectory,string proxy, CancellationToken cancellation) => Task.Run(()=>{
        using var request=new Request();using var registration=cancellation.Register(request.Cancel);cancellation.ThrowIfCancellationRequested();
        var grant=ParkFfiMethods.HostLiveLines(new(source,work,"_"),manifest,entries,cacheDirectory,proxy,WindowsTrust.Roots(),request);
        try{
            int index=checked((int)grant.PreferredIndex());
            var session=grant.Play(index,request);
            if(cancellation.IsCancellationRequested){session.Revoke();session.Dispose();cancellation.ThrowIfCancellationRequested();}
            return new VideoPlayback(session){liveGrant=grant,selectedLiveLine=(uint)index};
        }catch{grant.Dispose();throw;}
    },cancellation);

    public Task<HostLiveRecording> CreateCaptureAsync(string databaseFile,string title,string defaultDownloadDirectory,CancellationToken ct)=>Task.Run(()=>{
        using var request=new Request();using var registration=ct.Register(request.Cancel);ct.ThrowIfCancellationRequested();
        using var store=ProgressStore.OpenWindowsDatabase(databaseFile);
        lock(grantGate){
            ct.ThrowIfCancellationRequested();
            var result=(liveGrant??throw new ObjectDisposedException(nameof(VideoPlayback))).CreateHostRecording(store,selectedLiveLine,title,defaultDownloadDirectory,request);
            captureCreated=true;return result;
        }
    },ct);

    public static Task<VideoPlayback> OpenAsync(string source, string manifest, string entries,
        string cacheDirectory, string proxy, CancellationToken cancellation) => OpenSessionAsync(request =>
        ParkFfiMethods.OpenHostVideo(source, manifest, entries, cacheDirectory, proxy, WindowsTrust.Roots(), request), cancellation);

    public static Task<VideoPlayback> OpenOfflineAsync(string databaseFile, ChapterKey key, CancellationToken cancellation) =>
        OpenSessionAsync(request =>
        {
            using var store = ProgressStore.OpenWindowsDatabase(databaseFile);
            return store.OfflineVideo(key, request);
        }, cancellation);

    public static Task<VideoPlayback> OpenRecordingAsync(string databaseFile,string id,uint volume,CancellationToken cancellation)=>
        OpenSessionAsync(request=>{using var store=ProgressStore.OpenWindowsDatabase(databaseFile);return store.PlayRecordingVolume(id,volume,request);},cancellation);

    private static Task<VideoPlayback> OpenSessionAsync(Func<Request, PlaybackSession> open, CancellationToken cancellation) => Task.Run(() =>
    {
        using var request = new Request();
        using var registration = cancellation.Register(request.Cancel);
        cancellation.ThrowIfCancellationRequested();
        var session = open(request);
        if (!cancellation.IsCancellationRequested) return new VideoPlayback(session);
        session.Revoke();
        session.Dispose();
        throw new OperationCanceledException(cancellation);
    }, cancellation);

    public void Dispose()
    {
        lock(grantGate){liveGrant?.Dispose();liveGrant=null;}
        var current = Interlocked.Exchange(ref session, null);
        if (current is null) return;
        try { current.Revoke(); }
        finally { current.Dispose(); }
    }
}

public static class WindowsTrust
{
    public static byte[][] Roots()
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var roots = store.Certificates;
        try { return roots.Select(cert => cert.RawData).ToArray(); }
        finally { foreach (var cert in roots) cert.Dispose(); }
    }
}
