using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.Core;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Native.Bindings;

namespace Park.App.Views;

internal sealed class DictionarySettings : ContentControl
{
    private sealed record Pack(string Source, string Locale, string? Version = null);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private readonly ComboBox sites = new() { Header = L.Tr("站点"), DisplayMemberPath = "Value", SelectedValuePath = "Key" };
    private readonly ComboBox languages = new() { Header = L.Tr("语言"), DisplayMemberPath = "Name", SelectedValuePath = "Id" };
    private readonly Button install = new(), update = new(), remove = new(), all = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel panel = new() { Spacing = 8 };
    private IReadOnlyDictionary<(string Site,string Lang),string> bundled => BundledFiles.Value;
    private string? preferredLocale;
    private string? preferredSite;
    private readonly Dictionary<string,string> names = [];
    private Dictionary<(string Site,string Lang),string> remote = [];
    private HashSet<(string Site,string Lang)> installed = [];
    private CancellationTokenSource? lifetime;
    private bool changing;
    private (string Site,string Lang) Selection => (sites.SelectedValue as string ?? "", languages.SelectedValue as string ?? "");

    private static IReadOnlyDictionary<(string Site,string Lang),string> lastIndex = new Dictionary<(string,string),string>();
    private static readonly Lazy<Dictionary<(string Site,string Lang),string>> BundledFiles = new(() =>
    {
        var directory = Path.Combine(AppPaths.AssetsRoot,"tag_translations");
        var result=new Dictionary<(string,string),string>();
        var options=new EnumerationOptions {IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
        try {
            if(!Directory.Exists(directory))return result;
            foreach(var siteDir in Directory.EnumerateDirectories(directory,"*",options))
                foreach(var file in Directory.EnumerateFiles(siteDir,"*.json",options))
                    result[(Path.GetFileName(siteDir),Path.GetFileNameWithoutExtension(file))]=file;
        }
        catch(IOException){ }
        catch(UnauthorizedAccessException){ }
        return result;
    });
    internal static bool Offered(string site,string locale) =>
        BundledFiles.Value.ContainsKey((site,locale)) || lastIndex.ContainsKey((site,locale));

    internal static async Task InstallOffered(string site,string locale,CancellationToken ct)
    {
        var key = (site,locale);
        if (BundledFiles.Value.TryGetValue(key, out var path))
        {
            await AppHost.Instance.Database.InstallDictionaryAsync(site,locale,await File.ReadAllBytesAsync(path,ct),ct);
            return;
        }
        using var index = await FetchIndex(ct);
        await InstallRemote(index,key,ct);
    }

    public DictionarySettings(string? initialSite = null,string? initialLocale = null)
    {
        preferredLocale = initialLocale;
        preferredSite = initialSite;
        remote = new(lastIndex);
        Content = panel;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var reminders = new ToggleSwitch { Header = L.Tr("提醒下载标签词库"), IsOn = AppSettings.Instance.TagDownloadReminders };
        reminders.Toggled += (_, _) => AppSettings.Instance.TagDownloadReminders = reminders.IsOn;
        panel.Children.Add(reminders);
        panel.Children.Add(sites); panel.Children.Add(languages);
        Add(install,"安装内置词包",async ct => {
            var key = Selection;
            var bytes = await File.ReadAllBytesAsync(bundled[key],ct);
            await AppHost.Instance.Database.InstallDictionaryAsync(key.Site,key.Lang,bytes,ct);
            return L.Tr("翻译包已安装");
        });
        Add(update,"从官方仓库下载更新",async ct => {
            var key = Selection;
            using var index = await Index(ct);
            await InstallRemote(index,key,ct);
            return L.Tr("翻译包已安装");
        });
        Add(remove,"移除词库",async ct => {
            var key = Selection;
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = L.Tr("移除词库"),
                Content = L.Tr("移除 {site} 的 {language} 词库？").Replace("{site}",names.GetValueOrDefault(key.Site,key.Site))
                    .Replace("{language}",LanguageName(key.Lang)), CloseButtonText = L.Tr("取消"), PrimaryButtonText = L.Tr("移除词库"),
                DefaultButton = ContentDialogButton.Close };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return "";
            await AppHost.Instance.Database.RemoveDictionaryAsync(key.Site,key.Lang,ct);
            return L.Tr("词库已移除");
        });
        Add(all,"下载全部站点的 {language} 词包",InstallAll);
        Add(new Button(),"检查官方可用词包",async ct => { using var index = await Index(ct); return L.Tr("已更新可用词包列表"); });
        panel.Children.Add(status);
        sites.SelectionChanged += (_,_) => { if (!changing) SelectLanguage(); };
        languages.SelectionChanged += (_,_) => { if (!changing) ShowSelection(); };
        Loaded += async (_,_) => {
            lifetime = new(); var ct = lifetime.Token;
            await Work(async () => {
                var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(AppPaths.AssetsRoot,"sources","index.json"),ct));
                using (manifest) foreach (var row in manifest.RootElement.GetProperty("sources").EnumerateArray()) {
                    var key = row.GetProperty("key").GetString()!;
                    names[key] = row.GetProperty("name").GetString() ?? key;
                }
                return "";
            },ct);
        };
        Unloaded += (_,_) => { lifetime?.Cancel(); lifetime?.Dispose(); lifetime = null; };
    }

    private static string LanguageName(string id) => PublicContract.Languages.FirstOrDefault(l => l.Id == id)?.Name ?? id;
    private IEnumerable<(string Site,string Lang)> Choices => bundled.Keys.Union(remote.Keys).Union(installed);

    private void Add(Button button,string title,Func<CancellationToken,Task<string>> action)
    {
        button.Content = L.Tr(title);
        button.Click += async (_,_) => { if (lifetime is {} owner) await Work(() => action(owner.Token),owner.Token); };
        panel.Children.Add(button);
    }
    private async Task Work(Func<Task<string>> action,CancellationToken ct)
    {
        IsEnabled = false;
        try {
            var message = await action();
            var data = await AppHost.Instance.Database.DictionaryInventoryAsync(ct);
            ct.ThrowIfCancellationRequested();
            installed = (JsonSerializer.Deserialize<Pack[]>(data,Json) ?? []).Select(p => (p.Source,p.Locale)).ToHashSet();
            var site = preferredSite ?? Selection.Site;
            preferredSite = null;
            var options = Choices.Select(k => k.Site).Distinct().Order(StringComparer.Ordinal)
                .Select(k => KeyValuePair.Create(k,names.GetValueOrDefault(k,k))).ToArray();
            changing = true;
            sites.ItemsSource = options; sites.SelectedValue = options.Any(p => p.Key==site) ? site : options.FirstOrDefault().Key;
            changing = false; SelectLanguage();
            status.Text = message;
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch { if (!ct.IsCancellationRequested) status.Text = L.Tr("翻译包安装失败，请重试"); }
        finally { if (!ct.IsCancellationRequested) IsEnabled = true; }
    }
    private void SelectLanguage()
    {
        var (site,lang) = Selection;
        lang = preferredLocale ?? lang;
        preferredLocale = null;
        var locales = Choices.Where(p => p.Site==site).Select(p => p.Lang).ToHashSet();
        changing = true;
        languages.ItemsSource = PublicContract.Languages.Where(l => locales.Contains(l.Id)).ToArray();
        languages.SelectedValue = locales.Contains(lang) ? lang : locales.Contains(L.CurrentLocale) ? L.CurrentLocale : locales.Order().FirstOrDefault();
        changing = false; ShowSelection();
    }
    private int selectionRevision;
    private async void ShowSelection()
    {
        var revision = ++selectionRevision;
        var key = Selection;
        var hasLocal = installed.Contains(key);
        install.Visibility = bundled.ContainsKey(key) ? Visibility.Visible : Visibility.Collapsed;
        install.IsEnabled = !hasLocal;
        install.Content = L.Tr(hasLocal ? "翻译包已安装" : "安装内置词包");
        var offered = remote.TryGetValue(key, out var available);
        update.Visibility = offered ? Visibility.Visible : Visibility.Collapsed;
        update.IsEnabled = offered && !hasLocal;
        update.Content = L.Tr("从官方仓库下载更新");
        remove.Visibility = hasLocal ? Visibility.Visible : Visibility.Collapsed;
        all.IsEnabled = !string.IsNullOrEmpty(key.Lang);
        all.Content = L.Tr("下载全部站点的 {language} 词包").Replace("{language}",LanguageName(key.Lang));
        if (!offered || !hasLocal || lifetime is not {} owner) return;
        var ct = owner.Token;
        try {
            var bytes = await AppHost.Instance.Database.DictionaryAsync(key.Site,key.Lang,ct);
            if (revision != selectionRevision || ct.IsCancellationRequested) return;
            var current = false;
            if (bytes != null) {
                using var pack = new SearchDictionary(bytes,key.Site,key.Lang);
                using var document = JsonDocument.Parse(bytes);
                var version = document.RootElement.GetProperty("version").GetString();
                current = System.Globalization.CultureInfo.InvariantCulture.CompareInfo.Compare(version,available,
                    System.Globalization.CompareOptions.NumericOrdering) >= 0;
            }
            update.Content = L.Tr(current ? "翻译包已安装" : "从官方仓库下载更新");
            update.IsEnabled = !current;
        } catch (PreferenceException) {
            if (revision == selectionRevision && !ct.IsCancellationRequested) update.IsEnabled = true;
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch {
            if (revision == selectionRevision && !ct.IsCancellationRequested) status.Text = L.Tr("翻译包安装失败，请重试");
        }
    }
    private async Task<DictionaryIndex> Index(CancellationToken ct)
    {
        var index = await FetchIndex(ct);
        remote = new(lastIndex);
        return index;
    }
    private static async Task<DictionaryIndex> FetchIndex(CancellationToken ct)
    {
        var url = new Uri($"{PublicContract.OfficialRepositoryBase}/{PublicContract.OfficialTagTranslationsChannel}/index.json");
        var bytes = await AppHost.Instance.Http.DownloadBytesValidatedAsync(url,null,8*1024*1024,ct,followRedirects:false);
        var index = DictionaryIndex.Parse(bytes);
        try {
            var rows = JsonSerializer.Deserialize<Pack[]>(index.Packages(),Json) ?? [];
            lastIndex = rows.ToDictionary(p => (p.Source,p.Locale),p => p.Version!);
            return index;
        } catch { index.Dispose(); throw; }
    }
    private static async Task InstallRemote(DictionaryIndex index,(string Site,string Lang) key,CancellationToken ct)
    {
        var url = new Uri(index.AssetUrl(key.Site,key.Lang));
        var bytes = await AppHost.Instance.Http.DownloadBytesValidatedAsync(url,null,8*1024*1024,ct,followRedirects:false);
        index.Verify(key.Site,key.Lang,bytes);
        await AppHost.Instance.Database.InstallDictionaryAsync(key.Site,key.Lang,bytes,ct);
    }
    private async Task<string> InstallAll(CancellationToken ct)
    {
        var lang = Selection.Lang;
        var failures = new List<string>();
        DictionaryIndex? index = null;
        try { index = await Index(ct); } catch when (!ct.IsCancellationRequested) { failures.Add(L.Tr("官方词包网络请求失败")); }
        using (index) {
            var targets = bundled.Keys.Where(k => k.Lang==lang).ToHashSet();
            if (index != null) targets.UnionWith(remote.Keys.Where(k => k.Lang==lang));
            int completed = 0, processed = 0;
            var results = new List<string>();
            foreach (var key in targets.OrderBy(k => k.Site)) {
                ct.ThrowIfCancellationRequested();
                status.Text = $"{++processed} / {targets.Count}";
                try {
                    if (index != null && remote.ContainsKey(key)) await InstallRemote(index,key,ct);
                    else await AppHost.Instance.Database.InstallDictionaryAsync(key.Site,lang,await File.ReadAllBytesAsync(bundled[key],ct),ct);
                    completed++;
                    results.Add(names.GetValueOrDefault(key.Site,key.Site) + " · " + L.Tr("翻译包已安装"));
                } catch when (!ct.IsCancellationRequested) { failures.Add(names.GetValueOrDefault(key.Site,key.Site)); }
            }
            var text = L.Tr("已安装 {count} 个词包").Replace("{count}",completed.ToString());
            results.Insert(0, text);
            if (failures.Count > 0) results.Add(L.Tr("未完成：{items}").Replace("{items}",string.Join(", ",failures)));
            return string.Join("\n",results);
        }
    }
}
