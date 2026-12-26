// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Drawing;
using OnceScreen.Core.Models;
using PhotoSauce.MagicScaler;
using PhotoSauce.MagicScaler.Experimental;
using PhotoSauce.NativeCodecs.Libwebp;

namespace OnceScreen.Core.Services;

public sealed class ImageOptimizerService : IImageOptimizerService
{
    private const int MaxSide = 16384;
    private const long MaxPixels = 64_000_000;
    private const long MaxFileBytes = 128L * 1024 * 1024;

    static ImageOptimizerService() =>
        CodecManager.Configure(codecs =>
        {
            codecs.UseLibwebp();
            foreach (var codec in codecs.Where(c => !c.MimeTypes.Any(IsSupportedMime)).ToArray())
                codecs.Remove(codec);
        });

    private static bool IsSupportedMime(string? mime) =>
        mime is "image/png" or "image/jpeg" or "image/bmp" or "image/webp";

    public Task<ImageOptimizationResult> OptimizeAsync(
        string sourceImagePath, ImageOptimizationOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceImagePath);
        ArgumentNullException.ThrowIfNull(options);
        return Task.Run(() =>
        {
            using var input = File.OpenRead(sourceImagePath);
            var (originalW, originalH) = ReadDimensions(input);
            var dimensions = options.GetTargetDimensions();
            using var pipeline = MagicImageProcessor.BuildPipeline(input,
                Settings(dimensions, options.FitMode, options.PreserveAlpha, preview: false, manualCrop: GetManualCrop(options, (originalW, originalH))));
            var source = pipeline.PixelSource;
            ValidateDimensions(source.Width, source.Height);
            var png = EncodePng(source, options.PreserveAlpha, options.EnableQuantization, cancellationToken);
            return new ImageOptimizationResult(png, originalW, originalH, source.Width, source.Height,
                input.Length, png.LongLength);
        }, cancellationToken);
    }

    public Task<PreviewFrame> CreatePreviewAsync(
        string sourceImagePath, ImageOptimizationOptions options, CancellationToken cancellationToken = default) =>
        CreatePreviewAsync(sourceImagePath, options, 1200, cancellationToken);

    /// <summary>A bounded, higher-resolution frame for the full-screen viewer.</summary>
    public static Task<PreviewFrame> CreateDetailedPreviewAsync(
        string sourceImagePath, ImageOptimizationOptions options, CancellationToken cancellationToken = default) =>
        CreatePreviewAsync(sourceImagePath, options, 3840, cancellationToken);

    /// <summary>Decodes a bounded preview frame synchronously for UI converters when WIC lacks a codec (for example WebP).</summary>
    public static PreviewFrame DecodePreviewFrame(string sourceImagePath, int maxSide)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceImagePath);
        int limit = Math.Clamp(maxSide, 1, MaxSide);
        using var input = new FileStream(sourceImagePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var (w, h) = ReadDimensions(input);
        var scale = Math.Min(1d, (double)limit / Math.Max(w, h));
        var target = (Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
        using var pipeline = MagicImageProcessor.BuildPipeline(input,
            Settings(target, ImageFitMode.SmartCrop, preserveAlpha: true, preview: true, keepAspect: true));
        return CopyBgra(pipeline.PixelSource, CancellationToken.None);
    }

    private static Task<PreviewFrame> CreatePreviewAsync(
        string sourceImagePath, ImageOptimizationOptions options, int maxSide, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceImagePath);
        ArgumentNullException.ThrowIfNull(options);
        return Task.Run(() =>
        {
            using var input = File.OpenRead(sourceImagePath);
            var dimensions = ReadDimensions(input);
            var (w, h) = options.GetTargetDimensions() ?? dimensions;
            ValidateDimensions(w, h);
            var scale = Math.Min(1d, (double)maxSide / Math.Max(w, h));
            var target = (Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
            // KeepOriginal uses downscaling only, never cropping to account for rounding.
            using var pipeline = MagicImageProcessor.BuildPipeline(input,
                Settings(target, options.FitMode, options.PreserveAlpha, preview: true,
                    keepAspect: options.GetTargetDimensions() is null, manualCrop: GetManualCrop(options, dimensions)));

            if (!options.EnableQuantization)
                return CopyBgra(pipeline.PixelSource, cancellationToken);

            // Match palette behavior using just the display-sized frame.
            using var indexed = new MemoryStream(EncodePng(pipeline.PixelSource,
                options.PreserveAlpha, indexed: true, cancellationToken), writable: false);
            using var preview = MagicImageProcessor.BuildPipeline(indexed, Settings(null, options.FitMode,
                options.PreserveAlpha, preview: true));
            return CopyBgra(preview.PixelSource, cancellationToken);
        }, cancellationToken);
    }

    public Task<byte[]> CreateThumbnailAsync(
        byte[] sourcePngBytes, int targetWidth, int targetHeight, ImageFitMode fitMode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePngBytes);
        return Task.Run(() =>
        {
            using var stream = new MemoryStream(sourcePngBytes, writable: false);
            _ = ReadDimensions(stream);
            using var pipeline = MagicImageProcessor.BuildPipeline(stream,
                Settings((Math.Clamp(targetWidth, 16, 1920), Math.Clamp(targetHeight, 16, 1080)),
                    fitMode, preserveAlpha: false, preview: false));
            return EncodePng(pipeline.PixelSource, preserveAlpha: false, indexed: false, cancellationToken);
        }, cancellationToken);
    }

    internal static (int Width, int Height) ReadDimensions(Stream input)
    {
        if (input.Length > MaxFileBytes)
            throw new InvalidDataException("This image exceeds the 128 MiB input limit.");

        var info = ImageFileInfo.Load(input);
        input.Position = 0;
        if (!IsSupportedMime(info.MimeType))
            throw new InvalidDataException("Choose a PNG, JPEG, BMP or WebP image.");
        if (info.Frames.Count != 1)
            throw new InvalidDataException("Only single-frame images are supported.");

        var frame = info.Frames[0];
        ValidateDimensions(frame.Width, frame.Height);
        return (frame.Width, frame.Height);
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
            throw new InvalidDataException("This image exceeds the supported dimensions.");
    }

    // The crop is calculated against the exact output dimensions, even for scaled previews.
    // MagicScaler applies orientation before these pixel-coordinate crop bounds.
    private static Rectangle? GetManualCrop(ImageOptimizationOptions options, (int Width, int Height) source)
    {
        if (options.Crop is not { } crop || options.FitMode != ImageFitMode.SmartCrop ||
            options.GetTargetDimensions() is not { } target)
            return null;

        var bounds = crop.GetBounds((double)source.Width / source.Height, (double)target.Width / target.Height);
        var width = Math.Clamp((int)Math.Round(bounds.Width * source.Width), 1, source.Width);
        var height = Math.Clamp((int)Math.Round(bounds.Height * source.Height), 1, source.Height);
        var left = Math.Clamp((int)Math.Round(bounds.X * source.Width), 0, source.Width - width);
        var top = Math.Clamp((int)Math.Round(bounds.Y * source.Height), 0, source.Height - height);
        return new Rectangle(left, top, width, height);
    }

    private static ProcessImageSettings Settings((int Width, int Height)? size, ImageFitMode fit,
        bool preserveAlpha, bool preview, bool keepAspect = false, Rectangle? manualCrop = null)
    {
        if (size is { } dims)
            ValidateDimensions(dims.Width, dims.Height);
        return new ProcessImageSettings
        {
            Width = size?.Width ?? 0,
            Height = size?.Height ?? 0,
            Crop = manualCrop ?? Rectangle.Empty,
            ResizeMode = manualCrop is not null ? CropScaleMode.Stretch :
                keepAspect ? CropScaleMode.Contain :
                fit == ImageFitMode.SmartCrop ? CropScaleMode.Crop : CropScaleMode.Pad,
            OrientationMode = OrientationMode.Normalize,
            ColorProfileMode = ColorProfileMode.ConvertToSrgb,
            MatteColor = preserveAlpha ? Color.Transparent : Color.Black,
            Interpolation = preview ? InterpolationSettings.Cubic : InterpolationSettings.Lanczos,
            Sharpen = false
        };
    }

    private static byte[] EncodePng(IPixelSource source, bool preserveAlpha, bool indexed,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var format = preserveAlpha ? PixelFormats.Bgra32bpp : PixelFormats.Bgr24bpp;
        var converted = source.Format == format ? source : TransformFactory.CreateConversionTransform(source, format);
        try
        {
            using var output = new MemoryStream();
            var settings = Settings(null, ImageFitMode.SmartCrop, preserveAlpha, preview: false);
            settings.EncoderOptions = indexed ? PngIndexedEncoderOptions.Default : PngEncoderOptions.Default;
            if (!settings.TrySetEncoderFormat(".png"))
                throw new InvalidOperationException("The Windows PNG encoder is unavailable.");
            MagicImageProcessor.ProcessImage(converted, output, settings);
            cancellationToken.ThrowIfCancellationRequested();
            return output.ToArray();
        }
        finally
        {
            if (!ReferenceEquals(source, converted))
                (converted as IDisposable)?.Dispose();
        }
    }

    private static PreviewFrame CopyBgra(IPixelSource source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var converted = source.Format == PixelFormats.Bgra32bpp ? source :
            TransformFactory.CreateConversionTransform(source, PixelFormats.Bgra32bpp);
        try
        {
            var stride = checked(converted.Width * 4);
            var frame = new byte[checked(stride * converted.Height)];
            for (int y = 0; y < converted.Height; y += 16)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int rows = Math.Min(16, converted.Height - y);
                converted.CopyPixels(new Rectangle(0, y, converted.Width, rows), stride, frame.AsSpan(y * stride, rows * stride));
            }
            return new PreviewFrame(frame, converted.Width, converted.Height);
        }
        finally
        {
            if (!ReferenceEquals(source, converted))
                (converted as IDisposable)?.Dispose();
        }
    }
}



