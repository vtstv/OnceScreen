// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

public interface IPhotoSlotService
{
    Task<IReadOnlyList<PhotoSlot>> ScanSlotsAsync(
        string photoLocalPath,
        CancellationToken cancellationToken = default);
}
