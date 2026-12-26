// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Drawing;
using System.Runtime.CompilerServices;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;
using PhotoSauce.MagicScaler;
using Xunit;

namespace OnceScreen.Core.Tests;

internal static class ImageFixture
{
    internal static void Save(string path, int width, int height, Color? color = null)
    {
        RuntimeHelpers.RunClassConstructor(typeof(ImageOptimizerService).TypeHandle);
        using var bitmap = new FixtureBitmap(width, height);
        if (color is { } c)
        {
            for (int i = 0; i < bitmap.Pixels.Length; i += 4)
            {
                bitmap.Pixels[i] = c.B;
                bitmap.Pixels[i + 1] = c.G;
                bitmap.Pixels[i + 2] = c.R;
                bitmap.Pixels[i + 3] = c.A;
            }
        }
        else
        {
            new Random(7).NextBytes(bitmap.Pixels);
            for (int i = 3; i < bitmap.Pixels.Length; i += 4)
                bitmap.Pixels[i] = 255;
        }

        // Standard PNG/JPEG/WebP use the codec encoder; BMP fixture is a simple 24-bit DIB.
        if (Path.GetExtension(path).Equals(".bmp", StringComparison.OrdinalIgnoreCase))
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
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                    bitmap.Pixels.Slice((y * width + x) * 4, 3).CopyTo(row.AsSpan(x * 3, 3));
                bmp.Write(row);
            }
            return;
        }

        using var output = File.Create(path);
        var settings = new ProcessImageSettings { MatteColor = Color.Transparent };
        Assert.True(settings.TrySetEncoderFormat(Path.GetExtension(path)));
        MagicImageProcessor.ProcessImage(bitmap, output, settings);
    }

    internal static (int Width, int Height) ReadSize(string path)
    {
        using var stream = File.OpenRead(path);
        return ImageOptimizerService.ReadDimensions(stream);
    }

    private sealed class FixtureBitmap(int width, int height) :
        BitmapPixelSource(PixelFormats.Bgra32bpp, width, height, checked(width * 4))
    {
        private readonly byte[] _bytes = new byte[checked(width * height * 4)];
        protected override ReadOnlySpan<byte> Span => _bytes;
        public Span<byte> Pixels => _bytes;
    }
}

public sealed class ImageCodecTests
{
    [Theory]
    [InlineData(".png")]
    [InlineData(".jpg")]
    [InlineData(".webp")]
    [InlineData(".bmp")]
    public async Task SupportedFormat_ProducesValidRgbAndIndexedPng(string extension)
    {
        string input = Path.Combine(Path.GetTempPath(), $"oncescreen-{Guid.NewGuid():N}{extension}");
        try
        {
            ImageFixture.Save(input, 70, 50, Color.DeepSkyBlue);
            var optimizer = new ImageOptimizerService();
            var options = new ImageOptimizationOptions(ResolutionPreset.KeepOriginal);
            var result = await optimizer.OptimizeAsync(input, options);
            Assert.Equal((70, 50), (result.FinalWidth, result.FinalHeight));
            Assert.Equal(2, result.PngBytes[25]);
            var indexed = await optimizer.OptimizeAsync(input, options with { EnableQuantization = true });
            Assert.Equal(3, indexed.PngBytes[25]);
            var preview = await optimizer.CreatePreviewAsync(input, options);
            Assert.Equal((70, 50), (preview.Width, preview.Height));
            Assert.Equal(255, preview.Pixels[3]);
            Assert.True(preview.Pixels[0] > 240);
        }
        finally
        {
            File.Delete(input);
        }
    }

    [Fact]
    public async Task PngAlpha_IsPreservedInOutputAndPreview()
    {
        string input = Path.Combine(Path.GetTempPath(), $"oncescreen-{Guid.NewGuid():N}.png");
        try
        {
            ImageFixture.Save(input, 37, 25, Color.FromArgb(120, 22, 44, 99));
            var optimizer = new ImageOptimizerService();
            var options = new ImageOptimizationOptions(ResolutionPreset.KeepOriginal, PreserveAlpha: true);
            var result = await optimizer.OptimizeAsync(input, options);
            Assert.Equal(6, result.PngBytes[25]);
            var preview = await optimizer.CreatePreviewAsync(input, options);
            Assert.Equal(120, preview.Pixels[3]);
        }
        finally
        {
            File.Delete(input);
        }
    }

    [Fact]
    public async Task JpegExifOrientation_IsApplied()
    {
        string input = Path.Combine(Path.GetTempPath(), $"oncescreen-{Guid.NewGuid():N}.jpg");
        try
        {
            ImageFixture.Save(input, 70, 50, Color.Red);
            byte[] jpeg = await File.ReadAllBytesAsync(input);
            // EXIF Orientation 6: rotate 90 degrees clockwise.
            byte[] exif = [0xff, 0xe1, 0x00, 0x22, 0x45, 0x78, 0x69, 0x66, 0, 0,
                0x49, 0x49, 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
            await File.WriteAllBytesAsync(input, [.. jpeg[..2], .. exif, .. jpeg[2..]]);
            var result = await new ImageOptimizerService().OptimizeAsync(input,
                new ImageOptimizationOptions(ResolutionPreset.KeepOriginal));
            Assert.Equal((50, 70), (result.FinalWidth, result.FinalHeight));
        }
        finally
        {
            File.Delete(input);
        }
    }

    [Fact]
    public void DecodePreviewFrame_DecodesWebpAndDownscalesWithoutUpscaling()
    {
        string largeWebp = Path.Combine(Path.GetTempPath(), $"oncescreen-{Guid.NewGuid():N}.webp");
        string smallWebp = Path.Combine(Path.GetTempPath(), $"oncescreen-{Guid.NewGuid():N}.webp");
        string renamedWebp = Path.Combine(Path.GetTempPath(), $"oncescreen-{Guid.NewGuid():N}.jpg");
        try
        {
            ImageFixture.Save(largeWebp, 640, 360, Color.DeepSkyBlue);
            ImageFixture.Save(smallWebp, 120, 80, Color.FromArgb(140, 30, 120, 220));
            File.Copy(largeWebp, renamedWebp);

            var scaled = ImageOptimizerService.DecodePreviewFrame(largeWebp, 224);
            Assert.Equal((224, 126), (scaled.Width, scaled.Height));
            Assert.Equal(255, scaled.Pixels[3]);
            Assert.True(scaled.Pixels[0] > 240);

            var unscaled = ImageOptimizerService.DecodePreviewFrame(smallWebp, 1600);
            Assert.Equal((120, 80), (unscaled.Width, unscaled.Height));
            Assert.InRange(unscaled.Pixels[3], 135, 145);

            var fallback = ImageOptimizerService.DecodePreviewFrame(renamedWebp, 320);
            Assert.Equal((320, 180), (fallback.Width, fallback.Height));
            Assert.True(fallback.Pixels[0] > 240);

            // File must not remain locked after preview decoding.
            using var exclusive = File.Open(largeWebp, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.True(exclusive.Length > 0);
        }
        finally
        {
            File.Delete(largeWebp);
            File.Delete(smallWebp);
            File.Delete(renamedWebp);
        }
    }
}





