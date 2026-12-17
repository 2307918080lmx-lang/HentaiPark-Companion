using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Library;
using Park.Native;
using Windows.Media.Core;

namespace Park.App.Views;
internal static class RecordingShelf
{
    sealed record Part(uint Number,string Label);
    internal static Button Entry(MainWindow owner)
    {
        var button=ParkKit.TonalButton(L.Tr("录制分卷"));Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,L.Tr("录制分卷"));
        CancellationTokenSource? open=null;button.Unloaded+=(_,_)=>open?.Cancel();
        button.Click+=async(_,_)=>{if(open!=null||button.XamlRoot is not {} root)return;
            using var cts=new CancellationTokenSource();open=cts;
            try{await Browse(owner,root,cts.Token);}
            catch(OperationCanceledException)when(cts.IsCancellationRequested){}
            finally{open=null;}
        };return button;
    }

    static string Summary(RecordingRow row){
        string stage=row.Unavailable?"无法读取录制文件":row.Status switch{"finished"=>"录制已完成","interrupted"=>"录制已中断，已保存已有内容",
            "recording"=>"正在录制","stopping"=>"正在结束录制",_=>"录制失败，已保存已有内容"};
        return string.Join(" · ",new[]{L.Tr(stage),row.Started,row.Source+" / "+row.Work,double.IsFinite(row.Seconds)&&row.Seconds>=0&&row.Seconds<TimeSpan.MaxValue.TotalSeconds?TimeSpan.FromSeconds(row.Seconds).ToString("c"):"",row.Bytes+" B"}.Where(v=>v.Length>0));
    }
    static async Task Browse(MainWindow owner,XamlRoot root,CancellationToken ct){
        var db=AppHost.Instance.Library.Database;string? selected=null;string? hint=null;uint? lastPart=null;
        while(!ct.IsCancellationRequested){
            RecordingRow[] list;try{list=await db.RecordingsAsync(ct);}catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
            catch{list=[];hint=L.Tr("无法读取录制文件");}
            ct.ThrowIfCancellationRequested();
            var rows=new ListView{ItemsSource=list,DisplayMemberPath=nameof(RecordingRow.Title),MaxHeight=210,SelectionMode=ListViewSelectionMode.Single};
            var parts=new ListView{Header=L.Tr("录制分卷"),DisplayMemberPath=nameof(Part.Label),SelectionMode=ListViewSelectionMode.Single,MaxHeight=112};
            var message=new TextBlock{Text=hint??(list.Length==0?L.Tr("没有结果"):""),TextWrapping=TextWrapping.Wrap};
            var metadata=new TextBlock{TextWrapping=TextWrapping.Wrap};
            var panel=new StackPanel{Spacing=7};panel.Children.Add(rows);panel.Children.Add(metadata);panel.Children.Add(parts);
            var refresh=ParkKit.TonalButton(L.Tr("刷新"));panel.Children.Add(refresh);panel.Children.Add(message);bool retry=false;
            var dlg=new ContentDialog{XamlRoot=root,Title=L.Tr("录制分卷"),Content=panel,PrimaryButtonText=L.Tr("播放"),SecondaryButtonText=L.Tr("删除录制"),CloseButtonText=L.Tr("返回"),DefaultButton=ContentDialogButton.Close};
            refresh.Click+=(_,_)=>{retry=true;dlg.Hide();};
            void Rebind(){
                var r=rows.SelectedItem as RecordingRow;metadata.Text=r==null?"":Summary(r);
                var options=(r?.Volumes??[]).Select(i=>new Part(i,(i+1L).ToString())).ToArray();parts.ItemsSource=options;
                parts.SelectedItem=options.FirstOrDefault(x=>x.Number==lastPart)??options.FirstOrDefault();
                parts.IsEnabled=r?.CanPlay==true;dlg.IsPrimaryButtonEnabled=r?.CanPlay==true&&parts.SelectedItem!=null;
                bool running=r!=null&&AppHost.Instance.LiveCaptures.IsActive(r.Id);
                dlg.SecondaryButtonText=L.Tr(running?"停止录制":"删除录制");dlg.IsSecondaryButtonEnabled=running||r?.CanDelete==true;
            }
            rows.SelectionChanged+=(_,_)=>Rebind();rows.SelectedItem=list.FirstOrDefault(r=>r.Id==selected)??list.FirstOrDefault();Rebind();
            using(var registration=ct.Register(()=>dlg.DispatcherQueue.TryEnqueue(()=>dlg.Hide()))){
                var action=await dlg.ShowAsync();ct.ThrowIfCancellationRequested();if(retry){hint=null;continue;}
                if(action==ContentDialogResult.None||rows.SelectedItem is not RecordingRow target)return;
                selected=target.Id;lastPart=(parts.SelectedItem as Part)?.Number;hint=null;
                if(action==ContentDialogResult.Primary&&target.CanPlay&&lastPart.HasValue){
                    try{await Play(owner,root,target,lastPart.Value,ct);}catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}catch{hint=L.Tr("无法读取录制文件");}
                }else if(action==ContentDialogResult.Secondary&&AppHost.Instance.LiveCaptures.IsActive(target.Id)){
                    try{await AppHost.Instance.LiveCaptures.StopAsync(target.Id);}catch{hint=L.Tr("录制失败，已保存已有内容");}
                }else if(action==ContentDialogResult.Secondary&&target.CanDelete){
                    var confirm=new ContentDialog{XamlRoot=root,Title=L.Tr("删除录制"),Content=target.Title+"\n"+L.Tr("删除这次录制及其全部文件？"),PrimaryButtonText=L.Tr("删除"),CloseButtonText=L.Tr("取消"),DefaultButton=ContentDialogButton.Close};
                    using var cancel=ct.Register(()=>confirm.DispatcherQueue.TryEnqueue(()=>confirm.Hide()));
                    if(await confirm.ShowAsync()!=ContentDialogResult.Primary)continue;
                    ct.ThrowIfCancellationRequested();try{await db.RemoveRecordingAsync(target,ct);selected=null;lastPart=null;}
                    catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}catch{hint=L.Tr("无法读取录制文件");}
                }
            }
        }
    }
    static async Task Play(MainWindow owner,XamlRoot root,RecordingRow row,uint part,CancellationToken ct){
        using var route=await VideoPlayback.OpenRecordingAsync(AppPaths.DatabaseFile,row.Id,part,ct);ct.ThrowIfCancellationRequested();
        var video=new MediaPlayerElement{AreTransportControlsEnabled=true,Height=240,MinWidth=280};
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap};var panel=new StackPanel{Spacing=6};panel.Children.Add(video);panel.Children.Add(status);
        var dlg=new ContentDialog{XamlRoot=root,Title=row.Title+" · "+L.Tr("录制分卷")+" "+(part+1L),Content=panel,CloseButtonText=L.Tr("返回")};
        using var audio=new DesktopAudio(video,owner);using var src=MediaSource.CreateFromUri(route.Address);
        var queue=dlg.DispatcherQueue;bool active=true,failed=false;var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
        timer.Tick+=(_,_)=>{if(active&&!failed){var clock=audio.Player.PlaybackSession;if(clock.NaturalDuration.TotalSeconds>0)status.Text=clock.Position.ToString(@"mm\:ss")+" / "+clock.NaturalDuration.ToString(@"mm\:ss");}};
        audio.Player.MediaOpened+=(_,_)=>queue.TryEnqueue(()=>{if(active&&!ct.IsCancellationRequested)audio.Play();});
        audio.Player.MediaFailed+=(_,_)=>queue.TryEnqueue(()=>{if(active){failed=true;status.Text=L.Tr("无法读取录制文件");}});
        using var cancel=ct.Register(()=>queue.TryEnqueue(()=>dlg.Hide()));
        dlg.Opened+=(_,_)=>{audio.Player.Source=src;timer.Start();};
        try{await dlg.ShowAsync();}finally{active=false;timer.Stop();audio.Player.Source=null;}
    }
}
