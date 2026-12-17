using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Engine.Sources;
using Park.Library;
using Park.Native.Bindings;
using Windows.System;

namespace Park.App.Views;

internal sealed class GameResourceView : Grid
{
    private readonly WorkItem work;
    private readonly MainWindow window;
    private readonly StackPanel offers = new() { Spacing=12 };
    private readonly StackPanel fields = new() { Spacing=8 };
    private readonly TextBlock feedback = new() { TextWrapping=TextWrapping.Wrap };
    private CancellationTokenSource? lifetime;
    private GameMenu? menu;
    private GameLinks? links;
    private bool resolving;

    internal GameResourceView(WorkItem work,MainWindow window)
    {
        this.work=work;this.window=window;
        var body=new StackPanel { Padding=new Thickness(24),Spacing=16 };
        body.Children.Add(ParkKit.SerifHeader(work.Title,24));
        body.Children.Add(new TextBlock{Text=L.Tr("游戏资源")});
        body.Children.Add(offers);body.Children.Add(fields);body.Children.Add(feedback);
        body.Children.Add(new GameDownloadRows(window,work.Source,work.Id));
        Children.Add(new ScrollViewer { Content=body });
        Loaded+=(_,_)=>{lifetime=new CancellationTokenSource();LoadOffers();};
        Unloaded+=(_,_)=>{lifetime?.Cancel();lifetime?.Dispose();lifetime=null;menu?.Dispose();menu=null;ClearFields();};
    }

    private async void LoadOffers()
    {
        if(lifetime is null)return;
        var token=lifetime.Token;
        offers.Children.Clear();feedback.Text="";offers.Children.Add(new ProgressRing{IsActive=true});
        try
        {
            var fresh=await AppHost.Instance.Sources.GameMenuAsync(work.Source,work.Id,token,
                (page,replay,ct)=>SiteReview.ShowAsync(this,window,page,replay,ct));
            if(token.IsCancellationRequested){fresh.Dispose();return;}
            menu?.Dispose();menu=fresh;
            var editions=JsonNode.Parse(menu.Offers.Entries())!.AsArray();
            offers.Children.Clear();
            if(editions.Count==0)offers.Children.Add(new TextBlock{Text=L.Tr("暂无游戏资源")});
            foreach(var row in editions.OfType<JsonObject>())
            {
                var edition=row["id"]!.ToString();
                var title=row["title"]!.ToString();
                offers.Children.Add(ParkKit.SerifHeader(title.Length>0?title:edition,20));
                var metadata=new List<string>{row["version"]!.ToString(),row["size"]!.ToString()};
                foreach(var field in new[]{"platforms","languages"})
                    metadata.AddRange(row[field]!.AsArray().Select(n=>n!.ToString()));
                metadata.Add(L.Tr(row["testStatus"]!.ToString() switch{"tested"=>"原站标记已测试","untested"=>"未测试",_=>"未提供测试状态"}));
                var expired=row["expired"]!.GetValue<bool>();
                if(expired)metadata.Add(L.Tr("已失效"));
                offers.Children.Add(new TextBlock{Text=string.Join(" · ",metadata.Where(s=>s.Length>0)),TextWrapping=TextWrapping.Wrap});
                if(row["notes"]?.ToString() is {Length:>0} notes)
                    offers.Children.Add(new TextBlock{Text=notes,TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true});
                foreach(var channel in row["channels"]!.AsArray().OfType<JsonObject>())
                {
                    var label=channel["label"]!.ToString();
                    var button=ParkKit.TonalButton(label.Length>0?label:channel["id"]!.ToString());
                    button.IsEnabled=!expired;
                    button.Click+=async (_,_)=>await Resolve(edition,channel,token);
                    offers.Children.Add(button);
                }
            }
        }
        catch when(token.IsCancellationRequested){}
        catch
        {
            offers.Children.Clear();feedback.Text=L.Tr("加载失败");
            offers.Children.Add(ParkKit.TonalButton(L.Tr("重试"),onClick:LoadOffers));
        }
    }

    private void ClearFields()
    {
        fields.Children.Clear();feedback.Text="";links?.Dispose();links=null;
    }
    private async Task Resolve(string edition,JsonObject channel,CancellationToken token)
    {
        if(resolving || menu is null || token.IsCancellationRequested)return;
        resolving=true;
        var enabledChannels=offers.Children.OfType<Button>().Where(b=>b.IsEnabled).ToArray();
        foreach(var button in enabledChannels)button.IsEnabled=false;
        try
        {
            var id=channel["id"]!.ToString();
            string? reply=null;
            if(channel["requiresReply"]!.GetValue<bool>())
            {
                reply=channel["replyText"]!.ToString();
                if (!AppSettings.Instance.AllowsGameReply(work.Source))
                {
                    var remember = new CheckBox { Content = L.Tr("这个站点不再询问") };
                    var content = new StackPanel { Spacing = 10 };
                    content.Children.Add(new TextBlock { Text = work.Title, TextWrapping = TextWrapping.Wrap });
                    content.Children.Add(new TextBlock { Text = reply, TextWrapping = TextWrapping.Wrap });
                    content.Children.Add(remember);
                    var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = L.Tr("回复解锁并获取链接"), Content = content,
                        PrimaryButtonText = L.Tr("回复并获取链接"), CloseButtonText = L.Tr("取消"), DefaultButton = ContentDialogButton.Close };
                    if (await dialog.ShowAsync() != ContentDialogResult.Primary || token.IsCancellationRequested) return;
                    if (remember.IsChecked == true) AppSettings.Instance.RememberGameReply(work.Source);
                }
            }
            ClearFields();
            var grant=await AppHost.Instance.Sources.ResolveGameAsync(menu,edition,id,reply,token);
            if(token.IsCancellationRequested){grant.Dispose();return;}
            links=grant;
            ShowLinks(new GameKey(work.Source,work.Id,edition,id),JsonNode.Parse(grant.Details())!.AsObject());
        }
        catch when(token.IsCancellationRequested){}
        catch{feedback.Text=L.Tr("加载失败");}
        finally{resolving=false;foreach(var button in enabledChannels)button.IsEnabled=true;}
    }
    private void ShowLinks(GameKey key,JsonObject info)
    {
        void Action(string name,Func<Task> handler)
        {
            var button=ParkKit.TonalButton(L.Tr(name));
            button.Click+=async (_,_)=>{
                try{await handler();}catch{feedback.Text=L.Tr("操作失败，请重试");}
            };
            fields.Children.Add(button);
        }
        void Open(string value,string name)=>Action(name,async ()=>{
            if(!await Launcher.LaunchUriAsync(new Uri(value)))feedback.Text=L.Tr("无法打开链接，请复制后手动打开");
        });
        var all=new List<string>{work.Title};
        void Field(string label,string text,string copy)
        {
            var line=label+": "+text;all.Add(line);
            fields.Children.Add(new TextBlock{Text=line,TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true});
            Action(copy,()=>{GameDownloadRows.Copy(text);feedback.Text=L.Tr("已复制");return Task.CompletedTask;});
        }
        if(info["confirmRequired"]?.GetValue<bool>()==true)
        {
            fields.Children.Add(new TextBlock{Text=L.Tr("请在站点页面中完成确认后继续")});
            if(info["original"]?.ToString() is string url)Open(url,"去确认");
        }
        else
        {
            var urls=info["urls"]!.AsArray();var codes=info["extractionCodes"]!.AsArray();
            var direct=info["direct"]!.GetValue<bool>();
            for(var i=0;i<urls.Count;i++)
            {
                var url=urls[i]!.ToString();all.Add("");
                Field(L.Tr("链接 {number}",new Dictionary<string,object?>{{"number",i+1}}),url,"复制");
                var code=i<codes.Count && !string.IsNullOrEmpty(codes[i]?.ToString())?codes[i]!.ToString():info["extractionCode"]?.ToString();
                if(!string.IsNullOrEmpty(code))Field(L.Tr("提取码"),code,"复制提取码");
                if(!direct)Open(url,"打开链接");
            }
            if(info["archivePassword"]?.ToString() is {Length:>0} password){all.Add("");Field(L.Tr("解压密码"),password,"复制解压密码");}
            Action("复制全部",()=>{GameDownloadRows.Copy(string.Join(Environment.NewLine,all));feedback.Text=L.Tr("已复制");return Task.CompletedTask;});
            if(direct)Action("直链下载",()=>{
                if(links is not null)AppHost.Instance.Downloads.QueueGame(key,work.Title,links);
                ClearFields();return Task.CompletedTask;
            });
        }
        Action("完成",()=>{ClearFields();return Task.CompletedTask;});
        fields.StartBringIntoView();
    }
}
