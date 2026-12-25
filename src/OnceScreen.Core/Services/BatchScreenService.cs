// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Buffers.Binary;
using System.Security.Cryptography;
using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

/// <summary>Applies explicitly selected default-screen entries and restores locally backed-up slots.</summary>
public sealed class BatchScreenService : IDisposable
{
    private const int MaxItems = 512;
    private const long MaxFileBytes = 128L * 1024 * 1024;
    private const long MaxTransactionBytes = 1024L * 1024 * 1024;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly IProcessGuardService _guard;
    private readonly IBackupService _backups;
    private readonly IImageOptimizerService _optimizer;
    private readonly Action<string, string, string?> _replace;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public BatchScreenService(IProcessGuardService guard, IBackupService backups, IImageOptimizerService optimizer)
        : this(guard, backups, optimizer, File.Replace) { }

    internal BatchScreenService(IProcessGuardService guard, IBackupService backups,
        IImageOptimizerService optimizer, Action<string, string, string?> replace)
    {
        _guard = guard;
        _backups = backups;
        _optimizer = optimizer;
        _replace = replace;
    }

    /// <summary>Check exact hashes of prepared collection images, without changing game files.</summary>
    public async Task<IReadOnlyList<BatchScreenStatus>> InspectAsync(
        string folder, IReadOnlyList<BatchScreenItem> items, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
        var result = new List<BatchScreenStatus>(items.Count);
        string? normalized = NormalizeFolder(folder, gaia: true);
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = BatchScreenState.Invalid;
            if (normalized is not null && IsDefaultName(item.FileName) && IsSha256(item.ExpectedSha256))
            {
                var target = Path.Combine(normalized, item.FileName);
                try
                {
                    if (!File.Exists(target))
                        state = BatchScreenState.Missing;
                    else if (DefaultScreenFiles.TryReadCandidate(new FileInfo(target), out bool alpha)
                        && IsSafeFile(item.SourceImagePath)
                        && ReadPreparedAlpha(item.SourceImagePath) == alpha
                        && Names.Equals(await HashAsync(item.SourceImagePath, cancellationToken).ConfigureAwait(false), item.ExpectedSha256))
                    {
                        state = Names.Equals(await HashAsync(target, cancellationToken).ConfigureAwait(false), item.ExpectedSha256)
                            ? BatchScreenState.Applied : BatchScreenState.Changed;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    state = BatchScreenState.Invalid;
                }
            }

            result.Add(new BatchScreenStatus(item.FileName, state));
        }
        return result;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Apply selection only to existing 1920x1080 default PNGs. Prepared set entries
    /// retain exact bytes and require matching RGB/RGBA format. Ordinary input images are optimized first.</summary>
    public Task<BatchScreenResult> ApplyAsync(string folder, IReadOnlyList<BatchScreenItem> items,
        ImageOptimizationOptions? options = null, IProgress<(int Completed, int Total)>? progress = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(folder, gaiaOnly: true, async (normalized, staging, ct) =>
        {
            if (items.Count is 0 or > MaxItems)
                throw Failure(OperationErrorCode.InvalidPath, "Select between 1 and 512 existing default screens.");

            var names = new HashSet<string>(Names);
            var candidates = new List<(BatchScreenItem Item, string Target, bool Alpha)>(items.Count);
            // Validate every destination before decoding any replacement.
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                if (!IsDefaultName(item.FileName) || !names.Add(item.FileName))
                    throw Failure(OperationErrorCode.InvalidPath, "Invalid or duplicate default-screen file name.");
                var target = Path.Combine(normalized, item.FileName);
                if (!DefaultScreenFiles.TryReadCandidate(new FileInfo(target), out bool alpha))
                    throw Failure(OperationErrorCode.InvalidPath, $"Missing or incompatible default screen: {item.FileName}");
                if (!IsSafeFile(item.SourceImagePath) || new FileInfo(item.SourceImagePath).Length > MaxFileBytes)
                    throw Failure(OperationErrorCode.ImageProcessingFailed, $"Invalid source image: {item.FileName}");
                if (item.ExpectedSha256 is not null && !IsSha256(item.ExpectedSha256))
                    throw Failure(OperationErrorCode.ImageProcessingFailed, $"Invalid image digest: {item.FileName}");
                candidates.Add((item, target, alpha));
            }

            var slots = new List<SlotPlan>();
            long bytes = 0;
            for (var index = 0; index < candidates.Count; index++)
            {
                var (item, target, alpha) = candidates[index];
                ct.ThrowIfCancellationRequested();
                progress?.Report((index + 1, candidates.Count));
                var originalHash = await HashAsync(target, ct).ConfigureAwait(false);
                var staged = NewStage(staging);
                try
                {
                    if (item.ExpectedSha256 is not null)
                    {
                        await CopyNewAsync(item.SourceImagePath, staged, ct).ConfigureAwait(false);
                        if (!Names.Equals(await HashAsync(staged, ct).ConfigureAwait(false), item.ExpectedSha256)
                            || ReadPreparedAlpha(staged) != alpha)
                            throw new InvalidDataException("The prepared image hash or RGB/RGBA format does not match.");
                        if (new FileInfo(staged).Length > CollectionPngValidation.MaxImageBytes)
                            throw new InvalidDataException("A collection image exceeds its size limit.");
                        CollectionPngValidation.Validate(await File.ReadAllBytesAsync(staged, ct).ConfigureAwait(false), ct);
                    }
                    else
                    {
                        var output = await _optimizer.OptimizeAsync(item.SourceImagePath,
                            (options ?? new ImageOptimizationOptions()) with
                            {
                                Preset = ResolutionPreset.FullHd16x9,
                                EnableQuantization = false,
                                PreserveAlpha = alpha
                            }, ct).ConfigureAwait(false);
                        await WriteNewAsync(staged, output.PngBytes, ct).ConfigureAwait(false);
                        if (ReadPreparedAlpha(staged) != alpha)
                            throw new InvalidDataException("The optimizer did not preserve the required RGB/RGBA format.");
                    }
                    bytes = CheckTransactionSize(bytes, staged);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
                {
                    throw Failure(OperationErrorCode.ImageProcessingFailed, $"{item.FileName}: {ex.Message}");
                }

                var desiredHash = await HashAsync(staged, ct).ConfigureAwait(false);
                if (Names.Equals(originalHash, desiredHash))
                    continue;

                var file = new FileInfo(target);
                var slot = new PhotoSlot(Path.GetFileNameWithoutExtension(item.FileName), target,
                    [target], file.LastWriteTimeUtc, file.Length);
                slots.Add(new SlotPlan(slot, [new FilePlan(target, staged, originalHash, desiredHash)]));
            }

            return slots;
        }, cancellationToken);

    /// <summary>Inspect earliest known local backup per slot; it is not proof of factory-original bytes.</summary>
    public async Task<IReadOnlyList<BatchScreenStatus>> InspectOriginalsAsync(string folder,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
        if (NormalizeFolder(folder, gaia: null) is not { } normalized)
            throw new InvalidDataException("Choose an existing recognized game image folder.");
        var candidates = await GetRestoreCandidatesAsync(normalized, cancellationToken).ConfigureAwait(false);
        return candidates.Select(c => new BatchScreenStatus(c.Entry.SlotDisplayName, c.State)).ToList();
        }
        finally { _gate.Release(); }
    }

    // Restore earliest known local backups within the active game source.
    public Task<BatchScreenResult> RestoreOriginalsAsync(string folder, CancellationToken cancellationToken = default) =>
        RunAsync(folder, gaiaOnly: false, async (normalized, staging, ct) =>
            await PrepareRestoreAsync(await GetRestoreCandidatesAsync(normalized, ct).ConfigureAwait(false), staging, ct)
                .ConfigureAwait(false), cancellationToken);

    /// <summary>Read-only preflight of explicitly selected revisions. No files are modified.</summary>
    public async Task<BatchScreenResult> InspectSelectedAsync(string folder, IReadOnlyList<BackupEntry> selected,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var normalized = NormalizeFolder(folder, gaia: null)
                ?? throw Failure(OperationErrorCode.BackupScopeMismatch, "Choose an existing recognized game image folder.");
            var candidates = await GetRestoreCandidatesAsync(normalized, cancellationToken, selected).ConfigureAwait(false);
            ValidateRestoreCandidates(candidates);
            return new BatchScreenResult(OperationResult.Ok(), candidates.Count(c => c.State == BatchScreenState.Changed));
        }
        catch (BatchFailure failed)
        {
            return new BatchScreenResult(OperationResult.Fail(failed.Code, failed.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new BatchScreenResult(OperationResult.Fail(OperationErrorCode.BackupNotFound, ex.Message));
        }
        finally { _gate.Release(); }
    }

    /// <summary>Restore exact selected revisions, not the earliest backup. Entire batch is staged and verified first.</summary>
    public Task<BatchScreenResult> RestoreSelectedAsync(string folder, IReadOnlyList<BackupEntry> selected,
        CancellationToken cancellationToken = default) =>
        RunAsync(folder, gaiaOnly: false, async (normalized, staging, ct) =>
            await PrepareRestoreAsync(await GetRestoreCandidatesAsync(normalized, ct, selected).ConfigureAwait(false), staging, ct)
                .ConfigureAwait(false), cancellationToken);

    private static void ValidateRestoreCandidates(List<RestoreCandidate> candidates)
    {
        if (candidates.Count == 0)
            throw Failure(OperationErrorCode.BackupNotFound, "No local backups exist for this installation and source.");
        if (candidates.Count > MaxItems)
            throw Failure(OperationErrorCode.InvalidPath, "Too many backup slots for a single transaction.");
        var invalid = candidates.FirstOrDefault(c => c.State is BatchScreenState.Missing or BatchScreenState.Invalid);
        if (invalid is not null)
            throw Failure(OperationErrorCode.BackupNotFound,
                $"Missing or invalid backup or current slot: {invalid.Entry.SlotDisplayName}");
    }

    private async Task<List<SlotPlan>> PrepareRestoreAsync(List<RestoreCandidate> candidates, string staging,
        CancellationToken ct)
    {
        ValidateRestoreCandidates(candidates);
        long bytes = 0;
        var slots = new List<SlotPlan>();
        foreach (var candidate in candidates.Where(c => c.State == BatchScreenState.Changed))
        {
            ct.ThrowIfCancellationRequested();
            var filePlans = new List<FilePlan>();
            foreach (var member in candidate.Files)
            {
                if (Names.Equals(member.CurrentHash, member.BackupHash)) continue;

                var staged = NewStage(staging);
                await CopyNewAsync(member.Source, staged, ct).ConfigureAwait(false);
                if (!Names.Equals(await HashAsync(staged, ct).ConfigureAwait(false), member.BackupHash))
                    throw Failure(OperationErrorCode.BackupNotFound, "A backup changed during restore preparation.");
                await ValidateDecodableAsync(staged, ct).ConfigureAwait(false);
                bytes = CheckTransactionSize(bytes, staged);
                filePlans.Add(new FilePlan(member.Target, staged, member.CurrentHash, member.BackupHash));
            }

            var existing = candidate.Slot!;
            slots.Add(new SlotPlan(existing with { RelatedFilePaths = filePlans.Select(f => f.Target).ToArray() }, filePlans));
        }

        return slots;
    }

    private async Task<BatchScreenResult> RunAsync(string folder, bool gaiaOnly,
        Func<string, string, CancellationToken, Task<List<SlotPlan>>> prepare, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        string? staging = null;
        var adjacent = new List<PreparedFile>();
        var attempted = new List<PreparedFile>();
        var preserveRecovery = new HashSet<string>(Names);
        try
        {
            CheckGame();
            var normalized = NormalizeFolder(folder, gaiaOnly ? true : null)
                ?? throw Failure(OperationErrorCode.InvalidPath, "Choose an existing recognized game image folder.");
            staging = Path.Combine(Path.GetTempPath(), $"OnceScreen-transaction-{Guid.NewGuid():N}");
            Directory.CreateDirectory(staging);
            var slots = await prepare(normalized, staging, ct).ConfigureAwait(false);
            if (slots.Count == 0) return new BatchScreenResult(OperationResult.Ok());

            // All inputs are staged off the game directory. Before any asset mutation,
            // create and verify an ordinary, durable OnceScreen backup for every planned slot.
            try
            {
                foreach (var slot in slots)
                {
                    ct.ThrowIfCancellationRequested();
                    CheckGame();
                    foreach (var file in slot.Files)
                        await RevalidateTargetAsync(normalized, file, ct).ConfigureAwait(false);
                    var backup = await _backups.CreateBackupAsync(slot.Slot, normalized, ct).ConfigureAwait(false);
                    var files = ValidateBackupFiles(backup, normalized);
                    if (files.Count != slot.Files.Count)
                        throw new IOException("Backup is incomplete.");
                    foreach (var file in slot.Files)
                    {
                        var name = Path.GetFileName(file.Target);
                        if (!files.TryGetValue(name, out var copy)
                            || !Names.Equals(await HashAsync(copy, ct).ConfigureAwait(false), file.OriginalHash))
                            throw new IOException($"Backup verification failed: {name}");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                throw Failure(OperationErrorCode.BackupFailed, ex.Message);
            }

            // Materialize adjacent temporaries so File.Replace is atomic even when the game
            // and %TEMP% reside on different drives. No targets change during this phase.
            foreach (var slot in slots)
            foreach (var file in slot.Files)
            {
                ct.ThrowIfCancellationRequested();
                CheckGame();
                await RevalidateTargetAsync(normalized, file, ct).ConfigureAwait(false);
                var prepared = new PreparedFile(file,
                    Path.Combine(normalized, $".oncescreen-{Guid.NewGuid():N}.tmp"),
                    Path.Combine(normalized, $".oncescreen-{Guid.NewGuid():N}.rollback"));
                adjacent.Add(prepared);
                await CopyNewAsync(file.Staged, prepared.Temp, ct).ConfigureAwait(false);
                if (!Names.Equals(await HashAsync(prepared.Temp, ct).ConfigureAwait(false), file.DesiredHash))
                    throw new IOException("A staged image changed before commit.");
            }

            // Verify every target again before beginning the commit.
            foreach (var prepared in adjacent)
                await RevalidateTargetAsync(normalized, prepared.Plan, ct).ConfigureAwait(false);

            foreach (var prepared in adjacent)
            {
                ct.ThrowIfCancellationRequested();
                CheckGame();
                await RevalidateTargetAsync(normalized, prepared.Plan, ct).ConfigureAwait(false);
                CheckGame();
                ct.ThrowIfCancellationRequested();
                attempted.Add(prepared);
                _replace(prepared.Temp, prepared.Plan.Target, prepared.Rollback);
                if (!Names.Equals(await HashAsync(prepared.Plan.Target, CancellationToken.None).ConfigureAwait(false),
                        prepared.Plan.DesiredHash)
                    || !Names.Equals(await HashAsync(prepared.Rollback, CancellationToken.None).ConfigureAwait(false),
                        prepared.Plan.OriginalHash))
                    throw new IOException("Post-write verification failed; the target may have changed concurrently.");
            }
            ct.ThrowIfCancellationRequested();
            return new BatchScreenResult(OperationResult.Ok(), slots.Count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Cancellation never interrupts recovery. If the game starts after a commit, refuse
            // further asset writes and leave verified durable backups plus recovery files in place.
            foreach (var file in attempted.AsEnumerable().Reverse())
            {
                try
                {
                    if (File.Exists(file.Plan.Target) && IsSafeFile(file.Plan.Target)
                        && Names.Equals(await HashAsync(file.Plan.Target, CancellationToken.None).ConfigureAwait(false),
                            file.Plan.OriginalHash))
                        continue; // Failed replacement did not change this target.
                    CheckGame();
                    var parent = Path.GetDirectoryName(file.Plan.Target)!;
                    if (NormalizeFolder(parent, gaia: null) is null || !IsSafeFile(file.Rollback))
                        throw new IOException("Recovery source or destination is unavailable.");
                    if (File.Exists(file.Plan.Target))
                    {
                        if (!IsSafeFile(file.Plan.Target)
                            || !Names.Equals(await HashAsync(file.Plan.Target, CancellationToken.None).ConfigureAwait(false),
                                file.Plan.DesiredHash))
                            throw new IOException("The current target changed outside OnceScreen.");
                        CheckGame();
                        File.Replace(file.Rollback, file.Plan.Target, null);
                    }
                    else
                    {
                        CheckGame();
                        File.Move(file.Rollback, file.Plan.Target, overwrite: false);
                    }
                    if (!Names.Equals(await HashAsync(file.Plan.Target, CancellationToken.None).ConfigureAwait(false),
                            file.Plan.OriginalHash))
                        throw new IOException("Restored bytes do not match the pre-operation backup.");
                }
                catch
                {
                    preserveRecovery.Add(file.Rollback);
                }
            }

            var code = ex is BatchFailure failed ? failed.Code : OperationErrorCode.FileWriteFailed;
            var details = ex is OperationCanceledException ? "Operation canceled." : ex.Message;
            if (preserveRecovery.Count != 0)
                details += " Automatic rollback could not finish. Close the game and use the newly created backups before proceeding.";
            return new BatchScreenResult(OperationResult.Fail(code, details), 0, preserveRecovery.Count != 0);
        }
        finally
        {
            foreach (var file in adjacent)
            {
                TryDelete(file.Temp);
                if (!preserveRecovery.Contains(file.Rollback)) TryDelete(file.Rollback);
            }

            if (staging is not null)
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            _gate.Release();
        }
    }

    private async Task<List<RestoreCandidate>> GetRestoreCandidatesAsync(string normalized, CancellationToken ct,
        IReadOnlyList<BackupEntry>? selected = null)
    {
        var gaia = Path.GetFileName(normalized).Equals("images", StringComparison.OrdinalIgnoreCase);
        var slots = (await new PhotoSlotService().ScanSlotsAsync(normalized, ct).ConfigureAwait(false))
            .ToDictionary(s => s.SlotId, Names);
        var seenTargets = new HashSet<string>(Names);
        var all = await _backups.GetBackupsAsync(ct).ConfigureAwait(false);
        List<BackupEntry> entries;
        if (selected is null)
        {
            entries = all
                .Where(b => FolderEquals(b.TargetPhotoLocalPath, normalized))
                .GroupBy(b => IsSafeName(b.SlotDisplayName) ? PhotoSlotService.NormalizeSlotKey(b.SlotDisplayName)
                    : $"INVALID:{b.BackupId}", Names)
                .Select(g => g.OrderBy(b => b.CreatedUtc).ThenBy(b => b.BackupId, StringComparer.Ordinal).First())
                .ToList();
        }
        else
        {
            if (selected.Count == 0 || selected.Count > MaxItems)
                throw Failure(OperationErrorCode.InvalidPath, "Select between 1 and 512 backup revisions.");
            var ids = new HashSet<string>(Names);
            var slotKeys = new HashSet<string>(Names);
            entries = new List<BackupEntry>(selected.Count);
            foreach (var snapshot in selected)
            {
                ct.ThrowIfCancellationRequested();
                if (!FolderEquals(snapshot.TargetPhotoLocalPath, normalized))
                    throw Failure(OperationErrorCode.BackupScopeMismatch,
                        "Selected backups must belong to the active installation and screen source.");
                if (!IsSafeName(snapshot.SlotDisplayName) || !IsSafeName(snapshot.BackupId))
                    throw Failure(OperationErrorCode.BackupNotFound, "Invalid selected backup manifest.");
                if (!ids.Add(snapshot.BackupId) || !slotKeys.Add(PhotoSlotService.NormalizeSlotKey(snapshot.SlotDisplayName)))
                    throw Failure(OperationErrorCode.ConflictingBackups,
                        $"Select only one backup revision per slot: {snapshot.SlotDisplayName}");
                var current = all.SingleOrDefault(b => Names.Equals(b.BackupId, snapshot.BackupId));
                if (current is null || !MatchesSnapshot(current, snapshot))
                    throw Failure(OperationErrorCode.BackupNotFound,
                        $"The selected backup changed or disappeared: {snapshot.SlotDisplayName}");
                entries.Add(current);
            }
        }

        var candidates = new List<RestoreCandidate>();
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var state = BatchScreenState.Invalid;
            var files = new List<RestoreMember>();
            PhotoSlot? slot = null;
            if (IsSafeName(entry.SlotDisplayName))
                slots.TryGetValue(PhotoSlotService.NormalizeSlotKey(entry.SlotDisplayName), out slot);
            try
            {
                if (!IsSafeName(entry.SlotDisplayName))
                    state = BatchScreenState.Invalid;
                else if (slot is null)
                    state = BatchScreenState.Missing;
                else
                {
                    var backupFiles = ValidateBackupFiles(entry, normalized);
                    if (backupFiles.Count == 0 || (gaia && backupFiles.Count != 1))
                        throw new InvalidDataException("Invalid backup file count.");
                    var current = slot.RelatedFilePaths.ToDictionary(p => Path.GetFileName(p), Names);
                    foreach (var (original, backup) in backupFiles)
                    {
                        if (!current.TryGetValue(original, out var target) || !File.Exists(target))
                        {
                            state = BatchScreenState.Missing;
                            break;
                        }
                        if (!IsSafeFile(target) || !FolderEquals(Path.GetDirectoryName(target), normalized)
                            || !seenTargets.Add(target))
                            throw new InvalidDataException("Invalid or duplicate restore target.");
                        if (gaia)
                        {
                            if (!DefaultScreenFiles.TryReadCandidate(new FileInfo(target), out _))
                                throw new InvalidDataException("The current default screen is incompatible.");
                            _ = ReadPreparedAlpha(backup);
                        }
                        else
                        {
                            if (!Names.Equals(PhotoSlotService.NormalizeSlotKey(original), slot.SlotId))
                                throw new InvalidDataException("A backup contains an unrelated album file.");
                            using var input = File.OpenRead(backup);
                            _ = ImageOptimizerService.ReadDimensions(input);
                        }
                        var backupHash = await HashAsync(backup, ct).ConfigureAwait(false);
                        var storedHash = entry.Files.Single(f => Names.Equals(f.OriginalFileName, original)).Sha256;
                        if (storedHash is not null && !Names.Equals(backupHash, storedHash))
                            throw new InvalidDataException("Backup checksum mismatch.");
                        files.Add(new RestoreMember(target, backup,
                            await HashAsync(target, ct).ConfigureAwait(false),
                            backupHash));
                    }
                    if (files.Count == backupFiles.Count)
                        state = files.All(f => Names.Equals(f.CurrentHash, f.BackupHash))
                            ? BatchScreenState.Applied : BatchScreenState.Changed;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                state = BatchScreenState.Invalid;
            }

            candidates.Add(new RestoreCandidate(entry, slot, state, files));
        }
        return candidates;
    }

    private static bool MatchesSnapshot(BackupEntry current, BackupEntry snapshot) =>
        Names.Equals(current.BackupId, snapshot.BackupId)
        && FolderEquals(current.BackupDirectory, snapshot.BackupDirectory)
        && FolderEquals(current.TargetPhotoLocalPath, snapshot.TargetPhotoLocalPath)
        && Names.Equals(current.SlotDisplayName, snapshot.SlotDisplayName)
        && current.CreatedUtc == snapshot.CreatedUtc
        && current.Files is not null && snapshot.Files is not null
        && current.Files.SequenceEqual(snapshot.Files);

    private Dictionary<string, string> ValidateBackupFiles(BackupEntry backup, string expectedFolder)
    {
        if (!FolderEquals(backup.TargetPhotoLocalPath, expectedFolder)
            || !IsSafeName(backup.BackupId) || !IsSafeName(backup.SlotDisplayName)
            || !IsSafeDirectory(backup.BackupDirectory) || !IsSafeDirectory(_backups.BackupsRootDirectory)
            || !FolderEquals(Path.GetDirectoryName(Path.GetFullPath(backup.BackupDirectory)), _backups.BackupsRootDirectory)
            || !Names.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(backup.BackupDirectory)), backup.BackupId))
            throw new InvalidDataException("Backup directory or target is invalid.");

        var results = new Dictionary<string, string>(Names);
        var sources = new HashSet<string>(Names);
        if (backup.Files is null) throw new InvalidDataException("Missing backup file list.");
        foreach (var file in backup.Files)
        {
            if (!IsSafeName(file.OriginalFileName) || !IsSafeName(file.BackupFileName) || !BackupService.IsBackupMemberName(file))
                throw new InvalidDataException("A backup contains an unsafe filename.");
            var source = Path.Combine(backup.BackupDirectory, file.BackupFileName);
            if (!IsSafeFile(source) || !sources.Add(source) || !results.TryAdd(file.OriginalFileName, source))
                throw new InvalidDataException("A backup file is missing, unsafe or duplicated.");
        }
        return results;
    }


    private static async Task RevalidateTargetAsync(string folder, FilePlan file, CancellationToken ct)
    {
        var gaia = Path.GetFileName(folder).Equals("images", StringComparison.OrdinalIgnoreCase);
        if (NormalizeFolder(folder, gaia) is null || !IsSafeFile(file.Target)
            || !FolderEquals(Path.GetDirectoryName(file.Target), folder)
            || (gaia && !DefaultScreenFiles.TryReadCandidate(new FileInfo(file.Target), out _))
            || !Names.Equals(await HashAsync(file.Target, ct).ConfigureAwait(false), file.OriginalHash))
            throw Failure(OperationErrorCode.InvalidPath, $"Target changed or is no longer safe: {Path.GetFileName(file.Target)}");
    }

    private async Task ValidateDecodableAsync(string path, CancellationToken ct)
    {
        // Decode pixels, not just the image header; the existing optimizer enforces image limits.
        _ = await _optimizer.CreatePreviewAsync(path,
            new ImageOptimizationOptions(ResolutionPreset.KeepOriginal, PreserveAlpha: true), ct).ConfigureAwait(false);
    }

    private static string? NormalizeFolder(string? folder, bool? gaia)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder)) return null;
        try
        {
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var isGaia = Path.GetFileName(normalized).Equals("images", StringComparison.OrdinalIgnoreCase);
            if ((gaia is not null && gaia != isGaia) || !IsSafeDirectory(normalized)
                || DefaultScreenFiles.FindGameRoot(normalized, isGaia) is null)
                return null;
            return normalized;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsSafeName(string? name) => !string.IsNullOrWhiteSpace(name)
        && name.Length <= 240 && name is not "." and not ".." && name[^1] is not '.' and not ' '
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.IndexOfAny(['/', '\\', ':']) < 0
        && Names.Equals(Path.GetFileName(name), name);

    private static bool IsDefaultName(string name) => IsSafeName(name)
        && Path.GetExtension(name).Equals(".png", StringComparison.OrdinalIgnoreCase)
        && Path.GetFileNameWithoutExtension(name) is { Length: 12 } stem && stem.All(char.IsAsciiDigit);

    private static bool IsSafeDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        try
        {
            var directory = new DirectoryInfo(path);
            if (!directory.Exists) return false;
            for (DirectoryInfo? current = directory; current is not null; current = current.Parent)
            {
                if (!current.Exists || current.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsSafeFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        try
        {
            var file = new FileInfo(path);
            return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)
                && IsSafeDirectory(file.DirectoryName);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool FolderEquals(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)
            || !Path.IsPathFullyQualified(left) || !Path.IsPathFullyQualified(right))
            return false;
        try
        {
            return Names.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    internal static bool ReadPreparedAlpha(string path)
    {
        if (!IsSafeFile(path)) throw new InvalidDataException("Prepared image is not a regular file.");
        using var stream = File.OpenRead(path);
        if (stream.Length is < 29 or > MaxFileBytes) throw new InvalidDataException("Invalid prepared image size.");
        Span<byte> header = stackalloc byte[29];
        stream.ReadExactly(header);
        if (!header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            || BinaryPrimitives.ReadUInt32BigEndian(header[8..12]) != 13
            || !header[12..16].SequenceEqual("IHDR"u8)
            || BinaryPrimitives.ReadUInt32BigEndian(header[16..20]) != 1920
            || BinaryPrimitives.ReadUInt32BigEndian(header[20..24]) != 1080
            || header[24] != 8 || header[25] is not (2 or 6))
            throw new InvalidDataException("Expected a single 1920x1080 RGB or RGBA PNG.");
        return header[25] == 6;
    }

    private static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        if (!IsSafeFile(path)) throw new IOException("File is missing or unsafe.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length is <= 0 or > MaxFileBytes) throw new IOException("File exceeds the permitted size.");
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private static async Task CopyNewAsync(string source, string destination, CancellationToken ct)
    {
        if (!IsSafeFile(source)) throw new IOException("Source file is missing or unsafe.");
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length is <= 0 or > MaxFileBytes) throw new IOException("Source file size is not supported.");
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            81920, FileOptions.Asynchronous);
        await input.CopyToAsync(output, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
    }

    private static async Task WriteNewAsync(string destination, byte[] bytes, CancellationToken ct)
    {
        if (bytes.LongLength is <= 0 or > MaxFileBytes) throw new IOException("Prepared image size is not supported.");
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            81920, FileOptions.Asynchronous);
        await output.WriteAsync(bytes, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
    }

    private static long CheckTransactionSize(long bytes, string file)
    {
        var total = checked(bytes + new FileInfo(file).Length);
        if (total > MaxTransactionBytes) throw new IOException("The selected batch exceeds 1 GiB.");
        return total;
    }

    private static string NewStage(string staging) => Path.Combine(staging, Guid.NewGuid().ToString("N") + ".png");

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void CheckGame()
    {
        if (_guard.IsGameRunning()) throw Failure(OperationErrorCode.GameIsRunning, "Close Once Human before modifying its image cache.");
    }

    public void Dispose() => _gate.Dispose();

    private static BatchFailure Failure(OperationErrorCode code, string message) => new(code, message);
    private sealed class BatchFailure(OperationErrorCode code, string message) : Exception(message)
    {
        public OperationErrorCode Code { get; } = code;
    }
    private sealed record SlotPlan(PhotoSlot Slot, List<FilePlan> Files);
    private sealed record FilePlan(string Target, string Staged, string OriginalHash, string DesiredHash);
    private sealed record PreparedFile(FilePlan Plan, string Temp, string Rollback);
    private sealed record RestoreMember(string Target, string Source, string CurrentHash, string BackupHash);
    private sealed record RestoreCandidate(BackupEntry Entry, PhotoSlot? Slot, BatchScreenState State, List<RestoreMember> Files);
}
