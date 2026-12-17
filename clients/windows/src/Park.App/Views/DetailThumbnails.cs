using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Engine.Runtime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Park.App.Views;

internal static class DetailThumbnails
{
    internal static FrameworkElement Create(WorkDetail detail, SourceManifest? site, Action<int> open, ReviewSitePage review)
    {
        var previews = detail.Thumbnails.ToList();
        var indices = previews.Where(p => p.Index.HasValue).Select(p => p.Index!.Value).ToHashSet();
        var tiles = previews.Where(p => p.Index is null).Select(p => (p.Url, p.X, p.Y)).ToHashSet();
        var remote = detail.HasThumbnailPages && (detail.ThumbnailTotal is null || detail.ThumbnailTotal > previews.Count);
        var page = 0;
        CancellationTokenSource? pending = null;
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(new TextBlock { Text = L.Tr("页面预览"), FontSize = 18 });
        var grid = new GridView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = false };
        section.Children.Add(grid);
        var next = 0;
        var more = ParkKit.TonalButton(L.Tr("加载更多预览"));
        section.Children.Add(more);

        void Append()
        {
            var end = Math.Min(previews.Count, next + (next == 0 ? 20 : 40));
            while (next < end)
            {
                var index = previews[next].Index ?? next;
                var entry = previews[next++];
                var label = ((long)index + 1).ToString();
                var image = new Image { Height = 100, Width = 88, Stretch = Stretch.Uniform };
                var content = new StackPanel { Spacing = 3 };
                content.Children.Add(image);
                content.Children.Add(new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Center });
                var button = new Button { Content = content };
                AutomationProperties.SetName(button, L.Tr("页面预览") + " " + label);
                button.Click += (_, _) => open(index);
                BitmapBounds? crop=entry.Width>0&&entry.Height>0?new BitmapBounds{X=(uint)entry.X,Y=(uint)entry.Y,Width=(uint)entry.Width,Height=(uint)entry.Height}:null;
                PrivatePreview.Bind(image,(_,ct)=>AppHost.Instance.Images.FetchImageBytesAsync(site,entry.Url,ct:ct),detail.Item.CoverBlurred,crop:crop);
                grid.Items.Add(button);
            }
            more.Visibility = next < previews.Count || remote ? Visibility.Visible : Visibility.Collapsed;
        }
        bool manualStarted = false;
        bool needsRetry = false;
        ScrollViewer? viewport = null;

        async Task LoadMoreAsync()
        {
            if (next < previews.Count) { Append(); return; }
            if (!remote || pending != null) return;
            using var request = new CancellationTokenSource();
            pending = request;
            more.IsEnabled = false;
            try
            {
                var batch = await AppHost.Instance.Sources.ReadThumbnailPageAsync(detail, page + 1, request.Token, review);
                request.Token.ThrowIfCancellationRequested();
                var count = previews.Count;
                previews.AddRange(batch.Items.Where(p => p.Index is int i ? indices.Add(i) : tiles.Add((p.Url, p.X, p.Y))));
                if (batch.HasNext && previews.Count == count)
                {
                    needsRetry = true;
                    more.Content = L.Tr("重试");
                    return;
                }
                page++;
                remote = batch.HasNext;
                more.Content = L.Tr("加载更多预览");
                Append();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch
            {
                if (!request.IsCancellationRequested)
                {
                    needsRetry = true;
                    more.Content = L.Tr("重试");
                }
            }
            finally { pending = null; more.IsEnabled = true; }
        }

        async void OnScroll(object? sender, ScrollViewerViewChangedEventArgs args)
        {
            if (args.IsIntermediate || !manualStarted || needsRetry || pending is not null ||
                viewport is null || more.Visibility != Visibility.Visible) return;
            var top = more.TransformToVisual(viewport).TransformPoint(default).Y;
            if (top >= -more.ActualHeight && top <= viewport.ActualHeight)
                await LoadMoreAsync();
        }

        section.Loaded += (_, _) =>
        {
            for (DependencyObject? parent = VisualTreeHelper.GetParent(section); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is not ScrollViewer scroll) continue;
                viewport = scroll;
                scroll.ViewChanged += OnScroll;
                break;
            }
        };
        section.Unloaded += (_, _) =>
        {
            pending?.Cancel();
            if (viewport is not null) viewport.ViewChanged -= OnScroll;
            viewport = null;
        };
        more.Click += async (_, _) =>
        {
            manualStarted = true;
            needsRetry = false;
            await LoadMoreAsync();
        };
        Append();
        return section;
    }
}
