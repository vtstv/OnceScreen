// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Security.Cryptography;
using System.Text.Json;
using OnceScreen.Core.Models;
using OnceScreen.Core.Serialization;

namespace OnceScreen.Core.Services;

public sealed class BackupService : IBackupService
{
    private const string ManifestFileName = "backup.manifest.json";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public string BackupsRootDirectory { get; }

    public BackupService(string? customBackupsRoot = null)
    {
        BackupsRootDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(customBackupsRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OnceScreen", "Backups")
            : customBackupsRoot);
    }

    public async Task<BackupEntry> CreateBackupAsync(PhotoSlot slot, string photoLocalPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(slot);
        if (!IsSafeDirectory(photoLocalPath) || slot.RelatedFilePaths.Count == 0
            || !IsSafeName(slot.DisplayName))
            throw new IOException("Invalid backup source folder or slot.");
        photoLocalPath = Normalize(photoLocalPath);
        var sourcePaths = new List<string>();
        var names = new HashSet<string>(Names);
        foreach (var source in slot.RelatedFilePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileName(source);
            if (!IsSafeName(name) || !names.Add(name) || !IsSafeFile(source)
                || !FolderEquals(Path.GetDirectoryName(Path.GetFullPath(source)), photoLocalPath)
                || !Names.Equals(PhotoSlotService.NormalizeSlotKey(name), PhotoSlotService.NormalizeSlotKey(slot.DisplayName)))
                throw new IOException("A backup source file is missing, unsafe, duplicated or unrelated to the selected slot.");
            sourcePaths.Add(source);
        }
        EnsureSafeRoot();
        var nowUtc = DateTime.UtcNow;
        var safeSlotName = SanitizeFileName(slot.SlotId);
        // A random component prevents collisions across installations, overlapping instances, or rapid reapply.
        var backupId = $"{nowUtc:yyyyMMdd_HHmmss_fff}_{safeSlotName}_{Guid.NewGuid():N}";
        var backupDir = Path.Combine(BackupsRootDirectory, backupId);
        var staging = Path.Combine(BackupsRootDirectory, $".stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            var backedUpFiles = new List<BackupFileItem>();
            for (int index = 0; index < sourcePaths.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sourcePath = sourcePaths[index];
                var originalName = Path.GetFileName(sourcePath);
                var backupFileName = $"{index:D2}_{originalName}";
                var destinationPath = Path.Combine(staging, backupFileName);
                await CopyNewAsync(sourcePath, destinationPath, cancellationToken).ConfigureAwait(false);
                var digest = await HashAsync(destinationPath, cancellationToken).ConfigureAwait(false);
                backedUpFiles.Add(new BackupFileItem(originalName, backupFileName, digest));
            }

            var entry = new BackupEntry(backupId, backupDir, photoLocalPath, slot.DisplayName, nowUtc, backedUpFiles);
            var json = JsonSerializer.Serialize(entry, OnceScreenJsonContext.Default.BackupEntry);
            await File.WriteAllTextAsync(Path.Combine(staging, ManifestFileName), json, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsSafeDirectory(BackupsRootDirectory) || !IsSafeDirectory(staging))
                throw new IOException("The backup folder became unsafe.");
            Directory.Move(staging, backupDir);
            return entry;
        }
        finally
        {
            if (Directory.Exists(staging) && IsSafeDirectory(staging))
                try { Directory.Delete(staging, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }
    }

    public async Task<IReadOnlyList<BackupEntry>> GetBackupsAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(BackupsRootDirectory)) return [];
        if (!IsSafeDirectory(BackupsRootDirectory)) throw new IOException("The backup folder is unsafe.");

        var results = new List<BackupEntry>();
        foreach (var dir in Directory.EnumerateDirectories(BackupsRootDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsSafeDirectory(dir) || Path.GetFileName(dir).StartsWith(".stage-", StringComparison.Ordinal))
                continue;
            var manifestPath = Path.Combine(dir, ManifestFileName);
            if (!IsSafeFile(manifestPath)) continue;
            try
            {
                // A manifest is small; bound input from disk.
                if (new FileInfo(manifestPath).Length > 1024 * 1024) continue;
                var json = await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
                var entry = JsonSerializer.Deserialize(json, OnceScreenJsonContext.Default.BackupEntry);
                if (entry is not null && FolderEquals(entry.BackupDirectory, dir) &&
                    Names.Equals(entry.BackupId, Path.GetFileName(dir)))
                    results.Add(entry);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException)
            {
                // Isolate corrupted manifests. Do not mask cancellation.
            }
        }
        return results.OrderByDescending(b => b.CreatedUtc).ThenByDescending(b => b.BackupId, StringComparer.Ordinal).ToList();
    }

    public Task RestoreBackupAsync(BackupEntry backup, CancellationToken cancellationToken = default) =>
        RestoreBackupAsync(backup, null, cancellationToken);

    internal async Task RestoreBackupAsync(BackupEntry backup, IProcessGuardService? guard,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        CheckGame(guard);
        var directory = ValidateBackupDirectory(backup);
        if (!IsSafeDirectory(backup.TargetPhotoLocalPath) || !IsSafeName(backup.SlotDisplayName)
            || backup.Files is null || backup.Files.Count == 0)
            throw new IOException("Invalid or missing backup target.");
        var folder = Normalize(backup.TargetPhotoLocalPath);
        var gaia = Path.GetFileName(folder).Equals("images", StringComparison.OrdinalIgnoreCase);
        if (gaia && (DefaultScreenFiles.FindGameRoot(folder, true) is null || backup.Files.Count != 1))
            throw new IOException("The default-screen backup target is not a recognized game folder.");

        var names = new HashSet<string>(Names);
        var sources = new HashSet<string>(Names);
        var plans = new List<RestoreFile>();
        foreach (var item in backup.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsSafeName(item.OriginalFileName) || !IsSafeName(item.BackupFileName)
                || !names.Add(item.OriginalFileName) || !sources.Add(item.BackupFileName)
                || !Names.Equals(PhotoSlotService.NormalizeSlotKey(item.OriginalFileName),
                    PhotoSlotService.NormalizeSlotKey(backup.SlotDisplayName))
                || !IsBackupMemberName(item))
                throw new IOException("A backup contains an unsafe, duplicate or unrelated file name.");
            var source = Path.Combine(directory, item.BackupFileName);
            var target = Path.Combine(folder, item.OriginalFileName);
            if (!IsSafeFile(source)) throw new FileNotFoundException($"Backup file missing or unsafe: {item.BackupFileName}", source);
            if (!IsSafeFile(target)) throw new FileNotFoundException($"Current slot is missing or unsafe: {item.OriginalFileName}", target);
            if (!gaia && !IsSupportedImageName(item.OriginalFileName))
                throw new IOException("The backup target is not an image.");
            if (gaia)
            {
                if (!DefaultScreenFiles.TryReadCandidate(new FileInfo(target), out _))
                    throw new IOException("The default-screen target is not a compatible PNG.");
                _ = BatchScreenService.ReadPreparedAlpha(source);
            }
            var hash = await HashAsync(source, cancellationToken).ConfigureAwait(false);
            if (item.Sha256 is not null && !Names.Equals(item.Sha256, hash))
                throw new IOException("A backup file failed its SHA-256 integrity check.");
            var before = await HashAsync(target, cancellationToken).ConfigureAwait(false);
            if (Names.Equals(before, hash)) continue;
            plans.Add(new RestoreFile(source, target, before, hash,
                Path.Combine(folder, $".oncescreen-{Guid.NewGuid():N}.tmp"),
                Path.Combine(folder, $".oncescreen-{Guid.NewGuid():N}.rollback")));
        }
        if (plans.Count == 0) return;

        // Preserve the current bytes independently of the selected prior backup.
        CheckGame(guard);
        var targetPaths = plans.Select(p => p.Target).ToArray();
        // Preserve the logical slot name even when only a thumbnail differs.
        var slot = new PhotoSlot(PhotoSlotService.NormalizeSlotKey(backup.SlotDisplayName),
            Path.Combine(folder, backup.SlotDisplayName), targetPaths, DateTime.UtcNow,
            targetPaths.Sum(p => new FileInfo(p).Length));
        var undo = await CreateBackupAsync(slot, folder, cancellationToken).ConfigureAwait(false);
        foreach (var plan in plans)
        {
            var member = undo.Files.Single(i => Names.Equals(i.OriginalFileName, Path.GetFileName(plan.Target)));
            if (!Names.Equals(member.Sha256, plan.Before))
                throw new IOException("The current slot changed while its undo backup was created.");
        }

        var attempted = new List<RestoreFile>();
        var retain = new HashSet<string>(Names);
        try
        {
            foreach (var plan in plans)
            {
                CheckGame(guard);
                cancellationToken.ThrowIfCancellationRequested();
                await CopyNewAsync(plan.Source, plan.Temp, cancellationToken).ConfigureAwait(false);
                if (!Names.Equals(await HashAsync(plan.Temp, cancellationToken).ConfigureAwait(false), plan.Desired))
                    throw new IOException("The backup changed during restore preparation.");
            }

            foreach (var plan in plans)
            {
                CheckGame(guard);
                cancellationToken.ThrowIfCancellationRequested();
                if (!Names.Equals(await HashAsync(plan.Target, cancellationToken).ConfigureAwait(false), plan.Before))
                    throw new IOException("The current file changed before restore.");
                CheckGame(guard);
                cancellationToken.ThrowIfCancellationRequested();
                attempted.Add(plan);
                File.Replace(plan.Temp, plan.Target, plan.Rollback);
                if (!Names.Equals(await HashAsync(plan.Target, CancellationToken.None).ConfigureAwait(false), plan.Desired)
                    || !Names.Equals(await HashAsync(plan.Rollback, CancellationToken.None).ConfigureAwait(false), plan.Before))
                    throw new IOException("Restore failed its post-write integrity check.");
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception ex)
        {
            foreach (var plan in attempted.AsEnumerable().Reverse())
            {
                try
                {
                    if (IsSafeFile(plan.Target) && Names.Equals(await HashAsync(plan.Target, CancellationToken.None).ConfigureAwait(false), plan.Before))
                        continue;
                    CheckGame(guard);
                    if (!IsSafeFile(plan.Rollback)) throw new IOException("Recovery copy is unavailable.");
                    if (IsSafeFile(plan.Target)
                        && Names.Equals(await HashAsync(plan.Target, CancellationToken.None).ConfigureAwait(false), plan.Desired))
                    {
                        CheckGame(guard);
                        File.Replace(plan.Rollback, plan.Target, null);
                    }
                    else if (!File.Exists(plan.Target))
                    {
                        CheckGame(guard);
                        File.Move(plan.Rollback, plan.Target, overwrite: false);
                    }
                    else throw new IOException("The current file changed unexpectedly.");
                }
                catch { retain.Add(plan.Rollback); }
            }

            if (retain.Count > 0)
                throw new IOException("Restore could not be fully rolled back. Close the game and use the newly created undo backup.", ex);
            throw;
        }
        finally
        {
            foreach (var plan in plans)
            {
                TryDelete(plan.Temp);
                if (!retain.Contains(plan.Rollback)) TryDelete(plan.Rollback);
            }
        }
    }

    public async Task DeleteBackupAsync(BackupEntry backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        cancellationToken.ThrowIfCancellationRequested();
        var dir = ValidateBackupDirectory(backup);
        var manifestPath = Path.Combine(dir, ManifestFileName);
        if (!IsSafeFile(manifestPath) || new FileInfo(manifestPath).Length > 1024 * 1024)
            throw new IOException("Backup manifest is missing or unsafe.");
        var json = await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
        var current = JsonSerializer.Deserialize(json, OnceScreenJsonContext.Default.BackupEntry);
        if (current is null || !Names.Equals(current.BackupId, backup.BackupId)
            || !FolderEquals(current.BackupDirectory, backup.BackupDirectory)
            || !FolderEquals(current.TargetPhotoLocalPath, backup.TargetPhotoLocalPath)
            || !Names.Equals(current.SlotDisplayName, backup.SlotDisplayName) || current.CreatedUtc != backup.CreatedUtc
            || current.Files is null || backup.Files is null || !current.Files.SequenceEqual(backup.Files))
            throw new IOException("The selected backup changed. Refresh the backup list before deleting.");
        cancellationToken.ThrowIfCancellationRequested();
        // OnceScreen backups are flat; do not recursively traverse unexpected children or links.
        if (Directory.EnumerateFileSystemEntries(dir).Any(p => !IsSafeFile(p)))
            throw new IOException("The backup contains unexpected directories or links; it was not deleted.");
        cancellationToken.ThrowIfCancellationRequested();
        Directory.Delete(dir, recursive: true);
    }

    private string ValidateBackupDirectory(BackupEntry backup)
    {
        if (!Directory.Exists(backup.BackupDirectory))
            throw new DirectoryNotFoundException("Backup directory is missing.");
        if (!IsSafeName(backup.BackupId) || !IsSafeDirectory(BackupsRootDirectory)
            || !IsSafeDirectory(backup.BackupDirectory))
            throw new IOException("Backup directory is unsafe.");
        var dir = Normalize(backup.BackupDirectory);
        if (!FolderEquals(Path.GetDirectoryName(dir), BackupsRootDirectory)
            || !Names.Equals(Path.GetFileName(dir), backup.BackupId))
            throw new IOException("Backup directory is outside the configured backup root.");
        return dir;
    }

    private void EnsureSafeRoot()
    {
        var existing = new DirectoryInfo(BackupsRootDirectory);
        while (!existing.Exists && existing.Parent is { } parent) existing = parent;
        if (!IsSafeDirectory(existing.FullName)) throw new IOException("The backup parent folder is unsafe.");
        Directory.CreateDirectory(BackupsRootDirectory);
        if (!IsSafeDirectory(BackupsRootDirectory)) throw new IOException("The backup folder is unsafe.");
    }

    internal static bool IsBackupMemberName(BackupFileItem item)
    {
        var suffix = "_" + item.OriginalFileName;
        return item.BackupFileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            && item.BackupFileName.Length > suffix.Length
            && item.BackupFileName[..^suffix.Length].All(char.IsAsciiDigit);
    }

    private static async Task CopyNewAsync(string source, string destination, CancellationToken cancellationToken)
    {
        if (!IsSafeFile(source)) throw new IOException("Source file is unsafe.");
        await using var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var dst = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
        await dst.FlushAsync(cancellationToken).ConfigureAwait(false);
        dst.Flush(flushToDisk: true);
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        if (!IsSafeFile(path)) throw new IOException("File is unsafe.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
    }

    private static bool IsSafeName(string? name) => !string.IsNullOrWhiteSpace(name)
        && name.Length <= 240 && name is not "." and not ".." && name[^1] is not '.' and not ' '
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.IndexOfAny(['/', '\\', ':']) < 0;

    private static bool IsSupportedImageName(string name) => Path.GetExtension(name).ToLowerInvariant()
        is "" or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp";

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool FolderEquals(string? left, string? right)
    {
        try { return left is not null && right is not null && Path.IsPathFullyQualified(left) &&
            Path.IsPathFullyQualified(right) && Names.Equals(Normalize(left), Normalize(right)); }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { return false; }
    }

    private static bool IsSafeDirectory(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
            for (DirectoryInfo? dir = new(path); dir is not null; dir = dir.Parent)
                if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    private static bool IsSafeFile(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
            var f = new FileInfo(path);
            return f.Exists && !f.Attributes.HasFlag(FileAttributes.ReparsePoint) && IsSafeDirectory(f.DirectoryName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void CheckGame(IProcessGuardService? guard)
    {
        if (guard?.IsGameRunning() == true) throw new GameRunningDuringRestoreException();
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return cleaned.Length > 40 ? cleaned[..40] : cleaned;
    }

    private sealed record RestoreFile(string Source, string Target, string Before, string Desired, string Temp, string Rollback);
}

internal sealed class GameRunningDuringRestoreException : IOException
{
    public GameRunningDuringRestoreException() : base("Close Once Human before restoring image files.") { }
}
