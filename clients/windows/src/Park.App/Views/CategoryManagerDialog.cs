using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Library;
using Park.Native.Bindings;

namespace Park.App.Views;

internal static class CategoryManagerDialog
{
    internal static Task EditDownloadAsync(XamlRoot root, LibraryStore library, DownloadTaskItem task) =>
        EditAsync(root, library, task.Work, (added, removed) => library.EditDownloadCategoriesAsync(task, added, removed));

    internal static Task EditFavoriteAsync(XamlRoot root, LibraryStore library, WorkItem work) =>
        EditAsync(root, library, work, (added, removed) => library.EditFavoriteCategoriesAsync(work, added, removed));

    private static async Task EditAsync(XamlRoot root, LibraryStore library, WorkItem work, Func<long[], long[], Task> save)
    {
        var groups = await library.WorkCategoriesAsync(work);
        var rows = new StackPanel { Spacing = 6 };
        rows.Children.Add(new TextBlock { Text = work.Title, TextWrapping = TextWrapping.Wrap });
        if (groups.Length == 0) rows.Children.Add(new TextBlock { Text = L.Tr("还没有分类") });
        var checks = groups.Select(group => new CheckBox { Content = group.Name, IsChecked = group.Selected, Tag = group }).ToArray();
        foreach (var check in checks) rows.Children.Add(check);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        rows.Children.Add(status);
        var dialog = new ContentDialog {
            XamlRoot = root, Title = L.Tr("分类"), Content = new ScrollViewer { MaxHeight = 360, Content = rows },
            PrimaryButtonText = L.Tr("确定"), CloseButtonText = L.Tr("取消"), IsPrimaryButtonEnabled = groups.Length > 0
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var pending = args.GetDeferral();
            foreach (var check in checks) check.IsEnabled = false;
            try
            {
                var added = checks.Where(c => c.IsChecked == true && !((LibraryCategory)c.Tag).Selected).Select(c => ((LibraryCategory)c.Tag).Id).ToArray();
                var removed = checks.Where(c => c.IsChecked != true && ((LibraryCategory)c.Tag).Selected).Select(c => ((LibraryCategory)c.Tag).Id).ToArray();
                if (added.Length + removed.Length > 0) await save(added, removed);
            }
            catch { args.Cancel = true; status.Text = L.Tr("操作失败，请重试"); }
            finally
            {
                foreach (var check in checks) check.IsEnabled = true;
                pending.Complete();
            }
        };
        await dialog.ShowAsync();
    }

    internal static async Task ShowAsync(XamlRoot root, LibraryStore library)
    {
        long? selectedId = null;
        string? message = null;
        while (true)
        {
            var groups = await library.GetCategoriesAsync();
            var list = new ListView { MaxHeight = 220, DisplayMemberPath = nameof(CategoryEntry.Name), ItemsSource = groups };
            list.SelectedItem = groups.FirstOrDefault(group => group.Id == selectedId);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var fields = new StackPanel { Spacing = 8 };
            var empty = new TextBlock { Text = L.Tr("还没有分类"), Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed };
            fields.Children.Add(empty);
            fields.Children.Add(list);
            fields.Children.Add(actions);
            var status = new TextBlock { Text = message == null ? "" : L.Tr(message), TextWrapping = TextWrapping.Wrap };
            fields.Children.Add(status);
            var dialog = new ContentDialog { XamlRoot = root, Title = L.Tr("管理分类"), Content = fields, CloseButtonText = L.Tr("完成") };
            string? command = null;
            foreach (var label in new[] { "新建分类", "重命名", "删除", "上移", "下移" })
            {
                var button = new Button { Content = L.Tr(label) };
                void Update() => button.IsEnabled = label switch {
                    "新建分类" => true, "上移" => list.SelectedIndex > 0,
                    "下移" => list.SelectedIndex >= 0 && list.SelectedIndex + 1 < groups.Count,
                    _ => list.SelectedIndex >= 0
                };
                Update();
                list.SelectionChanged += (_, _) => Update();
                button.Click += (_, _) => { command = label; dialog.Hide(); };
                actions.Children.Add(button);
            }
            var open = true;
            var read = 0;
            async Task Reload()
            {
                var revision = ++read;
                try
                {
                    var fresh = await library.GetCategoriesAsync();
                    if (!open || revision != read || groups.SequenceEqual(fresh)) return;
                    var chosen = (list.SelectedItem as CategoryEntry)?.Id;
                    groups = fresh;
                    list.ItemsSource = groups;
                    list.SelectedItem = groups.FirstOrDefault(group => group.Id == chosen);
                    empty.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                catch { if (open && revision == read) status.Text = L.Tr("加载失败"); }
            }
            void Changed(LibraryCollection collection)
            {
                if (collection == LibraryCollection.Categories) list.DispatcherQueue.TryEnqueue(() => { if (open) _ = Reload(); });
            }
            library.CollectionChanged += Changed;
            dialog.Opened += (_, _) => _ = Reload();
            try { await dialog.ShowAsync(); }
            finally { open = false; library.CollectionChanged -= Changed; }
            if (command == null) return;
            var selected = list.SelectedItem as CategoryEntry;
            selectedId = selected?.Id;
            message = null;
            try
            {
                if (command is "新建分类" or "重命名")
                {
                    var create = command == "新建分类";
                    var input = new TextBox { Text = create ? "" : selected!.Name };
                    var prompt = new ContentDialog { XamlRoot = root, Title = L.Tr(create ? command : "重命名分类"), Content = input,
                        PrimaryButtonText = L.Tr("确定"), CloseButtonText = L.Tr("取消"), DefaultButton = ContentDialogButton.Primary };
                    prompt.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
                    if (await prompt.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
                        await library.NameCategoryAsync(create ? null : selectedId, input.Text);
                }
                else if (command == "删除")
                {
                    var confirm = new ContentDialog { XamlRoot = root,
                        Title = L.Tr("删除分类「{value0}」？").Replace("{value0}", selected!.Name),
                        Content = L.Tr("分类中的作品不会被取消收藏；不再属于任何分类的作品会出现在\"默认\"中。"),
                        PrimaryButtonText = L.Tr("删除"), CloseButtonText = L.Tr("取消"), DefaultButton = ContentDialogButton.Close };
                    if (await confirm.ShowAsync() == ContentDialogResult.Primary) await library.RemoveCategoryAsync(selected.Id);
                }
                else
                {
                    var order = groups.Select(group => group.Id).ToArray();
                    var index = list.SelectedIndex;
                    var other = index + (command == "上移" ? -1 : 1);
                    (order[index], order[other]) = (order[other], order[index]);
                    await library.ReorderCategoriesAsync(order);
                }
            }
            catch (StorageException.Conflict) when (command is "新建分类" or "重命名") { message = "分类名称为空或已存在"; }
            catch { message = "保存失败，请重试"; }
        }
    }
}
