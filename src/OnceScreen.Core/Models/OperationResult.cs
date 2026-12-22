// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Models;

public enum OperationErrorCode
{
    None,
    GameIsRunning,
    BackupFailed,
    InvalidPath,
    ImageProcessingFailed,
    FileWriteFailed,
    BackupNotFound,
    ConflictingBackups,
    BackupScopeMismatch
}

public sealed record OperationResult(
    bool IsSuccess,
    OperationErrorCode ErrorCode = OperationErrorCode.None,
    string? ErrorDetail = null)
{
    public static OperationResult Ok() => new(true);

    public static OperationResult Fail(OperationErrorCode code, string? detail = null) =>
        new(false, code, detail);
}
