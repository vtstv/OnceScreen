// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Models;

/// <summary>A crop position in orientation-corrected source-image coordinates.</summary>
/// <remarks>Zoom 1 is the largest crop that fills the output; zoom 4 keeps one quarter of each crop axis.</remarks>
public sealed record ImageCrop(double CenterX = 0.5, double CenterY = 0.5, double Zoom = 1)
{
    public const double MaxZoom = 4;
    public static ImageCrop Centered { get; } = new();

    public CropBounds GetBounds(double sourceAspect, double targetAspect)
    {
        if (!double.IsFinite(sourceAspect) || sourceAspect <= 0 ||
            !double.IsFinite(targetAspect) || targetAspect <= 0)
            throw new ArgumentOutOfRangeException(nameof(sourceAspect), "Crop aspect ratios must be positive and finite.");

        if (!double.IsFinite(CenterX) || !double.IsFinite(CenterY) || !double.IsFinite(Zoom))
            throw new InvalidOperationException("Crop coordinates must be finite.");

        var zoom = Math.Clamp(Zoom, 1, MaxZoom);
        var width = Math.Min(1, targetAspect / sourceAspect) / zoom;
        var height = Math.Min(1, sourceAspect / targetAspect) / zoom;
        var left = Math.Clamp(CenterX - width / 2, 0, 1 - width);
        var top = Math.Clamp(CenterY - height / 2, 0, 1 - height);
        return new CropBounds(left, top, width, height);
    }

    public ImageCrop Clamp(double sourceAspect, double targetAspect)
    {
        var bounds = GetBounds(sourceAspect, targetAspect);
        return new ImageCrop(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2,
            Math.Clamp(Zoom, 1, MaxZoom));
    }
}

public readonly record struct CropBounds(double X, double Y, double Width, double Height);
