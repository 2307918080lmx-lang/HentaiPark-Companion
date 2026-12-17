using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Library;

namespace Park.App.Views;

internal static class TavernLorePreviewView
{
    internal static FrameworkElement Create(ParkDatabase db,string id,CancellationToken lifetime)
    {
        var panel=new StackPanel{Spacing=6};
        var sample=new TextBox{Header=L.Tr("消息"),AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MaxHeight=90};
        var check=ParkKit.TonalButton(L.Tr("测试触发"));
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap};
        var details=new ListView{SelectionMode=ListViewSelectionMode.None,MaxHeight=150};
        int version=0;bool busy=false;
        void Clear(){version++;status.Text="";details.ItemsSource=null;}
        sample.TextChanged+=(_,_)=>Clear();
        panel.Unloaded+=(_,_)=>Clear();
        check.Click+=async(_,_)=>{
            if(busy)return;
            Clear();int revision=version;busy=true;sample.IsEnabled=check.IsEnabled=false;
            try{
                var result=await db.PreviewTavernLoreAsync(id,sample.Text,lifetime);
                if(revision!=version||lifetime.IsCancellationRequested||!panel.IsLoaded)return;
                status.Text=L.Tr("本轮匹配 {count} 条世界书").Replace("{count}",result.Count.ToString());
                details.ItemsSource=result.Rows.Select(e=>string.Join(" · ",new[]{e.Entry,Reason(e.Reason),e.Key,e.Round}.Where(s=>!string.IsNullOrWhiteSpace(s)))).ToArray();
            }catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
            catch{if(revision==version&&panel.IsLoaded)status.Text=L.Tr("加载失败");}
            finally{busy=false;sample.IsEnabled=check.IsEnabled=true;}
        };
        panel.Children.Add(sample);panel.Children.Add(check);panel.Children.Add(status);panel.Children.Add(details);
        return new Expander{Header=L.Tr("测试触发"),Content=panel,HorizontalAlignment=HorizontalAlignment.Stretch};
    }
    static string Reason(string reason)=>reason switch{
        "keyword"=>L.Tr("关键词"),"constant"=>L.Tr("常驻"),"budget"=>L.Tr("超出词条预算"),"miss"=>L.Tr("关键词未命中"),
        "probability"=>L.Tr("概率未通过"),"disabled"=>L.Tr("已停用"),"unsupported"=>L.Tr("规则未支持"),
        "secondary"=>L.Tr("次关键词条件未满足"),"empty"=>L.Tr("正文为空"),_=>""};
}
