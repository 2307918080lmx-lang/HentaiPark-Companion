using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.Core.Configuration;
using Park.Core.Localization;

namespace Park.App.Views;

internal sealed class DictionaryReminder : ContentControl
{
    private static readonly HashSet<string> Deferred = new(StringComparer.Ordinal);
    private static event Action<string>? SourceChanged;
    private readonly string site;
    private readonly string locale;
    private readonly Func<Task> refreshLabels;
    private readonly Action openManager;
    private readonly Button install = new();
    private readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap };
    private CancellationTokenSource? lifetime;
    private bool retry;

    public DictionaryReminder(string site, string locale, Action openManager, Func<Task> refreshLabels)
    {
        this.site = site;
        this.locale = locale;
        this.refreshLabels = refreshLabels;
        this.openManager = openManager;
        Visibility = Visibility.Collapsed;
        install.Content = L.Tr("立即下载");
        install.Click += async (_, _) => await ActAsync();
        var menu = new MenuFlyout();
        void Choice(string title, Action choose)
        {
            var item = new MenuFlyoutItem { Text = L.Tr(title) };
            item.Click += (_, _) => choose();
            menu.Items.Add(item);
        }
        Choice("稍后", () => { Deferred.Add(site); SourceChanged?.Invoke(site); });
        Choice("本站不再提醒", () => AppSettings.Instance.IgnoreDictionaryReminder(site));
        Choice("所有站点不再提醒", () => AppSettings.Instance.TagDownloadReminders = false);
        var more = new Button { Content = L.Tr("更多"), Flyout = menu };
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        commands.Children.Add(install);
        commands.Children.Add(more);
        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(new TextBlock { Text = L.Tr("下载标签翻译词库"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Text = site + " · " + locale });
        content.Children.Add(commands);
        content.Children.Add(feedback);
        Content = content;
        Loaded += async (_, _) =>
        {
            IsEnabled = true;
            lifetime = new();
            SourceChanged += OnSourceChanged;
            AppSettings.Instance.Changed += OnSettingsChanged;
            await RefreshAsync();
        };
        Unloaded += (_, _) =>
        {
            SourceChanged -= OnSourceChanged;
            AppSettings.Instance.Changed -= OnSettingsChanged;
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
        };
    }

    private void OnSettingsChanged(SettingsDomain domain, string key)
    {
        if (key is "tagDownloadReminders" or "tagDownloadIgnoredSources") OnSourceChanged(site);
    }

    private void OnSourceChanged(string changed)
    {
        if (site == changed) DispatcherQueue.TryEnqueue(async () => await RefreshAsync());
    }

    private async Task RefreshAsync()
    {
        if (lifetime is not { } owner) return;
        var token = owner.Token;
        try
        {
            var bytes = await AppHost.Instance.Database.DictionaryAsync(site,locale,token);
            if (token.IsCancellationRequested) return;
            var show = bytes == null && !Deferred.Contains(site) && AppSettings.Instance.ShouldRemindAboutDictionary(site);
            Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (bytes != null) await refreshLabels();
        }
        catch (Exception) { if (!token.IsCancellationRequested) Visibility = Visibility.Collapsed; }
    }

    private async Task ActAsync()
    {
        if (lifetime is not { } owner || !IsEnabled) return;
        IsEnabled = false;
        var token = owner.Token;
        try
        {
            if (retry)
            {
                openManager();
                return;
            }
            else await DictionarySettings.InstallOffered(site,locale,token);
            if (!token.IsCancellationRequested) SourceChanged?.Invoke(site);
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
            {
                feedback.Text = L.Tr("翻译包安装失败，请重试");
                install.Content = L.Tr("重试");
                retry = true;
            }
        }
        finally { if (!token.IsCancellationRequested) IsEnabled = true; }
    }
}
