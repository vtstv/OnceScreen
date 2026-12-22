// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Buffers.Binary;
using System.IO.Compression;

namespace OnceScreen.Core.Services;

/// <summary>Validate the deliberately narrow prepared PNG format before a collection is accepted.
/// Bound both compressed and decompressed data; do not delegate untrusted archives to an image decoder.</summary>
internal static class CollectionPngValidation
{
    internal const int MaxImageBytes = 16 * 1024 * 1024;
    private static readonly uint[] CrcTable = CreateCrcTable();

    internal static void Validate(byte[] png, CancellationToken cancellationToken)
    {
        if (png.Length < 45 || png.Length > MaxImageBytes ||
            !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("A collection image must be a prepared PNG.");

        var offset = 8;
        var channels = 0;
        var hasData = false;
        var endedData = false;
        var ended = false;
        var hasPalette = false;
        var ancillary = new HashSet<string>(StringComparer.Ordinal);
        using var idat = new MemoryStream();
        while (offset < png.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (png.Length - offset < 12)
                throw new InvalidDataException("Truncated PNG chunk.");
            var length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            if (length > (uint)(png.Length - offset - 12))
                throw new InvalidDataException("Invalid PNG chunk length.");

            var n = (int)length;
            var type = png.AsSpan(offset + 4, 4);
            var data = png.AsSpan(offset + 8, n);
            var crc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + 8 + n, 4));
            foreach (var b in type)
                if (b is not (>= (byte)'A' and <= (byte)'Z') and not (>= (byte)'a' and <= (byte)'z'))
                    throw new InvalidDataException("Invalid PNG chunk name.");
            if ((type[2] & 0x20) != 0 || Crc32(png.AsSpan(offset + 4, n + 4)) != crc)
                throw new InvalidDataException("Invalid PNG chunk checksum.");

            if (offset == 8)
            {
                if (!type.SequenceEqual("IHDR"u8) || n != 13 ||
                    BinaryPrimitives.ReadUInt32BigEndian(data[..4]) != 1920 ||
                    BinaryPrimitives.ReadUInt32BigEndian(data[4..8]) != 1080 ||
                    data[8] != 8 || data[9] is not (2 or 6) ||
                    data[10] != 0 || data[11] != 0 || data[12] != 0)
                    throw new InvalidDataException("Collection images must be non-interlaced Full HD RGB/RGBA PNGs.");
                channels = data[9] == 2 ? 3 : 4;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (endedData)
                    throw new InvalidDataException("Separated PNG data chunks.");
                hasData = true;
                idat.Write(data);
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                if (hasPalette || hasData || n is < 3 or > 768 || n % 3 != 0)
                    throw new InvalidDataException("Invalid PNG palette.");
                hasPalette = true;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (!hasData || n != 0 || offset + 12 != png.Length)
                    throw new InvalidDataException("Invalid PNG ending.");
                ended = true;
                break;
            }
            else
            {
                // A portable pack contains image pixels, not camera EXIF, comments, arbitrary
                // compressed metadata, animation, or auxiliary payloads. The app always
                // prepares a fresh sRGB image before storage.
                var chunk = System.Text.Encoding.ASCII.GetString(type);
                var allowed = chunk switch
                {
                    "sRGB" => n == 1 && data[0] <= 3,
                    "gAMA" => n == 4 && BinaryPrimitives.ReadUInt32BigEndian(data) > 0,
                    "cHRM" => n == 32,
                    "pHYs" => n == 9 && data[8] <= 1,
                    "sBIT" => n == channels && data.ToArray().All(x => x is >= 1 and <= 8),
                    "bKGD" => n == 6,
                    _ => false
                };
                if (!allowed || hasData || !ancillary.Add(chunk))
                    throw new InvalidDataException("Unsupported or duplicate metadata in prepared PNG.");
            }
            if (hasData && !type.SequenceEqual("IDAT"u8))
                endedData = true;
            offset += n + 12;
        }

        if (!ended || idat.Length < 6)
            throw new InvalidDataException("Incomplete PNG.");

        // Do not inflate arbitrary lengths, even if a tiny file claims to be Full HD.
        idat.Position = 0;
        using var inflater = new ZLibStream(idat, CompressionMode.Decompress);
        var scanline = new byte[1920 * channels + 1];
        ulong a = 1, bChecksum = 0;
        try
        {
            for (var y = 0; y < 1080; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                inflater.ReadExactly(scanline);
                if (scanline[0] > 4)
                    throw new InvalidDataException("Invalid PNG row filter.");
                foreach (var value in scanline) { a += value; bChecksum += a; }
                a %= 65521;
                bChecksum %= 65521;
            }
            if (inflater.ReadByte() != -1)
                throw new InvalidDataException("Image exceeds expected Full HD pixel count.");
            var expectedAdler = BinaryPrimitives.ReadUInt32BigEndian(idat.GetBuffer().AsSpan((int)idat.Length - 4, 4));
            if ((uint)((bChecksum << 16) | a) != expectedAdler)
                throw new InvalidDataException("Invalid PNG image checksum.");
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Truncated PNG pixels.", ex);
        }
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xffffffffu;
        foreach (var b in bytes)
            crc = CrcTable[(int)((crc ^ b) & 0xff)] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (var i = 0; i < table.Length; i++)
        {
            var n = (uint)i;
            for (var bit = 0; bit < 8; bit++)
                n = (n & 1) != 0 ? (n >> 1) ^ 0xedb88320u : n >> 1;
            table[i] = n;
        }
        return table;
    }
}
