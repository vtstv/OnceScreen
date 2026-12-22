// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Drawing;
using System.Text.Json;
using OnceScreen.Core.Models;
using OnceScreen.Core.Serialization;
using OnceScreen.Core.Services;
using Xunit;

namespace OnceScreen.Core.Tests;

public sealed class SelectedBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"OnceScreenSelected_{Guid.NewGuid():N}");
    private readonly ImageOptimizerService _optimizer = new();
    private const string First = "123456789012.png";
    private const string Second = "223456789012.png";
    private string Images => Path.Combine(_root, "Game", "Documents", "res", "gaia", "images");
    private string Other => Path.Combine(_root, "Other", "Documents", "res", "gaia", "images");
    private string BackupRoot => Path.Combine(_root, "Backups");

    public SelectedBackupTests()
    {
        Directory.CreateDirectory(Images);
        Directory.CreateDirectory(Other);
    }

    [Fact]
    public async Task SelectedRestoreUsesExactRevisionsAndLeavesUnselectedTargetsAlone()
    {
        var backups = new BackupService(BackupRoot);
        using var batch = new BatchScreenService(Closed(), backups, _optimizer);
        var original = await SaveAsync(Images, First, Color.Blue);
        var earliest = await BackupAsync(backups, Images, First);
        var wanted = await SaveAsync(Images, First, Color.Green);
        var selected = await BackupAsync(backups, Images, First);
        var current = await SaveAsync(Images, First, Color.Red);
        var unrelated = await SaveAsync(Images, Second, Color.Gold);
        _ = await BackupAsync(backups, Images, Second);
        var otherCurrent = await SaveAsync(Other, First, Color.Orange);
        var otherBackup = await BackupAsync(backups, Other, First);

        var conflict = await batch.InspectSelectedAsync(Images, [earliest, selected]);
        Assert.Equal(OperationErrorCode.ConflictingBackups, conflict.Status.ErrorCode);
        var mixed = await batch.RestoreSelectedAsync(Images, [selected, otherBackup]);
        Assert.Equal(OperationErrorCode.BackupScopeMismatch, mixed.Status.ErrorCode);
        Assert.Equal(current, await ReadAsync(Images, First));
        Assert.Equal(unrelated, await ReadAsync(Images, Second));
        Assert.Equal(otherCurrent, await ReadAsync(Other, First));

        var preflight = await batch.InspectSelectedAsync(Images, [selected]);
        Assert.True(preflight.Status.IsSuccess, preflight.Status.ErrorDetail);
        Assert.Equal(1, preflight.ChangedCount);
        Assert.Equal(current, await ReadAsync(Images, First)); // preflight read-only
        var restored = await batch.RestoreSelectedAsync(Images, [selected]);
        Assert.True(restored.Status.IsSuccess, restored.Status.ErrorDetail);
        Assert.Equal(1, restored.ChangedCount);
        Assert.Equal(wanted, await ReadAsync(Images, First));
        Assert.NotEqual(original, await ReadAsync(Images, First));
        Assert.Equal(unrelated, await ReadAsync(Images, Second));
        Assert.Equal(otherCurrent, await ReadAsync(Other, First));
        Assert.Equal(5, (await backups.GetBackupsAsync()).Count); // 4 prior revisions, 1 undo
        Assert.Equal(0, (await batch.InspectSelectedAsync(Images, [selected])).ChangedCount);
    }

    [Fact]
    public async Task SelectedRestoreRejectsManifestRevisionChangedAfterPreflight()
    {
        var backups = new BackupService(BackupRoot);
        using var batch = new BatchScreenService(Closed(), backups, _optimizer);
        _ = await SaveAsync(Images, First, Color.Blue);
        var selected = await BackupAsync(backups, Images, First);
        var current = await SaveAsync(Images, First, Color.Red);
        Assert.True((await batch.InspectSelectedAsync(Images, [selected])).Status.IsSuccess);

        var modified = selected with { CreatedUtc = selected.CreatedUtc.AddSeconds(1) };
        await File.WriteAllTextAsync(Path.Combine(selected.BackupDirectory, "backup.manifest.json"),
            JsonSerializer.Serialize(modified, OnceScreenJsonContext.Default.BackupEntry));
        var result = await batch.RestoreSelectedAsync(Images, [selected]);
        Assert.Equal(OperationErrorCode.BackupNotFound, result.Status.ErrorCode);
        Assert.Equal(current, await ReadAsync(Images, First));
        Assert.Single(await backups.GetBackupsAsync());
    }

    [Fact]
    public async Task SelectedRestoreIsOneTransactionAndRollsBackOnSecondWriteFailure()
    {
        var backups = new BackupService(BackupRoot);
        _ = await SaveAsync(Images, First, Color.Blue);
        _ = await SaveAsync(Images, Second, Color.Green);
        var a = await BackupAsync(backups, Images, First);
        var b = await BackupAsync(backups, Images, Second);
        var beforeA = await SaveAsync(Images, First, Color.Red);
        var beforeB = await SaveAsync(Images, Second, Color.Gold);
        int calls = 0;
        using var batch = new BatchScreenService(Closed(), backups, _optimizer, (source, target, rollback) =>
        {
            if (++calls == 2) throw new IOException("Synthetic second write failure.");
            File.Replace(source, target, rollback);
        });
        var result = await batch.RestoreSelectedAsync(Images, [a, b]);
        Assert.False(result.Status.IsSuccess);
        Assert.False(result.RollbackFailed);
        Assert.Equal(2, calls);
        Assert.Equal(beforeA, await ReadAsync(Images, First));
        Assert.Equal(beforeB, await ReadAsync(Images, Second));
        Assert.Equal(4, (await backups.GetBackupsAsync()).Count); // both durable undo backups created first
        Assert.Empty(Directory.GetFiles(Images, ".oncescreen-*"));
    }

    [Fact]
    public async Task SelectedRestoreRejectedIfAnyBackupMissingOrGameRunning()
    {
        var backups = new BackupService(BackupRoot);
        _ = await SaveAsync(Images, First, Color.Blue);
        _ = await SaveAsync(Images, Second, Color.Green);
        var a = await BackupAsync(backups, Images, First);
        var b = await BackupAsync(backups, Images, Second);
        var beforeA = await SaveAsync(Images, First, Color.Red);
        var beforeB = await SaveAsync(Images, Second, Color.Gold);
        bool running = true;
        using var batch = new BatchScreenService(new ProcessGuardService(() => running ? ["ONCE_HUMAN"] : []),
            backups, _optimizer);
        Assert.Equal(OperationErrorCode.GameIsRunning, (await batch.RestoreSelectedAsync(Images, [a, b])).Status.ErrorCode);
        running = false;
        File.Delete(Path.Combine(b.BackupDirectory, Assert.Single(b.Files).BackupFileName));
        Assert.Equal(OperationErrorCode.BackupNotFound, (await batch.InspectSelectedAsync(Images, [a, b])).Status.ErrorCode);
        Assert.Equal(OperationErrorCode.BackupNotFound, (await batch.RestoreSelectedAsync(Images, [a, b])).Status.ErrorCode);
        Assert.Equal(beforeA, await ReadAsync(Images, First));
        Assert.Equal(beforeB, await ReadAsync(Images, Second));
        Assert.Equal(2, (await backups.GetBackupsAsync()).Count);
    }

    [Fact]
    public async Task DeleteRejectsOutdatedSnapshotAndCancellationWithoutChangingGameFiles()
    {
        var backups = new BackupService(BackupRoot);
        var gameBytes = await SaveAsync(Images, First, Color.Blue);
        var selected = await BackupAsync(backups, Images, First);
        await Assert.ThrowsAsync<IOException>(() => backups.DeleteBackupAsync(selected with { CreatedUtc = selected.CreatedUtc.AddSeconds(1) }));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => backups.DeleteBackupAsync(selected, cancel.Token));
        Assert.True(Directory.Exists(selected.BackupDirectory));
        Assert.Equal(gameBytes, await ReadAsync(Images, First));
        await backups.DeleteBackupAsync(selected);
        Assert.False(Directory.Exists(selected.BackupDirectory));
        Assert.Equal(gameBytes, await ReadAsync(Images, First));
    }

    private async Task<byte[]> SaveAsync(string folder, string name, Color color)
    {
        var image = Path.Combine(_root, "input.png");
        ImageFixture.Save(image, 120, 80, color);
        var result = await _optimizer.OptimizeAsync(image, new ImageOptimizationOptions());
        await File.WriteAllBytesAsync(Path.Combine(folder, name), result.PngBytes);
        return result.PngBytes;
    }

    private static Task<byte[]> ReadAsync(string folder, string name) =>
        File.ReadAllBytesAsync(Path.Combine(folder, name));

    private static async Task<BackupEntry> BackupAsync(BackupService backups, string folder, string name)
    {
        var slot = (await new PhotoSlotService().ScanSlotsAsync(folder)).Single(s => s.DisplayName == name);
        return await backups.CreateBackupAsync(slot, folder);
    }

    private static ProcessGuardService Closed() => new(() => []);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
