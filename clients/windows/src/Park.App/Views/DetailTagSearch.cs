using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Core.Models;

namespace Park.App.Views;

internal static class DetailTagSearch
{
    public static Button? Create(WorkDetail detail,Action<string,string,System.Text.Json.Nodes.JsonObject?> search,IReadOnlyDictionary<(string,string),string> labels)
    {
        TagSearchSelection Selection()=>new(detail.TagGroups,detail.Item.RawJson);
        if(!Selection().Available)return null;
        var button=ParkKit.TonalButton(L.Tr("多选标签"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,L.Tr("多选标签"));
        button.Click+=async (_,_)=>{
            if(!button.IsEnabled)return;
            button.IsEnabled=false;
            try {
                var model=Selection();
                var dialog=new ContentDialog {XamlRoot=button.XamlRoot,Title=L.Tr("多选标签"),CloseButtonText=L.Tr("取消"),
                    PrimaryButtonText=L.Tr("搜索"),IsPrimaryButtonEnabled=false,DefaultButton=ContentDialogButton.Close};
                var list=new StackPanel{Spacing=4};var choices=new List<(CheckBox Box,string Term)>();
                bool closed=false;
                void Refresh(){
                    foreach(var choice in choices)choice.Box.IsEnabled=model.CanToggle(choice.Term);
                    dialog.IsPrimaryButtonEnabled=model.Count>=2;
                    dialog.PrimaryButtonText=L.Tr("搜索（{count}）",new Dictionary<string,object?>{{"count",model.Count}});
                }
                var namespaces=detail.TagGroups.SelectMany(g=>g.Tags.Where(t=>t.SearchTerm!=null).Select(t=>(t,g.Namespace)))
                    .GroupBy(x=>x.t.SearchTerm!,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.First().Namespace,StringComparer.Ordinal);
                foreach(var tag in model.Candidates){
                    string term=tag.SearchTerm!;
                    var box=new CheckBox{Content=labels.GetValueOrDefault((namespaces[term],tag.Name))??tag.Name};
                    void Changed(object sender,RoutedEventArgs args){
                        if(closed||model.IsSelected(term)==(box.IsChecked==true))return;
                        if(!model.Toggle(term))box.IsChecked=model.IsSelected(term);
                        Refresh();
                    }
                    box.Checked+=Changed;box.Unchecked+=Changed;
                    list.Children.Add(box);choices.Add((box,term));
                }
                Refresh();dialog.Content=new ScrollViewer{Content=list,MaxHeight=420};
                void Unload(object sender,RoutedEventArgs e){closed=true;dialog.Hide();}
                button.Unloaded+=Unload;
                ContentDialogResult result;
                try {result=await dialog.ShowAsync();} finally{button.Unloaded-=Unload;}
                if(!closed&&button.IsLoaded&&model.Result(result==ContentDialogResult.Primary) is {} query)
                    search(detail.Item.Source,query.Keyword,query.Filters);
            }catch(System.Runtime.InteropServices.COMException) when(!button.IsLoaded){ }
            finally{button.IsEnabled=true;}
        };
        return button;
    }
}
