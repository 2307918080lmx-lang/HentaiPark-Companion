using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Engine.Sources;

namespace Park.App.Views;

internal static class PluginSettings
{
    internal static MenuFlyoutItem MenuItem(FrameworkElement anchor, InstalledSourceRecord source)
    {
        var item = new MenuFlyoutItem { Text = L.Tr("站点设置") };
        item.Click += async (_, _) => await ShowAsync(anchor, source);
        return item;
    }

    internal static async Task ShowAsync(FrameworkElement anchor, InstalledSourceRecord source)
    {
        if (anchor.XamlRoot is not { } root) return;
        var manager = AppHost.Instance.Sources;
        var fingerprint = source.ScriptSha256;
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var fields = new StackPanel { Spacing = 12 };
        var dialog = new ContentDialog { XamlRoot = root, Title = source.Manifest.Name + " · " + L.Tr("站点设置"),
            Content = new ScrollViewer { Content = fields }, CloseButtonText = L.Tr("取消") };
        var changes = new JsonObject();
        using var canceled = new CancellationTokenSource();
        dialog.Closed += (_, _) => canceled.Cancel();
        dialog.Opened += async (_, _) =>
        {
            var loading = new ProgressRing { IsActive = true, Width = 24, Height = 24 };
            fields.Children.Add(loading);
            try
            {
                var manifest = await manager.ReadPluginManifestAsync(source, canceled.Token);
                canceled.Token.ThrowIfCancellationRequested();
                var current = manager.PluginSettings(source.Key);
                foreach (var option in manifest.Settings.Where(o => o.Key.Length > 0 && !o.Key.StartsWith("__", StringComparison.Ordinal)))
                    AddField(fields, manifest, option, current[option.Key], changes);
                if (fields.Children.Count == 1) fields.Children.Add(new TextBlock { Text = L.Tr("没有结果") });
                else dialog.PrimaryButtonText = L.Tr("保存");
            }
            catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
            catch { error.Text = L.Tr("操作失败，请重试"); }
            finally { fields.Children.Remove(loading); fields.Children.Add(error); }
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            try { if (changes.Count > 0) await manager.SavePluginSettingsAsync(source, fingerprint, changes); }
            catch { args.Cancel = true; error.Text = L.Tr("保存失败，请重试"); }
            finally { dialog.IsPrimaryButtonEnabled = true; deferral.Complete(); }
        };
        await dialog.ShowAsync();
    }

    private static void AddField(StackPanel panel, SourceManifest manifest, FilterOptionDef option, JsonNode? current, JsonObject changes)
    {
        string Translate(string key) => L.TranslatePlugin(manifest.I18n, key);
        var key = option.Key;
        var label = Translate(option.Label);
        var definition = (manifest.RawManifest["settings"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(o => o["key"]?.ToString() == key);
        var stored = current ?? definition?["default"];
        var value = stored?.ToString() ?? option.DefaultValue;
        var choices = ((definition?["values"] ?? definition?["options"]) as JsonArray)?.OfType<JsonObject>()
            .Where(o => o["value"] is JsonValue).ToArray() ?? [];
        switch (option.Type == "text" && definition?["secret"]?.GetValue<bool>() == true ? "password" : option.Type)
        {
            case "switch":
                var toggle = new ToggleSwitch { Header = label, IsOn = bool.TryParse(value, out var enabled) && enabled };
                if (key == "managedAccount" && manifest.RawManifest["account"]?["managedAccount"]?.GetValue<bool>() == true)
                    toggle.IsEnabled = false;
                toggle.Toggled += (_, _) => changes[key] = toggle.IsOn;
                panel.Children.Add(toggle);
                break;
            case "select":
                var choose = new ComboBox { Header = label, HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var choice in choices)
                    choose.Items.Add(new ComboBoxItem { Content = Translate(choice["label"]?.ToString() ?? ""), Tag = choice["value"] });
                choose.SelectedItem = choose.Items.OfType<ComboBoxItem>().FirstOrDefault(c => JsonNode.DeepEquals((JsonNode)c.Tag, stored));
                choose.SelectionChanged += (_, _) => { if (choose.SelectedItem is ComboBoxItem item) changes[key] = ((JsonNode)item.Tag).DeepClone(); };
                panel.Children.Add(choose);
                break;
            case "multi":
                panel.Children.Add(new TextBlock { Text = label });
                var selected = stored is JsonArray array ? (JsonArray)array.DeepClone() : new JsonArray();
                foreach (var choice in choices)
                {
                    var item = choice["value"]!;
                    var check = new CheckBox { Content = Translate(choice["label"]?.ToString() ?? ""), IsChecked = selected.Any(v => JsonNode.DeepEquals(v, item)) };
                    check.Click += (_, _) =>
                    {
                        var existing = selected.FirstOrDefault(v => JsonNode.DeepEquals(v, item));
                        if (check.IsChecked == true && existing is null) selected.Add(item.DeepClone());
                        if (check.IsChecked != true && existing is not null) selected.Remove(existing);
                        changes[key] = selected.DeepClone();
                    };
                    panel.Children.Add(check);
                }
                break;
            case "number":
                var number = new NumberBox { Header = label, SmallChange = option.Step > 0 ? option.Step : 1,
                    Minimum = option.Minimum ?? double.MinValue, Maximum = option.Maximum ?? double.MaxValue,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
                if (double.TryParse(value, CultureInfo.InvariantCulture, out var n)) number.Value = n;
                number.ValueChanged += (_, args) => { if (double.IsFinite(args.NewValue)) changes[key] = args.NewValue; };
                panel.Children.Add(number);
                break;
            case "text":
                var text = new TextBox { Header = label, Text = value };
                text.TextChanged += (_, _) => changes[key] = text.Text;
                panel.Children.Add(text);
                break;
            case "password":
                var secret = new PasswordBox { Header = label, Password = value };
                secret.PasswordChanged += (_, _) => changes[key] = secret.Password;
                panel.Children.Add(secret);
                break;
        }
    }
}
