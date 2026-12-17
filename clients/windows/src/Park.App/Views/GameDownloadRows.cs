using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Interop;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Library;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Park.App.Views;

internal sealed class GameDownloadRows : StackPanel
{
    private readonly MainWindow window;
    private readonly string? source;
    private readonly string? work;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel rows = new() { Spacing = 10 };
    private sealed record RowView(string Signature, StackPanel Panel, TextBlock Progress);
    private readonly Dictionary<GameKey, RowView> views = [];
    private readonly TextBlock heading = ParkKit.SerifHeader(L.Tr("游戏资源"), 20);
    private bool showingError;
    private int revision;
    private bool busy;
    internal bool HasRows => rows.Children.Count>0;
    internal event Action? VisibilityChanged;
    internal GameDownloadRows(MainWindow window,string? source=null,string? work=null)
    {
        this.window=window;
        this.source=source;
        this.work=work;
        heading.Visibility = Visibility.Collapsed;
        Children.Add(heading);
        Children.Add(rows);
        Children.Add(feedback);
        Loaded+=(_,_)=>{ AppHost.Instance.Downloads.GamesChanged+=Changed; Refresh(); };
        Unloaded+=(_,_)=>{ AppHost.Instance.Downloads.GamesChanged-=Changed;timer.Stop();revision++; };
        timer.Tick+=(_,_)=>Refresh();
    }
    private void Changed()=>DispatcherQueue.TryEnqueue(Refresh);

    internal async void Refresh()
    {
        var version=++revision;
        if(!IsLoaded || busy)return;
        try
        {
            var data=await Task.Run(AppHost.Instance.Downloads.GameRecords);
            if(!IsLoaded || busy || version!=revision)return;
            var records=data.OfType<JsonObject>().Where(r=>source is null
                ? window.DownloadMediaFilter is null or "game" && (window.DownloadFilter is null || window.DownloadFilter==Status(r))
                : r["item"]?["source"]?.ToString()==source && r["item"]?["id"]?.ToString()==work).ToList();
            if(records.Any(r=>Status(r) is DownloadStatus.Queued or DownloadStatus.Running))timer.Start();else timer.Stop();
            UpdateRows(records);
            VisibilityChanged?.Invoke();
        }
        catch
        {
            if(!IsLoaded || version!=revision)return;
            showingError=true;timer.Stop();views.Clear();rows.Children.Clear();
            heading.Visibility = Visibility.Collapsed;
            rows.Children.Add(new TextBlock{Text=L.Tr("下载记录恢复失败")});
            rows.Children.Add(ParkKit.TonalButton(L.Tr("重试"),onClick:Refresh));
            VisibilityChanged?.Invoke();
        }
    }
    private static DownloadStatus Status(JsonObject r)=>r["status"]?.ToString() switch
    { "queued"=>DownloadStatus.Queued,"running"=>DownloadStatus.Running,"done"=>DownloadStatus.Completed,"paused"=>DownloadStatus.Paused,_=>DownloadStatus.Failed };
    private void UpdateRows(List<JsonObject> records)
    {
        if (showingError) { rows.Children.Clear(); showingError = false; }
        heading.Visibility = records.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var ordered = records.Select(record => {
            var parts = record["key"]!.AsArray();
            return (Key: new GameKey(parts[0]!.ToString(), parts[1]!.ToString(), parts[2]!.ToString(), parts[3]!.ToString()), Record: record);
        }).ToArray();
        var keys = ordered.Select(item => item.Key).ToHashSet();
        foreach (var key in views.Keys.Where(key => !keys.Contains(key)).ToArray())
        {
            rows.Children.Remove(views[key].Panel);
            views.Remove(key);
        }
        for (var i = 0; i < ordered.Length; i++)
        {
            var (key, row) = ordered[i];
            var status = ProgressLabel(row);
            row.Remove("bytes");
            row.Remove("total");
            var signature = row.ToJsonString();
            if (!views.TryGetValue(key, out var view) || view.Signature != signature)
            {
                if (view is not null) rows.Children.Remove(view.Panel);
                views[key] = view = CreateRow(key, row, signature);
            }
            if (view.Progress.Text != status) view.Progress.Text = status;
            if (i < rows.Children.Count && rows.Children[i] == view.Panel) continue;
            if (view.Panel.Parent == rows) rows.Children.Remove(view.Panel);
            rows.Children.Insert(i, view.Panel);
        }
    }
    private static string ProgressLabel(JsonObject row)
    {
        var label = row["missing"]?.GetValue<bool>() == true ? "本地文件已被删除" : Status(row) switch
        {
            DownloadStatus.Completed => "下载完成", DownloadStatus.Running => "下载中",
            DownloadStatus.Queued => "等待下载", DownloadStatus.Paused => "已暂停", _ => "下载失败"
        };
        return L.Tr(label) + " · " + (row["bytes"]?.ToString() ?? "0") + " / " + (row["total"]?.ToString() ?? "0");
    }
    private RowView CreateRow(GameKey key, JsonObject row, string signature)
    {
        var panel=new StackPanel{Spacing=5};
        panel.Children.Add(new TextBlock{Text=row["item"]?["title"]?.ToString()??key.Work,TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(new TextBlock{Text=row["filename"]?.ToString()??key.Channel,IsTextSelectionEnabled=true});
        var state=Status(row);
        var progress = new TextBlock();
        panel.Children.Add(progress);
        foreach(var (field,name) in new[]{("extractionCode","提取码"),("archivePassword","解压密码")})
            if(row[field]?.ToString() is {Length:>0} text) panel.Children.Add(new TextBlock{Text=L.Tr(name)+" · "+text,IsTextSelectionEnabled=true});
        void Action(string name,Func<Task> invoke)
        {
            var button=ParkKit.TonalButton(L.Tr(name));
            button.Click+=async (_,_)=>{
                if(busy)return;
                busy=true;feedback.Text="";button.IsEnabled=false;
                try{await invoke();}
                catch{feedback.Text=L.Tr("操作失败，请重试");}
                finally{busy=false;button.IsEnabled=true;Refresh();}
            };
            panel.Children.Add(button);
        }
        if(state is DownloadStatus.Running or DownloadStatus.Queued)
            Action("取消下载",()=>AppHost.Instance.Downloads.ChangeGameAsync(key,"pause"));
        else
        {
            if(state==DownloadStatus.Completed && row["file"]?.ToString() is string path)
            {
                Action("复制文件路径",()=>{Copy(path);feedback.Text=L.Tr("已复制");return Task.CompletedTask;});
                Action("分享", () => window.ShareFileAsync(path));
                Action("导出游戏文件",async ()=>{
                    var picker=new FileSavePicker{SuggestedFileName=Path.GetFileName(path)};
                    InitializeWithWindow.Initialize(picker,NativeWindowHelper.GetHwnd(window));
                    var ext=Path.GetExtension(path);
                    picker.FileTypeChoices.Add(L.Tr("游戏资源"),[string.IsNullOrEmpty(ext)?".bin":ext]);
                    var destination=await picker.PickSaveFileAsync();
                    if(destination is null || string.Equals(Path.GetFullPath(destination.Path),Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))return;
                    await using var input=File.OpenRead(path);
                    using var transaction=await destination.OpenTransactedWriteAsync();
                    using var output=transaction.Stream.AsStreamForWrite();
                    output.SetLength(0);await input.CopyToAsync(output);await output.FlushAsync();await transaction.CommitAsync();
                });
            }
            else Action("重试",()=>AppHost.Instance.Downloads.ChangeGameAsync(key,"resume"));
            Action("移除任务（保留文件）",()=>AppHost.Instance.Downloads.ChangeGameAsync(key,"remove"));
        }
        return new RowView(signature, panel, progress);
    }
    internal static void Copy(string text)
    {
        var packet=new DataPackage();packet.SetText(text);Clipboard.SetContent(packet);
    }
}
