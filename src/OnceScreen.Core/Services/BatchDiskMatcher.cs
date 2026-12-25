// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

/// <summary>Represents a 1:1 pairing between a default screen target slot and a disk image path.</summary>
public sealed record BatchDiskPair(PhotoSlot TargetSlot, string SourceImagePath);

/// <summary>Collects supported disk images from files or folders and pairs them 1:1 with target slots.</summary>
public static class BatchDiskMatcher
{
    public static readonly string[] SupportedExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    private static readonly HashSet<string> SupportedExtensionSet =
        new(SupportedExtensions, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> CollectImages(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var collected = new List<string>();

        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (Directory.Exists(fullPath))
            {
                var dir = new DirectoryInfo(fullPath);
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                try
                {
                    foreach (var file in dir.EnumerateFiles("*", SearchOption.TopDirectoryOnly))
                    {
                        AddFileIfSupported(file, unique, collected);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable directories without breaking remaining selections.
                }
            }
            else if (File.Exists(fullPath))
            {
                AddFileIfSupported(new FileInfo(fullPath), unique, collected);
            }
        }

        collected.Sort(NaturalPathComparer);
        return collected;
    }

    public static IReadOnlyList<BatchDiskPair> PairFirstN(
        IReadOnlyList<PhotoSlot> targetSlots,
        IReadOnlyList<string> sourceImagePaths) =>
        Pair(targetSlots, sourceImagePaths, BatchFillMode.FirstN);

    public static IReadOnlyList<BatchDiskPair> Pair(
        IReadOnlyList<PhotoSlot> targetSlots,
        IReadOnlyList<string> sourceImagePaths,
        BatchFillMode fillMode,
        int? randomSeed = null)
    {
        ArgumentNullException.ThrowIfNull(targetSlots);
        ArgumentNullException.ThrowIfNull(sourceImagePaths);

        var paired = PairItems(targetSlots, sourceImagePaths, fillMode, randomSeed);
        var result = new List<BatchDiskPair>(paired.Count);
        foreach (var (target, source) in paired)
        {
            result.Add(new BatchDiskPair(target, source));
        }

        return result;
    }

    public static IReadOnlyList<(TTarget Target, string SourceImagePath)> PairItems<TTarget>(
        IReadOnlyList<TTarget> targets,
        IReadOnlyList<string> sourceImagePaths,
        BatchFillMode fillMode,
        int? randomSeed = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(sourceImagePaths);

        if (targets.Count == 0 || sourceImagePaths.Count == 0)
        {
            return [];
        }

        if (fillMode == BatchFillMode.FirstN || sourceImagePaths.Count >= targets.Count)
        {
            var count = Math.Min(targets.Count, sourceImagePaths.Count);
            var direct = new List<(TTarget, string)>(count);
            for (var i = 0; i < count; i++)
            {
                direct.Add((targets[i], sourceImagePaths[i]));
            }

            return direct;
        }

        var result = new List<(TTarget, string)>(targets.Count);
        if (fillMode == BatchFillMode.RepeatRoundRobin)
        {
            for (var i = 0; i < targets.Count; i++)
            {
                result.Add((targets[i], sourceImagePaths[i % sourceImagePaths.Count]));
            }

            return result;
        }

        // RepeatRandomBalanced: distribute each source image evenly (counts differ by at most 1)
        // and shuffle the full pool with Fisher-Yates.
        var rng = randomSeed.HasValue ? new Random(randomSeed.Value) : Random.Shared;
        var sourceOrder = sourceImagePaths.ToList();
        Shuffle(sourceOrder, rng);

        var pool = new List<string>(targets.Count);
        var fullRounds = targets.Count / sourceOrder.Count;
        var remainder = targets.Count % sourceOrder.Count;

        for (var round = 0; round < fullRounds; round++)
        {
            pool.AddRange(sourceOrder);
        }

        for (var i = 0; i < remainder; i++)
        {
            pool.Add(sourceOrder[i]);
        }

        Shuffle(pool, rng);

        for (var i = 0; i < targets.Count; i++)
        {
            result.Add((targets[i], pool[i]));
        }

        return result;
    }

    private static void Shuffle<T>(List<T> items, Random rng)
    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    public static int CompareNaturalNames(string? left, string? right)
    {
        if (ReferenceEquals(left, right))
        {
            return 0;
        }

        if (left is null)
        {
            return -1;
        }

        if (right is null)
        {
            return 1;
        }

        var i = 0;
        var j = 0;
        while (i < left.Length && j < right.Length)
        {
            if (char.IsAsciiDigit(left[i]) && char.IsAsciiDigit(right[j]))
            {
                var leftStart = i;
                while (i < left.Length && char.IsAsciiDigit(left[i])) i++;
                var rightStart = j;
                while (j < right.Length && char.IsAsciiDigit(right[j])) j++;

                var leftTrim = leftStart;
                while (leftTrim < i && left[leftTrim] == '0') leftTrim++;
                var rightTrim = rightStart;
                while (rightTrim < j && right[rightTrim] == '0') rightTrim++;

                var leftSigLen = i - leftTrim;
                var rightSigLen = j - rightTrim;
                if (leftSigLen != rightSigLen)
                {
                    return leftSigLen.CompareTo(rightSigLen);
                }

                for (var k = 0; k < leftSigLen; k++)
                {
                    var cmp = left[leftTrim + k].CompareTo(right[rightTrim + k]);
                    if (cmp != 0)
                    {
                        return cmp;
                    }
                }

                var rawLenCmp = (i - leftStart).CompareTo(j - rightStart);
                if (rawLenCmp != 0)
                {
                    return rawLenCmp;
                }
            }
            else
            {
                var cmp = char.ToUpperInvariant(left[i]).CompareTo(char.ToUpperInvariant(right[j]));
                if (cmp != 0)
                {
                    return cmp;
                }

                i++;
                j++;
            }
        }

        return (left.Length - i).CompareTo(right.Length - j);
    }

    private static int NaturalPathComparer(string left, string right)
    {
        var nameCmp = CompareNaturalNames(Path.GetFileName(left), Path.GetFileName(right));
        return nameCmp != 0 ? nameCmp : StringComparer.OrdinalIgnoreCase.Compare(left, right);
    }

    private static void AddFileIfSupported(FileInfo file, HashSet<string> unique, List<string> collected)
    {
        if (!file.Exists
            || file.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || !SupportedExtensionSet.Contains(file.Extension))
        {
            return;
        }

        if (unique.Add(file.FullName))
        {
            collected.Add(file.FullName);
        }
    }
}
