// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Globalization;

namespace OnceScreen.Core.Models;

public sealed record BackupFileItem(
    string OriginalFileName,
    string BackupFileName,
    string? Sha256 = null);

public sealed record BackupEntry(
    string BackupId,
    string BackupDirectory,
    string TargetPhotoLocalPath,
    string SlotDisplayName,
    DateTime CreatedUtc,
    IReadOnlyList<BackupFileItem> Files)
{
    public string LocalTimestamp => CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
