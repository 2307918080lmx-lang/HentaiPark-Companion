using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Interop;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Library;
using Park.Native.Bindings;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Park.App.Views;

internal static class TavernCatalogView
{
    public static FrameworkElement Create(MainWindow window)
    {
        var db=AppHost.Instance.Library.Database;
        var layout=new Grid{RowSpacing=8,Padding=new Thickness(24)};
        layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        layout.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        var top=new StackPanel{Spacing=8};
        top.Children.Add(ParkKit.SerifHeader(L.Tr("角色卡与世界书"),24));
        var search=new TextBox{PlaceholderText=L.Tr("搜索")};top.Children.Add(search);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search,L.Tr("搜索"));
        var grouping=new StackPanel{Spacing=8,Orientation=Orientation.Horizontal};
        var sort=new ComboBox{Header=L.Tr("排序"),ItemsSource=new[]{L.Tr("最近更新"),L.Tr("名称")},SelectedIndex=0};
        var branches=new CheckBox{Content=L.Tr("分支会话")};
        grouping.Children.Add(sort);grouping.Children.Add(branches);top.Children.Add(grouping);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        var upload=ParkKit.TonalButton(L.Tr("导入"));
        var bookItem=new MenuFlyoutItem{Text=L.Tr("JSON 世界书")};
        var cardItem=new MenuFlyoutItem{Text=L.Tr("PNG 或 JSON 角色卡")};
        var sessionItem=new MenuFlyoutItem{Text=L.Tr("会话")+" / "+L.Tr("备份")};
        var importMenu=new MenuFlyout();importMenu.Items.Add(bookItem);importMenu.Items.Add(cardItem);importMenu.Items.Add(sessionItem);upload.Flyout=importMenu;
        var fresh=ParkKit.TonalButton(L.Tr("新建")+" "+L.Tr("世界书"));var edit=ParkKit.TonalButton(L.Tr("编辑世界书"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(fresh,L.Tr("新建")+" "+L.Tr("世界书"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(edit,L.Tr("编辑世界书"));
        var refresh=ParkKit.TonalButton(L.Tr("刷新"));var pin=ParkKit.TonalButton(L.Tr("置顶"));pin.IsEnabled=false;
        var view=ParkKit.TonalButton(L.Tr("查看世界书"));view.IsEnabled=false;
        var remove=ParkKit.TonalButton(L.Tr("删除"));remove.IsEnabled=false;
        var bookActions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};bookActions.Children.Add(fresh);bookActions.Children.Add(edit);top.Children.Add(bookActions);
        actions.Children.Add(upload);actions.Children.Add(refresh);actions.Children.Add(pin);actions.Children.Add(view);actions.Children.Add(remove);top.Children.Add(actions);
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap};top.Children.Add(status);layout.Children.Add(top);
        var list=new ListView{DisplayMemberPath=nameof(TavernCatalogRow.Label),SelectionMode=ListViewSelectionMode.Single};
        Grid.SetRow(list,1);layout.Children.Add(list);
        CancellationTokenSource? lifetime=null;TavernEntry[] entries=[];bool busy=false;
        void Update(){
            list.IsEnabled=search.IsEnabled=sort.IsEnabled=branches.IsEnabled=!busy;
            var selected=list.SelectedItem as TavernCatalogRow;
            fresh.IsEnabled=!busy;edit.IsEnabled=!busy&&selected?.Kind=="lorebook";
            pin.IsEnabled=!busy&&selected is not null&&selected.Kind!="session";
            remove.IsEnabled=pin.IsEnabled;
            view.IsEnabled=!busy&&selected?.Kind is "lorebook" or "session" or "character";
            ParkKit.SetTonalButtonLabel(view,L.Tr(selected?.Kind switch{"session"=>"会话","character"=>"角色卡",_=>"查看世界书"}));
            ParkKit.SetTonalButtonLabel(pin,L.Tr(selected?.Pinned==true?"取消置顶":"置顶"));
        }
        void Filter(string? id=null){
            var keep=id??(list.SelectedItem as TavernCatalogRow)?.Id;
            var q=search.Text.Trim();
            var visible=TavernCatalogRows.Build(entries,q,sort.SelectedIndex==1,branches.IsChecked==true);
            list.ItemsSource=visible;list.SelectedItem=visible.FirstOrDefault(e=>e.Id==keep);Update();
        }
        async Task Act(Func<CancellationToken,Task<string?>> change,string failure="加载失败",string? conflict=null){
            if(busy||lifetime is null)return;
            var ct=lifetime.Token;busy=true;upload.IsEnabled=refresh.IsEnabled=false;Update();status.Text="";
            try{
                var id=await change(ct);
                ct.ThrowIfCancellationRequested();entries=await db.TavernCatalogAsync(ct);ct.ThrowIfCancellationRequested();Filter(id);
                if(entries.Length==0)status.Text=L.Tr("还没有保存角色卡或世界书");
            }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
            catch(StorageException.Conflict)when(conflict!=null){status.Text=L.Tr(conflict);}
            catch{status.Text=L.Tr(failure);}
            finally{busy=false;upload.IsEnabled=refresh.IsEnabled=true;Update();}
        }
        list.SelectionChanged+=(_,_)=>Update();search.TextChanged+=(_,_)=>Filter();sort.SelectionChanged+=(_,_)=>Filter();branches.Click+=(_,_)=>Filter();
        remove.Click+=async(_,_)=>{
            if(list.SelectedItem is not TavernCatalogRow e||e.Kind=="session")return;
            await Act(async ct=>{
                var dlg=new ContentDialog{XamlRoot=layout.XamlRoot,Title=L.Tr("删除已保存的资源？"),Content=e.Title,
                    PrimaryButtonText=L.Tr("删除"),CloseButtonText=L.Tr("取消"),DefaultButton=ContentDialogButton.Close};
                if(await dlg.ShowAsync()!=ContentDialogResult.Primary)return e.Id;
                ct.ThrowIfCancellationRequested();await db.DeleteTavernAsync(e.Id,ct);return null;
            },"删除失败，请重试","请先删除使用此资源的会话");
        };
        view.Click+=async(_,_)=>{
            if(list.SelectedItem is TavernCatalogRow {Kind:"character"} ch){
                await Act(async ct=>{await TavernCharacterView.ShowAsync(db,ch.Id,ch.Title,layout.XamlRoot,ct);return ch.Id;});return;
            }
            if(list.SelectedItem is TavernCatalogRow {Kind:"session"} s){
                await Act(async ct=>{await TavernSessionView.ShowAsync(db,s.Id,s.Title,window,layout.XamlRoot,ct);return s.Id;});return;
            }
            if(list.SelectedItem is not TavernCatalogRow {Kind:"lorebook"} entry)return;
            await Act(async ct=>{
                var lines=await db.TavernBookAsync(entry.Id,ct);ct.ThrowIfCancellationRequested();
                var panel=new StackPanel{Spacing=8};
                var rows=new ListView{ItemsSource=lines,DisplayMemberPath=nameof(TavernBookLine.Label),MaxHeight=200};
                var body=new TextBlock{IsTextSelectionEnabled=true,TextWrapping=TextWrapping.Wrap};
                rows.SelectionChanged+=(_,_)=>body.Text=(rows.SelectedItem as TavernBookLine)?.Text??"";
                if(lines.Length>0)rows.SelectedIndex=0;else body.Text=L.Tr("没有世界书词条");
                panel.Children.Add(rows);panel.Children.Add(new ScrollViewer{Content=body,MaxHeight=220});
                if(lines.Length>0)panel.Children.Add(TavernLorePreviewView.Create(db,entry.Id,ct));
                var dialog=new ContentDialog{XamlRoot=layout.XamlRoot,Title=entry.Title,Content=new ScrollViewer{Content=panel,MaxHeight=520},CloseButtonText=L.Tr("完成")};
                await dialog.ShowAsync();return entry.Id;
            });
        };
        fresh.Click+=async(_,_)=>await Act(ct=>TavernLoreEditorView.Show(db,null,window,layout.XamlRoot,ct),"保存失败，请重试");
        edit.Click+=async(_,_)=>{if(list.SelectedItem is TavernCatalogRow{Kind:"lorebook"} book)await Act(async ct=>(await TavernLoreEditorView.Show(db,book.Id,window,layout.XamlRoot,ct))??book.Id,"保存失败，请重试");};
        refresh.Click+=async(_,_)=>await Act(_=>Task.FromResult<string?>(null));
        pin.Click+=async(_,_)=>{if(list.SelectedItem is TavernCatalogRow e&&e.Kind!="session")await Act(async ct=>{await db.PinTavernAsync(e.Id,!e.Pinned,ct);return e.Id;},"保存失败");};
        async Task Import(string kind)=>await Act(async ct=>{
            var picker=new FileOpenPicker();picker.FileTypeFilter.Add(".json");if(kind=="character")picker.FileTypeFilter.Add(".png");
            InitializeWithWindow.Initialize(picker,NativeWindowHelper.GetHwnd(window));
            var file=await picker.PickSingleFileAsync();ct.ThrowIfCancellationRequested();if(file is null)return null;
            using var input=await file.OpenStreamForReadAsync();
            if(kind=="lorebook")return await db.ImportTavernBookAsync(input,ct);
            if(kind=="character")return await db.ImportTavernCardAsync(input,ct);
            await db.ImportTavernFileAsync(input,ct);return null;
        },"导入失败，请检查文件格式");
        bookItem.Click+=async(_,_)=>await Import("lorebook");cardItem.Click+=async(_,_)=>await Import("character");sessionItem.Click+=async(_,_)=>await Import("session");
        layout.Loaded+=async(_,_)=>{lifetime=new CancellationTokenSource();await Act(_=>Task.FromResult<string?>(null));};
        layout.Unloaded+=(_,_)=>{lifetime?.Cancel();lifetime?.Dispose();lifetime=null;};
        return layout;
    }
}