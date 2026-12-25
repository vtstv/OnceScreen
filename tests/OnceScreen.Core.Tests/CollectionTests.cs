// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Buffers.Binary;
using System.Drawing;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;
using Xunit;

namespace OnceScreen.Core.Tests;

public sealed class CollectionTests : IDisposable
{
    private const string SlotA = "123456789012.png";
    private const string SlotB = "987654321098.png";
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "OnceScreenCollections_" + Guid.NewGuid().ToString("N"));
    private string Root => Path.Combine(_temp, "collections");
    private CollectionService Service => new(Root);

    public CollectionTests() => Directory.CreateDirectory(_temp);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedImage_ExportsImportsAndReproducesBytes(bool alpha)
    {
        var input = Path.Combine(_temp, "source.png");
        ImageFixture.Save(input, 32, 24, Color.FromArgb(alpha ? 120 : 255, 20, 42, 87));
        var prepared = (await new ImageOptimizerService().OptimizeAsync(input,
            new ImageOptimizationOptions(PreserveAlpha: alpha))).PngBytes;
        Assert.Equal(alpha ? 6 : 2, prepared[25]);
        var created = await Service.CreateAsync("  Winter  ");
        var saved = await Service.UpsertManyAsync(created.Id, new Dictionary<string, byte[]>
        {
            [SlotA] = prepared,
            [SlotB] = prepared
        });
        Assert.Equal("Winter", saved.Name);
        Assert.Equal(2, saved.Screens.Count);
        Assert.Equal(saved.Screens[0].Sha256, saved.Screens[1].Sha256);
        Assert.Single(Directory.GetFiles(Path.Combine(Root, saved.Id.ToString("N"), "images")));

        var path = Path.Combine(_temp, "winter.oncescreen");
        await Service.ExportAsync(saved.Id, path);
        using (var zip = ZipFile.OpenRead(path))
        {
            Assert.Equal(2, zip.Entries.Count);
            var expected = $"images/{saved.Screens[0].Sha256}.png";
            Assert.NotNull(zip.GetEntry(expected));
            using var manifest = new StreamReader(zip.GetEntry("manifest.json")!.Open());
            var metadata = await manifest.ReadToEndAsync();
            Assert.DoesNotContain(_temp, metadata);
            Assert.Contains(SlotA, metadata);
        }
        var originalArchive = await File.ReadAllBytesAsync(path);
        await Assert.ThrowsAsync<IOException>(() => Service.ExportAsync(saved.Id, path));
        Assert.Equal(originalArchive, await File.ReadAllBytesAsync(path));

        var another = new CollectionService(Path.Combine(_temp, "other-computer"));
        var imported = await another.ImportAsync(path);
        Assert.NotEqual(saved.Id, imported.Id);
        Assert.Equal(saved.Name, imported.Name);
        Assert.Equal(saved.Screens, imported.Screens);
        foreach (var screen in imported.Screens)
        {
            var image = await another.GetVerifiedImagePathAsync(imported.Id, screen.SlotFileName);
            Assert.Equal(prepared, await File.ReadAllBytesAsync(image));
        }
        Assert.Single(await another.ListAsync());
        // Re-import creates another local collection instead of overwriting either map.
        var importedAgain = await another.ImportAsync(path);
        Assert.NotEqual(imported.Id, importedAgain.Id);
        Assert.Equal(2, (await another.ListAsync()).Count);
    }

    [Fact]
    public async Task CollectionCrud_AndContentReferenceCleanup()
    {
        var created = await Service.CreateAsync("A");
        var png = CreatePng();
        await Service.UpsertManyAsync(created.Id, new Dictionary<string, byte[]> { [SlotA] = png, [SlotB] = png });
        var renamed = await Service.RenameAsync(created.Id, "B");
        Assert.Equal("B", renamed.Name);
        var shared = await Service.GetVerifiedImagePathAsync(created.Id, SlotA);
        await Service.RemoveScreenAsync(created.Id, SlotA);
        Assert.True(File.Exists(shared));
        await Service.RemoveScreenAsync(created.Id, SlotB);
        Assert.False(File.Exists(shared));
        Assert.Empty((await Service.LoadAsync(created.Id)).Screens);
        await Service.DeleteAsync(created.Id);
        Assert.Empty(await Service.ListAsync());
    }

    [Fact]
    public async Task RemoveSelected_ChangesOnlyRequestedMembersAndPreservesSharedImages()
    {
        const string slotC = "555555555555.png";
        var pack = await Service.CreateAsync("Subset");
        var common = CreatePng();
        var unique = CreatePng(firstFilter: 1);
        await Service.UpsertManyAsync(pack.Id, new Dictionary<string, byte[]>
        {
            [SlotA] = common, [SlotB] = unique, [slotC] = common
        });
        var sharedPath = await Service.GetVerifiedImagePathAsync(pack.Id, SlotA);
        var uniquePath = await Service.GetVerifiedImagePathAsync(pack.Id, SlotB);
        var original = await Service.LoadAsync(pack.Id);
        var manifestPath = Path.Combine(Root, pack.Id.ToString("N"), "manifest.json");
        var before = await File.ReadAllBytesAsync(manifestPath);

        // A stale or invalid member must not partially remove an otherwise valid selected row.
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.RemoveScreensAsync(pack.Id, [SlotA, "../escape.png"]));
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.RemoveScreensAsync(pack.Id, [SlotA, "111122223333.png"]));
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.RemoveScreensAsync(pack.Id, [SlotA, SlotA.ToUpperInvariant()]));
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.RemoveScreensAsync(pack.Id, []));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.RemoveScreensAsync(pack.Id, [SlotA, SlotB], new CancellationToken(canceled: true)));
        Assert.Equal(before, await File.ReadAllBytesAsync(manifestPath));
        Assert.Equal(original.Screens, (await Service.LoadAsync(pack.Id)).Screens);

        var remaining = await Service.RemoveScreensAsync(pack.Id, [SlotA.ToUpperInvariant(), SlotB]);
        Assert.Equal(slotC, Assert.Single(remaining.Screens).SlotFileName);
        Assert.True(File.Exists(sharedPath));
        Assert.False(File.Exists(uniquePath));
        Assert.Equal(common, await File.ReadAllBytesAsync(await Service.GetVerifiedImagePathAsync(pack.Id, slotC)));
        Assert.Empty((await Service.RemoveScreensAsync(pack.Id, [slotC])).Screens);
        Assert.False(File.Exists(sharedPath));
    }

    [Fact]
    public async Task BatchValidation_IsAtomicAndCancellationLeavesPreviousManifest()
    {
        var created = await Service.CreateAsync("Set");
        var valid = CreatePng();
        var original = await Service.UpsertAsync(created.Id, SlotA, valid);
        var different = CreatePng(firstFilter: 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.UpsertManyAsync(created.Id,
            new Dictionary<string, byte[]> { [SlotA] = different, [SlotB] = [1, 2, 3] }));
        Assert.Equal(original.Screens, (await Service.LoadAsync(created.Id)).Screens);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service.UpsertAsync(created.Id, SlotB, valid, cts.Token));
        Assert.Equal(original.Screens, (await Service.LoadAsync(created.Id)).Screens);
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.UpsertAsync(created.Id, "..\\malicious.png", valid));
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.UpsertManyAsync(created.Id,
            new Dictionary<string, byte[]> { [SlotA] = valid, [SlotA.ToUpperInvariant()] = valid }));
        Assert.Equal(original.Screens, (await Service.LoadAsync(created.Id)).Screens);
    }

    [Fact]
    public async Task BatchWriteFailure_LeavesManifestAndOldImagesIntact()
    {
        var created = await Service.CreateAsync("Set");
        var old = CreatePng();
        var original = await Service.UpsertAsync(created.Id, SlotA, old);
        var imageDirectory = Path.Combine(Root, created.Id.ToString("N"), "images");
        var next = CreatePng(firstFilter: 1);
        var last = CreatePng(firstFilter: 2);
        var nextPath = Path.Combine(imageDirectory, Convert.ToHexStringLower(SHA256.HashData(next)) + ".png");
        var lastPath = Path.Combine(imageDirectory, Convert.ToHexStringLower(SHA256.HashData(last)) + ".png");
        // Force the second final file move to fail, after the first image was written.
        Directory.CreateDirectory(lastPath);
        var ex = await Record.ExceptionAsync(() => Service.UpsertManyAsync(created.Id,
            new Dictionary<string, byte[]> { [SlotA] = next, [SlotB] = last }));
        Assert.NotNull(ex);
        Assert.True(ex is IOException or UnauthorizedAccessException);
        Assert.False(File.Exists(nextPath));
        Assert.Single(Directory.GetFiles(imageDirectory));
        Assert.Equal(original.Screens, (await Service.LoadAsync(created.Id)).Screens);
        Assert.Equal(old, await File.ReadAllBytesAsync(await Service.GetVerifiedImagePathAsync(created.Id, SlotA)));
    }

    [Fact]
    public async Task PackRejectsUnboundedOrPrivateImageMetadata()
    {
        var collection = await Service.CreateAsync("Set");
        var valid = CreatePng();
        using var withMetadata = new MemoryStream();
        withMetadata.Write(valid.AsSpan(0, 33)); // signature + IHDR
        WriteChunk(withMetadata, "iCCP"u8, [1, 2, 3]);
        withMetadata.Write(valid.AsSpan(33));
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.UpsertAsync(collection.Id, SlotA, withMetadata.ToArray()));
        Assert.Empty((await Service.LoadAsync(collection.Id)).Screens);
    }

    [Fact]
    public async Task ImportRejectsTooManyEntriesBeforeDecompression()
    {
        var pack = Path.Combine(_temp, "large-central-directory.oncescreen");
        using (var zip = ZipFile.Open(pack, ZipArchiveMode.Create))
            for (var i = 0; i < CollectionService.MaxScreens + 2; i++) WriteEntry(zip, $"entry-{i}", [42]);
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.ImportAsync(pack));
        Assert.Empty(await Service.ListAsync());
    }

    [Theory]
    [InlineData("traversal")]
    [InlineData("extra")]
    [InlineData("duplicate")]
    [InlineData("symlink")]
    [InlineData("hash")]
    [InlineData("version")]
    [InlineData("bad-slot")]
    [InlineData("duplicate-json")]
    [InlineData("invalid-image")]
    [InlineData("empty")]
    public async Task Import_RejectsUnsafeArchivesWithoutRegisteredOrStagedCollection(string variant)
    {
        var png = variant == "invalid-image" ? CreatePng(rows: 1081) : CreatePng();
        var hash = Convert.ToHexStringLower(SHA256.HashData(png));
        var entryName = $"images/{hash}.png";
        var screens = variant == "empty" ? Array.Empty<object>() : new object[]
        {
            new { slotFileName = variant == "bad-slot" ? "../escape.png" : SlotA, sha256 = hash, sizeBytes = png.LongLength }
        };
        var manifest = JsonSerializer.Serialize(new
        {
            formatVersion = variant == "version" ? 9 : 1,
            id = Guid.NewGuid(), name = "Test", screens
        });
        if (variant == "duplicate-json") manifest = manifest.Insert(1, "\"name\":\"shadow\",");
        if (variant == "hash") png = [.. png[..^1], (byte)(png[^1] ^ 1)];
        var pack = Path.Combine(_temp, "unsafe.oncescreen");
        using (var archive = ZipFile.Open(pack, ZipArchiveMode.Create))
        {
            WriteEntry(archive, "manifest.json", Encoding.UTF8.GetBytes(manifest));
            if (variant != "empty")
            {
                var image = WriteEntry(archive, entryName, png);
                if (variant == "symlink") image.ExternalAttributes = unchecked((int)0xA1FF0000);
            }
            if (variant == "traversal") WriteEntry(archive, "../escape.png", png);
            if (variant == "extra") WriteEntry(archive, "extra.txt", [42]);
            if (variant == "duplicate") WriteEntry(archive, entryName.ToUpperInvariant(), png);
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.ImportAsync(pack));
        Assert.Empty(await Service.ListAsync());
        Assert.Empty(Directory.GetDirectories(Root));
        Assert.False(File.Exists(Path.Combine(_temp, "escape.png")));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(1081)]
    public async Task CollectionRejectsTruncatedAndOverlongInflation(int rows)
    {
        var collection = await Service.CreateAsync("Test");
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.UpsertAsync(collection.Id, SlotA, CreatePng(rows)));
        Assert.Empty((await Service.LoadAsync(collection.Id)).Screens);
    }

    [Fact]
    public async Task TamperedLocalImage_CannotBeVerifiedOrExported()
    {
        var collection = await Service.CreateAsync("Set");
        await Service.UpsertAsync(collection.Id, SlotA, CreatePng());
        var path = await Service.GetVerifiedImagePathAsync(collection.Id, SlotA);
        await File.WriteAllBytesAsync(path, CreatePng(firstFilter: 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.GetVerifiedImagePathAsync(collection.Id, SlotA));
        var output = Path.Combine(_temp, "corrupt.oncescreen");
        await Assert.ThrowsAsync<InvalidDataException>(() => Service.ExportAsync(collection.Id, output));
        Assert.False(File.Exists(output));
        Assert.Empty(Directory.GetFiles(_temp, "*.tmp"));
    }

    [Fact]
    public async Task ReadPreparedOrReencodeAsync_PreservesValidBytesAndReencodesNonStandardPng()
    {
        var optimizer = new ImageOptimizerService();
        var valid = CreatePng();
        var validPath = Path.Combine(_temp, "123456789012.png");
        await File.WriteAllBytesAsync(validPath, valid);

        var preserved = await CollectionService.ReadPreparedOrReencodeAsync(validPath, optimizer, ImageFitMode.SmartCrop);
        Assert.Equal(valid, preserved);

        var smallPath = Path.Combine(_temp, "small.png");
        ImageFixture.Save(smallPath, 200, 120, System.Drawing.Color.SteelBlue);
        var reencoded = await CollectionService.ReadPreparedOrReencodeAsync(smallPath, optimizer, ImageFitMode.SmartCrop);
        var collection = await Service.CreateAsync("Captured");
        await Service.UpsertAsync(collection.Id, SlotA, reencoded);
        Assert.Single((await Service.LoadAsync(collection.Id)).Screens);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CollectionService.ReadPreparedOrReencodeAsync(Path.Combine(_temp, "missing.png"), optimizer, ImageFitMode.SmartCrop));
    }

    private static ZipArchiveEntry WriteEntry(ZipArchive archive, string name, byte[] bytes)
    {
        var entry = archive.CreateEntry(name);
        using var stream = entry.Open();
        stream.Write(bytes);
        return entry;
    }

    private static byte[] CreatePng(int rows = 1080, byte firstFilter = 0)
    {
        using var stream = new MemoryStream();
        stream.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0, 4), 1920);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), 1080);
        header[8] = 8; header[9] = 2;
        WriteChunk(stream, "IHDR"u8, header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[1920 * 3 + 1];
            row[0] = firstFilter;
            for (var y = 0; y < rows; y++) zlib.Write(row);
        }
        WriteChunk(stream, "IDAT"u8, compressed.ToArray());
        WriteChunk(stream, "IEND"u8, []);
        return stream.ToArray();
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        stream.Write(length);
        stream.Write(type);
        stream.Write(data);
        var crc = uint.MaxValue;
        foreach (var b in type) crc = UpdateCrc(crc, b);
        foreach (var b in data) crc = UpdateCrc(crc, b);
        BinaryPrimitives.WriteUInt32BigEndian(length, ~crc);
        stream.Write(length);
    }

    private static uint UpdateCrc(uint crc, byte b)
    {
        crc ^= b;
        for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xedb88320u : crc >> 1;
        return crc;
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);
}
