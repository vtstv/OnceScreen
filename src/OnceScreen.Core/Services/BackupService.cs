// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Text.Json;
using OnceScreen.Core.Models;
using OnceScreen.Core.Serialization;

namespace OnceScreen.Core.Services;

public sealed class BackupService : IBackupService
{
    private const string ManifestFileName = "backup.manifest.json";

    public string BackupsRootDirectory { get; }

    public BackupService(string? customBackupsRoot = null)
    {
        BackupsRootDirectory = string.IsNullOrWhiteSpace(customBackupsRoot)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "OnceScreen",
                "Backups")
            : customBackupsRoot;
    }

    public async Task<BackupEntry> CreateBackupAsync(
        PhotoSlot slot,
        string photoLocalPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentException.ThrowIfNullOrWhiteSpace(photoLocalPath);

        Directory.CreateDirectory(BackupsRootDirectory);

        var nowUtc = DateTime.UtcNow;
        var safeSlotName = SanitizeFileName(slot.SlotId);
        var backupId = $"{nowUtc:yyyyMMdd_HHmmss_fff}_{safeSlotName}";
        var backupDir = Path.Combine(BackupsRootDirectory, backupId);
        Directory.CreateDirectory(backupDir);

        var backedUpFiles = new List<BackupFileItem>();
        var index = 0;

        foreach (var sourcePath in slot.RelatedFilePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!File.Exists(sourcePath))
            {
                continue;
            }

            var originalName = Path.GetFileName(sourcePath);
            var backupFileName = $"{index:D2}_{originalName}";
            var destinationPath = Path.Combine(backupDir, backupFileName);

            await CopyFileAsync(sourcePath, destinationPath, cancellationToken).ConfigureAwait(false);
            backedUpFiles.Add(new BackupFileItem(originalName, backupFileName));
            index++;
        }

        if (backedUpFiles.Count == 0)
        {
            throw new IOException("No source files were found to back up.");
        }

        var entry = new BackupEntry(
            BackupId: backupId,
            BackupDirectory: backupDir,
            TargetPhotoLocalPath: photoLocalPath,
            SlotDisplayName: slot.DisplayName,
            CreatedUtc: nowUtc,
            Files: backedUpFiles);

        var manifestPath = Path.Combine(backupDir, ManifestFileName);
        var json = JsonSerializer.Serialize(entry, OnceScreenJsonContext.Default.BackupEntry);
        await File.WriteAllTextAsync(manifestPath, json, cancellationToken).ConfigureAwait(false);

        return entry;
    }

    public async Task<IReadOnlyList<BackupEntry>> GetBackupsAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(BackupsRootDirectory))
        {
            return [];
        }

        var results = new List<BackupEntry>();
        foreach (var dir in Directory.EnumerateDirectories(BackupsRootDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var manifestPath = Path.Combine(dir, ManifestFileName);
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            try
            {
                var json = await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
                var entry = JsonSerializer.Deserialize(json, OnceScreenJsonContext.Default.BackupEntry);
                if (entry is not null)
                {
                    results.Add(entry);
                }
            }
            catch
            {
                // Skip corrupted backup manifests.
            }
        }

        return results.OrderByDescending(b => b.CreatedUtc).ToList();
    }

    public async Task RestoreBackupAsync(BackupEntry backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);

        if (!Directory.Exists(backup.BackupDirectory))
        {
            throw new DirectoryNotFoundException($"Backup directory not found: {backup.BackupDirectory}");
        }

        Directory.CreateDirectory(backup.TargetPhotoLocalPath);

        foreach (var item in backup.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var sourcePath = Path.Combine(backup.BackupDirectory, item.BackupFileName);
            var targetPath = Path.Combine(backup.TargetPhotoLocalPath, item.OriginalFileName);

            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException($"Backup file is missing: {item.BackupFileName}", sourcePath);
            }

            await CopyFileAsync(sourcePath, targetPath, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task DeleteBackupAsync(BackupEntry backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(backup.BackupDirectory))
            {
                Directory.Delete(backup.BackupDirectory, recursive: true);
            }
        }, cancellationToken);
    }

    private static async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var dst = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return cleaned.Length > 40 ? cleaned[..40] : cleaned;
    }
}
