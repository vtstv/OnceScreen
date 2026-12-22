// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using OnceScreen.Core.Models;

namespace OnceScreen.App.Controls;

/// <summary>Loads thumbnails only for realized rows; never decodes an image on the UI thread.</summary>
public sealed class SlotThumbnail : Image
{
    public static readonly DependencyProperty SlotProperty = DependencyProperty.Register(
        nameof(Slot), typeof(PhotoSlot), typeof(SlotThumbnail),
        new PropertyMetadata(null, static (d, _) => ((SlotThumbnail)d).Reload()));

    public PhotoSlot? Slot
    {
        get => (PhotoSlot?)GetValue(SlotProperty);
        set => SetValue(SlotProperty, value);
    }

    private CancellationTokenSource? _request;

    public SlotThumbnail()
    {
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => Clear();
    }

    private void Clear()
    {
        _request?.Cancel();
        _request = null;
        Source = null;
    }

    private void Reload()
    {
        Clear();
        if (!IsLoaded || Slot is not { } slot)
            return;

        var request = new CancellationTokenSource();
        _request = request;
        _ = LoadAsync(slot, request);
    }

    private async Task LoadAsync(PhotoSlot slot, CancellationTokenSource request)
    {
        try
        {
            var thumbnail = await SlotThumbnailCache.GetAsync(slot, request.Token);
            if (ReferenceEquals(_request, request) && !request.IsCancellationRequested)
                Source = thumbnail;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // A recycled or unloaded row must never show the previous slot's image.
        }
        finally
        {
            if (ReferenceEquals(_request, request))
                _request = null;
            request.Dispose();
        }
    }
}

public static class SlotThumbnailCache
{
    private const int Capacity = 96;
    private const int DecodeWidth = 224;
    private static readonly SemaphoreSlim DecodeGate = new(2);
    private static readonly object CacheLock = new();
    private sealed record Key(string Path, DateTime ModifiedUtc, long Size);
    private static readonly LinkedList<(Key Key, BitmapSource Image)> Recent = new();
    private static readonly Dictionary<Key, LinkedListNode<(Key Key, BitmapSource Image)>> Entries = new();

    public static async Task<BitmapSource?> GetAsync(PhotoSlot slot, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = new Key(slot.PrimaryFilePath, slot.LastModifiedUtc, slot.TotalSizeBytes);
        if (TryGet(key) is { } ready)
            return ready;

        await DecodeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryGet(key) is { } cached)
                return cached;

            var bitmap = await Task.Run(() => Decode(key.Path), cancellationToken).ConfigureAwait(false);
            if (bitmap is not null)
                Add(key, bitmap);
            cancellationToken.ThrowIfCancellationRequested();
            return bitmap;
        }
        finally
        {
            DecodeGate.Release();
        }
    }

    private static BitmapSource? TryGet(Key key)
    {
        lock (CacheLock)
        {
            if (!Entries.TryGetValue(key, out var item))
                return null;
            Recent.Remove(item);
            Recent.AddFirst(item);
            return item.Value.Image;
        }
    }

    private static void Add(Key key, BitmapSource image)
    {
        lock (CacheLock)
        {
            if (Entries.ContainsKey(key))
                return;
            Entries.Add(key, Recent.AddFirst((key, image)));
            if (Recent.Count <= Capacity)
                return;
            var oldest = Recent.Last!;
            Entries.Remove(oldest.Value.Key);
            Recent.RemoveLast();
        }
    }

    private static BitmapImage? Decode(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = DecodeWidth;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            // Missing, unreadable, or invalid thumbnails retain the existing placeholder.
            return null;
        }
    }
}
