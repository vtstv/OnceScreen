// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OnceScreen.Core.Services;

namespace OnceScreen.App.Converters;

public sealed class FilePathToImageSourceConverter : IValueConverter
{
    private const int MaxCacheEntries = 128;

    private static readonly object CacheLock = new();
    private static readonly Dictionary<CacheKey, LinkedListNode<(CacheKey Key, BitmapSource Image)>> Cache = [];
    private static readonly LinkedList<(CacheKey Key, BitmapSource Image)> Lru = [];

    private readonly record struct CacheKey(string Path, long LastWriteTicks, long Length, int DecodePixelWidth);

    public int DecodePixelWidth { get; set; } = 480;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            var key = new CacheKey(info.FullName.ToUpperInvariant(), info.LastWriteTimeUtc.Ticks, info.Length, DecodePixelWidth);
            lock (CacheLock)
            {
                if (Cache.TryGetValue(key, out var existing))
                {
                    Lru.Remove(existing);
                    Lru.AddFirst(existing);
                    return existing.Value.Image;
                }
            }

            var bitmap = Decode(info.FullName, DecodePixelWidth);

            lock (CacheLock)
            {
                if (!Cache.ContainsKey(key))
                {
                    var node = Lru.AddFirst((key, bitmap));
                    Cache[key] = node;
                    while (Cache.Count > MaxCacheEntries && Lru.Last is { } oldest)
                    {
                        Lru.RemoveLast();
                        Cache.Remove(oldest.Value.Key);
                    }
                }
            }

            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource Decode(string fullPath, int decodePixelWidth)
    {
        // WPF's WIC decoder cannot reliably decode WebP without the optional Windows extension.
        // Route .webp directly through the bundled libwebp codec, and fall back to it if WIC fails
        // (for example, a WebP image saved with a .jpg or .png extension).
        if (string.Equals(Path.GetExtension(fullPath), ".webp", StringComparison.OrdinalIgnoreCase))
        {
            return DecodeWithMagicScaler(fullPath, decodePixelWidth);
        }

        try
        {
            using var ms = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = decodePixelWidth;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return DecodeWithMagicScaler(fullPath, decodePixelWidth);
        }
    }

    private static BitmapSource DecodeWithMagicScaler(string fullPath, int maxSide)
    {
        var frame = ImageOptimizerService.DecodePreviewFrame(fullPath, maxSide);
        var bitmap = BitmapSource.Create(
            frame.Width,
            frame.Height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            frame.Pixels,
            frame.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
