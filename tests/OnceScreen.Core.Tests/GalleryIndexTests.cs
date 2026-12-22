// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Models;
using OnceScreen.Core.Services;
using Xunit;

namespace OnceScreen.Core.Tests;

public sealed class GalleryIndexTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "OnceScreenGalleryTests_" + Guid.NewGuid().ToString("N"));
    private string Album => Path.Combine(_root, "photo_local");
    private string BackupRoot => Path.Combine(_root, "backups");

    private static async Task<PhotoSlot> CreateSlotAsync(string folder, string id, byte[] bytes, bool thumbnail = false)
    {
        Directory.CreateDirectory(folder);
        var primary = Path.Combine(folder, id + ".png");
        await File.WriteAllBytesAsync(primary, bytes);
        var paths = new List<string> { primary };
        if (thumbnail)
        {
            var thumb = Path.Combine(folder, id + "_thumb.png");
            await File.WriteAllBytesAsync(thumb, [7, 8, 9]);
            paths.Add(thumb);
        }
        return new PhotoSlot(id, primary, paths, DateTime.UtcNow, paths.Sum(p => new FileInfo(p).Length));
    }

    [Fact]
    public async Task OriginalModifiedAndUnverifiedAreIndependentOfPinAndBackupPresence()
    {
        var service = new BackupService(BackupRoot);
        var original = await CreateSlotAsync(Album, "original", [1, 2, 3]);
        var modified = await CreateSlotAsync(Album, "modified", [4, 5, 6], thumbnail: true);
        var unverified = await CreateSlotAsync(Album, "unknown", [7, 8, 9]);
        await service.CreateBackupAsync(original, Album);
        await service.CreateBackupAsync(modified, Album);
        // Same length, new bytes: timestamps and size alone do not prove equality.
        await File.WriteAllBytesAsync(modified.PrimaryFilePath, [9, 5, 6]);
        var states = await GalleryIndex.BuildAsync(Album, BackupRoot, [original, modified, unverified], await service.GetBackupsAsync());
        Assert.Equal(SlotModificationState.Original, states[0].Modification);
        Assert.Equal(SlotModificationState.Modified, states[1].Modification);
        Assert.Equal(SlotModificationState.Unknown, states[2].Modification);
        Assert.True(states[0].HasBackup);
        Assert.False(states[2].HasBackup);
        var pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { unverified.SlotId };
        Assert.Equal(unverified.SlotId, Assert.Single(GalleryIndex.FilterAndSort(states, pinned, null, GalleryFilter.Pinned, GallerySort.Newest)).Slot.SlotId);
        Assert.Equal(modified.SlotId, Assert.Single(GalleryIndex.FilterAndSort(states, pinned, null, GalleryFilter.Modified, GallerySort.Newest)).Slot.SlotId);
        Assert.Equal(3, GalleryIndex.FilterAndSort(states, pinned, null, GalleryFilter.OnceScreen, GallerySort.Newest).Count);

        await File.WriteAllBytesAsync(modified.PrimaryFilePath, [4, 5, 6]);
        // A modified thumbnail counts too, not just the largest image.
        await File.WriteAllBytesAsync(modified.RelatedFilePaths[1], [1, 2, 3]);
        Assert.Equal(SlotModificationState.Modified,
            Assert.Single(await GalleryIndex.BuildAsync(Album, BackupRoot, [modified], await service.GetBackupsAsync())).Modification);
        await File.WriteAllBytesAsync(modified.RelatedFilePaths[1], [7, 8, 9]);
        Assert.Equal(SlotModificationState.Original,
            Assert.Single(await GalleryIndex.BuildAsync(Album, BackupRoot, [modified], await service.GetBackupsAsync())).Modification);
    }

    [Fact]
    public async Task EarliestBackupIsUsedAndInvalidEarliestDoesNotFallBackToLaterVersion()
    {
        var service = new BackupService(BackupRoot);
        var slot = await CreateSlotAsync(Album, "picture", [1, 2, 3], thumbnail: true);
        var earlier = await service.CreateBackupAsync(slot, Album);
        await File.WriteAllBytesAsync(slot.PrimaryFilePath, [3, 2, 1]);
        await Task.Delay(25);
        var later = await service.CreateBackupAsync(slot, Album);
        Assert.Equal(SlotModificationState.Modified,
            Assert.Single(await GalleryIndex.BuildAsync(Album, BackupRoot, [slot], [later, earlier])).Modification);
        File.Delete(Path.Combine(earlier.BackupDirectory, earlier.Files[1].BackupFileName));
        Assert.Equal(SlotModificationState.Unknown,
            Assert.Single(await GalleryIndex.BuildAsync(Album, BackupRoot, [slot], [later, earlier])).Modification);
        var incomplete = earlier with { Files = [earlier.Files[0]] };
        Assert.Equal(SlotModificationState.Unknown,
            Assert.Single(await GalleryIndex.BuildAsync(Album, BackupRoot, [slot], [later, incomplete])).Modification);
    }

    [Fact]
    public async Task BackupOfSameSlotFromDifferentInstallationDoesNotAffectState()
    {
        var service = new BackupService(BackupRoot);
        var otherFolder = Path.Combine(_root, "other", "photo_local");
        var other = await CreateSlotAsync(otherFolder, "same", [1, 2, 3]);
        var entry = await service.CreateBackupAsync(other, otherFolder);
        var current = await CreateSlotAsync(Album, "same", [7, 8, 9]);
        var state = Assert.Single(await GalleryIndex.BuildAsync(Album, BackupRoot, [current], [entry]));
        Assert.False(state.HasBackup);
        Assert.Equal(SlotModificationState.Unknown, state.Modification);
    }

    [Fact]
    public async Task MalformedBackupPathsAndDuplicateFilesAreNotReadAsOriginals()
    {
        var service = new BackupService(BackupRoot);
        var slot = await CreateSlotAsync(Album, "pic", [1, 2, 3], thumbnail: true);
        var entry = await service.CreateBackupAsync(slot, Album);
        var invalidRoot = entry with { BackupDirectory = Album };
        var invalidFile = entry with { Files = [new BackupFileItem(entry.Files[0].OriginalFileName, "../pic.png"), entry.Files[1]] };
        var duplicate = entry with { Files = [entry.Files[0], entry.Files[0]] };
        foreach (var invalid in new[] { invalidRoot, invalidFile, duplicate })
            Assert.Equal(SlotModificationState.Unknown,
                Assert.Single(await GalleryIndex.BuildAsync(Album, BackupRoot, [slot], [invalid])).Modification);
    }

    [Fact]
    public async Task RecordedBackupDigestDetectsCorruptionEvenWhenCurrentAndBackupMatch()
    {
        var service = new BackupService(BackupRoot);
        var slot = await CreateSlotAsync(Album, "picture", [1, 2, 3]);
        var entry = await service.CreateBackupAsync(slot, Album);
        var item = Assert.Single(entry.Files);
        Assert.NotNull(item.Sha256);
        var legacy = entry with { Files = [item with { Sha256 = null }] };
        await File.WriteAllBytesAsync(slot.PrimaryFilePath, [9, 8, 7]);
        await File.WriteAllBytesAsync(Path.Combine(entry.BackupDirectory, item.BackupFileName), [9, 8, 7]);
        Assert.Equal(SlotModificationState.Unknown,
            Assert.Single(await GalleryIndex.BuildAsync(Album, BackupRoot, [slot], [entry])).Modification);
        // Legacy manifests can establish equality to their available bytes, never factory provenance.
        Assert.Equal(SlotModificationState.Original,
            Assert.Single(await GalleryIndex.BuildAsync(Album, BackupRoot, [slot], [legacy])).Modification);
    }

    [Fact]
    public void FilterAndSortNeverLimitsLargeGalleries()
    {
        var items = Enumerable.Range(0, 750).Select(i =>
        {
            var id = $"Photo{i:D4}";
            var slot = new PhotoSlot(id, id + ".png", [id + ".png"], DateTime.UnixEpoch.AddDays(i), i);
            return new GallerySlotState(slot, false, SlotModificationState.Unknown);
        }).ToList();
        var pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Photo0042" };
        Assert.Equal(750, GalleryIndex.FilterAndSort(items, pinned, null, GalleryFilter.All, GallerySort.Newest).Count);
        Assert.Equal("Photo0749", GalleryIndex.FilterAndSort(items, pinned, null, GalleryFilter.All, GallerySort.Newest)[0].Slot.SlotId);
        Assert.Equal("Photo0000", GalleryIndex.FilterAndSort(items, pinned, null, GalleryFilter.All, GallerySort.Oldest)[0].Slot.SlotId);
        Assert.Equal("Photo0000", GalleryIndex.FilterAndSort(items, pinned, null, GalleryFilter.All, GallerySort.NameAscending)[0].Slot.SlotId);
        Assert.Equal("Photo0749", GalleryIndex.FilterAndSort(items, pinned, null, GalleryFilter.All, GallerySort.NameDescending)[0].Slot.SlotId);
        Assert.Equal("Photo0749", GalleryIndex.FilterAndSort(items, pinned, null, GalleryFilter.All, GallerySort.Largest)[0].Slot.SlotId);
        Assert.Equal("Photo0000", GalleryIndex.FilterAndSort(items, pinned, null, GalleryFilter.All, GallerySort.Smallest)[0].Slot.SlotId);
        Assert.Equal("Photo0042", Assert.Single(GalleryIndex.FilterAndSort(items, pinned, "  PHOTO0042.png  ", GalleryFilter.All, GallerySort.NameAscending)).Slot.SlotId);
        Assert.Empty(GalleryIndex.FilterAndSort(items, pinned, "unmatched", GalleryFilter.All, GallerySort.Newest));
        Assert.Empty(GalleryIndex.FilterAndSort(items, pinned, "Photo0042", GalleryFilter.Modified, GallerySort.Newest));
        Assert.Equal("Photo0042", Assert.Single(GalleryIndex.FilterAndSort(items, pinned, null, GalleryFilter.Pinned, GallerySort.Newest)).Slot.SlotId);
    }

    [Fact]
    public async Task GalleryIndexHonorsCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GalleryIndex.BuildAsync(Album, BackupRoot, [], [], cts.Token));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
