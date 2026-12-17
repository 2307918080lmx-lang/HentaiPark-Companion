using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Park.App.Interop;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Engine.Sources;
using Park.Native.Bindings;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace Park.App.Views;

internal sealed class ReverseImageSearchView : UserControl
{
    private readonly MainWindow _host;
    private readonly Image _preview = new() { MaxHeight = 180 };
    private readonly TextBlock _status = Label("");
    private readonly StackPanel _results = new() { Spacing = 12 };
    private readonly List<(InstalledSourceRecord Source, CheckBox Choice)> _services = [];
    private readonly List<ReverseCandidates> _queries = [];
    private readonly Button _search;
    private readonly Button _remove;
    private readonly Button _crop;
    private readonly Button _cancel;
    private CancellationTokenSource? _query;
    private byte[]? _png;
    private int _imageRevision;
    private bool _busy;

    public ReverseImageSearchView(MainWindow host)
    {
        _host = host;
        var body = new StackPanel { Spacing = 14, Padding = new Thickness(24, 18, 24, 36) };
        body.Children.Add(ParkKit.SerifHeader(L.Tr("图片反搜"), 26));
        var input = new StackPanel { Spacing = 6, AllowDrop = true, Background = ParkTheme.Current.Card, Padding = new Thickness(16) };
        input.Children.Add(Label(L.Tr("拖入图片或使用粘贴快捷键，也可点击选择")));
        input.Children.Add(_preview);
        input.Children.Add(ParkKit.TonalButton(L.Tr("选择图片"), onClick: async () => await ChooseFileAsync()));
        input.DragOver += (_, e) => e.AcceptedOperation = DataPackageOperation.Copy;
        input.Drop += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try { await AcceptDataAsync(e.DataView); }
            finally { deferral.Complete(); }
        };
        var paste = new KeyboardAccelerator { Key = VirtualKey.V, Modifiers = VirtualKeyModifiers.Control };
        paste.Invoked += async (_, e) =>
        {
            e.Handled = true;
            try { await AcceptDataAsync(Clipboard.GetContent()); }
            catch { _status.Text = L.Tr("图片无法处理"); }
        };
        KeyboardAccelerators.Add(paste);
        body.Children.Add(input);
        _crop = ParkKit.TonalButton(L.Tr("裁剪图片"), onClick: async () => await CropAsync());
        body.Children.Add(_crop);
        _remove = ParkKit.TonalButton(L.Tr("移除图片"), onClick: ClearImage);
        body.Children.Add(_remove);
        body.Children.Add(Label(L.Tr("选择服务（可多选）")));
        var sources = AppHost.Instance.Sources.AllSources.Where(s => s.Enabled && s.Manifest.Capabilities.ReverseSearch).ToArray();
        foreach (var group in PublicContract.ReverseSearchCategories)
        {
            var members = sources.Where(s => s.ReverseSearchCategory == group).ToArray();
            if (members.Length == 0) continue;
            body.Children.Add(Label(L.Tr(group switch { "anime" => "里番", "gallery" => "本子", "jav" => "JAV", _ => "通用" })));
            foreach (var source in members)
            {
                var choice = new CheckBox { Content = source.Manifest.Name };
                _services.Add((source, choice));
                choice.Checked += (_, _) => InvalidateQuery();
                choice.Unchecked += (_, _) => InvalidateQuery();
                body.Children.Add(choice);
            }
        }
        if (_services.Count == 0) body.Children.Add(Label(L.Tr("没有启用的反搜服务")));
        body.Children.Add(Label(L.Tr("点击搜索后，图片会上传至所选服务；请勿上传私人或敏感图片")));
        _search = ParkKit.PrimaryButton(L.Tr("开始反搜"), onClick: async () => await SearchAsync());
        _cancel = ParkKit.TonalButton(L.Tr("取消"), onClick: InvalidateQuery);
        body.Children.Add(_search);
        body.Children.Add(_cancel);
        body.Children.Add(_status);
        body.Children.Add(_results);
        Content = new ScrollViewer { Content = body };
        Unloaded += (_, _) => ClearImage();
        UpdateActions();
    }

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private void UpdateActions()
    {
        _search.IsEnabled = !_busy && _png is not null && _services.Any(s => s.Choice.IsChecked == true);
        _remove.Visibility = _png is null ? Visibility.Collapsed : Visibility.Visible;
        _crop.Visibility = _remove.Visibility;
        _cancel.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InvalidateQuery()
    {
        _query?.Cancel();
        _query?.Dispose();
        _query = null;
        foreach (var item in _queries) item.Dispose();
        _queries.Clear();
        _results.Children.Clear();
        _busy = false;
        _status.Text = "";
        UpdateActions();
    }

    private void ClearImage()
    {
        ++_imageRevision;
        _preview.Source = null;
        _png = null;
        InvalidateQuery();
    }

    private async Task ChooseFileAsync()
    {
        var revision = _imageRevision;
        try
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, NativeWindowHelper.GetHwnd(_host));
            foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp" }) picker.FileTypeFilter.Add(ext);
            var file = await picker.PickSingleFileAsync();
            if (file is not null && revision == _imageRevision)
                await SetImageAsync(async () => await file.OpenReadAsync());
        }
        catch { if (revision == _imageRevision) _status.Text = L.Tr("图片无法处理"); }
    }

    internal Task AcceptDataAsync(DataPackageView data) => SetImageAsync(async () =>
    {
        if (data.Contains(StandardDataFormats.Bitmap))
            return await (await data.GetBitmapAsync()).OpenReadAsync();
        if (data.Contains(StandardDataFormats.StorageItems) && (await data.GetStorageItemsAsync()).FirstOrDefault() is StorageFile file)
            return await file.OpenReadAsync();
        throw new InvalidDataException();
    });

    private async Task SetImageAsync(Func<Task<IRandomAccessStream>> open)
    {
        ClearImage();
        var revision = _imageRevision;
        try
        {
            using var stream = await open();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var width = decoder.OrientedPixelWidth;
            var height = decoder.OrientedPixelHeight;
            var ratio = Math.Min(1d, 1600d / Math.Max(width, height));
            while (revision == _imageRevision)
            {
                var transform = new BitmapTransform
                {
                    ScaledWidth = Math.Max(1, (uint)(decoder.PixelWidth * ratio)),
                    ScaledHeight = Math.Max(1, (uint)(decoder.PixelHeight * ratio))
                };
                var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                    transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
                using var output = new InMemoryRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                var swapped = width != decoder.PixelWidth;
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                    swapped ? transform.ScaledHeight : transform.ScaledWidth, swapped ? transform.ScaledWidth : transform.ScaledHeight,
                    96, 96, pixels.DetachPixelData());
                await encoder.FlushAsync();
                if (output.Size > 1_800_000) { ratio *= 0.7; continue; }
                output.Seek(0);
                var bytes = new byte[(int)output.Size];
                using var reader = new DataReader(output.GetInputStreamAt(0));
                await reader.LoadAsync((uint)bytes.Length);
                reader.ReadBytes(bytes);
                output.Seek(0);
                var preview = new BitmapImage();
                await preview.SetSourceAsync(output);
                if (revision != _imageRevision) return;
                _png = bytes;
                _preview.Source = preview;
                UpdateActions();
                return;
            }
        }
        catch { if (revision == _imageRevision) _status.Text = L.Tr("图片无法处理"); }
    }

    private async Task CropAsync()
    {
        if (_preview.Source is not BitmapImage image || _png is not { } png) return;
        var revision = _imageRevision;
        var canvas = new Canvas
        {
            Width = image.PixelWidth, Height = image.PixelHeight,
            FlowDirection = FlowDirection.LeftToRight, Background = ParkTheme.Current.Workspace
        };
        canvas.Children.Add(new Image { Source = image, Width = canvas.Width, Height = canvas.Height, Stretch = Stretch.Fill });
        var scale = Math.Min(1d, Math.Min(440 / canvas.Width, 300 / canvas.Height));
        var selection = new Rectangle
        {
            Stroke = ParkTheme.Current.Primary, StrokeThickness = 2 / scale, IsHitTestVisible = false
        };
        canvas.Children.Add(selection);
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Label(L.Tr("在图片上拖动选择区域；保留需要识别的画面")));
        body.Children.Add(new Viewbox
        {
            Child = canvas, Width = canvas.Width * scale, Height = canvas.Height * scale,
            FlowDirection = FlowDirection.LeftToRight
        });
        var dialog = new ContentDialog
        {
            Title = L.Tr("裁剪图片"), PrimaryButtonText = L.Tr("应用裁剪"), CloseButtonText = L.Tr("取消"),
            IsPrimaryButtonEnabled = false, XamlRoot = XamlRoot, Content = body
        };
        Point start = default;
        uint? pointer = null;
        canvas.PointerPressed += (_, e) =>
        {
            if (pointer.HasValue || !e.GetCurrentPoint(canvas).Properties.IsLeftButtonPressed) return;
            start = e.GetCurrentPoint(canvas).Position;
            pointer = e.Pointer.PointerId;
            canvas.CapturePointer(e.Pointer);
            selection.Width = selection.Height = 0;
            dialog.IsPrimaryButtonEnabled = false;
            e.Handled = true;
        };
        void SelectArea(PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(canvas).Position;
            var x = Math.Clamp(point.X, 0, canvas.Width);
            var y = Math.Clamp(point.Y, 0, canvas.Height);
            Canvas.SetLeft(selection, Math.Min(start.X, x));
            Canvas.SetTop(selection, Math.Min(start.Y, y));
            selection.Width = Math.Abs(start.X - x);
            selection.Height = Math.Abs(start.Y - y);
            dialog.IsPrimaryButtonEnabled = selection.Width >= 1 && selection.Height >= 1;
        }
        canvas.PointerMoved += (_, e) => { if (e.Pointer.PointerId == pointer) SelectArea(e); };
        canvas.PointerReleased += (_, e) =>
        {
            if (e.Pointer.PointerId != pointer) return;
            SelectArea(e);
            pointer = null;
            canvas.ReleasePointerCapture(e.Pointer);
        };
        canvas.PointerCaptureLost += (_, _) => pointer = null;
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || revision != _imageRevision) return;
            var bounds = new BitmapBounds
            {
                X = (uint)Canvas.GetLeft(selection), Y = (uint)Canvas.GetTop(selection),
                Width = (uint)selection.Width, Height = (uint)selection.Height
            };
            using var original = new MemoryStream(png).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(original);
            var transform = new BitmapTransform { Bounds = bounds };
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, bounds.Width, bounds.Height, 96, 96, pixels.DetachPixelData());
            await encoder.FlushAsync();
            if (revision == _imageRevision)
                await SetImageAsync(() => Task.FromResult(output.CloneStream()));
        }
        catch { if (revision == _imageRevision) _status.Text = L.Tr("图片无法处理"); }
    }

    private async Task SearchAsync()
    {
        if (!_search.IsEnabled || _png is not { } image) return;
        var services = _services.Where(s => s.Choice.IsChecked == true).Select(s => s.Source).ToArray();
        InvalidateQuery();
        _query = new CancellationTokenSource();
        var token = _query.Token;
        _busy = true;
        UpdateActions();
        _status.Text = L.Tr("正在识别，服务繁忙时可能需要排队");
        try
        {
            foreach (var service in services)
            {
                token.ThrowIfCancellationRequested();
                var panel = new StackPanel { Spacing = 6 };
                _results.Children.Add(Label(service.Manifest.Name));
                _results.Children.Add(panel);
                try
                {
                    var candidates = await AppHost.Instance.Sources.ReverseImageAsync(service.Key, image, token);
                    if (token.IsCancellationRequested) { candidates.Dispose(); return; }
                    _queries.Add(candidates);
                    ShowMatches(panel, JsonNode.Parse(candidates.Preview())!.AsArray());
                    if (candidates.HasMore())
                    {
                        var more = ParkKit.TonalButton(L.Tr("查看全部结果"));
                        more.Click += async (_, _) =>
                        {
                            more.IsEnabled = false;
                            try
                            {
                                var rows = await AppHost.Instance.Sources.AllReverseMatchesAsync(service.Key, candidates, token);
                                if (!token.IsCancellationRequested) ShowMatches(panel, rows);
                            }
                            catch { if (!token.IsCancellationRequested) panel.Children.Add(Label(L.Tr("反搜服务返回无效数据"))); }
                        };
                        panel.Children.Add(more);
                    }
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    panel.Children.Add(Label(error is SourceError se
                        ? L.TranslatePlugin(service.Manifest.I18n, se.RawMessage, se.Params)
                        : L.Tr("反搜服务返回无效数据")));
                }
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                _busy = false;
                _status.Text = "";
                UpdateActions();
            }
        }
    }

    private void ShowMatches(StackPanel panel, JsonArray rows)
    {
        panel.Children.Clear();
        if (rows.Count == 0) panel.Children.Add(Label(L.Tr("服务未返回候选结果")));
        foreach (var row in rows.OfType<JsonObject>())
        {
            panel.Children.Add(Label(row["title"]!.GetValue<string>()));
            if (row["description"]?.GetValue<string>() is { Length: > 0 } description)
                panel.Children.Add(Label(description));
            if (row["keyword"]?.GetValue<string>() is { Length: > 0 } keyword)
                panel.Children.Add(ParkKit.TonalButton(L.Tr("搜索资源"), onClick: () => _host.SearchAcrossSources(keyword)));
            if (Uri.TryCreate(row["url"]?.GetValue<string>(), UriKind.Absolute, out var address))
                panel.Children.Add(new HyperlinkButton { Content = L.Tr("打开原站"), NavigateUri = address });
        }
    }
}
