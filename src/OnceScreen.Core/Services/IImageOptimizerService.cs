// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

public interface IImageOptimizerService
{
    Task<ImageOptimizationResult> OptimizeAsync(
        string sourceImagePath,
        ImageOptimizationOptions options,
        CancellationToken cancellationToken = default);

    Task<PreviewFrame> CreatePreviewAsync(
        string sourceImagePath,
        ImageOptimizationOptions options,
        CancellationToken cancellationToken = default);

    Task<byte[]> CreateThumbnailAsync(
        byte[] sourcePngBytes,
        int targetWidth,
        int targetHeight,
        ImageFitMode fitMode,
        CancellationToken cancellationToken = default);
}
