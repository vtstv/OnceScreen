// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Services;
using Xunit;

namespace OnceScreen.Core.Tests;

public sealed class GameDetectorAndSlotTests : IDisposable
{
    private readonly string _tempDir;

    public GameDetectorAndSlotTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"OnceScreenSlotTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ParseSteamLibraryPaths_ExtractsAllLibraryRoots()
    {
        const string sampleVdf = """
            "libraryfolders"
            {
                "0"
                {
                    "path"      "C:\\Program Files (x86)\\Steam"
                }
                "1"
                {
                    "path"      "D:\\Games\\SteamLibrary"
                }
            }
            """;

        var paths = GameDetectorService.ParseSteamLibraryPaths(sampleVdf);

        Assert.Equal(2, paths.Count);
        Assert.Contains(@"C:\Program Files (x86)\Steam", paths);
        Assert.Contains(@"D:\Games\SteamLibrary", paths);
    }

    [Fact]
    public async Task ScanSlotsAsync_GroupsPrimaryAndThumbnailFiles()
    {
        var mainPath = Path.Combine(_tempDir, "photo_12345.png");
        var thumbPath = Path.Combine(_tempDir, "photo_12345_thumb.png");

        await File.WriteAllBytesAsync(mainPath, new byte[2048]);
        await File.WriteAllBytesAsync(thumbPath, new byte[512]);

        var service = new PhotoSlotService();
        var slots = await service.ScanSlotsAsync(_tempDir);

        Assert.Single(slots);
        Assert.Equal(2, slots[0].FileCount);
        Assert.Equal(mainPath, slots[0].PrimaryFilePath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
