using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Park.App.Controls;

internal static class ComicPageColors
{
    private static readonly SemaphoreSlim Decoders = new(2);

    internal static async Task<ImageSource> DecodeAsync(IRandomAccessStream stream, bool grayscale, bool invert, bool crop, CancellationToken ct,
        bool? rightHalf = null, Action<bool>? measured = null)
    {
        if (!grayscale && !invert && !crop && rightHalf is null)
        {
            var original = new BitmapImage();
            await original.SetSourceAsync(stream).AsTask(ct);
            measured?.Invoke(original.PixelWidth > original.PixelHeight);
            return original;
        }
        await Decoders.WaitAsync(ct);
        try
        {
            var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct);
            // 限制同时在内存中的显示副本，磁盘原图和导出的原始分辨率保持完整。
            var scale = Math.Min(1d, 4096d / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
                ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale)),
            };
            using var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(ct);
            var wide = pixels.PixelWidth > pixels.PixelHeight;
            using var cropped = await Task.Run(() => Apply(pixels, grayscale, invert, crop, wide ? rightHalf : null, ct), ct);
            var bitmap = new SoftwareBitmapSource();
            await bitmap.SetBitmapAsync(cropped ?? pixels).AsTask(ct);
            measured?.Invoke(wide);
            return bitmap;
        }
        finally { Decoders.Release(); }
    }

    private static SoftwareBitmap? Apply(SoftwareBitmap bitmap, bool grayscale, bool invert, bool crop, bool? rightHalf, CancellationToken ct)
    {
        var values = new byte[checked(bitmap.PixelWidth * bitmap.PixelHeight * 4)];
        var buffer = values.AsBuffer();
        bitmap.CopyToBuffer(buffer);
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var rect = crop ? ContentBounds(values, width, height, ct) : (Left: 0, Top: 0, Width: width, Height: height);
        if (rightHalf.HasValue && rect.Width > 1)
        {
            var leftWidth = (rect.Width + 1) / 2;
            if (rightHalf.Value) { rect.Left += leftWidth; rect.Width -= leftWidth; }
            else rect.Width = leftWidth;
        }
        var cropped = rect.Width != width || rect.Height != height;
        if (cropped)
        {
            for (var y = 0; y < rect.Height; y++)
                System.Buffer.BlockCopy(values, ((rect.Top + y) * width + rect.Left) * 4, values, y * rect.Width * 4, rect.Width * 4);
        }
        var length = rect.Width * rect.Height * 4;
        for (var i = 0; (grayscale || invert) && i < length; i += 4)
        {
            if ((i & 0xffff) == 0) ct.ThrowIfCancellationRequested();
            if (grayscale)
            {
                var luminance = (byte)((722 * values[i] + 7152 * values[i + 1] + 2126 * values[i + 2] + 5000) / 10000);
                values[i] = values[i + 1] = values[i + 2] = luminance;
            }
            if (invert)
            {
                var alpha = values[i + 3];
                values[i] = (byte)(alpha - values[i]);
                values[i + 1] = (byte)(alpha - values[i + 1]);
                values[i + 2] = (byte)(alpha - values[i + 2]);
            }
        }
        if (cropped)
            return SoftwareBitmap.CreateCopyFromBuffer(values.AsBuffer(0, length), BitmapPixelFormat.Bgra8,
                rect.Width, rect.Height, BitmapAlphaMode.Premultiplied);
        if (grayscale || invert) bitmap.CopyFromBuffer(buffer);
        return null;
    }

    private static (int Left, int Top, int Width, int Height) ContentBounds(byte[] bgra, int width, int height, CancellationToken ct)
    {
        var full = (0, 0, width, height);
        if (width < 8 || height < 8) return full;
        bool Uniform(int start, int stride, int count)
        {
            ct.ThrowIfCancellationRequested();
            for (var i = 0; i < count; i++, start += stride)
                for (var channel = 0; channel < 4; channel++)
                    if (Math.Abs(bgra[start + channel] - bgra[channel]) > 24) return false;
            return true;
        }
        var top = 0;
        var bottom = height;
        while (top < bottom && Uniform(top * width * 4, 4, width)) top++;
        if (top == bottom) return full;
        while (bottom > top && Uniform((bottom - 1) * width * 4, 4, width)) bottom--;
        var left = 0;
        var right = width;
        while (left < right && Uniform((top * width + left) * 4, width * 4, bottom - top)) left++;
        while (right > left && Uniform((top * width + right - 1) * 4, width * 4, bottom - top)) right--;
        var padX = (width + 100) / 200;
        var padY = (height + 100) / 200;
        left = Math.Max(0, left - padX);
        right = Math.Min(width, right + padX);
        top = Math.Max(0, top - padY);
        bottom = Math.Min(height, bottom + padY);
        if (right - left < width * .4 || bottom - top < height * .4 ||
            (Math.Max(left, width - right) < width * .01 && Math.Max(top, height - bottom) < height * .01)) return full;
        return (left, top, right - left, bottom - top);
    }
}
