// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace OnceScreen.App.Converters;

public sealed class FilePathToImageSourceConverter : IValueConverter
{
    private const int MaxCacheEntries = 128;

    private static readonly object CacheLock = new();
    private static readonly Dictionary<CacheKey, LinkedListNode<(CacheKey Key, BitmapImage Image)>> Cache = [];
    private static readonly LinkedList<(CacheKey Key, BitmapImage Image)> Lru = [];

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

            using var ms = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = DecodePixelWidth;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();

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

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
