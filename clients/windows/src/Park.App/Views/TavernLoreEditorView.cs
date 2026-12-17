using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Theme;
using Park.App.Shell;
using Park.App.Interop;
using Windows.Storage.Pickers;
using WinRT.Interop;
using Park.Core.Localization;
using Park.Library;

namespace Park.App.Views;

internal static class TavernLoreEditorView
{
    internal static async Task<string?> Show(ParkDatabase db,string? uid,MainWindow window,XamlRoot root,CancellationToken ct){
        var model=await db.OpenLoreDraftAsync(uid,ct);ct.ThrowIfCancellationRequested();
        var panel=new StackPanel{Spacing=7};
        var title=new TextBox{Header=L.Tr("名称"),Text=model.Name};
        var words=new ComboBox{Header=L.Tr("世界书词条"),DisplayMemberPath=nameof(LoreEntryField.Label),HorizontalAlignment=HorizontalAlignment.Stretch};
        var keys=new TextBox{Header=L.Tr("关键词"),AcceptsReturn=true,MaxHeight=80,TextWrapping=TextWrapping.Wrap};
        var body=new TextBox{Header=L.Tr("内容"),AcceptsReturn=true,MinHeight=65,MaxHeight=150,TextWrapping=TextWrapping.Wrap};
        var action=new StackPanel{Spacing=5,Orientation=Orientation.Horizontal};
        var add=ParkKit.TonalButton(L.Tr("新世界书词条"));var remove=ParkKit.TonalButton(L.Tr("移除"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(add,L.Tr("新世界书词条"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove,L.Tr("移除"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(title,L.Tr("名称"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(keys,L.Tr("关键词"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(body,L.Tr("内容"));
        var append=ParkKit.TonalButton(L.Tr("导入世界书词条"));Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(append,L.Tr("导入世界书词条"));
        action.Children.Add(add);action.Children.Add(remove);action.Children.Add(append);
        var status=new TextBlock{Text=model.Recovered?L.Tr("已恢复编辑草稿"):"",TextWrapping=TextWrapping.Wrap};
        panel.Children.Add(title);panel.Children.Add(words);panel.Children.Add(action);panel.Children.Add(keys);panel.Children.Add(body);panel.Children.Add(status);
        var leave=ParkKit.TonalButton(L.Tr("离开"));leave.Visibility=Visibility.Collapsed;panel.Children.Add(leave);
        var scroller=new ScrollViewer{Content=panel,MaxHeight=470};
        var dialog=new ContentDialog{XamlRoot=root,Title=uid==null?L.Tr("新建")+" "+L.Tr("世界书"):L.Tr("编辑世界书"),Content=scroller,
            PrimaryButtonText=L.Tr("保存"),SecondaryButtonText=uid==null?"":L.Tr("另存为副本"),CloseButtonText=L.Tr("返回"),DefaultButton=ContentDialogButton.Close};
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(420)};
        string? editing=null,saved=null;bool filling=false,ended=false,writing=false,confirmedLeave=false;
        leave.Click+=(_,_)=>{confirmedLeave=true;dialog.Hide();};
        void Snapshot(){model.NameBook(title.Text);if(editing!=null)model.UpdateEntry(editing,keys.Text,body.Text);}
        void Paint(LoreEntryField? e){
            filling=true;editing=e?.Id;keys.Text=e?.Keywords??"";body.Text=e?.Text??"";
            keys.IsEnabled=body.IsEnabled=remove.IsEnabled=e!=null;filling=false;
        }
        void Reload(string? id){var all=model.Entries();filling=true;words.ItemsSource=all;words.SelectedItem=all.FirstOrDefault(x=>x.Id==id)??all.FirstOrDefault();filling=false;Paint(words.SelectedItem as LoreEntryField);}
        void Schedule(){if(ended||writing||filling)return;timer.Stop();timer.Start();}
        timer.Tick+=async(_,_)=>{timer.Stop();if(ended||writing||ct.IsCancellationRequested)return;
            try{Snapshot();await model.SaveDraftAsync(ct);}catch(OperationCanceledException)when(ct.IsCancellationRequested){}catch{if(!ended)status.Text=L.Tr("保存失败，请重试");}};
        title.TextChanged+=(_,_)=>Schedule();keys.TextChanged+=(_,_)=>Schedule();body.TextChanged+=(_,_)=>Schedule();
        words.SelectionChanged+=(_,_)=>{if(filling)return;Snapshot();var next=(words.SelectedItem as LoreEntryField)?.Id;Reload(next);Schedule();};
        add.Click+=(_,_)=>{Snapshot();Reload(model.AddEntry());Schedule();};
        remove.Click+=(_,_)=>{if(editing==null)return;Snapshot();model.RemoveEntry(editing);Reload(null);Schedule();};
        append.Click+=async(_,_)=>{
            if(writing||ended)return;Snapshot();string? old=editing;timer.Stop();writing=true;scroller.IsEnabled=false;dialog.IsPrimaryButtonEnabled=false;dialog.IsSecondaryButtonEnabled=false;
            try{
                var picker=new FileOpenPicker();picker.FileTypeFilter.Add(".json");InitializeWithWindow.Initialize(picker,NativeWindowHelper.GetHwnd(window));
                var file=await picker.PickSingleFileAsync();ct.ThrowIfCancellationRequested();if(ended||file==null)return;
                using var stream=await file.OpenStreamForReadAsync();
                var selected=await model.AppendEntriesAsync(stream,ct);if(ended)return;
                Reload(selected??old);
                try{await model.SaveDraftAsync(ct);status.Text=L.Tr("已导入");}
                catch(OperationCanceledException)when(ct.IsCancellationRequested){}
                catch{if(!ended)status.Text=L.Tr("已导入")+" · "+L.Tr("草稿保存不可用")+" · "+L.Tr("内容尚未保存。");}
            }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
            catch{if(!ended)status.Text=L.Tr("导入失败，请检查文件格式");}
            finally{writing=false;if(!ended){scroller.IsEnabled=true;dialog.IsPrimaryButtonEnabled=true;dialog.IsSecondaryButtonEnabled=uid!=null;Schedule();}}
        };
        Reload(null);
        async Task Publish(ContentDialogButtonClickEventArgs args,bool copy){
            if(writing){args.Cancel=true;return;}writing=true;timer.Stop();var wait=args.GetDeferral();scroller.IsEnabled=false;
            try{Snapshot();saved=await model.PublishAsync(copy,ct);}
            catch{args.Cancel=true;status.Text=L.Tr("保存失败，请重试");}finally{writing=false;scroller.IsEnabled=true;wait.Complete();}
        }
        dialog.PrimaryButtonClick+=async(_,args)=>await Publish(args,false);
        dialog.SecondaryButtonClick+=async(_,args)=>await Publish(args,true);
        dialog.Closing+=async(_,args)=>{
            timer.Stop();if(writing&&args.Result==ContentDialogResult.None&&!ct.IsCancellationRequested){args.Cancel=true;return;}
            if(confirmedLeave||saved!=null||writing||ct.IsCancellationRequested||args.Result!=ContentDialogResult.None)return;
            var wait=args.GetDeferral();try{Snapshot();await model.SaveDraftAsync(ct);}
            catch{args.Cancel=true;status.Text=L.Tr("草稿保存不可用")+" · "+L.Tr("内容尚未保存。");leave.Visibility=Visibility.Visible;}finally{wait.Complete();}
        };
        try{await dialog.ShowAsync();return saved;}finally{ended=true;timer.Stop();}
    }
}
