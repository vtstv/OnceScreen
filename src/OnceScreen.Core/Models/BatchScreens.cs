// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Models;

/// <summary>Strategy for pairing source disk images with checked target loading screens.</summary>
public enum BatchFillMode
{
    FirstN,
    RepeatRoundRobin,
    RepeatRandomBalanced
}

/// <summary>A selected default-screen name and either a source image or a verified, prepared collection PNG.</summary>
public sealed record BatchScreenItem(string FileName, string SourceImagePath, string? ExpectedSha256 = null);

/// <summary>Applied means the current bytes match the requested collection image or earliest local backup.</summary>
public enum BatchScreenState { Applied, Changed, Missing, Invalid }

public sealed record BatchScreenStatus(string FileName, BatchScreenState State);

/// <summary>ChangedCount counts complete slots; RollbackFailed means a recovery backup must be reviewed.</summary>
public sealed record BatchScreenResult(OperationResult Status, int ChangedCount = 0, bool RollbackFailed = false);
