// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;

namespace OnceScreen.App.Controls;

/// <summary>Shows the exact optimized preview and allows responsive, in-place crop gestures.</summary>
public sealed class CropViewport : FrameworkElement
{
    private static readonly ImageOptimizerService Optimizer = new();

    public static readonly DependencyProperty PreviewProperty = DependencyProperty.Register(
        nameof(Preview), typeof(BitmapSource), typeof(CropViewport),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SourcePathProperty = DependencyProperty.Register(
        nameof(SourcePath), typeof(string), typeof(CropViewport),
        new PropertyMetadata(null, (obj, _) => ((CropViewport)obj).ReloadSource()));

    public static readonly DependencyProperty CropProperty = DependencyProperty.Register(
        nameof(Crop), typeof(ImageCrop), typeof(CropViewport),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault |
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TargetAspectProperty = DependencyProperty.Register(
        nameof(TargetAspect), typeof(double), typeof(CropViewport),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender,
            (obj, _) => ((CropViewport)obj).UpdateInteraction()));

    public static readonly DependencyProperty CanAdjustProperty = DependencyProperty.Register(
        nameof(CanAdjust), typeof(bool), typeof(CropViewport),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender,
            (obj, _) => ((CropViewport)obj).UpdateInteraction()));

    public BitmapSource? Preview
    {
        get => (BitmapSource?)GetValue(PreviewProperty);
        set => SetValue(PreviewProperty, value);
    }

    public string? SourcePath
    {
        get => (string?)GetValue(SourcePathProperty);
        set => SetValue(SourcePathProperty, value);
    }

    public ImageCrop? Crop
    {
        get => (ImageCrop?)GetValue(CropProperty);
        set => SetValue(CropProperty, value);
    }

    public double TargetAspect
    {
        get => (double)GetValue(TargetAspectProperty);
        set => SetValue(TargetAspectProperty, value);
    }

    public bool CanAdjust
    {
        get => (bool)GetValue(CanAdjustProperty);
        set => SetValue(CanAdjustProperty, value);
    }

    private CancellationTokenSource? _sourceRequest;
    private BitmapSource? _source;
    private ImageCrop? _draft;
    private Point _lastPosition;
    private bool _dragged;

    private bool CanEdit => CanAdjust && _source is not null && double.IsFinite(TargetAspect) && TargetAspect > 0;
    private double SourceAspect => _source is { } bitmap ? (double)bitmap.PixelWidth / bitmap.PixelHeight : 1;
    private ImageCrop CurrentCrop => (Crop ?? ImageCrop.Centered).Clamp(SourceAspect, TargetAspect);

    public CropViewport()
    {
        Loaded += (_, _) => ReloadSource();
        Unloaded += (_, _) =>
        {
            _sourceRequest?.Cancel();
            _source = null;
            EndDrag(commit: false);
        };
        Focusable = false;
        ClipToBounds = true;
    }

    private void ReloadSource()
    {
        _sourceRequest?.Cancel();
        _source = null;
        EndDrag(commit: false);
        UpdateInteraction();
        if (IsLoaded && !string.IsNullOrWhiteSpace(SourcePath))
            _ = LoadSourceAsync(SourcePath);
    }

    private async Task LoadSourceAsync(string path)
    {
        using var request = new CancellationTokenSource();
        _sourceRequest = request;
        var token = request.Token;
        try
        {
            // Decode once, in the same orientation as the optimizer. This bounded frame
            // supplies pixels beyond the crop edges while the pointer is moving.
            var frame = await Optimizer.CreatePreviewAsync(path,
                new ImageOptimizationOptions(ResolutionPreset.KeepOriginal, PreserveAlpha: true), token);
            token.ThrowIfCancellationRequested();
            var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96,
                PixelFormats.Bgra32, null, frame.Pixels, frame.Width * 4);
            bitmap.Freeze();
            _source = bitmap;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            // The regular optimized preview reports decode failures. A failed
            // interactive source decode must not prevent normal image selection.
        }
        finally
        {
            if (ReferenceEquals(_sourceRequest, request))
            {
                _sourceRequest = null;
                UpdateInteraction();
                InvalidateVisual();
            }
        }
    }

    private void UpdateInteraction()
    {
        if (!CanEdit)
            EndDrag(commit: false);
        Cursor = CanEdit ? Cursors.SizeAll : null;
        Focusable = CanEdit;
        InvalidateVisual();
    }

    private Rect FitRect(double aspect)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0 || !double.IsFinite(aspect) || aspect <= 0)
            return Rect.Empty;
        double width = Math.Min(ActualWidth, ActualHeight * aspect);
        double height = width / aspect;
        return new Rect((ActualWidth - width) / 2, (ActualHeight - height) / 2, width, height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

        // Use the responsive crop only during a gesture or while the exact image
        // is being regenerated. Otherwise render the actual optimized preview.
        if (CanEdit && (_draft is not null || Preview is null))
        {
            var viewport = FitRect(TargetAspect);
            if (viewport.IsEmpty) return;
            var bounds = (_draft ?? CurrentCrop).GetBounds(SourceAspect, TargetAspect);
            var imageWidth = viewport.Width / bounds.Width;
            var imageHeight = viewport.Height / bounds.Height;
            var imageRect = new Rect(viewport.X - bounds.X * imageWidth,
                viewport.Y - bounds.Y * imageHeight, imageWidth, imageHeight);
            drawingContext.PushClip(new RectangleGeometry(viewport));
            drawingContext.DrawImage(_source!, imageRect);
            drawingContext.Pop();
        }
        else if (Preview is { } bitmap)
        {
            var viewport = FitRect((double)bitmap.PixelWidth / bitmap.PixelHeight);
            if (!viewport.IsEmpty) drawingContext.DrawImage(bitmap, viewport);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        // A single click opens a prepared non-croppable image. During interactive
        // cropping, reserve a double-click for the viewer and leave drag/wheel alone.
        if (Preview is { } preview && (!CanAdjust || e.ClickCount == 2))
        {
            var viewport = FitRect((double)preview.PixelWidth / preview.PixelHeight);
            if (viewport.Contains(e.GetPosition(this)))
            {
                e.Handled = true;
                EndDrag(commit: false);
                var options = (DataContext as ViewModels.ReplacerViewModel)?.GetViewerOptions();
                ImageViewerBehavior.Open(this, preview, SourcePath, options);
                return;
            }
        }
        // Keep the surrounding file picker available when no editable source
        // exists. Once editing is possible, all clicks belong to the viewport.
        if (!CanAdjust) return;
        e.Handled = true;
        if (!CanEdit || !FitRect(TargetAspect).Contains(e.GetPosition(this))) return;
        if (!CaptureMouse()) return;
        Focus();
        _draft = CurrentCrop;
        _lastPosition = e.GetPosition(this);
        _dragged = false;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!CanEdit || _draft is not { } draft || !IsMouseCaptured) return;
        var viewport = FitRect(TargetAspect);
        if (viewport.IsEmpty) return;
        var position = e.GetPosition(this);
        var delta = position - _lastPosition;
        if (delta.Length < 0.01) return;
        var bounds = draft.GetBounds(SourceAspect, TargetAspect);
        _draft = (draft with
        {
            CenterX = draft.CenterX - delta.X / viewport.Width * bounds.Width,
            CenterY = draft.CenterY - delta.Y / viewport.Height * bounds.Height
        }).Clamp(SourceAspect, TargetAspect);
        _dragged = true;
        _lastPosition = position;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_draft is null) return;
        EndDrag(commit: true);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag(commit: true);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var viewport = FitRect(TargetAspect);
        if (!CanEdit || !viewport.Contains(e.GetPosition(this))) return;
        if (_draft is not null) EndDrag(commit: true);
        var pointer = e.GetPosition(this);
        var anchorX = Math.Clamp((pointer.X - viewport.X) / viewport.Width, 0, 1);
        var anchorY = Math.Clamp((pointer.Y - viewport.Y) / viewport.Height, 0, 1);
        Zoom(Math.Pow(1.15, e.Delta / 120d), anchorX, anchorY);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!CanEdit) return;
        var crop = CurrentCrop;
        var bounds = crop.GetBounds(SourceAspect, TargetAspect);
        double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 0.1 : 0.03;
        switch (e.Key)
        {
            case Key.Left: CommitCrop(crop with { CenterX = crop.CenterX - step * bounds.Width }); break;
            case Key.Right: CommitCrop(crop with { CenterX = crop.CenterX + step * bounds.Width }); break;
            case Key.Up: CommitCrop(crop with { CenterY = crop.CenterY - step * bounds.Height }); break;
            case Key.Down: CommitCrop(crop with { CenterY = crop.CenterY + step * bounds.Height }); break;
            case Key.Add:
            case Key.OemPlus: Zoom(1.15, 0.5, 0.5); break;
            case Key.Subtract:
            case Key.OemMinus: Zoom(1 / 1.15, 0.5, 0.5); break;
            case Key.Home: SetCurrentValue(CropProperty, null); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Zoom(double factor, double anchorX, double anchorY)
    {
        var crop = CurrentCrop;
        var before = crop.GetBounds(SourceAspect, TargetAspect);
        var zoom = Math.Clamp(crop.Zoom * factor, 1, ImageCrop.MaxZoom);
        if (Math.Abs(zoom - crop.Zoom) < 0.00001) return;
        var after = (crop with { Zoom = zoom }).GetBounds(SourceAspect, TargetAspect);
        CommitCrop(crop with
        {
            Zoom = zoom,
            CenterX = before.X + anchorX * before.Width + (0.5 - anchorX) * after.Width,
            CenterY = before.Y + anchorY * before.Height + (0.5 - anchorY) * after.Height
        });
    }

    private void EndDrag(bool commit)
    {
        if (_draft is not { } draft) return;
        _draft = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (commit && _dragged && CanEdit) CommitCrop(draft);
        InvalidateVisual();
    }

    private void CommitCrop(ImageCrop crop)
    {
        var clamped = crop.Clamp(SourceAspect, TargetAspect);
        SetCurrentValue(CropProperty, clamped);
        InvalidateVisual();
    }
}
