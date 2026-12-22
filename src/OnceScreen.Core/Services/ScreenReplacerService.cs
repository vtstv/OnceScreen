// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

public sealed class ScreenReplacerService : IScreenReplacerService
{
    private const int DefaultThumbnailWidth = 384;
    private const int DefaultThumbnailHeight = 216;
    private const int MaxDetectedThumbnailWidth = 640;

    private readonly IProcessGuardService _processGuard;
    private readonly IBackupService _backupService;
    private readonly IImageOptimizerService _imageOptimizer;

    public ScreenReplacerService(
        IProcessGuardService processGuard,
        IBackupService backupService,
        IImageOptimizerService imageOptimizer)
    {
        _processGuard = processGuard ?? throw new ArgumentNullException(nameof(processGuard));
        _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
        _imageOptimizer = imageOptimizer ?? throw new ArgumentNullException(nameof(imageOptimizer));
    }

    public async Task<ReplaceScreenResult> ReplaceSlotAsync(
        PhotoSlot targetSlot,
        string photoLocalPath,
        string sourceImagePath,
        ImageOptimizationOptions options,
        CancellationToken cancellationToken = default)
    {
        if (_processGuard.IsGameRunning())
        {
            return new ReplaceScreenResult(OperationResult.Fail(OperationErrorCode.GameIsRunning));
        }

        if (string.IsNullOrWhiteSpace(photoLocalPath) || !Directory.Exists(photoLocalPath))
        {
            return new ReplaceScreenResult(OperationResult.Fail(OperationErrorCode.InvalidPath));
        }

        var gaia = Path.GetFileName(Path.TrimEndingDirectorySeparator(photoLocalPath))
            .Equals("images", StringComparison.OrdinalIgnoreCase);
        if (gaia)
        {
            if (DefaultScreenFiles.FindGameRoot(photoLocalPath, true) is null
                || targetSlot.RelatedFilePaths.Count != 1
                || !string.Equals(Path.GetFullPath(targetSlot.RelatedFilePaths[0]), Path.GetFullPath(targetSlot.PrimaryFilePath), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(targetSlot.PrimaryFilePath)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(photoLocalPath)), StringComparison.OrdinalIgnoreCase)
                || !DefaultScreenFiles.TryReadCandidate(new FileInfo(targetSlot.PrimaryFilePath), out var alpha))
                return new ReplaceScreenResult(OperationResult.Fail(OperationErrorCode.InvalidPath));

            options = options with { Preset = ResolutionPreset.FullHd16x9, EnableQuantization = false, PreserveAlpha = alpha };
        }

        ImageOptimizationResult optimization;
        try
        {
            optimization = await _imageOptimizer
                .OptimizeAsync(sourceImagePath, options, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new ReplaceScreenResult(OperationResult.Fail(OperationErrorCode.ImageProcessingFailed, ex.Message));
        }

        BackupEntry backup;
        try
        {
            backup = await _backupService
                .CreateBackupAsync(targetSlot, photoLocalPath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new ReplaceScreenResult(OperationResult.Fail(OperationErrorCode.BackupFailed, ex.Message));
        }

        try
        {
            if (gaia)
            {
                if (_processGuard.IsGameRunning())
                    return new ReplaceScreenResult(OperationResult.Fail(OperationErrorCode.GameIsRunning), CreatedBackup: backup);
                if (DefaultScreenFiles.FindGameRoot(photoLocalPath, true) is null
                    || !DefaultScreenFiles.TryReadCandidate(new FileInfo(targetSlot.PrimaryFilePath), out _))
                    return new ReplaceScreenResult(OperationResult.Fail(OperationErrorCode.InvalidPath), CreatedBackup: backup);

                var temp = Path.Combine(photoLocalPath, $".oncescreen-{Guid.NewGuid():N}.tmp");
                try
                {
                    await File.WriteAllBytesAsync(temp, optimization.PngBytes, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_processGuard.IsGameRunning())
                        return new ReplaceScreenResult(OperationResult.Fail(OperationErrorCode.GameIsRunning), CreatedBackup: backup);
                    File.Replace(temp, targetSlot.PrimaryFilePath, null);
                }
                finally
                {
                    if (File.Exists(temp))
                        File.Delete(temp);
                }

                return new ReplaceScreenResult(OperationResult.Ok(), backup, optimization);
            }

            var thumbnailCache = new Dictionary<(int Width, int Height), byte[]>();

            foreach (var targetFile in targetSlot.RelatedFilePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (PhotoSlotService.IsThumbnailFileName(Path.GetFileName(targetFile)))
                {
                    var thumbSize = await DetectThumbnailDimensionsAsync(targetFile, cancellationToken)
                        .ConfigureAwait(false);

                    if (!thumbnailCache.TryGetValue(thumbSize, out var thumbBytes))
                    {
                        thumbBytes = await _imageOptimizer
                            .CreateThumbnailAsync(
                                optimization.PngBytes,
                                thumbSize.Width,
                                thumbSize.Height,
                                options.FitMode,
                                cancellationToken)
                            .ConfigureAwait(false);
                        thumbnailCache[thumbSize] = thumbBytes;
                    }

                    await File.WriteAllBytesAsync(targetFile, thumbBytes, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await File.WriteAllBytesAsync(targetFile, optimization.PngBytes, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            return new ReplaceScreenResult(
                OperationResult.Fail(OperationErrorCode.FileWriteFailed, ex.Message),
                CreatedBackup: backup,
                Optimization: optimization);
        }

        return new ReplaceScreenResult(
            OperationResult.Ok(),
            CreatedBackup: backup,
            Optimization: optimization);
    }

    public async Task<OperationResult> RestoreBackupGuardedAsync(
        BackupEntry backup,
        CancellationToken cancellationToken = default)
    {
        if (_processGuard.IsGameRunning())
        {
            return OperationResult.Fail(OperationErrorCode.GameIsRunning);
        }

        try
        {
            if (_backupService is BackupService verified)
                await verified.RestoreBackupAsync(backup, _processGuard, cancellationToken).ConfigureAwait(false);
            else
                await _backupService.RestoreBackupAsync(backup, cancellationToken).ConfigureAwait(false);
            return OperationResult.Ok();
        }
        catch (GameRunningDuringRestoreException ex)
        {
            return OperationResult.Fail(OperationErrorCode.GameIsRunning, ex.Message);
        }
        catch (DirectoryNotFoundException ex)
        {
            return OperationResult.Fail(OperationErrorCode.BackupNotFound, ex.Message);
        }
        catch (FileNotFoundException ex)
        {
            return OperationResult.Fail(OperationErrorCode.BackupNotFound, ex.Message);
        }
        catch (Exception ex)
        {
            return OperationResult.Fail(OperationErrorCode.FileWriteFailed, ex.Message);
        }
    }

    private static async Task<(int Width, int Height)> DetectThumbnailDimensionsAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath))
        {
            return (DefaultThumbnailWidth, DefaultThumbnailHeight);
        }

        try
        {
            await using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);

            var info = await Task.Run(() => ImageOptimizerService.ReadDimensions(stream), cancellationToken).ConfigureAwait(false);
            if (info is { Width: > 0 and <= MaxDetectedThumbnailWidth, Height: > 0 })
            {
                return (info.Width, info.Height);
            }
        }
        catch
        {
            // Fall back to standard Once Human _low.png dimensions.
        }

        return (DefaultThumbnailWidth, DefaultThumbnailHeight);
    }
}

