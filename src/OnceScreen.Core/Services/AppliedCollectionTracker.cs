// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

/// <summary>Tracks previously applied screens locally and only reads game files to detect changes.
/// Registry paths and application history are never part of a portable collection.</summary>
public sealed class AppliedCollectionTracker
{
    private const int RegistryVersion = 1;
    private const int MaxEntries = 4096;
    private const int MaxRegistryBytes = 4 * 1024 * 1024;
    private const long MaxGameFileBytes = 128L * 1024 * 1024;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly string _registryPath;

    public AppliedCollectionTracker(string? registryPath = null)
    {
        _registryPath = Path.GetFullPath(registryPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "OnceScreen", "applied-collections.json"));
    }

    /// <summary>Only explicitly applied members are recorded. Another pack applied to the same
    /// installation and slot supersedes that slot, without dropping unaffected members.</summary>
    public async Task RecordAsync(string folder, Guid packId, IReadOnlyList<CollectionScreen> entries,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeFolder(folder);
        if (packId == Guid.Empty)
            throw new InvalidDataException("A collection identifier is required.");
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count is 0 or > CollectionService.MaxScreens)
            throw new InvalidDataException("Invalid applied collection member count.");
        var updates = new Dictionary<string, AppliedCollectionExpectation>(Names);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(entry);
            var name = NormalizeName(entry.SlotFileName);
            var sha = NormalizeHash(entry.Sha256);
            if (!updates.TryAdd(name, new AppliedCollectionExpectation(normalized, packId, name, sha)))
                throw new InvalidDataException("Duplicate applied screen.");
        }

        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        var existing = await ReadAsync(cancellationToken).ConfigureAwait(false);
        var merged = existing.Where(e => !Names.Equals(e.Folder, normalized) || !updates.ContainsKey(e.FileName))
            .Concat(updates.Values).ToList();
        await WriteAsync(merged, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AppliedCollectionExpectation>> GetAsync(string folder,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeFolder(folder);
        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        var entries = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return entries.Where(e => Names.Equals(e.Folder, normalized))
            .OrderBy(e => e.FileName, Names).ToArray();
    }

    /// <summary>Forget an expectation when the user intentionally replaces or restores that
    /// screen; null fileName means all previously applied collection screens in this installation.</summary>
    public async Task ForgetAsync(string folder, string? fileName = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeFolder(folder);
        var name = fileName is null ? null : NormalizeName(fileName);
        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        var entries = await ReadAsync(cancellationToken).ConfigureAwait(false);
        var remaining = entries.Where(e => !Names.Equals(e.Folder, normalized)
            || (name is not null && !Names.Equals(e.FileName, name))).ToList();
        if (remaining.Count != entries.Count)
            await WriteAsync(remaining, cancellationToken).ConfigureAwait(false);
    }

    public async Task ForgetPackAsync(Guid packId, CancellationToken cancellationToken = default)
    {
        if (packId == Guid.Empty)
            throw new InvalidDataException("A collection identifier is required.");
        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        var entries = await ReadAsync(cancellationToken).ConfigureAwait(false);
        var remaining = entries.Where(e => e.PackId != packId).ToList();
        if (remaining.Count != entries.Count)
            await WriteAsync(remaining, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Forget deleted collection members across local installations, without affecting
    /// any other pack's expectation for the same screen. The registry alone is changed.</summary>
    public async Task ForgetPackScreensAsync(Guid packId, IReadOnlyCollection<string> slotFileNames,
        CancellationToken cancellationToken = default)
    {
        if (packId == Guid.Empty)
            throw new InvalidDataException("A collection identifier is required.");
        ArgumentNullException.ThrowIfNull(slotFileNames);
        if (slotFileNames.Count is < 1 or > CollectionService.MaxScreens)
            throw new InvalidDataException("Invalid applied collection member count.");
        var selected = new HashSet<string>(Names);
        foreach (var name in slotFileNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!selected.Add(NormalizeName(name)))
                throw new InvalidDataException("Duplicate applied screen.");
        }

        using var gate = await AcquireAsync(cancellationToken).ConfigureAwait(false);
        var entries = await ReadAsync(cancellationToken).ConfigureAwait(false);
        var remaining = entries.Where(e => e.PackId != packId || !selected.Contains(e.FileName)).ToList();
        if (remaining.Count != entries.Count)
            await WriteAsync(remaining, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns only different, missing or incompatible previously applied entries.
    /// No files are created, replaced, or restored in a game installation.</summary>
    public async Task<IReadOnlyList<AppliedCollectionDifference>> DetectDifferencesAsync(string folder,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeFolder(folder);
        var expected = await GetAsync(normalized, cancellationToken).ConfigureAwait(false);
        var differences = new List<AppliedCollectionDifference>();
        if (expected.Count == 0) return differences;

        var folderState = DirectoryState(normalized);
        foreach (var item in expected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = folderState is BatchScreenState.Applied
                ? await InspectTargetAsync(normalized, item, cancellationToken).ConfigureAwait(false)
                : folderState;
            if (state != BatchScreenState.Applied)
                differences.Add(new AppliedCollectionDifference(item, state));
        }
        return differences;
    }

    private static async Task<BatchScreenState> InspectTargetAsync(string folder,
        AppliedCollectionExpectation item, CancellationToken ct)
    {
        var file = new FileInfo(Path.Combine(folder, item.FileName));
        try
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(file.FullName); }
            catch (FileNotFoundException) { return BatchScreenState.Missing; }
            catch (DirectoryNotFoundException) { return BatchScreenState.Missing; }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0
                || file.Length is < 29 or > MaxGameFileBytes
                || !DefaultScreenFiles.TryReadCandidate(file, out _))
                return BatchScreenState.Invalid;

            // Revalidate parent ancestry before opening the file; hold a read-only handle
            // that does not share with writers while hashing exact on-disk bytes.
            if (DirectoryState(folder) != BatchScreenState.Applied)
                return BatchScreenState.Invalid;
            await using var stream = new FileStream(file.FullName, FileMode.Open,
                FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length is < 29 or > MaxGameFileBytes)
                return BatchScreenState.Invalid;
            var sha = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
            return Names.Equals(item.Sha256, sha) ? BatchScreenState.Applied : BatchScreenState.Changed;
        }
        catch (FileNotFoundException) { return BatchScreenState.Missing; }
        catch (DirectoryNotFoundException) { return BatchScreenState.Missing; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return BatchScreenState.Invalid; }
    }

    private static string NormalizeFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || folder.Length > 2048)
            throw new InvalidDataException("Choose a fully qualified default-screen folder.");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var directory = new DirectoryInfo(path);
        foreach (var segment in new[] { "images", "gaia", "res", "Documents" })
        {
            if (directory is null || !Names.Equals(directory.Name, segment))
                throw new InvalidDataException("Invalid default-screen folder.");
            directory = directory.Parent;
        }
        if (directory is null)
            throw new InvalidDataException("Invalid game root.");
        return path;
    }

    private static string NormalizeName(string? name)
    {
        if (name is null || name.Length != 16 || !name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || !name[..12].All(char.IsAsciiDigit))
            throw new InvalidDataException("Invalid default-screen file name.");
        return name.ToLowerInvariant();
    }

    private static string NormalizeHash(string? sha)
    {
        if (sha is null || sha.Length != 64 || !sha.All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid expected SHA-256 digest.");
        return sha.ToLowerInvariant();
    }

    // Missing folders still have expectations (e.g. a game update clears its cache).
    // Never follow a reparse point even in an ancestor directory.
    private static BatchScreenState DirectoryState(string path)
    {
        try
        {
            var missing = false;
            for (DirectoryInfo? current = new(path); current is not null; current = current.Parent)
            {
                try
                {
                    var attributes = File.GetAttributes(current.FullName);
                    if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                        return BatchScreenState.Invalid;
                }
                catch (FileNotFoundException) { missing = true; }
                catch (DirectoryNotFoundException) { missing = true; }
            }
            return missing ? BatchScreenState.Missing : BatchScreenState.Applied;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return BatchScreenState.Invalid; }
    }

    private async Task<FileStream> AcquireAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(_registryPath)!;
        if (DirectoryState(directory) == BatchScreenState.Invalid)
            throw new InvalidDataException("The applied collection registry directory is unsafe.");
        Directory.CreateDirectory(directory);
        if (DirectoryState(directory) != BatchScreenState.Applied)
            throw new InvalidDataException("The applied collection registry directory is unsafe.");
        var lockPath = _registryPath + ".lock";
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(lockPath) && File.GetAttributes(lockPath).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("The applied collection registry lock is unsafe.");
            try { return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 50)
            {
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<List<AppliedCollectionExpectation>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_registryPath))
            return [];
        if (File.GetAttributes(_registryPath).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("The applied collection registry is unsafe.");

        await using var stream = new FileStream(_registryPath, FileMode.Open, FileAccess.Read,
            FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length is <= 0 or > MaxRegistryBytes)
            throw new InvalidDataException("Invalid applied collection registry size.");
        var registry = await JsonSerializer.DeserializeAsync(stream, AppliedCollectionJsonContext.Default.AppliedCollectionRegistry, ct)
            .ConfigureAwait(false);
        if (registry is null || registry.Version != RegistryVersion || registry.Entries is null)
            throw new InvalidDataException("Unsupported or damaged applied collection registry.");
        Validate(registry.Entries);
        return registry.Entries;
    }

    private async Task WriteAsync(List<AppliedCollectionExpectation> entries, CancellationToken ct)
    {
        Validate(entries);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            new AppliedCollectionRegistry(RegistryVersion, entries.OrderBy(e => e.Folder, Names)
                .ThenBy(e => e.FileName, Names).ToList()),
            AppliedCollectionJsonContext.Default.AppliedCollectionRegistry);
        if (bytes.Length > MaxRegistryBytes)
            throw new InvalidDataException("Applied collection registry limit exceeded.");
        if (File.Exists(_registryPath) && File.GetAttributes(_registryPath).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("The applied collection registry is unsafe.");

        var temporary = Path.Combine(Path.GetDirectoryName(_registryPath)!,
            ".applied-collections-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, _registryPath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void Validate(List<AppliedCollectionExpectation> entries)
    {
        if (entries.Count > MaxEntries)
            throw new InvalidDataException("Applied collection registry limit exceeded.");
        var folders = new Dictionary<string, HashSet<string>>(Names);
        foreach (var e in entries)
        {
            if (e is null || e.PackId == Guid.Empty || !Names.Equals(NormalizeFolder(e.Folder), e.Folder)
                || NormalizeName(e.FileName) != e.FileName || NormalizeHash(e.Sha256) != e.Sha256)
                throw new InvalidDataException("Invalid applied collection registry member.");
            if (!folders.TryGetValue(e.Folder, out var names))
            {
                names = new HashSet<string>(Names);
                folders.Add(e.Folder, names);
            }
            if (!names.Add(e.FileName))
                throw new InvalidDataException("Duplicate applied collection registry member.");
        }
    }
}

internal sealed record AppliedCollectionRegistry(int Version, List<AppliedCollectionExpectation> Entries);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(AppliedCollectionRegistry))]
internal sealed partial class AppliedCollectionJsonContext : JsonSerializerContext;
