// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Security.Cryptography;
using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

public static class GalleryIndex
{
    private const long MaxComparedFileSize = 128L * 1024 * 1024;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static Task<IReadOnlyList<GallerySlotState>> BuildAsync(string? activeFolder,
        string backupsRoot, IReadOnlyList<PhotoSlot> slots, IReadOnlyList<BackupEntry> backups,
        CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<GallerySlotState>>(() =>
    {
        var folder = NormalizeDirectory(activeFolder);
        var root = NormalizeDirectory(backupsRoot);
        var matched = new Dictionary<string, List<BackupEntry>>(Names);
        if (folder is not null)
        {
            foreach (var backup in backups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Names.Equals(folder, NormalizeDirectory(backup.TargetPhotoLocalPath)))
                    continue;
                var keys = new HashSet<string>(Names);
                if (IsPlainFileName(backup.SlotDisplayName))
                    keys.Add(PhotoSlotService.NormalizeSlotKey(backup.SlotDisplayName));
                if (backup.Files is not null)
                    foreach (var file in backup.Files)
                        if (file is not null && IsPlainFileName(file.OriginalFileName))
                            keys.Add(PhotoSlotService.NormalizeSlotKey(file.OriginalFileName));
                foreach (var key in keys)
                {
                    if (!matched.TryGetValue(key, out var list))
                        matched[key] = list = [];
                    list.Add(backup);
                }
            }
        }

        var result = new List<GallerySlotState>(slots.Count);
        foreach (var slot in slots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!matched.TryGetValue(slot.SlotId, out var entries))
            {
                result.Add(new(slot, false, SlotModificationState.Unknown));
                continue;
            }
            // Deliberately do not fall back to a later baseline if the oldest one is corrupt.
            var earliest = entries.OrderBy(item => item.CreatedUtc).ThenBy(item => item.BackupId, Names).First();
            var status = folder is not null && root is not null
                ? Compare(slot, folder, root, earliest, cancellationToken)
                : SlotModificationState.Unknown;
            result.Add(new(slot, true, status));
        }
        return result;
    }, cancellationToken);

    public static IReadOnlyList<GallerySlotState> FilterAndSort(IEnumerable<GallerySlotState> entries,
        IReadOnlySet<string> pinnedIds, string? search, GalleryFilter filter, GallerySort sort)
    {
        var term = search?.Trim();
        var query = entries.Where(item => filter switch
        {
            GalleryFilter.Original => item.Modification == SlotModificationState.Original,
            GalleryFilter.Modified => item.Modification == SlotModificationState.Modified,
            GalleryFilter.Unknown => item.Modification == SlotModificationState.Unknown,
            GalleryFilter.Pinned => pinnedIds.Contains(item.Slot.SlotId),
            GalleryFilter.OnceScreen => item.HasBackup || pinnedIds.Contains(item.Slot.SlotId),
            _ => true
        });
        if (!string.IsNullOrEmpty(term))
            query = query.Where(item => item.Slot.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || item.Slot.SlotId.Contains(term, StringComparison.OrdinalIgnoreCase));
        IOrderedEnumerable<GallerySlotState> sorted = sort switch
        {
            GallerySort.Oldest => query.OrderBy(item => item.Slot.LastModifiedUtc),
            GallerySort.NameAscending => query.OrderBy(item => item.Slot.DisplayName, Names),
            GallerySort.NameDescending => query.OrderByDescending(item => item.Slot.DisplayName, Names),
            GallerySort.Largest => query.OrderByDescending(item => item.Slot.TotalSizeBytes),
            GallerySort.Smallest => query.OrderBy(item => item.Slot.TotalSizeBytes),
            _ => query.OrderByDescending(item => item.Slot.LastModifiedUtc)
        };
        return sorted.ThenBy(item => item.Slot.DisplayName, Names).ThenBy(item => item.Slot.SlotId, Names).ToList();
    }

    private static SlotModificationState Compare(PhotoSlot slot, string folder, string root, BackupEntry entry,
        CancellationToken cancellationToken)
    {
        const SlotModificationState unknown = SlotModificationState.Unknown;
        if (entry.CreatedUtc == default || !IsPlainFileName(entry.BackupId) || entry.Files is null || entry.Files.Count == 0
            || !IsPlainFileName(entry.SlotDisplayName)
            || !Names.Equals(PhotoSlotService.NormalizeSlotKey(entry.SlotDisplayName), slot.SlotId)
            || NormalizeDirectory(entry.BackupDirectory) is not { } backupDirectory
            || !Names.Equals(backupDirectory, Path.Combine(root, entry.BackupId))
            || !IsPlainDirectory(root) || !IsPlainDirectory(backupDirectory) || !IsPlainDirectory(folder))
            return unknown;
        try
        {
            var current = new Dictionary<string, string>(Names);
            foreach (var path in slot.RelatedFilePaths)
            {
                var name = Path.GetFileName(path);
                if (!IsPlainFileName(name) || !Names.Equals(NormalizeDirectory(Path.GetDirectoryName(Path.GetFullPath(path))), folder)
                    || !Names.Equals(PhotoSlotService.NormalizeSlotKey(name), slot.SlotId)
                    || !current.TryAdd(name, path))
                    return unknown;
            }
            if (current.Count == 0 || current.Count != entry.Files.Count)
                return unknown;
            var consumed = new HashSet<string>(Names);
            var backupNames = new HashSet<string>(Names);
            var changed = false;
            foreach (var item in entry.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item is null || !IsPlainFileName(item.OriginalFileName) || !IsPlainFileName(item.BackupFileName)
                    || !consumed.Add(item.OriginalFileName) || !backupNames.Add(item.BackupFileName)
                    || !current.TryGetValue(item.OriginalFileName, out var target))
                    return unknown;
                var original = Path.Combine(backupDirectory, item.BackupFileName);
                if (!IsPlainFile(target) || !IsPlainFile(original))
                    return unknown;
                using var targetStream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var originalStream = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (targetStream.Length <= 0 || originalStream.Length <= 0 || targetStream.Length > MaxComparedFileSize || originalStream.Length > MaxComparedFileSize)
                    return unknown;
                // New manifests attest to the backup bytes; never compare against tampered data.
                // Legacy manifests lack the digest and are compared only as a local baseline.
                byte[]? originalHash = null;
                if (item.Sha256 is { } recordedHash)
                {
                    if (recordedHash.Length != 64 || !recordedHash.All(char.IsAsciiHexDigit)) return unknown;
                    originalHash = HashWithCancellation(originalStream, cancellationToken);
                    if (!string.Equals(recordedHash, Convert.ToHexString(originalHash), StringComparison.OrdinalIgnoreCase)) return unknown;
                }
                if (targetStream.Length != originalStream.Length)
                    changed = true;
                else
                {
                    originalHash ??= HashWithCancellation(originalStream, cancellationToken);
                    var targetHash = HashWithCancellation(targetStream, cancellationToken);
                    if (!originalHash.AsSpan().SequenceEqual(targetHash)) changed = true;
                }
            }
            return changed ? SlotModificationState.Modified : SlotModificationState.Original;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return unknown;
        }
    }

    private static byte[] HashWithCancellation(Stream stream, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer.AsSpan(0, read));
        }
        return hash.GetHashAndReset();
    }

    private static string? NormalizeDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    private static bool IsPlainFileName(string? name) => !string.IsNullOrWhiteSpace(name)
        && name is not ("." or "..") && !name.EndsWith('.') && !name.EndsWith(' ')
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.Contains('/') && !name.Contains('\\')
        && !name.Contains(':') && Names.Equals(Path.GetFileName(name), name);

    private static bool IsPlainFile(string path)
    {
        var file = new FileInfo(path);
        return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    private static bool IsPlainDirectory(string path)
    {
        try
        {
            var dir = new DirectoryInfo(path);
            return dir.Exists && !dir.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
}
