// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Buffers.Binary;

namespace OnceScreen.Core.Services;

// The Gaia cache also contains non-loading artwork. List only candidates; never bulk replace.
public static class DefaultScreenFiles
{
    internal static string ForGameRoot(string gameRoot) =>
        Path.Combine(gameRoot, "Documents", "res", "gaia", "images");

    public static string? ForAlbumFolder(string albumFolder) =>
        FindGameRoot(albumFolder, false) is { } root ? ForGameRoot(root) : null;

    internal static string? FindGameRoot(string folder, bool gaia)
    {
        var current = new DirectoryInfo(folder);
        foreach (var segment in gaia ? new[] { "images", "gaia", "res", "Documents" } : ["photo_local", "res", "Documents"])
        {
            if (current is null || !current.Name.Equals(segment, StringComparison.OrdinalIgnoreCase))
                return null;
            if (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return null;
            current = current.Parent;
        }

        return current is { Exists: true } && !current.Attributes.HasFlag(FileAttributes.ReparsePoint)
            ? current.FullName : null;
    }

    public static bool HasAlphaChannel(string filePath) => TryReadCandidate(new FileInfo(filePath), out var alpha) && alpha;

    internal static bool TryReadCandidate(FileInfo file, out bool hasAlpha)
    {
        hasAlpha = false;
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || !file.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileNameWithoutExtension(file.Name) is not { Length: 12 } stem
            || !stem.All(char.IsAsciiDigit))
            return false;

        try
        {
            Span<byte> header = stackalloc byte[29];
            using var stream = file.OpenRead();
            stream.ReadExactly(header);
            if (!header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                || !header[12..16].SequenceEqual("IHDR"u8)
                || BinaryPrimitives.ReadUInt32BigEndian(header[16..20]) != 1920
                || BinaryPrimitives.ReadUInt32BigEndian(header[20..24]) != 1080
                || header[24] != 8 || header[25] is not (2 or 6))
                return false;
            hasAlpha = header[25] == 6;
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
