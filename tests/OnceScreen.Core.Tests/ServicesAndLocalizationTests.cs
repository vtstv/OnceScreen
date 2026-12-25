// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Xml.Linq;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;
using System.Drawing;
using Xunit;

namespace OnceScreen.Core.Tests;

public sealed class ServicesAndLocalizationTests : IDisposable
{
    private readonly string _tempDir;

    public ServicesAndLocalizationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"OnceScreenExtraTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task BackupService_CreatesListsSortsAndDeletesBackups()
    {
        var backupsRoot = Path.Combine(_tempDir, "Backups");
        var photoLocal = Path.Combine(_tempDir, "photo_local");
        Directory.CreateDirectory(photoLocal);

        var fileA = Path.Combine(photoLocal, "slot_a.png");
        await File.WriteAllBytesAsync(fileA, [1, 2, 3, 4]);
        var slotA = new PhotoSlot("slot_a", fileA, [fileA], DateTime.UtcNow, 4);

        var service = new BackupService(backupsRoot);
        var first = await service.CreateBackupAsync(slotA, photoLocal);
        await Task.Delay(20);
        var second = await service.CreateBackupAsync(slotA, photoLocal);

        // Corrupted manifest should be skipped without throwing
        var corruptedDir = Path.Combine(backupsRoot, "corrupted_entry");
        Directory.CreateDirectory(corruptedDir);
        await File.WriteAllTextAsync(Path.Combine(corruptedDir, "backup.manifest.json"), "{ invalid json");

        var list = await service.GetBackupsAsync();
        Assert.Equal(2, list.Count);
        Assert.Equal(second.BackupId, list[0].BackupId);
        Assert.Equal(first.BackupId, list[1].BackupId);

        await service.DeleteBackupAsync(second);
        var afterDelete = await service.GetBackupsAsync();
        Assert.Single(afterDelete);
        Assert.Equal(first.BackupId, afterDelete[0].BackupId);
    }

    [Fact]
    public async Task RestoreBackupGuardedAsync_BlocksWhenGameIsRunning()
    {
        var guard = new ProcessGuardService(() => ["ONCE_HUMAN_Win64_Shipping"]);
        var backupService = new BackupService(Path.Combine(_tempDir, "Backups"));
        var replacer = new ScreenReplacerService(guard, backupService, new ImageOptimizerService());

        var entry = new BackupEntry("id", Path.Combine(_tempDir, "Backups", "id"), _tempDir, "slot.png", DateTime.UtcNow, []);
        var result = await replacer.RestoreBackupGuardedAsync(entry);

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.GameIsRunning, result.ErrorCode);
    }

    [Fact]
    public async Task RestoreBackupGuardedAsync_ReturnsBackupNotFound_WhenDirectoryMissing()
    {
        var guard = new ProcessGuardService(() => ["explorer"]);
        var backupService = new BackupService(Path.Combine(_tempDir, "Backups"));
        var replacer = new ScreenReplacerService(guard, backupService, new ImageOptimizerService());

        var missing = new BackupEntry("missing", Path.Combine(_tempDir, "DoesNotExist"), _tempDir, "slot.png", DateTime.UtcNow, []);
        var result = await replacer.RestoreBackupGuardedAsync(missing);

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.BackupNotFound, result.ErrorCode);
    }

    [Fact]
    public async Task ReplaceSlotAsync_AbortsWithoutMutatingTarget_WhenBackupFails()
    {
        var guard = new ProcessGuardService(() => ["explorer"]);
        var backupService = new FailingBackupService();
        var replacer = new ScreenReplacerService(guard, backupService, new ImageOptimizerService());

        var photoLocal = Path.Combine(_tempDir, "photo_local");
        Directory.CreateDirectory(photoLocal);
        var targetFile = Path.Combine(photoLocal, "keep_me.png");
        byte[] originalBytes = [9, 8, 7, 6];
        await File.WriteAllBytesAsync(targetFile, originalBytes);

        var sourceFile = Path.Combine(_tempDir, "src.png");
        ImageFixture.Save(sourceFile, 200, 100, Color.CornflowerBlue);

        var slot = new PhotoSlot("keep_me", targetFile, [targetFile], DateTime.UtcNow, originalBytes.Length);
        var result = await replacer.ReplaceSlotAsync(slot, photoLocal, sourceFile, new ImageOptimizationOptions());

        Assert.False(result.Status.IsSuccess);
        Assert.Equal(OperationErrorCode.BackupFailed, result.Status.ErrorCode);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(targetFile));
    }

    [Fact]
    public async Task ReplaceSlotAsync_ReturnsInvalidPath_WhenDirectoryMissing()
    {
        var guard = new ProcessGuardService(() => ["explorer"]);
        var backupService = new BackupService(Path.Combine(_tempDir, "Backups"));
        var replacer = new ScreenReplacerService(guard, backupService, new ImageOptimizerService());

        var slot = new PhotoSlot("s", Path.Combine(_tempDir, "x.png"), [], DateTime.UtcNow, 0);
        var result = await replacer.ReplaceSlotAsync(
            slot,
            Path.Combine(_tempDir, "no_such_dir"),
            Path.Combine(_tempDir, "no_such_img.png"),
            new ImageOptimizationOptions());

        Assert.False(result.Status.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidPath, result.Status.ErrorCode);
    }

    [Fact]
    public async Task ImageOptimizerService_SupportsLetterboxKeepOriginalMonitorNativeAndQuantization()
    {
        var sourceFile = Path.Combine(_tempDir, "source.png");
        ImageFixture.Save(sourceFile, 500, 500, Color.MediumPurple);

        var optimizer = new ImageOptimizerService();

        var letterbox = await optimizer.OptimizeAsync(
            sourceFile,
            new ImageOptimizationOptions(ResolutionPreset.MonitorNative, ImageFitMode.PadLetterbox, EnableQuantization: true, MonitorWidth: 1280, MonitorHeight: 720));
        Assert.Equal(1280, letterbox.FinalWidth);
        Assert.Equal(720, letterbox.FinalHeight);
        Assert.True(letterbox.FinalSizeBytes > 0);

        var keepOriginal = await optimizer.OptimizeAsync(
            sourceFile,
            new ImageOptimizationOptions(ResolutionPreset.KeepOriginal));
        Assert.Equal(500, keepOriginal.FinalWidth);
        Assert.Equal(500, keepOriginal.FinalHeight);

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            optimizer.OptimizeAsync(Path.Combine(_tempDir, "missing.png"), new ImageOptimizationOptions()));
    }

    [Fact]
    public async Task SettingsService_RoundTripsAndHandlesCorruptedJson()
    {
        var settingsPath = Path.Combine(_tempDir, "config", "settings.json");
        var service = new SettingsService(settingsPath);

        // Missing file returns defaults
        var defaults = await service.LoadAsync();
        Assert.Equal(ResolutionPreset.FullHd16x9, defaults.DefaultResolutionPreset);
        Assert.Equal(ImageFitMode.SmartCrop, defaults.DefaultFitMode);
        Assert.False(defaults.EnableQuantization);
        Assert.Equal(20, defaults.MaxVisibleSlots);

        // Save and reload
        var updated = new AppSettings
        {
            LanguageCode = "ru",
            CustomPhotoLocalPath = @"D:\Games\OnceHuman\Documents\res\photo_local",
            DefaultResolutionPreset = ResolutionPreset.Qhd16x9,
            DefaultFitMode = ImageFitMode.PadLetterbox,
            EnableQuantization = true,
            MaxVisibleSlots = 35,
            PinnedSlotIds = ["slot_alpha", "slot_beta"]
        };
        await service.SaveAsync(updated);

        var loaded = await service.LoadAsync();
        Assert.Equal("ru", loaded.LanguageCode);
        Assert.Equal(updated.CustomPhotoLocalPath, loaded.CustomPhotoLocalPath);
        Assert.Equal(ResolutionPreset.Qhd16x9, loaded.DefaultResolutionPreset);
        Assert.Equal(ImageFitMode.PadLetterbox, loaded.DefaultFitMode);
        Assert.True(loaded.EnableQuantization);
        Assert.Equal(35, loaded.MaxVisibleSlots);
        Assert.Equal(["slot_alpha", "slot_beta"], loaded.PinnedSlotIds);

        // Corrupted file falls back gracefully
        await File.WriteAllTextAsync(settingsPath, "not valid json");
        var fallback = await service.LoadAsync();
        Assert.Equal(ResolutionPreset.FullHd16x9, fallback.DefaultResolutionPreset);
    }

    [Fact]
    public async Task PhotoSlotService_GroupsAllKnownSuffixesAndHandlesMissingDirectory()
    {
        var service = new PhotoSlotService();
        Assert.Empty(await service.ScanSlotsAsync(Path.Combine(_tempDir, "nope")));

        var photoLocal = Path.Combine(_tempDir, "photo_local");
        Directory.CreateDirectory(photoLocal);

        await File.WriteAllBytesAsync(Path.Combine(photoLocal, "pic.png"), new byte[1024]);
        await File.WriteAllBytesAsync(Path.Combine(photoLocal, "pic_thumb.png"), new byte[100]);
        await File.WriteAllBytesAsync(Path.Combine(photoLocal, "pic_preview.jpg"), new byte[200]);
        await File.WriteAllBytesAsync(Path.Combine(photoLocal, "pic_small.webp"), new byte[150]);
        await File.WriteAllBytesAsync(Path.Combine(photoLocal, "pic_mini.png"), new byte[80]);
        await File.WriteAllBytesAsync(Path.Combine(photoLocal, "pic_low.png"), new byte[90]);

        var slots = await service.ScanSlotsAsync(photoLocal);
        Assert.Single(slots);
        Assert.Equal(6, slots[0].FileCount);
        Assert.Equal("pic.png", slots[0].DisplayName);
    }

    [Fact]
    public void GameDetectorService_CreateCustomInstallation_ResolvesDirectAndNestedPaths()
    {
        var detector = new GameDetectorService();

        Assert.Null(detector.CreateCustomInstallation(Path.Combine(_tempDir, "missing")));

        var gameRoot = Path.Combine(_tempDir, "GameRoot");
        var nestedPhotoLocal = Path.Combine(gameRoot, "Documents", "res", "photo_local");
        Directory.CreateDirectory(nestedPhotoLocal);

        var fromRoot = detector.CreateCustomInstallation(gameRoot);
        Assert.NotNull(fromRoot);
        Assert.Equal(GamePlatform.Custom, fromRoot!.Platform);
        Assert.Equal(nestedPhotoLocal, fromRoot.PhotoLocalPath);

        var fromDirect = detector.CreateCustomInstallation(nestedPhotoLocal);
        Assert.NotNull(fromDirect);
        Assert.Equal(nestedPhotoLocal, fromDirect!.PhotoLocalPath);
    }

    [Fact]
    public async Task PhotoSlotService_SortsNewestFirst()
    {
        var photoLocal = Path.Combine(_tempDir, "sorted_slots");
        Directory.CreateDirectory(photoLocal);

        var oldest = Path.Combine(photoLocal, "a_old.png");
        var middle = Path.Combine(photoLocal, "b_mid.png");
        var newest = Path.Combine(photoLocal, "c_new.png");
        await File.WriteAllBytesAsync(oldest, [1]);
        await File.WriteAllBytesAsync(middle, [2]);
        await File.WriteAllBytesAsync(newest, [3]);

        File.SetLastWriteTimeUtc(oldest, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(middle, new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newest, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var slots = await new PhotoSlotService().ScanSlotsAsync(photoLocal);
        Assert.Equal(3, slots.Count);
        Assert.Equal("c_new.png", slots[0].DisplayName);
        Assert.Equal("b_mid.png", slots[1].DisplayName);
        Assert.Equal("a_old.png", slots[2].DisplayName);
    }

    [Fact]
    public async Task GitHubUpdateService_ParsesReleaseAndHandles404()
    {
        const string sampleRelease = """
            {
              "tag_name": "v9.9.9",
              "body": "Bug fixes and improvements",
              "published_at": "2026-12-20T12:00:00Z",
              "assets": [
                { "name": "OnceScreen-Setup.exe", "browser_download_url": "https://example.com/setup.exe" },
                { "name": "OnceScreen.exe", "browser_download_url": "https://example.com/OnceScreen.exe" }
              ]
            }
            """;

        using var okClient = new HttpClient(new StubHttpMessageHandler(System.Net.HttpStatusCode.OK, sampleRelease));
        using var okService = new GitHubUpdateService(okClient, "https://example.test/releases/latest", currentVersion: "1.0.0");
        var info = await okService.CheckForUpdatesAsync();

        Assert.True(info.HasUpdate);
        Assert.False(info.IsNotFoundOnGitHub);
        Assert.Equal("9.9.9", info.LatestVersion);
        Assert.Null(info.DownloadUrl);
        Assert.Equal("Bug fixes and improvements", info.ReleaseNotes);

        using var notFoundClient = new HttpClient(new StubHttpMessageHandler(System.Net.HttpStatusCode.NotFound, string.Empty));
        using var notFoundService = new GitHubUpdateService(notFoundClient, "https://example.test/releases/latest", currentVersion: "1.0.0");
        var missing = await notFoundService.CheckForUpdatesAsync();

        Assert.False(missing.HasUpdate);
        Assert.True(missing.IsNotFoundOnGitHub);
    }

    [Fact]
    public void LocalizationResources_HaveIdenticalKeysAndNonEmptyValues()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OnceScreen.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var resourcesDir = Path.Combine(dir!.FullName, "src", "OnceScreen.App", "Resources");

        var en = LoadResx(Path.Combine(resourcesDir, "Strings.resx"));
        var de = LoadResx(Path.Combine(resourcesDir, "Strings.de.resx"));
        var ru = LoadResx(Path.Combine(resourcesDir, "Strings.ru.resx"));

        Assert.True(en.Count > 40);
        Assert.Equal(en.Keys.Order(), de.Keys.Order());
        Assert.Equal(en.Keys.Order(), ru.Keys.Order());

        Assert.All(en, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"Empty EN key: {kv.Key}"));
        Assert.All(de, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"Empty DE key: {kv.Key}"));
        Assert.All(ru, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"Empty RU key: {kv.Key}"));
    }

    private static Dictionary<string, string> LoadResx(string path)
    {
        var doc = XDocument.Load(path);
        return doc.Root!
            .Elements("data")
            .ToDictionary(
                e => e.Attribute("name")!.Value,
                e => e.Element("value")?.Value ?? string.Empty);
    }

    [Theory]
    [InlineData(AppearanceMode.System)]
    [InlineData(AppearanceMode.Light)]
    [InlineData(AppearanceMode.Dark)]
    public async Task Appearance_RoundTripsAndLegacySettingsFollowWindows(AppearanceMode mode)
    {
        var path = Path.Combine(_tempDir, "theme-settings.json");
        var service = new SettingsService(path);
        await File.WriteAllTextAsync(path, """{"languageCode":"de","maxVisibleSlots":42}""");
        var settings = await service.LoadAsync();
        Assert.Equal(AppearanceMode.System, settings.Appearance);
        Assert.Equal(42, settings.MaxVisibleSlots);
        settings.Appearance = mode;
        await service.SaveAsync(settings);
        var saved = await service.LoadAsync();
        Assert.Equal(mode, saved.Appearance);
        Assert.Equal("de", saved.LanguageCode);
        Assert.Equal(42, saved.MaxVisibleSlots);
    }

    [Fact]
    public async Task WindowBounds_RoundTripInSettings()
    {
        var path = Path.Combine(_tempDir, "window-settings.json");
        var service = new SettingsService(path);
        var settings = await service.LoadAsync();
        Assert.Null(settings.WindowLeft);
        Assert.Null(settings.WindowWidth);
        Assert.False(settings.WindowMaximized);

        settings.WindowLeft = 120;
        settings.WindowTop = 80;
        settings.WindowWidth = 1360;
        settings.WindowHeight = 840;
        settings.WindowMaximized = true;
        await service.SaveAsync(settings);

        var loaded = await service.LoadAsync();
        Assert.Equal(120, loaded.WindowLeft);
        Assert.Equal(80, loaded.WindowTop);
        Assert.Equal(1360, loaded.WindowWidth);
        Assert.Equal(840, loaded.WindowHeight);
        Assert.True(loaded.WindowMaximized);
    }

    [Theory]
    [InlineData(ThemePreset.Teal)]
    [InlineData(ThemePreset.Catppuccin)]
    [InlineData(ThemePreset.Nord)]
    [InlineData(ThemePreset.TokyoNight)]
    [InlineData(ThemePreset.Dracula)]
    public async Task ThemePreset_RoundTripsInSettings(ThemePreset preset)
    {
        var path = Path.Combine(_tempDir, $"preset-{preset}.json");
        var service = new SettingsService(path);
        var settings = await service.LoadAsync();
        Assert.Equal(ThemePreset.Teal, settings.ThemePreset);

        settings.ThemePreset = preset;
        await service.SaveAsync(settings);

        var loaded = await service.LoadAsync();
        Assert.Equal(preset, loaded.ThemePreset);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class FailingBackupService : IBackupService
    {
        public string BackupsRootDirectory => string.Empty;

        public Task<BackupEntry> CreateBackupAsync(PhotoSlot slot, string photoLocalPath, CancellationToken cancellationToken = default) =>
            throw new IOException("Simulated backup failure");

        public Task<IReadOnlyList<BackupEntry>> GetBackupsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BackupEntry>>([]);

        public Task RestoreBackupAsync(BackupEntry backup, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DeleteBackupAsync(BackupEntry backup, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class StubHttpMessageHandler(System.Net.HttpStatusCode statusCode, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body)
            });
    }
}
