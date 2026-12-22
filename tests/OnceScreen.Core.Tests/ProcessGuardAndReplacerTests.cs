// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Models;
using OnceScreen.Core.Services;
using System.Drawing;
using Xunit;

namespace OnceScreen.Core.Tests;

public sealed class ProcessGuardAndReplacerTests : IDisposable
{
    private readonly string _tempDir;

    public ProcessGuardAndReplacerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"OnceScreenTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ProcessGuard_DetectsRunningOnceHumanProcess()
    {
        var guard = new ProcessGuardService(() => ["explorer", "ONCE_HUMAN", "chrome"]);

        Assert.True(guard.IsGameRunning());
        Assert.Contains("ONCE_HUMAN", guard.GetRunningGameProcesses());
    }

    [Fact]
    public async Task ReplaceSlotAsync_BlocksOperation_WhenGameIsRunning()
    {
        var guard = new ProcessGuardService(() => ["OnceHuman"]);
        var backupService = new BackupService(Path.Combine(_tempDir, "Backups"));
        var optimizer = new ImageOptimizerService();
        var replacer = new ScreenReplacerService(guard, backupService, optimizer);

        var photoLocal = Path.Combine(_tempDir, "photo_local");
        Directory.CreateDirectory(photoLocal);
        var slotFile = Path.Combine(photoLocal, "shot_01.png");
        await File.WriteAllBytesAsync(slotFile, [1, 2, 3]);

        var slot = new PhotoSlot("shot_01", slotFile, [slotFile], DateTime.UtcNow, 3);
        var result = await replacer.ReplaceSlotAsync(
            slot,
            photoLocal,
            slotFile,
            new ImageOptimizationOptions());

        Assert.False(result.Status.IsSuccess);
        Assert.Equal(OperationErrorCode.GameIsRunning, result.Status.ErrorCode);
    }

    [Fact]
    public async Task ReplaceSlotAsync_CreatesBackupAndOptimizesImage_WhenGameIsClosed()
    {
        var guard = new ProcessGuardService(() => ["explorer"]);
        var backupService = new BackupService(Path.Combine(_tempDir, "Backups"));
        var optimizer = new ImageOptimizerService();
        var replacer = new ScreenReplacerService(guard, backupService, optimizer);

        var photoLocal = Path.Combine(_tempDir, "photo_local");
        Directory.CreateDirectory(photoLocal);

        var targetMain = Path.Combine(photoLocal, "album_01.png");
        var targetThumb = Path.Combine(photoLocal, "album_01_thumb.png");
        await File.WriteAllBytesAsync(targetMain, [10, 20, 30]);
        await File.WriteAllBytesAsync(targetThumb, [40, 50, 60]);

        var sourceImage = Path.Combine(_tempDir, "custom.png");
        ImageFixture.Save(sourceImage, 800, 600, Color.DarkSlateBlue);

        var slot = new PhotoSlot("album_01", targetMain, [targetMain, targetThumb], DateTime.UtcNow, 6);
        var result = await replacer.ReplaceSlotAsync(
            slot,
            photoLocal,
            sourceImage,
            new ImageOptimizationOptions(ResolutionPreset.FullHd16x9, ImageFitMode.SmartCrop));

        Assert.True(result.Status.IsSuccess);
        Assert.NotNull(result.CreatedBackup);
        Assert.NotNull(result.Optimization);
        Assert.Equal(1920, result.Optimization!.FinalWidth);
        Assert.Equal(1080, result.Optimization.FinalHeight);

        var mainInfo = ImageFixture.ReadSize(targetMain);
        var thumbInfo = ImageFixture.ReadSize(targetThumb);
        Assert.Equal(1920, mainInfo.Width);
        Assert.Equal(1080, mainInfo.Height);
        Assert.Equal(384, thumbInfo.Width);
        Assert.Equal(216, thumbInfo.Height);

        var restoreResult = await replacer.RestoreBackupGuardedAsync(result.CreatedBackup!);
        Assert.True(restoreResult.IsSuccess);
        Assert.Equal([10, 20, 30], await File.ReadAllBytesAsync(targetMain));
        Assert.Equal([40, 50, 60], await File.ReadAllBytesAsync(targetThumb));
    }

    [Fact]
    public async Task ReplaceSlotAsync_PreservesOriginalLowDimensions_AndFallsBackWhenOversized()
    {
        var guard = new ProcessGuardService(() => ["explorer"]);
        var backupService = new BackupService(Path.Combine(_tempDir, "Backups2"));
        var optimizer = new ImageOptimizerService();
        var replacer = new ScreenReplacerService(guard, backupService, optimizer);

        var photoLocal = Path.Combine(_tempDir, "photo_local_low");
        Directory.CreateDirectory(photoLocal);

        var targetMain = Path.Combine(photoLocal, "photo_02.png");
        var targetLowCustom = Path.Combine(photoLocal, "photo_02_low.png");
        var targetOversizedLow = Path.Combine(photoLocal, "photo_02_thumb.png");

        var sourceImage = Path.Combine(_tempDir, "source_low.png");
        ImageFixture.Save(sourceImage, 1920, 1080, Color.DarkCyan);
        ImageFixture.Save(targetMain, 1920, 1080, Color.DarkCyan);
        ImageFixture.Save(targetOversizedLow, 1920, 1080, Color.DarkCyan);

        ImageFixture.Save(targetLowCustom, 320, 180, Color.Black);

        var slot = new PhotoSlot("photo_02", targetMain, [targetMain, targetLowCustom, targetOversizedLow], DateTime.UtcNow, 100);
        var result = await replacer.ReplaceSlotAsync(
            slot,
            photoLocal,
            sourceImage,
            new ImageOptimizationOptions(ResolutionPreset.FullHd16x9, ImageFitMode.SmartCrop));

        Assert.True(result.Status.IsSuccess);

        var mainInfo = ImageFixture.ReadSize(targetMain);
        var customLowInfo = ImageFixture.ReadSize(targetLowCustom);
        var oversizedLowInfo = ImageFixture.ReadSize(targetOversizedLow);

        Assert.Equal((1920, 1080), (mainInfo.Width, mainInfo.Height));
        Assert.Equal((320, 180), (customLowInfo.Width, customLowInfo.Height));
        Assert.Equal((384, 216), (oversizedLowInfo.Width, oversizedLowInfo.Height));
    }

    [Fact]
    public async Task DefaultScreens_ChangesOnlySelectedFullHdPngAndRestoresOriginal()
    {
        var images = Path.Combine(_tempDir, "Documents", "res", "gaia", "images");
        Directory.CreateDirectory(images);
        var target = Path.Combine(images, "123456789012.png");
        var other = Path.Combine(images, "223456789012.png");
        var source = Path.Combine(_tempDir, "source.png");
        ImageFixture.Save(target, 1920, 1080, Color.FromArgb(120, 12, 45, 93));
        ImageFixture.Save(other, 402, 58, Color.Red);
        ImageFixture.Save(source, 800, 600, Color.Blue);
        var originalBytes = await File.ReadAllBytesAsync(target);
        var otherBytes = await File.ReadAllBytesAsync(other);
        var slot = Assert.Single(await new PhotoSlotService().ScanSlotsAsync(images));
        var backup = new BackupService(Path.Combine(_tempDir, "Backups"));
        var optimizer = new ImageOptimizerService();
        var blocked = new ScreenReplacerService(new ProcessGuardService(() => ["OnceHuman"]), backup, optimizer);
        Assert.Equal(OperationErrorCode.GameIsRunning, (await blocked.ReplaceSlotAsync(
            slot, images, source, new ImageOptimizationOptions())).Status.ErrorCode);
        var replacer = new ScreenReplacerService(new ProcessGuardService(() => []), backup, optimizer);
        var forged = new PhotoSlot("wrong", other, [other], DateTime.UtcNow, otherBytes.Length);
        Assert.Equal(OperationErrorCode.InvalidPath, (await replacer.ReplaceSlotAsync(
            forged, images, source, new ImageOptimizationOptions())).Status.ErrorCode);
        var result = await replacer.ReplaceSlotAsync(slot, images, source,
            new ImageOptimizationOptions(ResolutionPreset.Uhd4K16x9, EnableQuantization: true));
        Assert.True(result.Status.IsSuccess, result.Status.ErrorDetail);
        var replacement = await File.ReadAllBytesAsync(target);
        Assert.Equal(6, replacement[25]);
        Assert.Equal((1920, 1080), (result.Optimization!.FinalWidth, result.Optimization.FinalHeight));
        Assert.NotEqual(originalBytes, replacement);
        Assert.Equal(otherBytes, await File.ReadAllBytesAsync(other));
        Assert.True((await replacer.RestoreBackupGuardedAsync(result.CreatedBackup!)).IsSuccess);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(target));
    }

    [Fact]
    public async Task DisplayPreview_PreservesAspectFitAndDoesNotMutateSource()
    {
        var path = Path.Combine(_tempDir, "preview.png");
        ImageFixture.Save(path, 1600, 1200, Color.Blue);
        byte[] before = await File.ReadAllBytesAsync(path);
        var optimizer = new ImageOptimizerService();
        var crop = await optimizer.CreatePreviewAsync(path,
            new ImageOptimizationOptions(ResolutionPreset.Uhd4K16x9, ImageFitMode.SmartCrop));
        var pad = await optimizer.CreatePreviewAsync(path,
            new ImageOptimizationOptions(ResolutionPreset.Uhd4K16x9, ImageFitMode.PadLetterbox));
        Assert.Equal((1200, 675), (crop.Width, crop.Height));
        Assert.Equal((1200, 675), (pad.Width, pad.Height));
        Assert.Equal(crop.Width * crop.Height * 4, crop.Pixels.Length);
        Assert.Equal(255, crop.Pixels[0]); // B channel, center crop fills the frame
        Assert.Equal(0, pad.Pixels[0]); // left pillarbox
        Assert.Equal(255, pad.Pixels[(pad.Width / 2) * 4]);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        var original = await optimizer.CreatePreviewAsync(path,
            new ImageOptimizationOptions(ResolutionPreset.KeepOriginal, EnableQuantization: true));
        Assert.Equal((1200, 900), (original.Width, original.Height));
    }

    [Fact]
    public async Task DisplayPreview_ReportsTimingComparedToFullPng()
    {
        var path = Path.Combine(_tempDir, "detailed.png");
        ImageFixture.Save(path, 2560, 1440);
        var optimizer = new ImageOptimizerService();
        var options = new ImageOptimizationOptions();
        await optimizer.CreatePreviewAsync(path, options);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await optimizer.OptimizeAsync(path, options);
        var fullTime = sw.ElapsedMilliseconds;
        sw.Restart();
        var frame = await optimizer.CreatePreviewAsync(path, options);
        Console.WriteLine($"PREVIEW_TIMING full_png_ms={fullTime} direct_display_ms={sw.ElapsedMilliseconds}");
        Assert.Equal((1200, 675), (frame.Width, frame.Height));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}

