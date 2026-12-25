// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

/// <summary>Local, self-contained collections. Images are content-addressed and manifests
/// are replaced atomically. No method writes into a game installation.</summary>
public sealed class CollectionService
{
    public const int FormatVersion = 1;
    public const int MaxScreens = 128;
    public const long MaxTotalImageBytes = 512L * 1024 * 1024;
    public const string FileExtension = ".oncescreen";
    private const int MaxManifestBytes = 64 * 1024;
    private const long MaxArchiveBytes = MaxTotalImageBytes + MaxManifestBytes + 1024 * 1024;
    private const string ManifestFileName = "manifest.json";
    private const string ImagesDirectory = "images";
    private readonly string _rootDirectory;

    public CollectionService(string? rootDirectory = null)
    {
        _rootDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "OnceScreen", "Collections")));
    }

    /// <summary>List registered collections without decoding every image.
    /// Individual image integrity is checked before use or export.</summary>
    public async Task<IReadOnlyList<CollectionManifest>> ListAsync(CancellationToken cancellationToken = default)
    {
        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<CollectionManifest>();
        foreach (var directory in Directory.EnumerateDirectories(_rootDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(directory);
            if (!Guid.TryParseExact(name, "N", out var id) ||
                id == Guid.Empty || !string.Equals(name, id.ToString("N"), StringComparison.Ordinal))
                continue;
            try
            {
                results.Add(await LoadCoreAsync(id, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                // A damaged or unrelated local directory must not hide valid collections.
                // Leave it untouched for manual recovery.
            }
        }
        return results.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Id).ToArray();
    }

    public async Task<CollectionManifest> LoadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        return await LoadCoreAsync(id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CollectionManifest> CreateAsync(string name, CancellationToken cancellationToken = default)
    {
        var manifest = new CollectionManifest(FormatVersion, Guid.NewGuid(), NormalizeName(name), []);
        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        return await CreateStagedAsync(manifest, null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CollectionManifest> RenameAsync(Guid id, string name, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeName(name);
        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        var manifest = (await LoadCoreAsync(id, cancellationToken).ConfigureAwait(false)) with { Name = normalized };
        await SaveManifestAsync(CollectionDirectory(id), manifest, cancellationToken).ConfigureAwait(false);
        return manifest;
    }

    public Task<CollectionManifest> UpsertAsync(Guid id, string slotFileName, byte[] preparedPng,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preparedPng);
        return UpsertManyAsync(id, new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            [NormalizeSlot(slotFileName)] = preparedPng
        }, cancellationToken);
    }

    /// <summary>Reads an existing default-screen PNG for capturing into a collection. Preserves exact bytes
    /// when it already satisfies collection PNG validation; otherwise re-encodes as Full HD RGB/RGBA PNG.</summary>
    public static async Task<byte[]> ReadPreparedOrReencodeAsync(
        string filePath,
        IImageOptimizerService optimizer,
        ImageFitMode fitMode,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(optimizer);

        var file = new FileInfo(filePath);
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Source default screen is missing or unsafe.");

        if (file.Length <= CollectionPngValidation.MaxImageBytes)
        {
            var bytes = await ReadFileAsync(filePath, CollectionPngValidation.MaxImageBytes, cancellationToken).ConfigureAwait(false);
            try
            {
                CollectionPngValidation.Validate(bytes, cancellationToken);
                return bytes;
            }
            catch (InvalidDataException)
            {
                // Fall through and re-encode cleanly without auxiliary chunks.
            }
        }

        var options = new ImageOptimizationOptions(
            ResolutionPreset.FullHd16x9,
            fitMode,
            EnableQuantization: false,
            PreserveAlpha: DefaultScreenFiles.HasAlphaChannel(filePath));
        return (await optimizer.OptimizeAsync(filePath, options, cancellationToken).ConfigureAwait(false)).PngBytes;
    }

    /// <summary>All inputs are validated first, then images stored, then one manifest committed.
    /// A failed or cancelled operation leaves the old collection mapping intact.</summary>
    public async Task<CollectionManifest> UpsertManyAsync(Guid id, IReadOnlyDictionary<string, byte[]> preparedPngs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preparedPngs);
        if (preparedPngs.Count is < 1 or > MaxScreens)
            throw new InvalidDataException("Invalid collection replacement count.");

        // CPU-heavy validation must not run on the calling UI thread.
        var inputs = await Task.Run(() =>
        {
            var result = new Dictionary<string, (CollectionScreen Screen, byte[] Bytes)>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var (key, bytes) in preparedPngs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var slot = NormalizeSlot(key);
                ArgumentNullException.ThrowIfNull(bytes);
                total = checked(total + bytes.LongLength);
                if (total > MaxTotalImageBytes)
                    throw new InvalidDataException("Collection exceeds its image size limit.");
                CollectionPngValidation.Validate(bytes, cancellationToken);
                var screen = new CollectionScreen(slot, Hash(bytes), bytes.LongLength);
                if (!result.TryAdd(slot, (screen, bytes)))
                    throw new InvalidDataException("Duplicate collection screen.");
            }
            return result;
        }, cancellationToken).ConfigureAwait(false);

        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        var old = await LoadCoreAsync(id, cancellationToken).ConfigureAwait(false);
        var updated = old.Screens.ToDictionary(x => x.SlotFileName, StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs.Values)
            updated[input.Screen.SlotFileName] = input.Screen;
        var manifest = old with { Screens = updated.Values.OrderBy(x => x.SlotFileName, StringComparer.Ordinal).ToList() };
        ValidateManifest(manifest);

        var directory = CollectionDirectory(id);
        var createdPaths = new List<string>();
        try
        {
            foreach (var input in inputs.Values.GroupBy(x => x.Screen.Sha256, StringComparer.Ordinal).Select(x => x.First()))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = LocalImagePath(directory, input.Screen.Sha256);
                // The input buffer is not retained and the written bytes must match its recorded digest.
                if (Hash(input.Bytes) != input.Screen.Sha256)
                    throw new InvalidDataException("Collection input changed during preparation.");
                if (File.Exists(path))
                {
                    var existing = await ReadFileAsync(path, CollectionPngValidation.MaxImageBytes, cancellationToken).ConfigureAwait(false);
                    if (existing.LongLength != input.Screen.SizeBytes || Hash(existing) != input.Screen.Sha256)
                        throw new InvalidDataException("Existing collection image is damaged.");
                }
                else
                {
                    await WriteAtomicAsync(path, input.Bytes, overwrite: false, cancellationToken).ConfigureAwait(false);
                    createdPaths.Add(path);
                }
            }
            await SaveManifestAsync(directory, manifest, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The previous manifest does not reference these newly-created files. No orphan
            // should be left when a subsequent write, validation or manifest swap fails.
            foreach (var path in createdPaths) TryDeleteFile(path);
            throw;
        }
        // Only now remove previously referenced images no longer referenced by the new manifest.
        CleanupUnreferenced(directory, old, manifest);
        return manifest;
    }

    public Task<CollectionManifest> RemoveScreenAsync(Guid id, string slotFileName, CancellationToken cancellationToken = default)
        => RemoveScreensAsync(id, [slotFileName], cancellationToken);

    /// <summary>Remove exactly the selected members with a single manifest commit. No game
    /// files are touched, and content shared by remaining members is preserved.</summary>
    public async Task<CollectionManifest> RemoveScreensAsync(Guid id, IReadOnlyCollection<string> slotFileNames,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(slotFileNames);
        if (slotFileNames.Count is < 1 or > MaxScreens)
            throw new InvalidDataException("Invalid collection removal count.");
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in slotFileNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!selected.Add(NormalizeSlot(name)))
                throw new InvalidDataException("Duplicate collection screen.");
        }

        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        var old = await LoadCoreAsync(id, cancellationToken).ConfigureAwait(false);
        if (selected.Count != old.Screens.Count(screen => selected.Contains(screen.SlotFileName)))
            throw new InvalidDataException("One or more selected screens are no longer in this collection.");

        var manifest = old with { Screens = old.Screens.Where(screen => !selected.Contains(screen.SlotFileName)).ToList() };
        var directory = CollectionDirectory(id);
        await SaveManifestAsync(directory, manifest, cancellationToken).ConfigureAwait(false);
        CleanupUnreferenced(directory, old, manifest);
        return manifest;
    }

    public async Task<string> GetVerifiedImagePathAsync(Guid id, string slotFileName, CancellationToken cancellationToken = default)
    {
        var slot = NormalizeSlot(slotFileName);
        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        var manifest = await LoadCoreAsync(id, cancellationToken).ConfigureAwait(false);
        var screen = manifest.Screens.FirstOrDefault(x => x.SlotFileName == slot)
            ?? throw new InvalidDataException("Screen is not part of this collection.");
        var directory = CollectionDirectory(id);
        _ = await ReadVerifiedImageAsync(directory, screen, cancellationToken).ConfigureAwait(false);
        return LocalImagePath(directory, screen.Sha256);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        _ = await LoadCoreAsync(id, cancellationToken).ConfigureAwait(false);
        var directory = CollectionDirectory(id);
        CheckTree(directory);
        cancellationToken.ThrowIfCancellationRequested();
        // Detach the directory first: a partial cleanup cannot leave a registered invalid manifest.
        var trash = Path.Combine(_rootDirectory, ".deleted-" + Guid.NewGuid().ToString("N"));
        Directory.Move(directory, trash);
        TryRemoveStage(trash);
    }

    public async Task ExportAsync(Guid id, string destinationPath, CancellationToken cancellationToken = default)
    {
        var destination = RequirePackPath(destinationPath);
        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        var manifest = await LoadCoreAsync(id, cancellationToken).ConfigureAwait(false);
        if (manifest.Screens.Count == 0)
            throw new InvalidDataException("An empty collection cannot be exported.");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("The destination already exists.");
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, ".oncescreen-export-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var output = OpenNew(temporary))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: false))
            {
                var manifestEntry = archive.CreateEntry(ManifestFileName, CompressionLevel.Optimal);
                await using (var stream = manifestEntry.Open())
                {
                    await stream.WriteAsync(ManifestBytes(manifest), cancellationToken).ConfigureAwait(false);
                }
                var directory = CollectionDirectory(id);
                foreach (var screen in manifest.Screens.GroupBy(x => x.Sha256, StringComparer.Ordinal).Select(x => x.First()))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var bytes = await ReadVerifiedImageAsync(directory, screen, cancellationToken).ConfigureAwait(false);
                    var entry = archive.CreateEntry(ArchiveImageName(screen.Sha256), CompressionLevel.NoCompression);
                    await using var entryStream = entry.Open();
                    await entryStream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false);
        }
        finally { TryDeleteFile(temporary); }
    }

    public async Task<CollectionManifest> ImportAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        var source = RequirePackPath(sourcePath);
        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        using var stream = OpenRead(source);
        var count = VerifyArchiveHeader(stream);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        if (archive.Entries.Count != count)
            throw new InvalidDataException("Invalid collection archive entry count.");

        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateArchiveEntry(entry);
            if (!entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException("Duplicate archive entry.");
        }
        if (!entries.TryGetValue(ManifestFileName, out var manifestEntry) || manifestEntry.FullName != ManifestFileName)
            throw new InvalidDataException("Missing collection manifest.");
        var bytes = await ReadEntryAsync(manifestEntry, MaxManifestBytes, cancellationToken).ConfigureAwait(false);
        var original = ParseManifest(bytes);
        if (original.Screens.Count == 0)
            throw new InvalidDataException("An empty collection cannot be imported.");

        var unique = original.Screens.GroupBy(x => x.Sha256, StringComparer.Ordinal).Select(x => x.First()).ToList();
        if (entries.Count != unique.Count + 1)
            throw new InvalidDataException("Unexpected collection archive entries.");
        foreach (var screen in unique)
        {
            var file = ArchiveImageName(screen.Sha256);
            if (!entries.TryGetValue(file, out var entry) || entry.FullName != file || entry.Length != screen.SizeBytes)
                throw new InvalidDataException("Missing or incorrectly sized collection image.");
        }

        // Importing always creates a new local identity; it cannot overwrite an existing collection.
        var imported = original with { Id = Guid.NewGuid() };
        return await CreateStagedAsync(imported, async (directory, token) =>
        {
            foreach (var screen in unique)
            {
                token.ThrowIfCancellationRequested();
                var image = await ReadEntryAsync(entries[ArchiveImageName(screen.Sha256)], CollectionPngValidation.MaxImageBytes, token)
                    .ConfigureAwait(false);
                await VerifyImageAsync(image, screen, token).ConfigureAwait(false);
                await WriteAtomicAsync(LocalImagePath(directory, screen.Sha256), image, false, token).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CollectionManifest> CreateStagedAsync(CollectionManifest manifest,
        Func<string, CancellationToken, Task>? populate, CancellationToken ct)
    {
        ValidateManifest(manifest);
        var stage = Path.Combine(_rootDirectory, ".staging-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(stage);
            Directory.CreateDirectory(Path.Combine(stage, ImagesDirectory));
            if (populate is not null)
                await populate(stage, ct).ConfigureAwait(false);
            await SaveManifestAsync(stage, manifest, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage, CollectionDirectory(manifest.Id));
            return manifest;
        }
        finally { TryRemoveStage(stage); }
    }

    private async Task<CollectionManifest> LoadCoreAsync(Guid id, CancellationToken ct)
    {
        var directory = CollectionDirectory(id);
        EnsureDirectory(directory);
        EnsureDirectory(Path.Combine(directory, ImagesDirectory));
        var bytes = await ReadFileAsync(Path.Combine(directory, ManifestFileName), MaxManifestBytes, ct).ConfigureAwait(false);
        var manifest = ParseManifest(bytes);
        if (manifest.Id != id)
            throw new InvalidDataException("Local collection identity mismatch.");
        return manifest;
    }

    private static CollectionManifest ParseManifest(byte[] bytes)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize(bytes, CollectionJsonContext.Default.CollectionManifest)
                ?? throw new InvalidDataException("Missing collection metadata.");
            ValidateManifest(manifest);
            return manifest;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid collection manifest.", ex); }
    }

    private static byte[] ManifestBytes(CollectionManifest manifest)
    {
        ValidateManifest(manifest);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, CollectionJsonContext.Default.CollectionManifest);
        if (bytes.Length > MaxManifestBytes)
            throw new InvalidDataException("Collection manifest is too large.");
        return bytes;
    }

    private static Task SaveManifestAsync(string directory, CollectionManifest manifest, CancellationToken ct)
    {
        EnsureDirectory(directory);
        return WriteAtomicAsync(Path.Combine(directory, ManifestFileName), ManifestBytes(manifest), overwrite: true, ct);
    }

    private static void ValidateManifest(CollectionManifest manifest)
    {
        if (manifest.FormatVersion != FormatVersion || manifest.Id == Guid.Empty ||
            NormalizeName(manifest.Name) != manifest.Name || manifest.Screens == null ||
            manifest.Screens.Count > MaxScreens)
            throw new InvalidDataException("Unsupported or invalid collection manifest.");
        var slots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        long total = 0;
        foreach (var screen in manifest.Screens)
        {
            if (screen is null || NormalizeSlot(screen.SlotFileName) != screen.SlotFileName ||
                !slots.Add(screen.SlotFileName) || !IsSha256(screen.Sha256) ||
                screen.SizeBytes is < 45 or > CollectionPngValidation.MaxImageBytes)
                throw new InvalidDataException("Invalid or duplicate collection screen.");
            if (sizes.TryGetValue(screen.Sha256, out var size))
            {
                if (size != screen.SizeBytes)
                    throw new InvalidDataException("Inconsistent collection image sizes.");
            }
            else
            {
                sizes.Add(screen.Sha256, screen.SizeBytes);
                total = checked(total + screen.SizeBytes);
                if (total > MaxTotalImageBytes)
                    throw new InvalidDataException("Collection exceeds its image size limit.");
            }
        }
    }

    private static string NormalizeName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 120 || trimmed.Any(char.IsControl))
            throw new InvalidDataException("Collection names must have 1–120 characters.");
        return trimmed;
    }

    private static string NormalizeSlot(string? slot)
    {
        if (slot is null || slot.Length != 16 || !slot.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            !slot.AsSpan(0, 12).ToString().All(char.IsAsciiDigit))
            throw new InvalidDataException("A collection must use an existing numeric default-screen filename.");
        return slot.ToLowerInvariant();
    }

    private static bool IsSha256(string? hash) =>
        hash is { Length: 64 } && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private string CollectionDirectory(Guid id)
    {
        if (id == Guid.Empty) throw new InvalidDataException("Invalid collection identity.");
        return Path.Combine(_rootDirectory, id.ToString("N"));
    }

    private static string ArchiveImageName(string hash)
    {
        if (!IsSha256(hash)) throw new InvalidDataException("Invalid image digest.");
        return $"images/{hash}.png";
    }

    private static string LocalImagePath(string directory, string hash)
    {
        if (!IsSha256(hash)) throw new InvalidDataException("Invalid image digest.");
        EnsureDirectory(directory);
        var images = Path.Combine(directory, ImagesDirectory);
        EnsureDirectory(images);
        return Path.Combine(images, hash + ".png");
    }

    private static async Task<byte[]> ReadVerifiedImageAsync(string directory, CollectionScreen screen, CancellationToken ct)
    {
        var bytes = await ReadFileAsync(LocalImagePath(directory, screen.Sha256), CollectionPngValidation.MaxImageBytes, ct).ConfigureAwait(false);
        await VerifyImageAsync(bytes, screen, ct).ConfigureAwait(false);
        return bytes;
    }

    private static Task VerifyImageAsync(byte[] bytes, CollectionScreen screen, CancellationToken ct) =>
        Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (bytes.LongLength != screen.SizeBytes || Hash(bytes) != screen.Sha256)
                throw new InvalidDataException("Collection image integrity check failed.");
            CollectionPngValidation.Validate(bytes, ct);
        }, ct);

    private static string RequirePackPath(string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        var path = Path.GetFullPath(file);
        if (!Path.GetExtension(path).Equals(FileExtension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A collection file must use the .oncescreen extension.");
        return path;
    }

    // Only the single-volume ZIP32 archives produced by this format are accepted.
    // Preflight the EOCD so a giant central directory cannot exhaust memory before our entry checks.
    private static int VerifyArchiveHeader(FileStream stream)
    {
        if (stream.Length is < 22 or > MaxArchiveBytes)
            throw new InvalidDataException("Collection archive exceeds its size limit.");
        Span<byte> eocd = stackalloc byte[22];
        stream.Seek(-22, SeekOrigin.End);
        stream.ReadExactly(eocd);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(eocd[10..12]);
        var centralSize = BinaryPrimitives.ReadUInt32LittleEndian(eocd[12..16]);
        var centralOffset = BinaryPrimitives.ReadUInt32LittleEndian(eocd[16..20]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(eocd[..4]) != 0x06054b50 ||
            BinaryPrimitives.ReadUInt32LittleEndian(eocd[4..8]) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(eocd[8..10]) != count ||
            count is < 2 or > MaxScreens + 1 ||
            centralSize is < 46 or > 64 * 1024 ||
            (long)centralOffset + centralSize != stream.Length - 22 ||
            BinaryPrimitives.ReadUInt16LittleEndian(eocd[20..22]) != 0)
            throw new InvalidDataException("Invalid or unsupported collection ZIP structure.");
        stream.Position = 0;
        return count;
    }

    private static void ValidateArchiveEntry(ZipArchiveEntry entry)
    {
        var name = entry.FullName;
        var isManifest = name == ManifestFileName;
        var isImage = name.Length == 75 && name.StartsWith("images/", StringComparison.Ordinal) &&
            name.EndsWith(".png", StringComparison.Ordinal) && IsSha256(name[7..71]);
        // There is no extraction by entry name and there are no directory entries. Refuse symlinks,
        // junctions, special files, alternate path spellings and any extra payloads.
        var unixKind = (entry.ExternalAttributes >> 16) & 0xF000;
        var dosAttributes = (FileAttributes)(entry.ExternalAttributes & 0xffff);
        var limit = isManifest ? MaxManifestBytes : CollectionPngValidation.MaxImageBytes;
        if ((!isManifest && !isImage) || unixKind is not (0 or 0x8000) ||
            (dosAttributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
            entry.Length <= 0 || entry.Length > limit || entry.CompressedLength <= 0 ||
            entry.CompressedLength > limit + 65536L)
            throw new InvalidDataException("Invalid or unexpected collection archive entry.");
    }

    private static async Task<byte[]> ReadEntryAsync(ZipArchiveEntry entry, int limit, CancellationToken ct)
    {
        await using var stream = entry.Open();
        return await ReadLimitedAsync(stream, entry.Length, limit, ct).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadFileAsync(string path, int limit, CancellationToken ct)
    {
        await using var stream = OpenRead(path);
        return await ReadLimitedAsync(stream, stream.Length, limit, ct).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream stream, long length, int limit, CancellationToken ct)
    {
        if (length <= 0 || length > limit)
            throw new InvalidDataException("Collection data exceeds its size limit.");
        var result = new byte[(int)length];
        try
        {
            await stream.ReadExactlyAsync(result.AsMemory(), ct).ConfigureAwait(false);
            var extra = new byte[1];
            if (await stream.ReadAsync(extra.AsMemory(), ct).ConfigureAwait(false) != 0)
                throw new InvalidDataException("Collection entry contains more data than declared.");
            return result;
        }
        catch (EndOfStreamException ex) { throw new InvalidDataException("Collection entry is truncated.", ex); }
    }

    private static FileStream OpenRead(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("Collection files must not be links or directories.");
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private static FileStream OpenNew(string path) => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
        FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static async Task WriteAtomicAsync(string destination, byte[] bytes, bool overwrite, CancellationToken ct)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, ".write-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (File.Exists(destination) && File.GetAttributes(destination).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Collection file must not be a link.");
            await using (var stream = OpenNew(temporary))
            {
                await stream.WriteAsync(bytes.AsMemory(), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite);
        }
        finally { TryDeleteFile(temporary); }
    }

    private async Task<FileStream> AcquireAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_rootDirectory);
        EnsureDirectory(_rootDirectory);
        var lockFile = Path.Combine(_rootDirectory, ".collection.lock");
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(lockFile) && File.GetAttributes(lockFile).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Invalid collection lock file.");
            try { return new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 50)
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
    }

    private static void EnsureDirectory(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Collection directory is missing or is a link.");
    }

    private static void CheckTree(string directory)
    {
        EnsureDirectory(directory);
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Collection contains a link.");
            if (attributes.HasFlag(FileAttributes.Directory))
                CheckTree(path);
        }
    }

    private void TryRemoveStage(string directory)
    {
        // This helper only handles our own staging/deletion directories directly below the root.
        var full = Path.GetFullPath(directory);
        var name = Path.GetFileName(full);
        if (!string.Equals(Path.GetDirectoryName(full), _rootDirectory, StringComparison.OrdinalIgnoreCase) ||
            !(name.StartsWith(".staging-", StringComparison.Ordinal) || name.StartsWith(".deleted-", StringComparison.Ordinal)))
            throw new ArgumentException("Unsafe staging path.", nameof(directory));
        if (!Directory.Exists(full)) return;
        try
        {
            CheckTree(full);
            Directory.Delete(full, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // A hidden incomplete stage is never registered or used by the app.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void CleanupUnreferenced(string directory, CollectionManifest old, CollectionManifest current)
    {
        var keep = current.Screens.Select(x => x.Sha256).ToHashSet(StringComparer.Ordinal);
        foreach (var hash in old.Screens.Select(x => x.Sha256).Distinct(StringComparer.Ordinal))
            if (!keep.Contains(hash))
                TryDeleteFile(LocalImagePath(directory, hash));
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    WriteIndented = true)]
[JsonSerializable(typeof(CollectionManifest))]
internal sealed partial class CollectionJsonContext : JsonSerializerContext;
