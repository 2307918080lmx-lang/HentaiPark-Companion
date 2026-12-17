using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Native.Bindings;

namespace Park.App.Views;

internal sealed class ScopedSearchHistory:StackPanel
{
    readonly string[] scope; readonly MainWindow owner;readonly string? category,source;
    readonly bool historyOnly;readonly AppSettings settings=AppSettings.Instance;
    int revision;
    public ScopedSearchHistory(MainWindow window,string? domain,string term,bool remember,string? sourceKey=null)
    {
        owner=window;category=domain;source=sourceKey;scope=sourceKey!=null?["source",sourceKey]:domain is null?["all"]:["domain",domain];
        historyOnly=string.IsNullOrWhiteSpace(term);Spacing=8;
        var initial=settings.BeginPlaybackHistory();
        bool submitted=false;
        Loaded+=(_,_)=>{
            settings.HistoryPrivacyChanged+=PrivacyChanged;
            if(remember&&!submitted&&!historyOnly){
                submitted=true;
                _=Refresh(new KeywordHistoryEdit.Remember(term),initial);
            }else _=Refresh(new KeywordHistoryEdit.Read(),settings.BeginPlaybackHistory());
        };
        Unloaded+=(_,_)=>{settings.HistoryPrivacyChanged-=PrivacyChanged;revision++;Children.Clear();};
    }
    void PrivacyChanged(){
        void Update(){revision++;Children.Clear();if(IsLoaded&&!settings.Incognito)_=Refresh(new KeywordHistoryEdit.Read(),settings.BeginPlaybackHistory());}
        if(DispatcherQueue.HasThreadAccess)Update();else DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High,Update);
    }
    async Task Refresh(KeywordHistoryEdit edit,AppSettings.PlaybackHistoryScope privacy){
        var generation=++revision;
        if(!settings.MaySavePlayback(privacy))return;
        try{
            var words=await AppHost.Instance.Database.KeywordsAsync(scope,edit,privacy);
            if(!IsLoaded||generation!=revision||!settings.MaySavePlayback(privacy))return;
            Children.Clear();
            if(!historyOnly){
                Children.Add(ParkKit.TonalButton(L.Tr("最近搜索"),onClick:()=>owner.SearchAcrossSources("",category)));
                return;
            }
            if(words.Length==0)return;
            var clear=ParkKit.TonalButton(L.Tr("清空"),onClick:()=>_=Refresh(new KeywordHistoryEdit.Clear(),settings.BeginPlaybackHistory()));
            Children.Add(clear);
            foreach(var word in words){
                var line=new Grid{ColumnSpacing=8};line.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                var browse=ParkKit.TonalButton(word,onClick:()=>_ = Replay(word));
                line.Children.Add(browse);
                var remove=ParkKit.TonalButton(L.Tr("删除"),onClick:()=>_=Refresh(new KeywordHistoryEdit.Remove(word),settings.BeginPlaybackHistory()));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove,L.Tr("删除 {value0}",new Dictionary<string,object?>{{"value0",word}}));
                Grid.SetColumn(remove,1);line.Children.Add(remove);Children.Add(line);
            }
        }catch(Exception) {
            if(IsLoaded&&generation==revision&&settings.MaySavePlayback(privacy)){
                Children.Clear();Children.Add(new TextBlock{Text=L.Tr("保存失败，请重试")});
                Children.Add(ParkKit.TonalButton(L.Tr("重试"),onClick:()=>_=Refresh(edit,settings.BeginPlaybackHistory())));
            }
        }
    }
    async Task Replay(string word){
        var permission=settings.BeginPlaybackHistory();
        if(!permission.Enabled)return;
        if(source is null){owner.SearchAcrossSources(word,category,remember:true);return;}
        try{
            await AppHost.Instance.Database.KeywordsAsync(scope,new KeywordHistoryEdit.Remember(word),permission);
            if(IsLoaded&&settings.MaySavePlayback(permission))owner.OpenSource(source,word);
        }catch(Exception){
            if(IsLoaded&&settings.MaySavePlayback(permission))Children.Add(new TextBlock{Text=L.Tr("保存失败，请重试")});
        }
    }
}