using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Core.Configuration;
using Park.Engine.Sources;

namespace Park.App.Views;

internal static class AlbumViews
{
    public static FrameworkElement Create(string sourceKey, WorkNavigationCallbacks callbacks, MainWindow window, JsonObject scope)
    {
        var record = AppHost.Instance.Sources.GetSource(sourceKey);
        if (record is null || !record.Manifest.Capabilities.Album)
            return ParkKit.EmptyState("\uE721", L.Tr("此站点暂无可浏览的相册。"), sourceKey);

        var root = new Grid { Padding = new Thickness(24, 18, 24, 32), RowSpacing = 14 };
        var items = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var settings = AppSettings.Instance;
        var expanded = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        var pageNumber = 0;
        bool loading = false;
        string? error = null;
        var request = new CancellationTokenSource();
        var state = new StackPanel { Spacing = 14 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(ParkKit.SerifHeader(L.Tr("相册"), 24));
        var back = ParkKit.TonalButton(L.Tr("返回"), "\uE72B", onClick: window.NavigateBackFromView);
        Grid.SetColumn(back, 1); header.Children.Add(back);
        var refresh = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C");
        Grid.SetColumn(refresh, 2); header.Children.Add(refresh);
        root.Children.Add(header);

        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var kind = new ComboBox { Width = 150, Header = L.Tr("媒体"), PlaceholderText = L.Tr("全部") };
        kind.Items.Add(new ComboBoxItem { Content = L.Tr("全部"), Tag = "all" });
        kind.Items.Add(new ComboBoxItem { Content = L.Tr("图片"), Tag = "image" });
        kind.Items.Add(new ComboBoxItem { Content = L.Tr("视频"), Tag = "video" });
        kind.SelectedIndex = 0;
        var from = new CalendarDatePicker { Header = L.Tr("起始日期") };
        var to = new CalendarDatePicker { Header = L.Tr("结束日期") };
        var clear = ParkKit.TonalButton(L.Tr("清除日期"), onClick: () => { from.Date = null; to.Date = null; Render(); });
        filters.Children.Add(kind); filters.Children.Add(from); filters.Children.Add(to); filters.Children.Add(clear);
        var columns = new ComboBox { Header = L.Tr("相册列数"), ItemsSource = Enumerable.Range(1,6).ToArray(), SelectedItem = settings.AlbumColumns };
        var collapse = new CheckBox { Content = L.Tr("收起同一作品的媒体"), IsChecked = settings.AlbumCollapsed };
        filters.Children.Add(columns); filters.Children.Add(collapse);
        var filterScroll = new ScrollViewer { Content = filters, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(filterScroll, 1); root.Children.Add(filterScroll);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 2); root.Children.Add(scroll);
        scroll.Content = state;

        bool Matches(JsonObject row)
        {
            var date = row["date"]?.ToString();
            DateTimeOffset parsed;
            var hasDate = DateTimeOffset.TryParse(date, out parsed);
            if (from.Date is { } start && (!hasDate || parsed.LocalDateTime.Date < start.Date)) return false;
            if (to.Date is { } end && (!hasDate || parsed.LocalDateTime.Date > end.Date)) return false;
            var selected = (kind.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "all";
            return selected == "all" || row["media"] is JsonArray media && media.OfType<JsonObject>().Any(m => m["type"]?.ToString() == selected);
        }

        void Render()
        {
            state.Children.Clear();
            if (!string.IsNullOrWhiteSpace(error)) state.Children.Add(ParkKit.EmptyState("\uE783", error!, sourceKey,
                ParkKit.PrimaryButton(L.Tr("重试"), "\uE72C", () => _ = LoadAsync(cursor))));
            var visible = items.Values.Where(Matches).ToList();
            foreach (var row in visible)
            {
                var card = new StackPanel { Spacing = 8 };
                var title = row["title"]?.ToString() ?? row["id"]!.ToString();
                void OpenEntry()
                {
                    if (row["presentation"]?.ToString() == "work")
                        window.OpenWork(WorkItem.FromJson(sourceKey,(JsonObject)row.DeepClone(),record.Manifest.Type),root);
                    else
                    {
                        var post = SourceManager.ReadPost(record.Manifest,row);
                        window.NavigatePrimary(() => WorkDetailAndReadersViews.CreateWorkDetailView(post.Item,window,callbacks,post),true,root);
                    }
                }
                card.Children.Add(ParkKit.TonalButton(title,onClick: OpenEntry));
                if (row["date"] is not null) card.Children.Add(new TextBlock { Text = row["date"]!.ToString(), FontSize = 12, Foreground = ParkTheme.Current.OnSurfaceVariant });
                var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8, MaxWidth = 1100, HorizontalAlignment=HorizontalAlignment.Stretch };
                if (row["media"] is JsonArray media)
                {
                    var selected = (kind.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "all";
                    var matching = media.OfType<JsonObject>().Where(m => selected == "all" || m["type"]?.ToString() == selected).ToList();
                    var id = row["id"]!.ToString();
                    var folded = settings.AlbumCollapsed && !expanded.Contains(id);
                    if (settings.AlbumCollapsed && matching.Count > 1)
                        card.Children.Add(ParkKit.TonalButton(L.Tr(folded ? "展开" : "收起"),onClick: () => { if (!expanded.Remove(id)) expanded.Add(id); Render(); }));
                    var count = folded ? Math.Min(1, matching.Count) : matching.Count;
                    for (var col=0; col<settings.AlbumColumns; col++) grid.ColumnDefinitions.Add(new ColumnDefinition());
                    for (var index=0; index<count; index++)
                    {
                        var node = matching[index];
                        var tile = PreviewTile(record.Manifest, node, row["locked"]?.GetValue<bool>() == true, row["coverBlurred"]?.GetValue<bool>()==true||node["coverBlurred"]?.GetValue<bool>()==true, title, OpenEntry);
                        if (index%settings.AlbumColumns==0) grid.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
                        Grid.SetColumn(tile,index%settings.AlbumColumns); Grid.SetRow(tile,index/settings.AlbumColumns); grid.Children.Add(tile);
                    }
                }
                card.Children.Add(grid); state.Children.Add(card);
            }
            if (visible.Count == 0 && string.IsNullOrWhiteSpace(error) && !loading) state.Children.Add(ParkKit.EmptyState("\uE721", L.Tr("没有结果"), record.Manifest.Name));
            if (loading) state.Children.Add(new ProgressRing { IsActive = true, Width = 34, Height = 34 });
            if (!loading && cursor is not null) state.Children.Add(ParkKit.TonalButton(L.Tr("加载更多"), "\uE74B", onClick: () => _ = LoadAsync(cursor)));
        }

        async Task LoadAsync(string? next)
        {
            if (loading) return;
            loading = true; error = null; request.Cancel(); request.Dispose(); request = new CancellationTokenSource(); Render();
            try
            {
                var requestedPage = next is null ? 1 : pageNumber + 1;
                var page = await AppHost.Instance.Sources.FetchAlbumAsync(sourceKey, scope, next, requestedPage, request.Token,
                    (page, replay, token) => SiteReview.ShowAsync(root, window, page, replay, token));
                if (request.IsCancellationRequested) return;
                foreach (var row in page.Items)
                {
                    if (row["id"]?.ToString() is not { Length: > 0 } id) continue;
                    if (items.TryGetValue(id, out var existing) && existing["media"] is JsonArray prior && row["media"] is JsonArray incoming)
                    {
                        var ids = prior.OfType<JsonObject>().Select(MediaKey).ToHashSet(StringComparer.Ordinal);
                        foreach (var media in incoming.OfType<JsonObject>())
                            if (ids.Add(MediaKey(media))) prior.Add(media.DeepClone());
                    }
                    else items[id] = row;
                }
                pageNumber = page.Page;
                cursor = page.Cursor;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception ex) { error = ex is SourceError se ? L.TranslatePlugin(record.Manifest.I18n, se.RawMessage, se.Params) : ex.Message; }
            finally { loading = false; Render(); }
        }

        kind.SelectionChanged += (_, _) => Render();
        columns.SelectionChanged += (_, _) => { if (columns.SelectedItem is int value) { settings.AlbumColumns=value; Render(); } };
        collapse.Click += (_, _) => { settings.AlbumCollapsed=collapse.IsChecked==true; expanded.Clear(); Render(); };
        from.DateChanged += (_, _) => Render();
        to.DateChanged += (_, _) => Render();
        refresh.Click += (_, _) => { if (loading) return; items.Clear(); cursor = null; pageNumber = 0; _ = LoadAsync(null); };
        root.Unloaded += (_, _) => request.Cancel();
        cursor = null; error = null; loading = false; Render(); _ = LoadAsync(null);
        return root;
    }

    private static FrameworkElement PreviewTile(SourceManifest manifest, JsonObject media, bool locked, bool forced, string title, Action open)
    {
        var image = new Image { Height = 170, Stretch = Stretch.UniformToFill };
        var url = media["preview"]?.ToString();
        var preview = media["previewResource"] as JsonObject;
        if (string.IsNullOrWhiteSpace(url) && preview is null && !locked && media["previewOnly"]?.GetValue<bool>() != true && media["type"]?.ToString() == "image")
            url = media["url"]?.ToString();

        var button = new Button { Content = image, Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Stretch };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title);
        button.Click += (_, _) => open();
        if (!string.IsNullOrWhiteSpace(url))
        {
            WorkCardBuilder.BindCover(manifest,url,image,forced:forced);
            return button;
        }
        if (preview is null)
        {
            button.Content = L.Tr(media["type"]?.ToString() == "video" ? "视频" : "图片");
            return button;
        }

        var tile = new StackPanel { Spacing = 4 };
        var retry = ParkKit.TonalButton(L.Tr("重试"));
        retry.Visibility = Visibility.Collapsed;
        tile.Children.Add(button);
        tile.Children.Add(retry);
        var load=PrivatePreview.Bind(image,(refresh,ct)=>AppHost.Instance.Sources.FetchAlbumPreviewAsync(manifest.Key,preview,AppHost.Instance.Images,ct,refresh),forced,
            failed:value=>retry.Visibility=value?Visibility.Visible:Visibility.Collapsed);
        retry.Click+=(_,_)=>load(true);
        return tile;
    }

    private static string MediaKey(JsonObject media) => media["id"]?.ToString() ?? media["url"]?.ToString() ?? media.ToJsonString();
}
