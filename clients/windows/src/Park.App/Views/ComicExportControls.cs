using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Library;
using StorageFile = Windows.Storage.StorageFile;
using Windows.System;

namespace Park.App.Views;

internal static class ComicExportControls
{
    internal static Button Menu(DownloadTaskItem task, DownloadCoordinator manager, TextBlock message)
    {
        var button = ParkKit.TonalButton(L.Tr("导出"));
        var menu = new MenuFlyout();
        foreach (var pdf in new[] { false, true })
        {
            var item = new MenuFlyoutItem { Text = L.Tr(pdf ? "导出为 PDF" : "导出为 CBZ") };
            item.Click += async (_, _) =>
            {
                try
                {
                    int? pages = null;
                    if (pdf)
                    {
                        var options = new ComboBox { Header = L.Tr("每个文件最多页数") };
                        foreach (var value in new[] { 100, 300, 1000, 0 })
                            options.Items.Add(new ComboBoxItem { Tag = value, Content = value == 0 ? L.Tr("不限") :
                                L.Tr("{value0} 页").Replace("{value0}", value.ToString()) });
                        options.SelectedItem = options.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
                            Equals(i.Tag, AppSettings.Instance.PdfPagesPerFile)) ?? options.Items[1];
                        var confirm = new ContentDialog { XamlRoot = button.XamlRoot, Title = L.Tr("导出 PDF"), Content = options,
                            PrimaryButtonText = L.Tr("导出"), CloseButtonText = L.Tr("取消") };
                        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                        pages = (int)((ComboBoxItem)options.SelectedItem).Tag;
                    }
                    message.Text = L.Tr("已在后台导出，可在“导出文件”中查看");
                    await manager.ExportComicAsync(task, pages);
                }
                catch { message.Text = L.Tr("导出失败，请重试"); }
            };
            menu.Items.Add(item);
        }
        button.Flyout = menu;
        return button;
    }

    internal static Button Shelf(DownloadCoordinator manager, MainWindow window)
    {
        var button = ParkKit.TonalButton(L.Tr("导出文件"));
        button.Click += async (_, _) =>
        {
            var rows = new StackPanel { Spacing = 8 };
            void Refresh()
            {
                rows.Children.Clear();
                foreach (var job in manager.ExportJobs())
                {
                    var state = job.FileCount switch {
                        null => L.Tr("正在导出…"), < 0 => L.Tr("导出失败，请重试"),
                        _ => L.Tr("已导出 {value0} 个文件").Replace("{value0}", job.FileCount.ToString())
                    };
                    rows.Children.Add(new TextBlock { Text = job.Title + (job.Pdf ? " · PDF · " : " · CBZ · ") + state });
                    if (job.FileCount.HasValue)
                        rows.Children.Add(ParkKit.TonalButton(L.Tr("移除记录"), onClick: () => manager.RemoveExport(job.Id)));
                }
                try
                {
                    var files = DownloadCoordinator.ExportedFiles();
                    var names = files.ToLookup(file => file.Name, StringComparer.OrdinalIgnoreCase);
                    foreach (var file in files)
                    {
                        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                        var link = new HyperlinkButton { Content = file.Name };
                        ToolTipService.SetToolTip(link, file.FullName);
                        link.Click += async (_, _) =>
                        {
                            try { if (await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(file.FullName))) return; }
                            catch (Exception) { }
                            rows.Children.Add(new TextBlock { Text = L.Tr("离线文件不可用，请检查存储位置后重试") });
                        };
                        line.Children.Add(link);
                        var share = ParkKit.TonalButton(L.Tr("分享"));
                        share.Click += async (_, _) =>
                        {
                            try { await window.ShareFileAsync(file.FullName); }
                            catch { rows.Children.Add(new TextBlock { Text = L.Tr("操作失败，请重试") }); }
                        };
                        line.Children.Add(share);
                        var remove = ParkKit.TonalButton(L.Tr("删除"));
                        var prompt = new StackPanel { Spacing = 8 };
                        prompt.Children.Add(new TextBlock { Text = L.Tr("删除导出文件？") });
                        prompt.Children.Add(new TextBlock { Text = names[file.Name].Count() > 1 ? file.FullName : file.Name, TextWrapping = TextWrapping.Wrap });
                        var confirm = new Flyout { Content = prompt };
                        prompt.Children.Add(ParkKit.TonalButton(L.Tr("取消"), onClick: () => confirm.Hide()));
                        prompt.Children.Add(ParkKit.TonalButton(L.Tr("删除"), onClick: () =>
                        {
                            confirm.Hide();
                            try { manager.RemoveExportedFile(file); }
                            catch (Exception) { rows.Children.Add(new TextBlock { Text = L.Tr("操作失败，请重试") }); }
                        }));
                        remove.Flyout = confirm;
                        line.Children.Add(remove);
                        rows.Children.Add(line);
                        if (names[file.Name].Count() > 1)
                            rows.Children.Add(new TextBlock { Text = file.DirectoryName, TextWrapping = TextWrapping.Wrap });
                    }
                    if (rows.Children.Count == 0) rows.Children.Add(new TextBlock { Text = L.Tr("还没有导出文件") });
                }
                catch (Exception reason) when (reason is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                {
                    rows.Children.Add(new TextBlock { Text = L.Tr("加载失败") });
                }
            }
            void Changed() => rows.DispatcherQueue.TryEnqueue(Refresh);
            manager.ExportsChanged += Changed;
            try
            {
                Refresh();
                await new ContentDialog { XamlRoot = button.XamlRoot, Title = L.Tr("导出文件"),
                    Content = new ScrollViewer { MaxHeight = 420, Content = rows }, CloseButtonText = L.Tr("完成") }.ShowAsync();
            }
            finally { manager.ExportsChanged -= Changed; }
        };
        return button;
    }
}
