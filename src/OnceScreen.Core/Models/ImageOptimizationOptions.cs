// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Models;

public enum ResolutionPreset
{
    FullHd16x9,
    Qhd16x9,
    Uhd4K16x9,
    Ultrawide21x9,
    MonitorNative,
    KeepOriginal
}

public enum ImageFitMode
{
    SmartCrop,
    PadLetterbox
}

public sealed record ImageOptimizationOptions(
    ResolutionPreset Preset = ResolutionPreset.FullHd16x9,
    ImageFitMode FitMode = ImageFitMode.SmartCrop,
    bool EnableQuantization = false,
    int MonitorWidth = 1920,
    int MonitorHeight = 1080,
    bool PreserveAlpha = false, ImageCrop? Crop = null)
{
    public (int Width, int Height)? GetTargetDimensions() => Preset switch
    {
        ResolutionPreset.FullHd16x9 => (1920, 1080),
        ResolutionPreset.Qhd16x9 => (2560, 1440),
        ResolutionPreset.Uhd4K16x9 => (3840, 2160),
        ResolutionPreset.Ultrawide21x9 => (3440, 1440),
        ResolutionPreset.MonitorNative => (Math.Max(640, MonitorWidth), Math.Max(360, MonitorHeight)),
        ResolutionPreset.KeepOriginal => null,
        _ => (1920, 1080)
    };
}
