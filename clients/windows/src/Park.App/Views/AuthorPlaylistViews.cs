using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Theme;
using Park.App.Services;
using Park.App.Shell;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Library;

namespace Park.App.Views;

internal static class AuthorPlaylistViews
{
    private static AppHost Host=>AppHost.Instance;
    private static AuthorPlaylistStore Store=>AuthorPlaylistStore.Instance;
    private static readonly Func<WorkItem,bool> Blocked=x=>Host.CurrentBlockEngine.IsBlocked(x);
    private static string Caption(AuthorPlaylist list,int seconds)=> L.Tr("第 {current} 条 / 共 {total} 条 · {time}",new Dictionary<string,object?> {
        ["current"]=list.Index+1,["total"]=list.Items.Length,["time"]=TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss")});
    private static (Grid Root,StackPanel Panel,TextBlock Status) Stage(string title)
    {
        var p=new StackPanel{Spacing=12,Padding=new Thickness(24)};var s=new TextBlock{TextWrapping=TextWrapping.Wrap};
        p.Children.Add(ParkKit.SerifHeader(title,24));p.Children.Add(s);
        var root=new Grid();root.Children.Add(new ScrollViewer{Content=p});return(root,p,s);
    }
    public static FrameworkElement Author(MainWindow w,string source,string url,string author)
    {
        var (root,p,status)=Stage(author);
        var reviewHost=new Grid();p.Children.Add(reviewHost);
        var cancel=ParkKit.TonalButton(L.Tr("取消"));var load=ParkKit.TonalButton(L.Tr("播放全部"));
        p.Children.Add(load);p.Children.Add(cancel);cancel.Visibility=Visibility.Collapsed;
        p.Children.Add(ParkKit.TonalButton(L.Tr("在线浏览"),onClick:()=>w.OpenSource(source,link:url,returnView:root)));
        CancellationTokenSource? pending=null;
        root.Unloaded+=(_,_)=>pending?.Cancel();cancel.Click+=(_,_)=>pending?.Cancel();
        load.Click+=async(_,_)=>{
            if(pending!=null)return;
            using var current=new CancellationTokenSource();pending=current;var ct=current.Token;
            var scope=AppSettings.Instance.BeginPlaybackHistory();load.IsEnabled=false;cancel.Visibility=Visibility.Visible;status.Text="";
            try{
                var old=(await Store.LoadAsync(ct)).FirstOrDefault(x=>x.Source==source&&x.Url==url);
                var list=(await AuthorPlaylistStore.CollectAsync(source,url,author,old?.Current,(page,cursor,token)=>
                    Host.Sources.SearchLinkAsync(source,url,page,cursor,token,(u,r,t)=>SiteReview.ShowAsync(reviewHost,w,u,r,t)),ct)).Visible(Blocked);
                if(list==null){status.Text=L.Tr("没有视频");return;}
                await Store.SaveAsync(list,scope,false,ct);ct.ThrowIfCancellationRequested();
                w.NavigatePrimary(()=>Queue(w,list,scope),true,root);
            }catch(Exception) when(ct.IsCancellationRequested){}catch{status.Text=L.Tr("站点加载失败，请重试");}
            finally{pending=null;load.IsEnabled=true;cancel.Visibility=Visibility.Collapsed;}
        };
        return root;
    }
    public static FrameworkElement Shelf(MainWindow w)
    {
        var(root,p,status)=Stage(L.Tr("播放列表"));var rows=new StackPanel{Spacing=8};p.Children.Add(rows);
        CancellationTokenSource? pending=null;root.Unloaded+=(_,_)=>pending?.Cancel();
        root.Loaded+=async(_,_)=>{
            pending?.Cancel();using var current=new CancellationTokenSource();pending=current;var ct=current.Token;
            try{
                rows.Children.Clear();status.Text="";
                foreach(var row in await Store.LoadAsync(ct)){
                    var list=row.Visible(Blocked);if(list==null)continue;
                    var history=await Host.Library.GetWorkHistoryAsync(WorkItem.FromJson(list.Source,list.Items[list.Index],"video"),ct);
                    ct.ThrowIfCancellationRequested();
                    rows.Children.Add(ParkKit.TonalButton(list.Author+" · "+Caption(list,history?.Position??0),onClick:()=>
                        w.NavigatePrimary(()=>Queue(w,list,AppSettings.Instance.BeginPlaybackHistory()),true,root)));
                }
                if(!rows.Children.Any())status.Text=L.Tr("没有播放列表");
            }catch(Exception) when(ct.IsCancellationRequested){}catch{status.Text=L.Tr("加载失败");}
            finally{if(ReferenceEquals(pending,current))pending=null;}
        };
        return root;
    }
    private static FrameworkElement Queue(MainWindow w,AuthorPlaylist list,AppSettings.PlaybackHistoryScope scope)
    {
        var root=new Grid();
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        var top=new StackPanel{Spacing=6,Padding=new Thickness(12,6,12,0)};
        var nav=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};
        var prev=ParkKit.TonalButton("‹");var next=ParkKit.TonalButton("›");
        var pick=new ComboBox{MinWidth=160,MaxWidth=360,DisplayMemberPath=nameof(WorkItem.Title),Header=list.Author};
        var retry=ParkKit.TonalButton(L.Tr("重试"));retry.Visibility=Visibility.Collapsed;
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap};
        var frame=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
        var reviewHost=new Grid();
        var navHost=new ContentControl{Content=nav};
        nav.Children.Add(prev);nav.Children.Add(pick);nav.Children.Add(next);nav.Children.Add(retry);
        top.Children.Add(navHost);top.Children.Add(status);top.Children.Add(reviewHost);
        Grid.SetRow(frame,1);root.Children.Add(top);root.Children.Add(frame);
        WorkItem[] items=[];bool rebinding=false;int wanted=-1;
        CancellationTokenSource? pending=null;
        void Rebind(int i){
            rebinding=true;
            try{pick.SelectedIndex=i;}finally{rebinding=false;}
            prev.IsEnabled=i>0;next.IsEnabled=i>=0&&i+1<items.Length;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(prev,i>0?items[i-1].Title:"‹");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(next,i+1<items.Length&&i>=0?items[i+1].Title:"›");
        }
        async Task Select(int i){
            if(i<0||i>=items.Length||pending!=null||!root.IsLoaded)return;
            var item=items[i];wanted=i;
            using var current=new CancellationTokenSource();pending=current;var ct=current.Token;
            navHost.IsEnabled=false;frame.Content=null;status.Text="";retry.Visibility=Visibility.Collapsed;Rebind(i);
            try{
                if(Host.CurrentBlockEngine.IsBlocked(item))throw new InvalidDataException();
                var detail=await Host.Sources.FetchDetailAsync(item.Source,item.Id,item,ct,(u,r,t)=>SiteReview.ShowAsync(reviewHost,w,u,r,t));
                if(detail.Item.Id!=item.Id||Host.CurrentBlockEngine.IsBlocked(detail))throw new InvalidDataException();
                var history=await Host.Library.GetWorkHistoryAsync(item,ct);
                var chapters=await Host.Library.GetChapterProgressAsync(item.Source,item.Id,ct);
                var target=PlaybackResolver.Resolve(detail,history,chapters);
                var updated=list with {Current=item.Id};
                await Store.SaveAsync(updated,scope,true,ct);ct.ThrowIfCancellationRequested();
                list=updated;
                void ReplaceEpisode(FrameworkElement reader){if(root.IsLoaded&&wanted==i)frame.Content=reader;}
                ReplaceEpisode(WorkDetailAndReadersViews.CreateMediaPlayerView(detail,target.ChapterId,target.ChapterTitle,target.PositionSeconds,w,queueScope:scope,replaceEpisode:ReplaceEpisode));
            }catch(Exception)when(ct.IsCancellationRequested){}catch{status.Text=L.Tr("站点加载失败，请重试");retry.Visibility=Visibility.Visible;}
            finally{if(ReferenceEquals(current,pending)){pending=null;navHost.IsEnabled=true;}}
        }
        prev.Click+=async(_,_)=>await Select(wanted-1);next.Click+=async(_,_)=>await Select(wanted+1);
        retry.Click+=async(_,_)=>await Select(wanted);
        pick.SelectionChanged+=async(_,_)=>{if(!rebinding&&pick.SelectedIndex!=wanted)await Select(pick.SelectedIndex);};
        root.Unloaded+=(_,_)=>{pending?.Cancel();pending=null;frame.Content=null;};
        root.Loaded+=async(_,_)=>{
            var visible=list.Visible(Blocked);
            if(visible==null){status.Text=L.Tr("没有视频");navHost.IsEnabled=false;return;}
            items=visible.Items.Select(x=>WorkItem.FromJson(list.Source,x,"video")).ToArray();
            rebinding=true;try{pick.ItemsSource=items;}finally{rebinding=false;}
            await Select(visible.Index);
        };
        return root;
    }
}
