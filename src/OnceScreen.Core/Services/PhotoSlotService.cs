// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

public sealed class PhotoSlotService : IPhotoSlotService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp"
    };

    public Task<IReadOnlyList<PhotoSlot>> ScanSlotsAsync(
        string photoLocalPath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<PhotoSlot>>(() =>
        {
            if (string.IsNullOrWhiteSpace(photoLocalPath) || !Directory.Exists(photoLocalPath))
            {
                return [];
            }

            bool gaia = Path.GetFileName(Path.TrimEndingDirectorySeparator(photoLocalPath))
                .Equals("images", StringComparison.OrdinalIgnoreCase);
            if (gaia && DefaultScreenFiles.FindGameRoot(photoLocalPath, true) is null)
                return [];

            var files = new DirectoryInfo(photoLocalPath)
                .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                .Where(f => gaia ? DefaultScreenFiles.TryReadCandidate(f, out _) :
                    SupportedExtensions.Contains(f.Extension) || string.IsNullOrEmpty(f.Extension))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            var grouped = new Dictionary<string, List<FileInfo>>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var key = NormalizeSlotKey(file.Name);
                if (!grouped.TryGetValue(key, out var list))
                {
                    list = [];
                    grouped[key] = list;
                }

                list.Add(file);
            }

            var slots = new List<PhotoSlot>(grouped.Count);
            foreach (var (slotId, groupFiles) in grouped)
            {
                var ordered = groupFiles
                    .OrderByDescending(f => f.Length)
                    .ThenBy(f => IsThumbnailFileName(f.Name) ? 1 : 0)
                    .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var primary = ordered[0];
                var latestWrite = groupFiles.Max(f => f.LastWriteTimeUtc);
                var totalSize = groupFiles.Sum(f => f.Length);

                slots.Add(new PhotoSlot(
                    SlotId: slotId,
                    PrimaryFilePath: primary.FullName,
                    RelatedFilePaths: ordered.Select(f => f.FullName).ToList(),
                    LastModifiedUtc: latestWrite,
                    TotalSizeBytes: totalSize));
            }

            return slots
                .OrderByDescending(s => s.LastModifiedUtc)
                .ThenByDescending(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, cancellationToken);
    }

    private static readonly string[] ThumbnailSuffixes = ["_thumb", "_small", "_preview", "_mini", "_s", "_low"];

    public static bool IsThumbnailFileName(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        return ThumbnailSuffixes.Any(suffix => stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    public static string NormalizeSlotKey(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);

        foreach (var suffix in ThumbnailSuffixes)
        {
            if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return stem[..^suffix.Length];
            }
        }

        return stem;
    }
}
