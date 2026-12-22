// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Globalization;

namespace OnceScreen.Core.Models;

public sealed record PhotoSlot(
    string SlotId,
    string PrimaryFilePath,
    IReadOnlyList<string> RelatedFilePaths,
    DateTime LastModifiedUtc,
    long TotalSizeBytes)
{
    public string DisplayName => Path.GetFileName(PrimaryFilePath);

    public int FileCount => RelatedFilePaths.Count;

    public string LocalTimestamp => LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
