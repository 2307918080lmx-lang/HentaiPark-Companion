using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Interop;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Library;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Park.App.Views;
internal static class TavernSessionOptionsView
{
    internal static async Task Persona(TavernSessionEditor editor,XamlRoot root,CancellationToken ct){
        var initial=editor.Persona();var name=new TextBox{Header=L.Tr("名称"),Text=initial.Name};
        var description=new TextBox{Header=L.Tr("角色设定"),AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Text=initial.Description};
        var error=new TextBlock{TextWrapping=TextWrapping.Wrap};var stack=new StackPanel{Spacing=8};
        stack.Children.Add(name);stack.Children.Add(description);stack.Children.Add(error);
        var dlg=new ContentDialog{XamlRoot=root,Title=L.Tr("用户人格"),PrimaryButtonText=L.Tr("保存"),CloseButtonText=L.Tr("取消"),Content=stack,DefaultButton=ContentDialogButton.Close};
        dlg.PrimaryButtonClick+=async(_,args)=>{var wait=args.GetDeferral();dlg.IsPrimaryButtonEnabled=false;try{
            await editor.SetPersonaAsync(initial.Name,initial.Description,name.Text,description.Text,ct);
        }catch{args.Cancel=true;error.Text=L.Tr("保存失败，请重试");}finally{dlg.IsPrimaryButtonEnabled=true;wait.Complete();}};
        await dlg.ShowAsync();
    }

    internal static async Task Books(ParkDatabase db,TavernSessionEditor editor,MainWindow window,XamlRoot root,CancellationToken ct){
        var choice=new TavernSessionBooks(editor.Books());var rows=new StackPanel{Spacing=3};
        var content=new StackPanel{Spacing=7};var buttons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};
        var reload=ParkKit.TonalButton(L.Tr("刷新"));var import=ParkKit.TonalButton(L.Tr("导入")+" JSON");buttons.Children.Add(reload);buttons.Children.Add(import);
        var hint=new TextBlock{Text=L.Tr("选择要用于本会话的世界书。角色卡内嵌世界书会自动使用。"),TextWrapping=TextWrapping.Wrap};
        var feedback=new TextBlock{TextWrapping=TextWrapping.Wrap};var preview=new StackPanel{Spacing=4};
        content.Children.Add(hint);content.Children.Add(buttons);content.Children.Add(feedback);
        content.Children.Add(new ScrollViewer{Content=rows,MaxHeight=208});content.Children.Add(new ScrollViewer{Content=preview,MaxHeight=120});
        var dialog=new ContentDialog{XamlRoot=root,Title=L.Tr("关联世界书"),PrimaryButtonText=L.Tr("保存"),CloseButtonText=L.Tr("取消"),Content=content,DefaultButton=ContentDialogButton.Close,IsPrimaryButtonEnabled=false};
        using var active=CancellationTokenSource.CreateLinkedTokenSource(ct);var token=active.Token;
        bool busy=false;
        void Busy(bool b){busy=b;rows.IsHitTestVisible=!b;reload.IsEnabled=import.IsEnabled=!b;dialog.IsPrimaryButtonEnabled=!b&&choice.Ready;}
        async Task ReadList(){
            rows.Children.Clear();feedback.Text="";preview.Children.Clear();
            var all=await choice.RefreshAsync(db.TavernCatalogAsync,token);token.ThrowIfCancellationRequested();
            foreach(var book in all){
                var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};var check=new CheckBox{Content=book.Title,IsChecked=choice.Selected(book.Id)};
                check.Click+=(_,_)=>choice.Set(book.Id,check.IsChecked==true);
                row.Children.Add(check);
                var show=ParkKit.TonalButton(L.Tr("查看世界书"));show.Click+=async(_,_)=>{
                    if(busy)return;Busy(true);preview.Children.Clear();feedback.Text="";try{
                        var words=await db.TavernBookAsync(book.Id,token);token.ThrowIfCancellationRequested();
                        preview.Children.Add(new TextBlock{Text=book.Title,TextWrapping=TextWrapping.Wrap});
                        var entries=new ListView{ItemsSource=words,DisplayMemberPath=nameof(TavernBookLine.Label),MaxHeight=100};
                        var body=new TextBlock{TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true};
                        entries.SelectionChanged+=(_,_)=>body.Text=(entries.SelectedItem as TavernBookLine)?.Text??"";
                        preview.Children.Add(entries);preview.Children.Add(body);if(words.Length>0)entries.SelectedIndex=0;else body.Text=L.Tr("没有世界书词条");
                    }catch(OperationCanceledException)when(token.IsCancellationRequested){}catch{feedback.Text=L.Tr("加载失败");}finally{if(!token.IsCancellationRequested)Busy(false);}
                };row.Children.Add(show);rows.Children.Add(row);
            }
            if(all.Length==0)feedback.Text=L.Tr("没有结果");
        }
        async Task Fetch(bool picking){
            if(busy)return;Busy(true);try{
                if(picking){
                    var picker=new FileOpenPicker();picker.FileTypeFilter.Add(".json");InitializeWithWindow.Initialize(picker,NativeWindowHelper.GetHwnd(window));
                    var f=await picker.PickSingleFileAsync();token.ThrowIfCancellationRequested();if(f is null)return;
                    using var input=await f.OpenStreamForReadAsync();var id=await db.ImportTavernBookAsync(input,token);token.ThrowIfCancellationRequested();
                    choice.Set(id,true);
                }
                await ReadList();
            }catch(OperationCanceledException)when(token.IsCancellationRequested){}
            catch{feedback.Text=L.Tr(picking?"导入失败，请检查文件格式":"加载失败");}
            finally{if(!token.IsCancellationRequested)Busy(false);}
        }
        dialog.Opened+=async(_,_)=>await Fetch(false);reload.Click+=async(_,_)=>await Fetch(false);import.Click+=async(_,_)=>await Fetch(true);
        dialog.PrimaryButtonClick+=async(_,args)=>{
            if(!choice.Ready||busy){args.Cancel=true;return;}
            var wait=args.GetDeferral();Busy(true);
            try{await editor.SetBooksAsync(choice.Original,choice.Selection(),token);}
            catch{args.Cancel=true;feedback.Text=L.Tr("保存失败，请重试");}
            finally{Busy(false);wait.Complete();}
        };
        dialog.Closed+=(_,_)=>active.Cancel();
        await dialog.ShowAsync();
    }
}
