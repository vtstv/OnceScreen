// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

public sealed record ReplaceScreenResult(
    OperationResult Status,
    BackupEntry? CreatedBackup = null,
    ImageOptimizationResult? Optimization = null);

public interface IScreenReplacerService
{
    Task<ReplaceScreenResult> ReplaceSlotAsync(
        PhotoSlot targetSlot,
        string photoLocalPath,
        string sourceImagePath,
        ImageOptimizationOptions options,
        CancellationToken cancellationToken = default);

    Task<OperationResult> RestoreBackupGuardedAsync(
        BackupEntry backup,
        CancellationToken cancellationToken = default);
}
