using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;

namespace Park.App.Views;

internal static class StorageSettings
{
    internal static FrameworkElement Create()
    {
        var host = AppHost.Instance;
        var panel = new StackPanel { Spacing = 8 };
        var controls = new ContentControl { Content = panel, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap };
        void Add(string title, Func<Task<string?>> operation)
        {
            var button = ParkKit.TonalButton(L.Tr(title));
            button.Click += async (_, _) =>
            {
                controls.IsEnabled = false;
                try { feedback.Text = await operation() ?? ""; }
                catch { feedback.Text = L.Tr("未完成：{items}").Replace("{items}", L.Tr(title)); }
                finally { controls.IsEnabled = true; }
            };
            panel.Children.Add(button);
        }
        foreach (var (label, home) in new[] { ("主页数据缓存", true), ("媒体缓存", false) })
        {
            Add(label, async () =>
            {
                await host.Database.ClearStorageCacheAsync(AppPaths.CacheDir, home);
                if (!home) await host.Images.ClearCacheAsync();
                return L.Tr("缓存已清除");
            });
        }
        Add("删除已读章节的下载", async () =>
        {
            var dialog = new ContentDialog { XamlRoot = panel.XamlRoot, Title = L.Tr("删除已读章节的下载"),
                Content = L.Tr("只删除标记为已读的漫画章节，本地导入不受影响"),
                PrimaryButtonText = L.Tr("删除"), CloseButtonText = L.Tr("取消") };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
            var count = await host.Downloads.DeleteReadChaptersAsync(host.Library);
            return L.Tr("已删除 {value0} 个章节").Replace("{value0}", count.ToString());
        });
        Add("清除某个站点的 Cookie", async () =>
        {
            var sites = new ComboBox { Header = L.Tr("站点"), HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var site in host.Sources.AllSources)
                sites.Items.Add(new ComboBoxItem { Tag = site.Key, Content = site.Manifest.Name });
            var dialog = new ContentDialog { XamlRoot = panel.XamlRoot, Title = L.Tr("清除哪个站点的 Cookie？"),
                Content = sites, PrimaryButtonText = L.Tr("清除"), CloseButtonText = L.Tr("取消"), IsPrimaryButtonEnabled = false };
            sites.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = sites.SelectedItem != null;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || sites.SelectedItem is not ComboBoxItem selected) return null;
            await host.Cookies.ClearAsync((string)selected.Tag);
            return L.Tr("已清除 {value0} 的 Cookie").Replace("{value0}", selected.Content.ToString());
        });
        panel.Children.Add(feedback);
        return ParkKit.RowGroupCard(L.Tr("存储空间"), [controls]);
    }
}
