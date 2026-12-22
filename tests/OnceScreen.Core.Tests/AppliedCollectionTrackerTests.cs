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

public sealed class AppliedCollectionTrackerTests : IDisposable
{
    private const string A = "123456789012.png";
    private const string B = "987654321098.png";
    private const string C = "555555555555.png";
    private const string D = "111111111111.png";
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "OnceScreenApplied_" + Guid.NewGuid().ToString("N"));
    private string RegistryPath => Path.Combine(_temp, "local", "tracking.json");
    private AppliedCollectionTracker Tracker => new(RegistryPath);

    [Fact]
    public async Task DetectDifferences_ReadOnlyAndPersistedAcrossInstances()
    {
        var folder = CreateFolder("game-one");
        var packId = Guid.NewGuid();
        var a = SaveScreen(folder, A, Color.Blue);
        var b = SaveScreen(folder, B, Color.Blue);
        var c = SaveScreen(folder, C, Color.Blue);
        var d = SaveScreen(folder, D, Color.Blue);
        await Tracker.RecordAsync(folder, packId, [a, b, c, d]);
        Assert.Empty(await Tracker.DetectDifferencesAsync(folder));

        // Simulate game updating only some previously applied files, deleting one,
        // and replacing another with an incompatible asset.
        _ = SaveScreen(folder, A, Color.Red);
        File.Delete(Path.Combine(folder, B));
        ImageFixture.Save(Path.Combine(folder, C), 32, 24, Color.Black);
        var originals = Directory.GetFiles(folder).ToDictionary(p => Path.GetFileName(p)!, Hash);
        var differences = await Tracker.DetectDifferencesAsync(folder);
        Assert.Equal(3, differences.Count);
        Assert.All(differences, x => Assert.Equal(packId, x.Expectation.PackId));
        Assert.Contains(differences, x => x.Expectation.FileName == A && x.State == BatchScreenState.Changed);
        Assert.Contains(differences, x => x.Expectation.FileName == B && x.State == BatchScreenState.Missing);
        Assert.Contains(differences, x => x.Expectation.FileName == C && x.State == BatchScreenState.Invalid);
        Assert.DoesNotContain(differences, x => x.Expectation.FileName == D);
        Assert.Equal(originals, Directory.GetFiles(folder).ToDictionary(p => Path.GetFileName(p)!, Hash));
        Assert.Equal(4, (await Tracker.GetAsync(folder)).Count);
    }

    [Fact]
    public async Task ApplyingAnotherPack_ReplacesOnlyOverlappingSlotInThisInstallation()
    {
        var first = CreateFolder("first");
        var second = CreateFolder("second");
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var a = SaveScreen(first, A, Color.Blue);
        var b = SaveScreen(first, B, Color.Red);
        var other = SaveScreen(second, A, Color.White);
        await Tracker.RecordAsync(first + Path.DirectorySeparatorChar, firstId, [a, b]);
        await Tracker.RecordAsync(second, firstId, [other]);
        var replacement = SaveScreen(first, A, Color.Green);
        await Tracker.RecordAsync(first, secondId, [replacement]);

        var entries = await Tracker.GetAsync(first.ToUpperInvariant());
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.FileName == A && e.PackId == secondId && e.Sha256 == replacement.Sha256);
        Assert.Contains(entries, e => e.FileName == B && e.PackId == firstId && e.Sha256 == b.Sha256);
        var isolated = Assert.Single(await Tracker.GetAsync(second));
        Assert.Equal(firstId, isolated.PackId);
        Assert.Equal(other.Sha256, isolated.Sha256);
        Assert.Empty(await Tracker.DetectDifferencesAsync(first));
        Assert.Empty(await Tracker.DetectDifferencesAsync(second));
    }

    [Fact]
    public async Task IntentionalRestore_ForgetsOnlyRequestedFolderAndScreen()
    {
        var first = CreateFolder("first");
        var second = CreateFolder("second");
        var id = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        await Tracker.RecordAsync(first, id, [SaveScreen(first, A, Color.Blue), SaveScreen(first, B, Color.Blue)]);
        await Tracker.RecordAsync(second, id, [SaveScreen(second, A, Color.Blue)]);
        await Tracker.RecordAsync(second, secondId, [SaveScreen(second, B, Color.Green)]);
        await Tracker.ForgetAsync(first, A.ToUpperInvariant());
        Assert.Equal(B, Assert.Single(await Tracker.GetAsync(first)).FileName);
        Assert.Equal(2, (await Tracker.GetAsync(second)).Count);
        await Tracker.ForgetAsync(first);
        Assert.Empty(await Tracker.GetAsync(first));
        await Tracker.ForgetPackAsync(id);
        var unaffected = Assert.Single(await Tracker.GetAsync(second));
        Assert.Equal(secondId, unaffected.PackId);
        Assert.Equal(B, unaffected.FileName);
    }

    [Fact]
    public async Task CollectionMemberDeletion_ForgetsOnlySelectedMembersOfThatPack()
    {
        var first = CreateFolder("first");
        var second = CreateFolder("second");
        var id = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        await Tracker.RecordAsync(first, id, [SaveScreen(first, A, Color.Blue),
            SaveScreen(first, B, Color.Blue), SaveScreen(first, C, Color.Green)]);
        await Tracker.RecordAsync(second, id, [SaveScreen(second, B, Color.Blue),
            SaveScreen(second, C, Color.Green)]);
        await Tracker.RecordAsync(second, otherId, [SaveScreen(second, A, Color.Red)]);
        var unchanged = Directory.GetFiles(first).Concat(Directory.GetFiles(second)).ToDictionary(x => x, Hash);
        var before = File.ReadAllBytes(RegistryPath);

        await Assert.ThrowsAsync<InvalidDataException>(() => Tracker.ForgetPackScreensAsync(id, [A, "../outside.png"]));
        await Assert.ThrowsAsync<InvalidDataException>(() => Tracker.ForgetPackScreensAsync(id, [A, A.ToUpperInvariant()]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Tracker.ForgetPackScreensAsync(id, [A, B], new CancellationToken(canceled: true)));
        Assert.Equal(before, File.ReadAllBytes(RegistryPath));

        await Tracker.ForgetPackScreensAsync(id, [A.ToUpperInvariant(), B]);
        var firstRemaining = Assert.Single(await Tracker.GetAsync(first));
        Assert.Equal(C, firstRemaining.FileName);
        var secondRemaining = await Tracker.GetAsync(second);
        Assert.Equal(2, secondRemaining.Count);
        Assert.Contains(secondRemaining, x => x.PackId == otherId && x.FileName == A);
        Assert.Contains(secondRemaining, x => x.PackId == id && x.FileName == C);
        Assert.Equal(unchanged, Directory.GetFiles(first).Concat(Directory.GetFiles(second)).ToDictionary(x => x, Hash));
    }

    [Fact]
    public async Task ARemovedGameCacheRemainsTrackedAsMissing()
    {
        var folder = CreateFolder("first");
        await Tracker.RecordAsync(folder, Guid.NewGuid(), [SaveScreen(folder, A, Color.Blue)]);
        var moved = Path.Combine(Path.GetDirectoryName(folder)!, "moved-images");
        Directory.Move(folder, moved);
        var difference = Assert.Single(await Tracker.DetectDifferencesAsync(folder));
        Assert.Equal(BatchScreenState.Missing, difference.State);
        Assert.False(Directory.Exists(folder));
        Assert.Single(await Tracker.GetAsync(folder));
    }

    [Fact]
    public async Task RejectInvalidOrDuplicateInputWithoutChangingPriorRegistry()
    {
        var folder = CreateFolder("first");
        var id = Guid.NewGuid();
        var a = SaveScreen(folder, A, Color.Blue);
        await Tracker.RecordAsync(folder, id, [a]);
        var before = File.ReadAllBytes(RegistryPath);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Tracker.RecordAsync(folder, id, [a with { SlotFileName = "../secret.png" }]));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Tracker.RecordAsync(folder, id, [a with { Sha256 = "wrong" }]));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Tracker.RecordAsync(folder, id, [a, a with { SlotFileName = A.ToUpperInvariant() }]));
        await Assert.ThrowsAsync<InvalidDataException>(() => Tracker.RecordAsync("images", id, [a]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Tracker.RecordAsync(folder, id, [a], new CancellationToken(canceled: true)));
        Assert.Equal(before, File.ReadAllBytes(RegistryPath));
    }

    [Fact]
    public async Task CorruptRegistryIsNotSilentlyOverwritten()
    {
        var folder = CreateFolder("first");
        var a = SaveScreen(folder, A, Color.Blue);
        Directory.CreateDirectory(Path.GetDirectoryName(RegistryPath)!);
        await File.WriteAllTextAsync(RegistryPath, """{"version":99,"entries":[]}""");
        await Assert.ThrowsAsync<InvalidDataException>(() => Tracker.RecordAsync(folder, Guid.NewGuid(), [a]));
        Assert.Contains("99", await File.ReadAllTextAsync(RegistryPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(RegistryPath)!, "*.tmp"));
    }

    [Fact]
    public async Task MultipleInstances_DoNotLoseConcurrentUpdates()
    {
        var folder = CreateFolder("first");
        var a = SaveScreen(folder, A, Color.Blue);
        var b = SaveScreen(folder, B, Color.Red);
        var first = Tracker;
        var second = Tracker;
        await Task.WhenAll(first.RecordAsync(folder, Guid.NewGuid(), [a]),
            second.RecordAsync(folder, Guid.NewGuid(), [b]));
        Assert.Equal(2, (await Tracker.GetAsync(folder)).Count);
    }

    private string CreateFolder(string name)
    {
        var folder = Path.Combine(_temp, name, "Documents", "res", "gaia", "images");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static CollectionScreen SaveScreen(string folder, string name, Color color)
    {
        var path = Path.Combine(folder, name);
        ImageFixture.Save(path, 1920, 1080, color);
        return new CollectionScreen(name, Hash(path), new FileInfo(path).Length);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    public void Dispose()
    {
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, recursive: true);
    }
}
