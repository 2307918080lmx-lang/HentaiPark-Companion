using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Park.Core.Localization;
using Park.Library;
using Windows.Storage.Streams;

namespace Park.App.Views;

internal static class TavernCharacterView
{
    public static async Task ShowAsync(ParkDatabase db,string id,string title,XamlRoot root,CancellationToken ct)
    {
        var card=await db.TavernCharacterAsync(id,ct);ct.ThrowIfCancellationRequested();
        using var doc=JsonDocument.Parse(card.Content);
        var data=doc.RootElement;
        if(data.TryGetProperty("data",out var nested)&&nested.ValueKind==JsonValueKind.Object)data=nested;
        var pane=new StackPanel{Spacing=8};
        if(card.Portrait is {Length:>0} bytes){
            using var stream=new InMemoryRandomAccessStream();
            using(var writer=new DataWriter(stream)){writer.WriteBytes(bytes);await writer.StoreAsync();writer.DetachStream();}
            stream.Seek(0);var image=new BitmapImage{DecodePixelWidth=192};await image.SetSourceAsync(stream);ct.ThrowIfCancellationRequested();
            var portrait=new Image{Source=image,Width=128,Height=128,HorizontalAlignment=HorizontalAlignment.Left};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(portrait,title+" · "+L.Tr("头像"));
            pane.Children.Add(portrait);
        }
        void Add(string heading,string text,bool fold=false){
            if(string.IsNullOrWhiteSpace(text))return;
            var body=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true};
            if(fold){var section=new Expander{Header=L.Tr(heading),Content=body,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(section,L.Tr(heading));pane.Children.Add(section);return;}
            pane.Children.Add(new TextBlock{Text=L.Tr(heading),FontWeight=Microsoft.UI.Text.FontWeights.SemiBold});pane.Children.Add(body);
        }
        foreach(var (key,label) in new[]{("creator_notes","作者说明"),("description","角色设定"),("personality","性格"),("scenario","场景"),("mes_example","示例对话"),("first_mes","开场白")}){
            if(data.TryGetProperty(key,out var field)&&field.ValueKind==JsonValueKind.String)Add(label,field.GetString()!,key!="first_mes");
        }
        if(data.TryGetProperty("alternate_greetings",out var alternatives)&&alternatives.ValueKind==JsonValueKind.Array)
            foreach(var g in alternatives.EnumerateArray())if(g.ValueKind==JsonValueKind.String)Add("其他开场白",g.GetString()!);
        if(data.TryGetProperty("character_book",out var book)&&book.ValueKind==JsonValueKind.Object){
            var lines=TavernBookLine.Read(book.GetRawText());
            if(lines.Length>0){
                var name=book.TryGetProperty("name",out var n)&&n.ValueKind==JsonValueKind.String?n.GetString():null;
                var panel=new StackPanel{Spacing=6};
                panel.Children.Add(new TextBlock{Text=string.IsNullOrWhiteSpace(name)?L.Tr("世界书"):name,TextWrapping=TextWrapping.Wrap});
                panel.Children.Add(new TextBlock{Text=L.Tr("该资源没有独立详情页"),TextWrapping=TextWrapping.Wrap});
                var list=new ListView{ItemsSource=lines,DisplayMemberPath=nameof(TavernBookLine.Label),MaxHeight=140};
                var body=new TextBlock{TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true};
                list.SelectionChanged+=(_,_)=>body.Text=(list.SelectedItem as TavernBookLine)?.Text??"";
                list.SelectedIndex=0;panel.Children.Add(list);panel.Children.Add(body);
                var related=new Expander{Header=L.Tr("查看关联资源"),Content=panel,HorizontalAlignment=HorizontalAlignment.Stretch};
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(related,L.Tr("查看关联资源"));pane.Children.Add(related);
            }
        }
        ct.ThrowIfCancellationRequested();await new ContentDialog{XamlRoot=root,Title=title,Content=new ScrollViewer{Content=pane,MaxHeight=420},CloseButtonText=L.Tr("完成")}.ShowAsync();
    }
}