using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.Core.Localization;
using Park.Core.Models;

namespace Park.App.Views;

internal static class SiteInteractionDialog
{
    public static async Task ShowAsync(XamlRoot root, WorkItem work)
    {
        var sources = AppHost.Instance.Sources;
        using var scope = new CancellationTokenSource();
        var controls = new StackPanel { Spacing = 10 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new TextBlock { Text = L.Tr("使用当前登录账号，保存到原站用于表达喜好"), TextWrapping = TextWrapping.Wrap });
        body.Children.Add(controls);
        body.Children.Add(status);
        var dialog = new ContentDialog { XamlRoot = root, Title = L.Tr("原站互动"), Content = body, CloseButtonText = L.Tr("关闭") };
        bool writing = false;
        dialog.Closing += (_, e) => e.Cancel = writing;

        async Task LoadAsync(JsonObject action)
        {
            controls.IsHitTestVisible = false;
            writing = action.Count != 0;
            try
            {
                var rows = await sources.SiteInteractionsAsync(work.Source, work.Id, action, scope.Token);
                if (scope.IsCancellationRequested) return;
                controls.Children.Clear();
                foreach (var row in rows)
                {
                    string label = L.Tr(row.Type switch { "like" => "原站点赞", "favorite" => "原站收藏", _ => "原站评分" });
                    if (row.Type == "rating")
                    {
                        var ratings = Enumerable.Range(1, 10).Select(n => n / 2.0).ToList();
                        var picker = new ComboBox { Header = label, ItemsSource = ratings, SelectedItem = row.Rating, PlaceholderText = L.Tr("原站未提供个人评分") };
                        picker.SelectionChanged += async (_, _) =>
                        {
                            if (!writing && picker.SelectedItem is double value && value != row.Rating)
                                await LoadAsync(new JsonObject { ["type"] = row.Type, ["value"] = value });
                        };
                        controls.Children.Add(picker);
                    }
                    else
                    {
                        var toggle = new CheckBox { Content = label, IsChecked = row.Enabled, IsEnabled = row.CanUnset || row.Enabled != true };
                        toggle.Click += async (_, _) =>
                        {
                            if (!writing) await LoadAsync(new JsonObject { ["type"] = row.Type, ["value"] = toggle.IsChecked == true });
                        };
                        controls.Children.Add(toggle);
                    }
                }
                status.Text = writing ? L.Tr("原站操作已完成") : "";
            }
            catch (OperationCanceledException) when (scope.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (scope.IsCancellationRequested) return;
                status.Text = ex is SourceError se && sources.GetSource(work.Source) is {} record
                    ? L.TranslatePlugin(record.Manifest.I18n, se.RawMessage, se.Params) : L.Tr("操作失败，请重试");
                controls.Children.Clear();
                var retry = new Button { Content = L.Tr("重试") };
                retry.Click += async (_, _) => await LoadAsync(new JsonObject());
                controls.Children.Add(retry);
            }
            finally { writing = false; controls.IsHitTestVisible = true; }
        }

        var read = LoadAsync(new JsonObject());
        try { await dialog.ShowAsync(); }
        finally { scope.Cancel(); await read; }
    }
}
