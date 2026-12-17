namespace Park.Core.Models;

/// <summary>显示所属线程发起装载；切换本图前先清空，迟到的原图或失败不覆盖新状态。</summary>
public sealed class CoverPrivacyLoader<T>(bool forced,Func<bool> enabled,Func<bool> active,
    Func<bool,bool,CancellationToken,Task<T>> read,Action clear,Action<T> show,Action<bool> failed)
{
    private readonly CoverPrivacySlot slot=new(forced);
    private CancellationTokenSource? pending;
    public void Invalidate()=>slot.Invalidate();
    public void Unload(){Invalidate();pending?.Cancel();pending=null;clear();}
    public async Task LoadAsync(bool refresh){
        pending?.Cancel();using var own=new CancellationTokenSource();pending=own;var ct=own.Token;
        var ticket=slot.Begin(enabled(),clear);failed(false);
        try{
            var bitmap=await read(refresh,ticket.Blurred,ct);ct.ThrowIfCancellationRequested();
            if(!ReferenceEquals(own,pending)||!active())return;
            slot.Publish(ticket,enabled(),()=>show(bitmap));
        }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch{if(ReferenceEquals(own,pending)&&active())failed(true);}
        finally{if(ReferenceEquals(own,pending))pending=null;}
    }
}