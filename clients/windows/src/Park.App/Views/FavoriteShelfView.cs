using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Library;
using Park.Native.Bindings;

namespace Park.App.Views;

internal sealed class FavoriteShelfView(bool showHistory = false, HistoryDomainScope? historyScope = null)
{
    private bool history = showHistory;
    private readonly Stack<HistoryEntry> historyPages = new();
    private string historyKeyword = "";
    private string? historySource;
    private string keyword = "";
    private string? category;
    private int revision;
    private static AppSettings Settings => AppSettings.Instance;

    internal FrameworkElement Create(WorkNavigationCallbacks navigation, MainWindow window)
    {
        var layout = new StackPanel { Spacing = 12, Padding = new Thickness(24, 18, 24, 36) };
        var scroll = new ScrollViewer { Content = layout };
        var toolbar = new StackPanel { Spacing = 8, Orientation = Orientation.Horizontal };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var body = new StackPanel { Spacing = 12 };
        var reviewHost = new Grid();
        var selected = new HashSet<string>(StringComparer.Ordinal);
        var historySelection = new Dictionary<string, HistoryEntry>(StringComparer.Ordinal);
        var targets = new List<WorkItem>();
        var selecting = false;
        var editing = false;
        IReadOnlyList<string> shelfSources = [];
        var library = AppHost.Instance.Library;
        var heading = ParkKit.SerifHeader(L.Tr(history ? "历史" : "收藏"), 26);
        layout.Children.Add(heading);
        if (!history) layout.Children.Add(ParkKit.TonalButton(L.Tr("角色卡与世界书"),onClick: () =>
            window.NavigatePrimary(() => TavernCatalogView.Create(window),true,scroll)));
        if (!history) layout.Children.Add(ParkKit.TonalButton(L.Tr("播放列表"),onClick: () =>
            window.NavigatePrimary(() => AuthorPlaylistViews.Shelf(window),true,scroll)));
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        layout.Children.Add(tabs);
        layout.Children.Add(toolbar);
        layout.Children.Add(status);
        layout.Children.Add(reviewHost);
        layout.Children.Add(body);
        scroll.KeyDown += (_, e) =>
        {
            if (history && selecting && !editing && e.Key == Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                EndHistorySelection();
            }
        };
        _ = Refresh();
        return scroll;

        async Task CheckUpdates()
        {
            if (editing) return;
            editing = true;
            var requestedCategory = category;
            var host = AppHost.Instance;
            using var pending = new CancellationTokenSource();
            void Leave(object sender, RoutedEventArgs args) => pending.Cancel();
            layout.Unloaded += Leave;
            try
            {
                long? id = requestedCategory is null ? null :
                    (await library.GetCategoriesAsync(pending.Token)).Single(group => group.Name == requestedCategory).Id;
                var manifests = new JsonObject();
                foreach (var site in host.Sources.AllSources.Where(site => site.Enabled))
                    manifests[site.Key] = site.Manifest.RawManifest.DeepClone();
                status.Text = L.Tr("正在检查书库更新");
                using var batch = await library.BeginFavoriteCheckAsync(id, manifests.ToJsonString(), pending.Token);
                if (batch is null)
                {
                    await Refresh();
                    return;
                }
                var books = JsonNode.Parse(batch.Targets())!.AsArray();
                int updated = 0, chapters = 0, failures = 0;
                Task<bool> Review(Uri url, bool replay, CancellationToken ct) => SiteReview.ShowAsync(reviewHost, window, url, replay, ct);
                for (int i = 0; i < books.Count; i++)
                {
                    pending.Token.ThrowIfCancellationRequested();
                    var row = books[i]!;
                    string source = row["source"]!.GetValue<string>(), work = row["id"]!.GetValue<string>();
                    try
                    {
                        var preview = WorkItem.FromJson(source, row["item"]!.AsObject());
                        var detail = await host.Sources.FetchDetailAsync(source, work, preview, pending.Token, Review);
                        var result = await library.ApplyFavoriteDetailAsync(batch, i, detail, pending.Token);
                        var fresh = result["chapters"]!.AsArray();
                        if (fresh.Count == 0) continue;
                        updated++;
                        chapters += fresh.Count;
                        if ((bool?)result["autoDownload"] == true)
                            await host.Downloads.AdoptFavoriteChaptersAsync(detail.Item, fresh.Select(ch => ch!["id"]!.GetValue<string>()).ToArray());
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { failures++; }
                }
                if (requestedCategory is null) Settings.MarkLibraryChecked();
                if (category != requestedCategory || history || pending.IsCancellationRequested) return;
                await Refresh();
                if (category != requestedCategory || history || pending.IsCancellationRequested) return;
                string failed = failures == 0 ? "" : L.Tr("（{value0} 部检查失败）", new Dictionary<string, object?> { ["value0"] = failures });
                status.Text = chapters == 0 ? L.Tr("没有新章节{value0}", new Dictionary<string, object?> { ["value0"] = failed }) :
                    L.Tr("{value0} 部作品有 {value1} 个新章节", new Dictionary<string, object?> { ["value0"] = updated, ["value1"] = chapters }) +
                        (failed.Length > 0 ? " " + failed : "");
            }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
            catch { status.Text = L.Tr("加载失败"); }
            finally
            {
                layout.Unloaded -= Leave;
                editing = false;
            }
        }

        void EndHistorySelection()
        {
            historySelection.Clear();
            selecting = false;
            _ = Refresh();
        }

        async Task Refresh()
        {
            var current = ++revision;
            heading.Text = L.Tr(history ? "历史" : "收藏");
            status.Text = "";
            tabs.Children.Clear();
            foreach (var (isHistory, title) in new[] { (false, "收藏"), (true, "历史") })
                tabs.Children.Add(ParkKit.TonalButton(L.Tr(title), selected: history == isHistory, onClick: () =>
                {
                    history = isHistory;
                    historyPages.Clear();
                    historySelection.Clear();
                    selected.Clear();
                    selecting = false;
                    _ = Refresh();
                }));
            try
            {
                if (history)
                {
                    const int pageSize = 40;
                    historyPages.TryPeek(out var before);
                    var items = await library.GetHistoryAsync(pageSize + 1, before: before, source: historySource, keyword: historyKeyword, scope: historyScope);
                    var canClear = items.Count > 0;
                    if (!canClear && !selecting && (before is not null || historyKeyword.Length > 0))
                        canClear = (await library.GetHistoryAsync(1, source: historySource, scope: historyScope)).Count > 0;
                    if (current != revision) return;
                    toolbar.Children.Clear();
                    toolbar.Children.Add(ParkKit.TonalButton(L.Tr("筛选"), onClick: async () => await FilterHistory()));
                    status.Text = string.Join(" · ", new[] {
                        historySource is null ? null : AppHost.Instance.Sources.GetSource(historySource)?.Manifest.Name ?? historySource,
                        historyKeyword
                    }.Where(value => !string.IsNullOrEmpty(value)));
                    body.Children.Clear();
                    if (items.Count == 0) body.Children.Add(ParkKit.EmptyState("\uE81C", L.Tr("历史"), L.Tr("没有结果")));
                    if (selecting)
                    {
                        toolbar.Children.Add(ParkKit.TonalButton(L.Tr("取消选择"), onClick: EndHistorySelection));
                        var remove = ParkKit.TonalButton(L.Tr("删除"), onClick: () => _ = RemoveSelectedHistory());
                        remove.IsEnabled = historySelection.Count > 0;
                        toolbar.Children.Add(remove);
                        foreach (var item in items.Take(pageSize))
                        {
                            var key = item.Item.Uid;
                            var box = new CheckBox { Content = item.Item.Title, IsChecked = historySelection.ContainsKey(key) };
                            box.Checked += (_, _) => { historySelection[key] = item; remove.IsEnabled = true; };
                            box.Unchecked += (_, _) => { historySelection.Remove(key); remove.IsEnabled = historySelection.Count > 0; };
                            body.Children.Add(box);
                        }
                    }
                    else
                    {
                        toolbar.Children.Add(ParkKit.TonalButton(L.Tr(Settings.HistoryGrid ? "切换为列表" : "切换为网格"), onClick: () =>
                        {
                            Settings.HistoryGrid = !Settings.HistoryGrid;
                            _ = Refresh();
                        }));
                        var clear = ParkKit.TonalButton(L.Tr("清空历史"), onClick: () => _ = ClearHistoryScope());
                        clear.IsEnabled = canClear;
                        toolbar.Children.Add(clear);
                        if (items.Count > 0)
                            toolbar.Children.Add(ParkKit.TonalButton(L.Tr("批量选择"), onClick: () => { selecting = true; _ = Refresh(); }));
                        if (Settings.HistoryGrid && items.Count > 0)
                        {
                            var cards = CreateCardGrid(Settings.GridColumns);
                            foreach (var entry in items.Take(pageSize))
                            {
                                var work = entry.Item;
                                var card = work.MediaKind == "novel" && string.IsNullOrEmpty(work.Cover)
                                    ? WorkCardBuilder.CreateListRow(work, navigation)
                                    : WorkCardBuilder.CreateCard(work, navigation, Settings.GridColumns > 0 ? double.NaN : 186);
                                if (Settings.GridColumns == 0) card.Width = 186;
                                cards.Items.Add(card);
                            }
                            body.Children.Add(cards);
                        }
                        else foreach (var item in items.Take(pageSize)) body.Children.Add(WorkCardBuilder.CreateListRow(item.Item, navigation));
                    }
                    if (before is not null)
                        toolbar.Children.Add(ParkKit.TonalButton(L.Tr("上一页"), onClick: () =>
                        {
                            if (current != revision) return;
                            historyPages.Pop();
                            _ = Refresh();
                        }));
                    if (items.Count > pageSize)
                        toolbar.Children.Add(ParkKit.TonalButton(L.Tr("下一页"), onClick: () =>
                        {
                            if (current != revision) return;
                            historyPages.Push(items[pageSize - 1]);
                            _ = Refresh();
                        }));
                    return;
                }
                var entries = await library.GetFavoritesAsync();
                var stats = await library.FavoriteCardStatsAsync();
                if (current != revision) return;
                JsonNode? Info(FavoriteWorkEntry entry) => stats[entry.Item.Uid];
                var chosenSources = Settings.LibraryFilterSources.ToHashSet(StringComparer.Ordinal);
                shelfSources = entries.Select(e => e.Item.Source).Concat(chosenSources).Distinct(StringComparer.Ordinal).Order().ToArray();
                var completed = AppHost.Instance.Downloads.Snapshot()
                    .Where(d => d.Status == DownloadStatus.Completed).Select(d => d.Work.Uid).ToHashSet(StringComparer.Ordinal);
                bool Downloaded(WorkItem work) => completed.Contains(work.Uid) || (bool?)stats[work.Uid]?["downloaded"] == true;
                var matches = entries.Where(entry =>
                    (category is null || entry.Categories.Contains(category)) &&
                    (keyword.Length == 0 || entry.Item.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                        || entry.Item.Subtitle.Contains(keyword, StringComparison.OrdinalIgnoreCase)) &&
                    (chosenSources.Count == 0 || chosenSources.Contains(entry.Item.Source)) &&
                    (Settings.LibraryFilterKind == "all" || entry.Item.MediaKind == Settings.LibraryFilterKind) &&
                    (!Settings.LibraryFilterUnread || ((long?)Info(entry)?["unread"] ?? 0) > 0) &&
                    (!Settings.LibraryFilterDownloaded || Downloaded(entry.Item)));
                var sorted = Settings.LibrarySort switch
                {
                    "title" => Settings.LibrarySortAsc ? matches.OrderBy(e => e.Item.Title, StringComparer.CurrentCultureIgnoreCase)
                        : matches.OrderByDescending(e => e.Item.Title, StringComparer.CurrentCultureIgnoreCase),
                    _ => Settings.LibrarySortAsc ? matches.OrderBy(e => SortValue(e, Info(e))) : matches.OrderByDescending(e => SortValue(e, Info(e)))
                };
                targets = sorted.ThenBy(e => e.Item.Title, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(e => e.Item.Uid, StringComparer.Ordinal).Select(e => e.Item).ToList();
                selected.IntersectWith(targets.Select(w => w.Uid));
                body.Children.Clear();
                toolbar.Children.Clear();
                if (selecting)
                {
                    toolbar.Children.Add(ParkKit.TonalButton(L.Tr("取消选择"), onClick: () => { selecting = false; selected.Clear(); _ = Refresh(); }));
                    var actions = new ComboBox { PlaceholderText = L.Tr("批量选择") };
                    foreach (var title in new[] { "分类", "标为已读", "取消收藏", "迁移到其他站点" }) actions.Items.Add(L.Tr(title));
                    toolbar.Children.Add(actions);
                    toolbar.Children.Add(ParkKit.TonalButton(L.Tr("应用"), onClick: () => _ = Edit(actions.SelectedIndex)));
                    foreach (var work in targets)
                    {
                        var check = new CheckBox { Content = work.Title, IsChecked = selected.Contains(work.Uid) };
                        check.Checked += (_, _) => selected.Add(work.Uid);
                        check.Unchecked += (_, _) => selected.Remove(work.Uid);
                        body.Children.Add(check);
                    }
                }
                else
                {
                    toolbar.Children.Add(ParkKit.TonalButton(L.Tr("筛选与排序"), onClick: () => _ = Filter()));
                    toolbar.Children.Add(ParkKit.TonalButton(L.Tr("管理分类"), onClick: async () =>
                    {
                        if (editing) return;
                        editing = true;
                        try { await CategoryManagerDialog.ShowAsync(layout.XamlRoot, library); await Refresh(); }
                        catch { status.Text = L.Tr("加载失败"); }
                        finally { editing = false; }
                    }));
                    toolbar.Children.Add(ParkKit.TonalButton(L.Tr(category is null ? "检查全部更新" : "检查当前分类的更新"), onClick: () => _ = CheckUpdates()));
                    toolbar.Children.Add(ParkKit.TonalButton(L.Tr("批量选择"), onClick: () => { selecting = true; _ = Refresh(); }));
                    toolbar.Children.Add(ParkKit.TonalButton(L.Tr(Settings.LibraryGrid ? "切换为列表" : "切换为网格"), onClick: () =>
                    {
                        Settings.LibraryGrid = !Settings.LibraryGrid;
                        _ = Refresh();
                    }));
                    var columns = Settings.GridColumns;
                    var cards = Settings.LibraryGrid ? CreateCardGrid(columns) : null;
                    foreach (var work in targets)
                    {
                        var labels = new List<string>();
                        var unreadCount = (long?)stats[work.Uid]?["unread"] ?? 0;
                        if (Settings.BadgeUnread && unreadCount > 0 && (bool?)stats[work.Uid]?["oneShot"] != true)
                            labels.Add($"{L.Tr("未读数")} {unreadCount}");
                        if (Settings.BadgeDownloaded && Downloaded(work)) labels.Add(L.Tr("已下载"));
                        var summary = string.Join(" · ", labels);
                        var card = cards is null || (work.MediaKind == "novel" && string.IsNullOrEmpty(work.Cover))
                            ? WorkCardBuilder.CreateListRow(work, navigation, Settings.BadgeSource, summary)
                            : WorkCardBuilder.CreateCard(work, navigation, columns > 0 ? double.NaN : 186, Settings.BadgeSource, summary);
                        if (cards is null) body.Children.Add(card);
                        else cards.Items.Add(card);
                    }
                    if (cards is not null) body.Children.Add(cards);
                }
                if (targets.Count == 0) body.Children.Add(ParkKit.EmptyState("\uE8F1", L.Tr("收藏"), L.Tr("没有结果")));
            }
            catch
            {
                if (current != revision) return;
                body.Children.Clear();
                status.Text = L.Tr("加载失败");
                toolbar.Children.Clear();
                toolbar.Children.Add(ParkKit.TonalButton(L.Tr("重试"), onClick: () => _ = Refresh()));
            }
        }

        void EnableToolbar(bool enabled)
        {
            foreach (var control in toolbar.Children.OfType<Control>()) control.IsEnabled = enabled;
        }

        async Task RemoveSelectedHistory()
        {
            if (editing || historySelection.Count == 0) return;
            editing = true;
            var entries = historySelection.Values.ToArray();
            var current = revision;
            try
            {
                var titles = new TextBlock { Text = string.Join("\n", entries.Select(entry => entry.Item.Title)), TextWrapping = TextWrapping.Wrap };
                if (await Dialog("删除选中的历史记录？", titles, "删除") != ContentDialogResult.Primary || current != revision) return;
                await library.RemoveHistoryAsync(entries);
                historyPages.Clear();
                EndHistorySelection();
            }
            catch { status.Text = L.Tr("保存失败，请重试"); }
            finally { editing = false; }
        }

        async Task ClearHistoryScope()
        {
            if (editing) return;
            editing = true;
            var current = revision;
            try
            {
                var positions = await library.GetHistoryScopePositionsAsync(historySource, historyScope);
                if (current != revision || !layout.IsLoaded) return;
                if (positions.Length == 0)
                {
                    status.Text = L.Tr("没有结果");
                    return;
                }
                var domains = historyScope is null ? L.Tr("全部分类") : string.Join(" · ", historyScope.Categories.Select(L.DomainDisplayName));
                var label = historySource is null ? domains : domains + " · " + (AppHost.Instance.Sources.GetSource(historySource)?.Manifest.Name ?? historySource);
                var message = L.Tr("仅清空“{scope}”的浏览与阅读位置记录，章节已读状态保留。", new Dictionary<string, object?> { ["scope"] = label });
                var content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
                if (await Dialog("清空历史记录？", content, "清空") != ContentDialogResult.Primary || current != revision) return;
                await library.RemoveHistoryAsync(positions);
                historyPages.Clear();
                await Refresh();
            }
            catch { status.Text = L.Tr("保存失败，请重试"); }
            finally { editing = false; }
        }

        async Task FilterHistory()
        {
            if (editing) return;
            editing = true;
            var current = revision;
            try
            {
                var sources = await library.GetHistorySourcesAsync(scope: historyScope);
                if (current != revision || !layout.IsLoaded) return;
                var search = new TextBox { Header = L.Tr("搜索"), Text = historyKeyword };
                var sites = new ComboBox { Header = L.Tr("站点") };
                sites.Items.Add(new ComboBoxItem { Content = L.Tr("全部") });
                sites.SelectedIndex = 0;
                foreach (var source in sources)
                {
                    var item = new ComboBoxItem { Tag = source, Content = AppHost.Instance.Sources.GetSource(source)?.Manifest.Name ?? source };
                    sites.Items.Add(item);
                    if (source == historySource) sites.SelectedItem = item;
                }
                var fields = new StackPanel { Spacing = 8 };
                fields.Children.Add(search);
                fields.Children.Add(sites);
                if (await Dialog("筛选", fields, "应用筛选") != ContentDialogResult.Primary || current != revision) return;
                historyKeyword = search.Text.Trim();
                historySource = (sites.SelectedItem as ComboBoxItem)?.Tag as string;
                historySelection.Clear();
                selecting = false;
                historyPages.Clear();
                await Refresh();
            }
            catch { status.Text = L.Tr("加载失败"); }
            finally { editing = false; }
        }

        async Task Filter()
        {
            if (editing) return;
            editing = true;
            EnableToolbar(false);
            try
            {
                var groups = await library.GetCategoriesAsync();
                var search = new TextBox { Header = L.Tr("搜索"), Text = keyword };
                var group = new ComboBox { Header = L.Tr("分类") };
                group.Items.Add(L.Tr("全部分类"));
                foreach (var g in groups) group.Items.Add(g.Name);
                group.SelectedIndex = Math.Max(0, groups.ToList().FindIndex(g => g.Name == category) + 1);
                var sort = new ComboBox { Header = L.Tr("排序") };
                var keys = new[] { "added", "title", "read", "updated" };
                foreach (var title in new[] { "添加时间", "标题", "最近阅读", "最近更新" }) sort.Items.Add(L.Tr(title));
                sort.SelectedIndex = Math.Max(0, Array.IndexOf(keys, Settings.LibrarySort));
                var ascending = new CheckBox { Content = L.Tr("升序"), IsChecked = Settings.LibrarySortAsc };
                var unread = new CheckBox { Content = L.Tr("有未读"), IsChecked = Settings.LibraryFilterUnread };
                var downloaded = new CheckBox { Content = L.Tr("已下载"), IsChecked = Settings.LibraryFilterDownloaded };
                var fields = new StackPanel { Spacing = 8 };
                foreach (var field in new FrameworkElement[] { search, group, sort, ascending, unread, downloaded }) fields.Children.Add(field);
                var kinds = new[] { "all", "comic", "video", "voice", "novel", "game", "article" };
                var media = new ComboBox { Header = L.Tr("媒体类型") };
                foreach (var label in new[] { "全部", "漫画", "视频", "音声", "小说", "游戏", "文章" }) media.Items.Add(L.Tr(label));
                media.SelectedIndex = Math.Max(0, Array.IndexOf(kinds, Settings.LibraryFilterKind));
                fields.Children.Add(media);
                var sources = new ListView { Header = L.Tr("站点"), SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 180 };
                var selectedSources = Settings.LibraryFilterSources;
                foreach (var key in shelfSources)
                {
                    var item = new ListViewItem { Content = AppHost.Instance.Sources.GetSource(key)?.Manifest.Name ?? key, Tag = key };
                    sources.Items.Add(item);
                    if (selectedSources.Contains(key)) sources.SelectedItems.Add(item);
                }
                fields.Children.Add(sources);
                var columns = new ComboBox { Header = L.Tr("每行封面数") };
                columns.Items.Add(L.Tr("自动"));
                for (int count = 1; count <= 10; count++) columns.Items.Add(count.ToString());
                columns.SelectedIndex = Settings.GridColumns;
                fields.Children.Add(columns);
                var badgeUnread = new CheckBox { Content = L.Tr("未读数徽标"), IsChecked = Settings.BadgeUnread };
                var badgeDownloaded = new CheckBox { Content = L.Tr("已下载徽标"), IsChecked = Settings.BadgeDownloaded };
                var badgeSource = new CheckBox { Content = L.Tr("站点图标"), IsChecked = Settings.BadgeSource };
                foreach (var field in new[] { badgeUnread, badgeDownloaded, badgeSource }) fields.Children.Add(field);
                if (await Dialog("筛选与排序", fields, "应用筛选") != ContentDialogResult.Primary) return;
                keyword = search.Text.Trim();
                category = group.SelectedIndex <= 0 ? null : groups[group.SelectedIndex - 1].Name;
                Settings.LibrarySort = keys[sort.SelectedIndex];
                Settings.LibrarySortAsc = ascending.IsChecked == true;
                Settings.LibraryFilterUnread = unread.IsChecked == true;
                Settings.LibraryFilterDownloaded = downloaded.IsChecked == true;
                Settings.LibraryFilterKind = kinds[media.SelectedIndex];
                Settings.LibraryFilterSources = sources.SelectedItems.Cast<ListViewItem>().Select(item => (string)item.Tag).ToArray();
                Settings.GridColumns = columns.SelectedIndex;
                Settings.BadgeUnread = badgeUnread.IsChecked == true;
                Settings.BadgeDownloaded = badgeDownloaded.IsChecked == true;
                Settings.BadgeSource = badgeSource.IsChecked == true;
                await Settings.FlushAsync();
                await Refresh();
            }
            catch { status.Text = L.Tr("保存失败，请重试"); }
            finally { EnableToolbar(true); editing = false; }
        }

        async Task Edit(int operation)
        {
            var works = targets.Where(w => selected.Contains(w.Uid)).ToList();
            if (editing || operation < 0 || works.Count == 0) return;
            editing = true;
            EnableToolbar(false);
            try
            {
                if (operation == 3)
                {
                    string message = "";
                    foreach (var from in works)
                    {
                        var outcome = await Migrate(from);
                        if (outcome is null) { message = status.Text; break; }
                        selected.Remove(from.Uid);
                        message = outcome;
                    }
                    selecting = selected.Count > 0;
                    await Refresh();
                    status.Text = message;
                    return;
                }
                FavoriteEdit action;
                if (operation == 0)
                {
                    var groups = await library.GetCategoriesAsync();
                    var group = new ComboBox { Header = L.Tr("分类"), ItemsSource = groups.Select(g => g.Name).ToList() };
                    var name = new TextBox { Header = L.Tr("新建分类") };
                    var fields = new StackPanel { Spacing = 8, Children = { group, name } };
                    if (await Dialog("分类", fields, "保存") != ContentDialogResult.Primary) return;
                    if (!string.IsNullOrWhiteSpace(name.Text))
                    {
                        var newName = name.Text.Trim();
                        await library.CreateCategoryAsync(newName);
                        action = new FavoriteEdit.AddCategory((await library.GetCategoriesAsync()).Single(g => g.Name == newName).Id);
                    }
                    else if (group.SelectedIndex >= 0) action = new FavoriteEdit.AddCategory(groups[group.SelectedIndex].Id);
                    else return;
                }
                else if (operation == 1) action = new FavoriteEdit.MarkRead();
                else
                {
                    var question = L.Tr("取消收藏 {value0} 部作品？").Replace("{value0}", works.Count.ToString());
                    if (await Dialog("取消收藏", new TextBlock { Text = question }, "取消收藏") != ContentDialogResult.Primary) return;
                    action = new FavoriteEdit.Remove();
                }
                await library.EditFavoritesAsync(works, action);
                selected.Clear();
                selecting = false;
                await Refresh();
            }
            catch { status.Text = L.Tr("保存失败，请重试"); }
            finally { EnableToolbar(true); editing = false; }
        }

        async Task<string?> Migrate(WorkItem from)
        {
            var sources = AppHost.Instance.Sources;
            var sites = sources.AllSources.Where(s => s.Enabled && s.Key != from.Source && s.Manifest.Type == from.MediaKind
                && s.Manifest.Capabilities.Search && s.Manifest.Capabilities.Detail).ToList();
            if (sites.Count == 0) { status.Text = L.Tr("没有结果"); return null; }
            var site = new ComboBox { Header = L.Tr("站点"), ItemsSource = sites.Select(s => s.Manifest.Name).ToArray(), SelectedIndex = 0 };
            var query = new TextBox { Header = L.Tr("搜索"), Text = from.Title };
            var fields = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = from.Title }, site, query } };
            if (await Dialog("迁移到其他站点", fields, "搜索") != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(query.Text)) return null;
            var destination = sites[site.SelectedIndex];
            using var pending = new CancellationTokenSource();
            void Leave(object sender, RoutedEventArgs args) => pending.Cancel();
            layout.Unloaded += Leave;
            try
            {
                Task<bool> Review(Uri url, bool replay, CancellationToken token) => SiteReview.ShowAsync(reviewHost, window, url, replay, token);
                var results = new List<WorkItem>();
                WorkPage page;
                int number = 1;
                string? cursor = null;
                WorkItem target;
                while (true)
                {
                    page = await sources.SearchSourceAsync(destination.Key, query.Text.Trim(), number, cursor, ct: pending.Token, review: Review);
                    pending.Token.ThrowIfCancellationRequested();
                    results.AddRange(page.Items);
                    if (results.Count == 0 && !page.HasNext) { status.Text = L.Tr("没有结果"); return null; }
                    var choices = new ListView { MaxHeight = 320, ItemsSource = results.Select(w => w.Title).ToArray() };
                    var dialog = new ContentDialog { XamlRoot = layout.XamlRoot, Title = destination.Manifest.Name, Content = choices,
                        PrimaryButtonText = L.Tr("下一步"), SecondaryButtonText = page.HasNext ? L.Tr("加载更多") : "",
                        CloseButtonText = L.Tr("取消"), IsPrimaryButtonEnabled = false };
                    choices.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = choices.SelectedIndex >= 0;
                    var choice = await dialog.ShowAsync();
                    if (choice == ContentDialogResult.None) return null;
                    if (choice == ContentDialogResult.Primary) { target = results[choices.SelectedIndex]; break; }
                    number++;
                    cursor = page.Cursor;
                }
                var detail = await sources.FetchDetailAsync(destination.Key, target.Id, target, pending.Token, Review);
                pending.Token.ThrowIfCancellationRequested();
                if (detail.Item.Id != target.Id) throw new InvalidDataException();
                var categories = new CheckBox { Content = L.Tr("复制分类"), IsChecked = true };
                var copyProgress = !Settings.Incognito && from.MediaKind != "game";
                var progress = new CheckBox { Content = L.Tr("复制已读章节"), IsChecked = copyProgress, IsEnabled = copyProgress };
                var options = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = from.Title + " → " + detail.Item.Title }, categories, progress } };
                var confirm = new ContentDialog { XamlRoot = layout.XamlRoot, Title = L.Tr("迁移到其他站点"), Content = options,
                    PrimaryButtonText = L.Tr("迁移"), SecondaryButtonText = L.Tr("复制"), CloseButtonText = L.Tr("取消") };
                var answer = await confirm.ShowAsync();
                if (answer == ContentDialogResult.None) return null;
                bool remove = answer == ContentDialogResult.Primary;
                var removed = await library.MigrateFavoriteAsync(from, detail, destination.Manifest.Category, categories.IsChecked == true,
                    progress.IsChecked == true && !Settings.Incognito, remove, pending.Token);
                return L.Tr(removed ? "已迁移到新的站点" : remove ? "已复制到新的站点；未匹配的进度保留在原收藏中" : "已复制到新的站点");
            }
            finally { layout.Unloaded -= Leave; }
        }

        async Task<ContentDialogResult> Dialog(string title, FrameworkElement content, string confirm) =>
            await new ContentDialog { XamlRoot = layout.XamlRoot, Title = L.Tr(title), Content = new ScrollViewer { Content = content },
                PrimaryButtonText = L.Tr(confirm), CloseButtonText = L.Tr("取消") }.ShowAsync();
    }

    private static GridView CreateCardGrid(int columns)
    {
        var cards = new GridView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = false };
        if (columns > 0)
        {
            void SizeColumns()
            {
                if (cards.ItemsPanelRoot is ItemsWrapGrid grid && cards.ActualWidth > 1)
                {
                    grid.MaximumRowsOrColumns = columns;
                    grid.ItemWidth = Math.Max(1, Math.Floor((cards.ActualWidth - cards.Padding.Left - cards.Padding.Right) / columns));
                }
            }
            cards.SizeChanged += (_, _) => SizeColumns();
            cards.Loaded += (_, _) => SizeColumns();
        }
        return cards;
    }

    private static long SortValue(FavoriteWorkEntry work, JsonNode? stats) =>
        Settings.LibrarySort switch { "updated" => (long?)stats?["updated"] ?? 0, "read" => work.LastRead, _ => work.FavoritedAt ?? 0 };
}
