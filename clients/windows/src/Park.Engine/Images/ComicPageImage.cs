using Windows.Graphics.Imaging;

namespace Park.Engine.Images;

// 阅读和下载都在显示选项（裁切、分屏、灰度）之前还原页面；磁盘缓存仍保存原始传输数据。
internal static class ComicPageImage
{
    private static readonly SemaphoreSlim DecodeGate = new(1, 1);

    internal static async Task<byte[]> PrepareAsync(byte[] original, int segments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (segments <= 1) return original;
        await DecodeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var input = new MemoryStream(original, writable: false);
            using var stream = input.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
            if (decoder.FrameCount > 1) return original; // 不把动图压成首帧。
            var width = checked((int)decoder.OrientedPixelWidth);
            var height = checked((int)decoder.OrientedPixelHeight);
            if (width <= 0 || height < segments || (long)width * height > 40_000_000)
                throw new InvalidDataException();
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb)
                .AsTask(ct).ConfigureAwait(false);
            var ordered = Reorder(pixels.DetachPixelData(), width, height, segments, ct);
            using var output = new MemoryStream();
            using var destination = output.AsRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, destination).AsTask(ct).ConfigureAwait(false);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)width, (uint)height,
                decoder.DpiX, decoder.DpiY, ordered);
            await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return output.ToArray();
        }
        finally { DecodeGate.Release(); }
    }

    internal static byte[] Reorder(ReadOnlySpan<byte> pixels, int width, int height, int segments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (width <= 0 || height <= 0 || checked((long)width * height * 4) != pixels.Length || segments > height)
            throw new InvalidDataException();
        if (segments <= 1) return pixels.ToArray();
        var stride = checked(width * 4);
        var step = height / segments;
        var remainder = height % segments;
        var output = new byte[pixels.Length];
        var target = 0;
        for (int strip = segments - 1; strip >= 0; strip--)
        {
            ct.ThrowIfCancellationRequested();
            var rows = step + (strip == segments - 1 ? remainder : 0);
            var size = checked(rows * stride);
            pixels.Slice(strip * step * stride, size).CopyTo(output.AsSpan(target, size));
            target += size;
        }
        return output;
    }
}
