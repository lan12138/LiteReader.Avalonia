using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MD.Models;
using SkiaSharp;

namespace LiteReader.Views;

public sealed partial class MarkdownSurface
{
    // 打开本地笔记不会自动发送网络请求。位图在后台读取并缩小，失败时仍可编辑替代文字。
    private readonly Dictionary<string, Bitmap?> _images = new(StringComparer.Ordinal);
    private int _imageGeneration;
    private int _imagesPending;
    private static readonly SemaphoreSlim Decoders = new(2);
    private const int MaxBytes = 16 * 1024 * 1024;

    private void ClearImages()
    {
        _imageGeneration++;
        _imagesPending = 0;
        foreach (var bitmap in _images.Values) bitmap?.Dispose();
        _images.Clear();
    }

    private static Size ImageSize(Box box, Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        double scale = Math.Min(1, Math.Min(box.Width / size.Width, 600.0 / size.Height));
        return new Size(size.Width * scale, size.Height * scale);
    }

    private Bitmap? ImageFor(ImageBlock image, bool request)
    {
        if (_images.TryGetValue(image.Url, out var bitmap)) return bitmap;
        if (!request || _images.Count >= 40 || Document == null) return null;
        _images.Add(image.Url, null);
        _imagesPending++;
        _ = LoadImageAsync(image.Url, Document.FilePath, _imageGeneration);
        return null;
    }

    private async Task LoadImageAsync(string url, string document, int generation)
    {
        Bitmap? bitmap = null;
        await Decoders.WaitAsync();
        try
        {
            if (generation != _imageGeneration) return;
            bitmap = await Task.Run(() => ReadImage(url, document));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 缺失文件、格式不支持、坏图片均使用替代文字。
        }
        finally { Decoders.Release(); }

        // 即使小图同步解码完成，也不能在 Render 中让控件失效。坏图也要结束等待。
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _imageGeneration) { bitmap?.Dispose(); return; }
            _imagesPending--;
            if (bitmap != null)
            {
                _images[url] = bitmap;
                _dirty = true;
            }
            if (bitmap != null || _imagesPending == 0) InvalidateVisual();
        });
    }

    private static Bitmap? ReadImage(string url, string document)
    {
        byte[] bytes;
        if (url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            int comma = url.IndexOf(',');
            if (comma < 0 || url.Length > MaxBytes * 4 / 3 ||
                !url.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
            bytes = Convert.FromBase64String(url[(comma + 1)..]);
        }
        else
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (!uri.IsFile || uri.IsUnc)) return null;
            string name = uri?.LocalPath ?? Uri.UnescapeDataString(url);
            string? folder = Path.GetDirectoryName(document);
            if (string.IsNullOrEmpty(folder)) return null;
            string path = Path.GetFullPath(name, folder);
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
                || Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp" or ".ico"))
                return null;
            using var stream = File.OpenRead(path);
            if (stream.Length is 0 or > MaxBytes) return null;
            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }
        using var codec = SKCodec.Create(new MemoryStream(bytes, false));
        if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
            (long)codec.Info.Width * codec.Info.Height > 32_000_000) return null;
        using var input = new MemoryStream(bytes, false);
        if (codec.Info.Height > 1200 && codec.Info.Height > codec.Info.Width)
            return Bitmap.DecodeToHeight(input, 1200);
        return codec.Info.Width > 1600 ? Bitmap.DecodeToWidth(input, 1600) : new Bitmap(input);
    }
}
