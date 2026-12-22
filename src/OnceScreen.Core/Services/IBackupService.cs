// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

public interface IBackupService
{
    string BackupsRootDirectory { get; }

    Task<BackupEntry> CreateBackupAsync(
        PhotoSlot slot,
        string photoLocalPath,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BackupEntry>> GetBackupsAsync(
        CancellationToken cancellationToken = default);

    Task RestoreBackupAsync(
        BackupEntry backup,
        CancellationToken cancellationToken = default);

    Task DeleteBackupAsync(
        BackupEntry backup,
        CancellationToken cancellationToken = default);
}
