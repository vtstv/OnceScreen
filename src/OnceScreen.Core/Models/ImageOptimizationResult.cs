// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Models;

public sealed record ImageOptimizationResult(
    byte[] PngBytes,
    int OriginalWidth,
    int OriginalHeight,
    int FinalWidth,
    int FinalHeight,
    long OriginalSizeBytes,
    long FinalSizeBytes);
