// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Drawing;
using System.Security.Cryptography;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;
using Xunit;

namespace OnceScreen.Core.Tests;

public sealed class BatchScreenTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"OnceScreenBatch_{Guid.NewGuid():N}");
    private readonly ImageOptimizerService _optimizer = new();
    private const string First = "123456789012.png";
    private const string Second = "223456789012.png";
    private string Images => Path.Combine(_root, "Game", "Documents", "res", "gaia", "images");
    private string Album => Path.Combine(_root, "Game", "Documents", "res", "photo_local");
    private string BackupRoot => Path.Combine(_root, "Backups");

    public BatchScreenTests() => Directory.CreateDirectory(Images);

    [Fact]
    public async Task PreparedBatchAppliesExactBytesDetectsResetAndRestoresEarliestBackups()
    {
        var backups = new BackupService(BackupRoot);
        using var batch = new BatchScreenService(Closed(), backups, _optimizer);
        var (items, originals) = await FixtureAsync();
        Assert.All(await batch.InspectAsync(Images, items), s => Assert.Equal(BatchScreenState.Changed, s.State));

        var result = await batch.ApplyAsync(Images, items);
        Assert.True(result.Status.IsSuccess, result.Status.ErrorDetail);
        Assert.Equal(2, result.ChangedCount);
        Assert.All(await batch.InspectAsync(Images, items), s => Assert.Equal(BatchScreenState.Applied, s.State));
        foreach (var item in items)
            Assert.Equal(await File.ReadAllBytesAsync(item.SourceImagePath), await File.ReadAllBytesAsync(Path.Combine(Images, item.FileName)));
        var list = await backups.GetBackupsAsync();
        Assert.Equal(2, list.Count);
        Assert.All(list, b => Assert.NotNull(Assert.Single(b.Files).Sha256));

        var unchanged = await batch.ApplyAsync(Images, items);
        Assert.True(unchanged.Status.IsSuccess);
        Assert.Equal(0, unchanged.ChangedCount);
        Assert.Equal(2, (await backups.GetBackupsAsync()).Count);

        // A simulated game update resets only one synthetic screen.
        await File.WriteAllBytesAsync(Path.Combine(Images, First), originals[0]);
        var statuses = await batch.InspectAsync(Images, items);
        Assert.Equal(BatchScreenState.Changed, statuses[0].State);
        Assert.Equal(BatchScreenState.Applied, statuses[1].State);
        Assert.Equal(originals[0], await File.ReadAllBytesAsync(Path.Combine(Images, First)));
        var reapply = await batch.ApplyAsync(Images, items);
        Assert.True(reapply.Status.IsSuccess, reapply.Status.ErrorDetail);
        Assert.Equal(1, reapply.ChangedCount);
        Assert.Equal(3, (await backups.GetBackupsAsync()).Count);

        Assert.All(await batch.InspectOriginalsAsync(Images), s => Assert.Equal(BatchScreenState.Changed, s.State));
        var restore = await batch.RestoreOriginalsAsync(Images);
        Assert.True(restore.Status.IsSuccess, restore.Status.ErrorDetail);
        Assert.Equal(2, restore.ChangedCount);
        Assert.Equal(originals[0], await File.ReadAllBytesAsync(Path.Combine(Images, First)));
        Assert.Equal(originals[1], await File.ReadAllBytesAsync(Path.Combine(Images, Second)));
        Assert.All(await batch.InspectOriginalsAsync(Images), s => Assert.Equal(BatchScreenState.Applied, s.State));
        Assert.Empty(Directory.GetFiles(Images, ".oncescreen-*"));
    }

    [Fact]
    public async Task BatchRejectsAllIfAnyTargetOrDigestIsInvalid()
    {
        var backups = new BackupService(BackupRoot);
        using var batch = new BatchScreenService(Closed(), backups, _optimizer);
        var (items, originals) = await FixtureAsync();
        var invalids = new BatchScreenItem[]
        {
            items[1] with { FileName = @"..\223456789012.png" },
            items[1] with { FileName = First },
            items[1] with { FileName = "323456789012.png" },
            items[1] with { ExpectedSha256 = new string('0', 64) },
            items[1] with { SourceImagePath = items[0].SourceImagePath, ExpectedSha256 = items[0].ExpectedSha256 }
        };
        foreach (var bad in invalids)
        {
            var result = await batch.ApplyAsync(Images, [items[0], bad]);
            Assert.False(result.Status.IsSuccess);
            Assert.Equal(originals[0], await File.ReadAllBytesAsync(Path.Combine(Images, First)));
            Assert.Equal(originals[1], await File.ReadAllBytesAsync(Path.Combine(Images, Second)));
        }
        Assert.Empty(await backups.GetBackupsAsync());
    }

    [Fact]
    public async Task BatchFailureAfterFirstReplaceRollsBackAndKeepsDurableBackups()
    {
        var backups = new BackupService(BackupRoot);
        var (items, originals) = await FixtureAsync();
        int calls = 0;
        using var batch = new BatchScreenService(Closed(), backups, _optimizer, (source, target, rollback) =>
        {
            if (++calls == 2) throw new IOException("Synthetic failure after one replacement.");
            File.Replace(source, target, rollback);
        });
        var result = await batch.ApplyAsync(Images, items);
        Assert.Equal(2, calls);
        Assert.False(result.Status.IsSuccess);
        Assert.False(result.RollbackFailed);
        Assert.Equal(originals[0], await File.ReadAllBytesAsync(Path.Combine(Images, First)));
        Assert.Equal(originals[1], await File.ReadAllBytesAsync(Path.Combine(Images, Second)));
        Assert.Equal(2, (await backups.GetBackupsAsync()).Count);
        Assert.Empty(Directory.GetFiles(Images, ".oncescreen-*"));
    }

    [Fact]
    public async Task CancellationDuringCommitRollsBackAlreadyWrittenFile()
    {
        var backups = new BackupService(BackupRoot);
        var (items, originals) = await FixtureAsync();
        using var cancellation = new CancellationTokenSource();
        using var batch = new BatchScreenService(Closed(), backups, _optimizer, (source, target, rollback) =>
        {
            File.Replace(source, target, rollback);
            cancellation.Cancel();
        });
        var result = await batch.ApplyAsync(Images, items, cancellationToken: cancellation.Token);
        Assert.False(result.Status.IsSuccess);
        Assert.False(result.RollbackFailed);
        Assert.Equal(originals[0], await File.ReadAllBytesAsync(Path.Combine(Images, First)));
        Assert.Equal(originals[1], await File.ReadAllBytesAsync(Path.Combine(Images, Second)));
    }

    [Fact]
    public async Task GameStartDuringBatchStopsFurtherWritesAndPreservesRecovery()
    {
        var backups = new BackupService(BackupRoot);
        var (items, originals) = await FixtureAsync();
        bool running = true;
        var guard = new ProcessGuardService(() => running ? ["ONCE_HUMAN"] : []);
        using var batch = new BatchScreenService(guard, backups, _optimizer, (source, target, rollback) =>
        {
            File.Replace(source, target, rollback);
            running = true;
        });
        Assert.Equal(OperationErrorCode.GameIsRunning, (await batch.ApplyAsync(Images, items)).Status.ErrorCode);
        Assert.Empty(await backups.GetBackupsAsync());
        running = false;
        var result = await batch.ApplyAsync(Images, items);
        Assert.Equal(OperationErrorCode.GameIsRunning, result.Status.ErrorCode);
        Assert.True(result.RollbackFailed);
        Assert.Equal(await File.ReadAllBytesAsync(items[0].SourceImagePath), await File.ReadAllBytesAsync(Path.Combine(Images, First)));
        Assert.Equal(originals[1], await File.ReadAllBytesAsync(Path.Combine(Images, Second)));
        Assert.Equal(2, (await backups.GetBackupsAsync()).Count);
        running = false;
        using var recovery = new BatchScreenService(guard, backups, _optimizer);
        var restored = await recovery.RestoreOriginalsAsync(Images);
        Assert.True(restored.Status.IsSuccess, restored.Status.ErrorDetail);
        Assert.Equal(originals[0], await File.ReadAllBytesAsync(Path.Combine(Images, First)));
    }

    [Fact]
    public async Task EarliestAlbumBackupRestoresAllMembersAndSkipsOtherInstallation()
    {
        var backups = new BackupService(BackupRoot);
        using var batch = new BatchScreenService(Closed(), backups, _optimizer);
        Directory.CreateDirectory(Album);
        var main = Path.Combine(Album, "photo1.png");
        var thumb = Path.Combine(Album, "photo1_low.png");
        ImageFixture.Save(main, 640, 480, Color.Green);
        ImageFixture.Save(thumb, 160, 120, Color.Blue);
        var originalMain = await File.ReadAllBytesAsync(main);
        var originalThumb = await File.ReadAllBytesAsync(thumb);
        var slot = Assert.Single(await new PhotoSlotService().ScanSlotsAsync(Album));
        await backups.CreateBackupAsync(slot, Album);
        ImageFixture.Save(main, 640, 480, Color.Red);
        ImageFixture.Save(thumb, 160, 120, Color.Orange);
        var current = Assert.Single(await new PhotoSlotService().ScanSlotsAsync(Album));
        await backups.CreateBackupAsync(current, Album);
        ImageFixture.Save(main, 640, 480, Color.Black);
        ImageFixture.Save(thumb, 160, 120, Color.White);
        var other = Path.Combine(_root, "Other", "Documents", "res", "photo_local");
        Directory.CreateDirectory(other);
        var o = Path.Combine(other, "photo1.png");
        ImageFixture.Save(o, 320, 160, Color.Gold);
        var otherSlot = Assert.Single(await new PhotoSlotService().ScanSlotsAsync(other));
        await backups.CreateBackupAsync(otherSlot, other);
        ImageFixture.Save(o, 320, 160, Color.Purple);
        var otherCurrent = await File.ReadAllBytesAsync(o);

        var restore = await batch.RestoreOriginalsAsync(Album);
        Assert.True(restore.Status.IsSuccess, restore.Status.ErrorDetail);
        Assert.Equal(1, restore.ChangedCount);
        Assert.Equal(originalMain, await File.ReadAllBytesAsync(main));
        Assert.Equal(originalThumb, await File.ReadAllBytesAsync(thumb));
        Assert.Equal(otherCurrent, await File.ReadAllBytesAsync(o));
    }

    [Fact]
    public async Task ChangedBackupDigestBlocksEntireRestoreAndSingleRestore()
    {
        var backups = new BackupService(BackupRoot);
        using var batch = new BatchScreenService(Closed(), backups, _optimizer);
        var (items, _) = await FixtureAsync();
        Assert.True((await batch.ApplyAsync(Images, items)).Status.IsSuccess);
        var victim = (await backups.GetBackupsAsync()).Single(b => b.SlotDisplayName == First);
        var copy = Path.Combine(victim.BackupDirectory, Assert.Single(victim.Files).BackupFileName);
        // Keep valid PNG data but deliberately substitute different bytes.
        File.Copy(items[0].SourceImagePath, copy, true);
        var inspect = await batch.InspectOriginalsAsync(Images);
        Assert.Contains(inspect, s => s.FileName == First && s.State == BatchScreenState.Invalid);
        var result = await batch.RestoreOriginalsAsync(Images);
        Assert.False(result.Status.IsSuccess);
        var single = await new ScreenReplacerService(Closed(), backups, _optimizer).RestoreBackupGuardedAsync(victim);
        Assert.False(single.IsSuccess);
        foreach (var item in items)
            Assert.Equal(await File.ReadAllBytesAsync(item.SourceImagePath), await File.ReadAllBytesAsync(Path.Combine(Images, item.FileName)));
    }

    [Fact]
    public async Task ForgedBackupPathsCannotReadOverwriteOrDeleteOutsideBackupRoot()
    {
        var backups = new BackupService(BackupRoot);
        var (items, originals) = await FixtureAsync();
        var slot = (await new PhotoSlotService().ScanSlotsAsync(Images)).Single(s => s.DisplayName == First);
        var backup = await backups.CreateBackupAsync(slot, Images);
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        var sentinel = Path.Combine(outside, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "keep");
        var forged = backup with { BackupDirectory = outside, BackupId = "outside" };
        await Assert.ThrowsAsync<IOException>(() => backups.DeleteBackupAsync(forged));
        await Assert.ThrowsAsync<IOException>(() => backups.RestoreBackupAsync(forged));
        Assert.Equal("keep", await File.ReadAllTextAsync(sentinel));

        var traversal = backup with { Files = [new BackupFileItem(@"..\223456789012.png", backup.Files[0].BackupFileName)] };
        await Assert.ThrowsAsync<IOException>(() => backups.RestoreBackupAsync(traversal));
        Assert.Equal(originals[1], await File.ReadAllBytesAsync(Path.Combine(Images, Second)));
        Assert.True(File.Exists(items[0].SourceImagePath));
    }

    private async Task<(BatchScreenItem[] Items, byte[][] Originals)> FixtureAsync()
    {
        var small = Path.Combine(_root, "fixture.png");
        var items = new List<BatchScreenItem>();
        var originals = new List<byte[]>();
        for (int i = 0; i < 2; i++)
        {
            var name = i == 0 ? First : Second;
            var alpha = i == 1;
            ImageFixture.Save(small, 100, 100, Color.FromArgb(alpha ? 130 : 255, 40, 100, 30));
            var original = (await _optimizer.OptimizeAsync(small, new ImageOptimizationOptions(PreserveAlpha: alpha))).PngBytes;
            await File.WriteAllBytesAsync(Path.Combine(Images, name), original);
            originals.Add(original);
            ImageFixture.Save(small, 100, 100, Color.FromArgb(alpha ? 110 : 255, 150, 25, 50));
            var replacement = (await _optimizer.OptimizeAsync(small, new ImageOptimizationOptions(PreserveAlpha: alpha))).PngBytes;
            var source = Path.Combine(_root, $"prepared-{i}.png");
            await File.WriteAllBytesAsync(source, replacement);
            items.Add(new BatchScreenItem(name, source, Convert.ToHexString(SHA256.HashData(replacement))));
        }
        return (items.ToArray(), originals.ToArray());
    }

    private static ProcessGuardService Closed() => new(() => []);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
