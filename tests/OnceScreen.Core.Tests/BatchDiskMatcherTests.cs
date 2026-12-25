// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Drawing;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;
using Xunit;

namespace OnceScreen.Core.Tests;

public sealed class BatchDiskMatcherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"OnceScreenDiskBatch_{Guid.NewGuid():N}");
    private readonly ImageOptimizerService _optimizer = new();
    private string Images => Path.Combine(_root, "Game", "Documents", "res", "gaia", "images");
    private string Backups => Path.Combine(_root, "Backups");

    public BatchDiskMatcherTests()
    {
        Directory.CreateDirectory(Images);
    }

    [Fact]
    public void CollectImages_GathersSupportedTopLevelFilesDeduplicatesAndSortsNaturally()
    {
        var folder = Path.Combine(_root, "Disk");
        var nested = Path.Combine(folder, "sub");
        Directory.CreateDirectory(nested);

        var img10 = Path.Combine(folder, "shot10.png");
        var img2 = Path.Combine(folder, "shot2.jpg");
        var img1 = Path.Combine(folder, "shot1.webp");
        var img25 = Path.Combine(folder, "shot25.BMP");
        var txt = Path.Combine(folder, "readme.txt");
        var subImg = Path.Combine(nested, "shot0.png");

        File.WriteAllBytes(img10, [1]);
        File.WriteAllBytes(img2, [1]);
        File.WriteAllBytes(img1, [1]);
        File.WriteAllBytes(img25, [1]);
        File.WriteAllBytes(txt, [1]);
        File.WriteAllBytes(subImg, [1]);

        var collected = BatchDiskMatcher.CollectImages(
        [
            folder,
            img2,
            Path.Combine(_root, "missing.png")
        ]);

        Assert.Equal([img1, img2, img10, img25], collected);
    }

    [Theory]
    [InlineData(5, 3, 3)]
    [InlineData(3, 5, 3)]
    [InlineData(25, 25, 25)]
    [InlineData(0, 5, 0)]
    [InlineData(5, 0, 0)]
    public void PairFirstN_MatchesMinimumCountInOrder(int targetsCount, int sourcesCount, int expectedCount)
    {
        var targets = Enumerable.Range(1, targetsCount)
            .Select(i => new PhotoSlot($"slot{i}", Path.Combine(Images, $"{100000000000 + i}.png"), [], DateTime.UtcNow, 10))
            .ToList();
        var sources = Enumerable.Range(1, sourcesCount)
            .Select(i => Path.Combine(_root, $"disk_{i}.png"))
            .ToList();

        var pairs = BatchDiskMatcher.PairFirstN(targets, sources);
        Assert.Equal(expectedCount, pairs.Count);
        for (var i = 0; i < expectedCount; i++)
        {
            Assert.Equal(targets[i].DisplayName, pairs[i].TargetSlot.DisplayName);
            Assert.Equal(sources[i], pairs[i].SourceImagePath);
        }
    }

    [Fact]
    public void Pair_RoundRobin_FillsAllTargetsCyclically()
    {
        var targets = Enumerable.Range(1, 25)
            .Select(i => new PhotoSlot($"slot{i}", Path.Combine(Images, $"{100000000000 + i}.png"), [], DateTime.UtcNow, 10))
            .ToList();
        var sources = Enumerable.Range(1, 5)
            .Select(i => Path.Combine(_root, $"disk_{i}.png"))
            .ToList();

        var pairs = BatchDiskMatcher.Pair(targets, sources, BatchFillMode.RepeatRoundRobin);
        Assert.Equal(25, pairs.Count);
        for (var i = 0; i < 25; i++)
        {
            Assert.Equal(targets[i].DisplayName, pairs[i].TargetSlot.DisplayName);
            Assert.Equal(sources[i % 5], pairs[i].SourceImagePath);
        }
    }

    [Theory]
    [InlineData(25, 5, 5, 5)]
    [InlineData(23, 5, 4, 5)]
    [InlineData(7, 3, 2, 3)]
    public void Pair_RandomBalanced_DistributesSourcesEvenlyAndRespectsSeed(
        int targetCount, int sourceCount, int expectedMin, int expectedMax)
    {
        var targets = Enumerable.Range(1, targetCount)
            .Select(i => new PhotoSlot($"slot{i}", Path.Combine(Images, $"{100000000000 + i}.png"), [], DateTime.UtcNow, 10))
            .ToList();
        var sources = Enumerable.Range(1, sourceCount)
            .Select(i => Path.Combine(_root, $"disk_{i}.png"))
            .ToList();

        var runA = BatchDiskMatcher.Pair(targets, sources, BatchFillMode.RepeatRandomBalanced, randomSeed: 42);
        var runB = BatchDiskMatcher.Pair(targets, sources, BatchFillMode.RepeatRandomBalanced, randomSeed: 42);
        var runC = BatchDiskMatcher.Pair(targets, sources, BatchFillMode.RepeatRandomBalanced, randomSeed: 99);

        Assert.Equal(targetCount, runA.Count);
        Assert.Equal(runA, runB);
        Assert.NotEqual(runA.Select(p => p.SourceImagePath), runC.Select(p => p.SourceImagePath));

        var counts = runA.GroupBy(p => p.SourceImagePath).Select(g => g.Count()).ToList();
        Assert.Equal(sourceCount, counts.Count);
        Assert.All(counts, c => Assert.InRange(c, expectedMin, expectedMax));
    }

    [Fact]
    public void Pair_RepeatModes_WhenMoreSourcesThanTargets_UseFirstN()
    {
        var targets = Enumerable.Range(1, 3)
            .Select(i => new PhotoSlot($"slot{i}", Path.Combine(Images, $"{100000000000 + i}.png"), [], DateTime.UtcNow, 10))
            .ToList();
        var sources = Enumerable.Range(1, 10)
            .Select(i => Path.Combine(_root, $"disk_{i}.png"))
            .ToList();

        foreach (var mode in new[] { BatchFillMode.FirstN, BatchFillMode.RepeatRoundRobin, BatchFillMode.RepeatRandomBalanced })
        {
            var pairs = BatchDiskMatcher.Pair(targets, sources, mode, randomSeed: 7);
            Assert.Equal(3, pairs.Count);
            Assert.Equal(sources.Take(3), pairs.Select(p => p.SourceImagePath));
        }
    }

    [Fact]
    public void CompareNaturalNames_OrdersNumericRunsAndLeadingZerosDeterministically()
    {
        var input = new[] { "img10.png", "img2.png", "img02.png", "img1.png", "IMG20.png" };
        var sorted = input.OrderBy(s => s, Comparer<string>.Create(BatchDiskMatcher.CompareNaturalNames)).ToArray();
        Assert.Equal(["img1.png", "img2.png", "img02.png", "img10.png", "IMG20.png"], sorted);
    }

    [Fact]
    public async Task DiskBatchApply_ReplacesOnlyPairedFirstNScreensPreservesAlphaAndLeavesRestUntouched()
    {
        var names = new[] { "111111111111.png", "222222222222.png", "333333333333.png" };
        var originals = new List<byte[]>();
        var seed = Path.Combine(_root, "seed.png");

        for (var i = 0; i < names.Length; i++)
        {
            var alpha = i == 1;
            ImageFixture.Save(seed, 160, 90, Color.FromArgb(alpha ? 180 : 255, 20 + i * 30, 40, 80));
            var original = (await _optimizer.OptimizeAsync(seed, new ImageOptimizationOptions(PreserveAlpha: alpha))).PngBytes;
            await File.WriteAllBytesAsync(Path.Combine(Images, names[i]), original);
            originals.Add(original);
        }

        var diskDir = Path.Combine(_root, "DiskSources");
        Directory.CreateDirectory(diskDir);
        var src1 = Path.Combine(diskDir, "1_new.png");
        var src2 = Path.Combine(diskDir, "2_new.png");
        ImageFixture.Save(src1, 800, 800, Color.Crimson);
        ImageFixture.Save(src2, 640, 360, Color.Gold);

        var targets = names.Select(n =>
        {
            var p = Path.Combine(Images, n);
            return new PhotoSlot(Path.GetFileNameWithoutExtension(n), p, [p], DateTime.UtcNow, new FileInfo(p).Length);
        }).ToList();

        var pairs = BatchDiskMatcher.PairFirstN(targets, BatchDiskMatcher.CollectImages([diskDir]));
        Assert.Equal(2, pairs.Count);

        var backupService = new BackupService(Backups);
        using var batch = new BatchScreenService(new ProcessGuardService(() => []), backupService, _optimizer);

        var items = pairs.Select(p => new BatchScreenItem(p.TargetSlot.DisplayName, p.SourceImagePath)).ToList();
        var options = new ImageOptimizationOptions(ResolutionPreset.FullHd16x9, ImageFitMode.PadLetterbox);
        var result = await batch.ApplyAsync(Images, items, options);

        Assert.True(result.Status.IsSuccess, result.Status.ErrorDetail);
        Assert.Equal(2, result.ChangedCount);
        Assert.False(DefaultScreenFiles.HasAlphaChannel(Path.Combine(Images, names[0])));
        Assert.True(DefaultScreenFiles.HasAlphaChannel(Path.Combine(Images, names[1])));
        Assert.NotEqual(originals[0], await File.ReadAllBytesAsync(Path.Combine(Images, names[0])));
        Assert.NotEqual(originals[1], await File.ReadAllBytesAsync(Path.Combine(Images, names[1])));
        Assert.Equal(originals[2], await File.ReadAllBytesAsync(Path.Combine(Images, names[2])));
        Assert.Equal(2, (await backupService.GetBackupsAsync()).Count);
    }

    [Fact]
    public async Task DiskBatchApply_BlocksWhenGameIsRunning()
    {
        var targetPath = Path.Combine(Images, "111111111111.png");
        var srcPath = Path.Combine(_root, "source.png");
        ImageFixture.Save(srcPath, 100, 100, Color.Teal);
        var original = (await _optimizer.OptimizeAsync(srcPath, new ImageOptimizationOptions())).PngBytes;
        await File.WriteAllBytesAsync(targetPath, original);

        var backupService = new BackupService(Backups);
        using var batch = new BatchScreenService(new ProcessGuardService(() => ["ONCE_HUMAN"]), backupService, _optimizer);

        var result = await batch.ApplyAsync(Images, [new BatchScreenItem("111111111111.png", srcPath)]);
        Assert.False(result.Status.IsSuccess);
        Assert.Equal(OperationErrorCode.GameIsRunning, result.Status.ErrorCode);
        Assert.Equal(original, await File.ReadAllBytesAsync(targetPath));
        Assert.Empty(await backupService.GetBackupsAsync());
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
