// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Models;
using OnceScreen.Core.Services;
using PhotoSauce.MagicScaler;
using Xunit;

namespace OnceScreen.Core.Tests;

public sealed class InteractiveCropTests
{
    [Fact]
    public async Task DetailedViewerPreviewRetainsCropAndFullHdResolution()
    {
        var input = TempFile(".bmp");
        try
        {
            WriteSplitBmp(input, 320, 160);
            var optimizer = new ImageOptimizerService();
            var options = new ImageOptimizationOptions(Crop: new ImageCrop(0.9, 0.5, 3));
            var normal = await optimizer.CreatePreviewAsync(input, options);
            var detail = await ImageOptimizerService.CreateDetailedPreviewAsync(input, options);
            Assert.Equal((1200, 675), (normal.Width, normal.Height));
            Assert.Equal((1920, 1080), (detail.Width, detail.Height));
            AssertColor(normal, blue: true);
            AssertColor(detail, blue: true);

            var original = await ImageOptimizerService.CreateDetailedPreviewAsync(input,
                new ImageOptimizationOptions(ResolutionPreset.KeepOriginal));
            Assert.Equal((320, 160), (original.Width, original.Height));
        }
        finally
        {
            File.Delete(input);
        }
    }

    [Fact]
    public void BoundsClampAtImageEdgesAndRetainTargetRatio()
    {
        var crop = new ImageCrop(10, -5, 3);
        var bounds = crop.GetBounds(3, 16d / 9);
        Assert.Equal(1, bounds.X + bounds.Width, 10);
        Assert.Equal(0, bounds.Y, 10);
        Assert.Equal(16d / 9, bounds.Width * 3 / bounds.Height, 10);
        Assert.Equal(1d / 3, bounds.Height, 10);
        Assert.Equal(bounds, crop.Clamp(3, 16d / 9).GetBounds(3, 16d / 9));
        Assert.Throws<InvalidOperationException>(() => new ImageCrop(0, 0, double.NaN).GetBounds(1, 1));
    }

    [Theory]
    [InlineData(0.1, false)]
    [InlineData(0.9, true)]
    public async Task ManualCropSelectsSameSideInPreviewAndFullHdOutput(double centerX, bool blue)
    {
        var input = TempFile(".bmp");
        var output = TempFile(".png");
        try
        {
            WriteSplitBmp(input, 320, 160);
            var optimizer = new ImageOptimizerService();
            var options = new ImageOptimizationOptions(Crop: new ImageCrop(centerX, 0.5, 3));
            var preview = await optimizer.CreatePreviewAsync(input, options);
            Assert.Equal((1200, 675), (preview.Width, preview.Height));
            AssertColor(preview, blue);

            var result = await optimizer.OptimizeAsync(input, options);
            Assert.Equal((1920, 1080), (result.FinalWidth, result.FinalHeight));
            Assert.Equal(2, result.PngBytes[25]);
            await File.WriteAllBytesAsync(output, result.PngBytes);
            var outputPreview = await optimizer.CreatePreviewAsync(output,
                new ImageOptimizationOptions(ResolutionPreset.KeepOriginal));
            Assert.Equal((preview.Width, preview.Height), (outputPreview.Width, outputPreview.Height));
            AssertColor(outputPreview, blue);
        }
        finally
        {
            File.Delete(input);
            File.Delete(output);
        }
    }

    [Fact]
    public async Task ManualCropIsIgnoredByFitAndKeepOriginalAndPreservesAlpha()
    {
        var input = TempFile(".bmp");
        var alpha = TempFile(".png");
        try
        {
            WriteSplitBmp(input, 320, 160);
            var optimizer = new ImageOptimizerService();
            var crop = new ImageCrop(0, 0, 4);
            var keep = new ImageOptimizationOptions(ResolutionPreset.KeepOriginal);
            var fitted = new ImageOptimizationOptions(ResolutionPreset.MonitorNative,
                ImageFitMode.PadLetterbox, MonitorWidth: 640, MonitorHeight: 360);
            foreach (var options in new[] { keep, fitted })
            {
                var before = await optimizer.CreatePreviewAsync(input, options);
                var after = await optimizer.CreatePreviewAsync(input, options with { Crop = crop });
                Assert.Equal(before.Pixels, after.Pixels);
            }

            ImageFixture.Save(alpha, 320, 160, System.Drawing.Color.FromArgb(121, 30, 50, 90));
            var alphaOptions = new ImageOptimizationOptions(PreserveAlpha: true, Crop: crop);
            var result = await optimizer.OptimizeAsync(alpha, alphaOptions);
            Assert.Equal((1920, 1080), (result.FinalWidth, result.FinalHeight));
            Assert.Equal(6, result.PngBytes[25]);
            var preview = await optimizer.CreatePreviewAsync(alpha, alphaOptions);
            Assert.Equal(121, preview.Pixels[3]);
        }
        finally
        {
            File.Delete(input);
            File.Delete(alpha);
        }
    }

    [Fact]
    public async Task ManualCropUsesOrientationCorrectedCoordinates()
    {
        var input = TempFile(".bmp");
        var jpeg = TempFile(".jpg");
        try
        {
            WriteSplitBmp(input, 320, 160);
            var optimizer = new ImageOptimizerService();
            using (var source = File.OpenRead(input))
            using (var output = File.Create(jpeg))
            {
                var settings = new ProcessImageSettings();
                Assert.True(settings.TrySetEncoderFormat(".jpg"));
                MagicImageProcessor.ProcessImage(source, output, settings);
            }

            byte[] original = await File.ReadAllBytesAsync(jpeg);
            // EXIF Orientation 6: clockwise rotation; original left half becomes the top half.
            byte[] exif = [0xff, 0xe1, 0x00, 0x22, 0x45, 0x78, 0x69, 0x66, 0, 0,
                0x49, 0x49, 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
            await File.WriteAllBytesAsync(jpeg, [.. original[..2], .. exif, .. original[2..]]);
            var full = await optimizer.CreatePreviewAsync(jpeg, new ImageOptimizationOptions(ResolutionPreset.KeepOriginal));
            Assert.Equal((160, 320), (full.Width, full.Height));
            var options = new ImageOptimizationOptions(Crop: new ImageCrop(0.5, 0.1, 2));
            AssertColor(await optimizer.CreatePreviewAsync(jpeg, options), blue: false);
            AssertColor(await optimizer.CreatePreviewAsync(jpeg, options with
            {
                Crop = new ImageCrop(0.5, 0.9, 2)
            }), blue: true);
        }
        finally
        {
            File.Delete(input);
            File.Delete(jpeg);
        }
    }

    private static void AssertColor(PreviewFrame frame, bool blue)
    {
        foreach (var (x, y) in new[] { (1, 1), (frame.Width / 2, frame.Height / 2), (frame.Width - 2, frame.Height - 2) })
        {
            int offset = (y * frame.Width + x) * 4;
            int channel = blue ? 0 : 2;
            Assert.True(frame.Pixels[offset + channel] > 220);
            Assert.True(frame.Pixels[offset + (2 - channel)] < 40);
        }
    }

    private static string TempFile(string extension) => Path.Combine(Path.GetTempPath(), $"oncescreen-crop-{Guid.NewGuid():N}{extension}");

    // Portable fixture: a top-down 24-bit BMP whose left and right halves are red and blue.
    private static void WriteSplitBmp(string path, int width, int height)
    {
        int stride = (width * 3 + 3) & ~3;
        using var bmp = new BinaryWriter(File.Create(path));
        bmp.Write((ushort)0x4D42);
        bmp.Write(54 + stride * height);
        bmp.Write(0);
        bmp.Write(54);
        bmp.Write(40);
        bmp.Write(width);
        bmp.Write(-height);
        bmp.Write((ushort)1);
        bmp.Write((ushort)24);
        bmp.Write(0);
        bmp.Write(stride * height);
        bmp.Write(0);
        bmp.Write(0);
        bmp.Write(0);
        bmp.Write(0);
        var row = new byte[stride];
        for (int x = 0; x < width; x++)
            row[x * 3 + (x < width / 2 ? 2 : 0)] = 255;
        for (int y = 0; y < height; y++) bmp.Write(row);
    }
}
