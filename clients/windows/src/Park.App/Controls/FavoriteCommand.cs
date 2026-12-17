using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using System.Text.Json.Nodes;

namespace Park.App.Controls;

internal static class FavoriteCommand
{
    internal static async Task ToggleAsync(FrameworkElement anchor, WorkItem item, WorkNavigationCallbacks navigation, bool? desiredState = null)
    {
        var library = AppHost.Instance.Library;
        var isFavorite = await library.IsFavoriteAsync(item.Source, item.Id);
        if (isFavorite == desiredState) return;
        if (isFavorite)
        {
            await library.SetFavoriteAsync(item, false);
            return;
        }
        var match = await library.SimilarFavoriteAsync(item);
        if (anchor.XamlRoot is not { } root) return;
        if (match is not null)
        {
            var source = AppHost.Instance.Sources.GetSource(match.Source)?.Manifest.Name ?? match.Source;
            var choice = await new ContentDialog {
                XamlRoot = root, Title = L.Tr("书库中已有相似作品"), Content = $"「{match.Title}」（{source}）",
                PrimaryButtonText = L.Tr("仍然收藏"), SecondaryButtonText = L.Tr("打开已有"), CloseButtonText = L.Tr("取消")
            }.ShowAsync();
            if (choice == ContentDialogResult.Secondary)
                navigation.OpenWork(WorkItem.FromJson(match.Source, new JsonObject { ["id"] = match.Id, ["title"] = match.Title }), false);
            if (choice != ContentDialogResult.Primary) return;
        }
        List<string>? names = null;
        if (AppSettings.Instance.AskCategoryOnFavorite)
        {
            var categories = await library.GetCategoriesAsync();
            if (categories.Count > 0)
            {
                var choices = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 360,
                    ItemsSource = categories.Select(c => c.Name).ToList() };
                var choice = await new ContentDialog {
                    XamlRoot = root, Title = L.Tr("收藏到"), Content = choices,
                    PrimaryButtonText = L.Tr("确定"), CloseButtonText = L.Tr("取消")
                }.ShowAsync();
                if (choice != ContentDialogResult.Primary) return;
                names = choices.SelectedItems.Cast<string>().ToList();
            }
        }
        await library.SetFavoriteAsync(item, true, names);
    }
}
