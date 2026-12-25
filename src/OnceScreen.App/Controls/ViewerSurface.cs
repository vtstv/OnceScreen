// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OnceScreen.App.Controls;

/// <summary>A bounded, pannable image surface. The default view always fits the entire image.</summary>
public sealed class ViewerSurface : FrameworkElement
{
    private BitmapSource? _picture;
    private double _zoom = 1;
    private Vector _pan;
    private Point _lastPosition;

    public double Zoom => _zoom;
    public event EventHandler? ViewChanged;
    public event EventHandler? ExitRequested;

    public ViewerSurface()
    {
        ClipToBounds = true;
        Focusable = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public void SetPicture(BitmapSource picture)
    {
        _picture = picture;
        ClampPan();
        InvalidateVisual();
    }

    public void ResetView() => SetZoom(1, new Point(ActualWidth / 2, ActualHeight / 2));

    public void ZoomBy(double factor) =>
        SetZoom(Zoom * factor, new Point(ActualWidth / 2, ActualHeight / 2));

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var rect = DrawRect();
        if (_picture is not null && !rect.IsEmpty)
            drawingContext.DrawImage(_picture, rect);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        ClampPan();
        InvalidateVisual();
    }

    private Size DrawSize()
    {
        if (_picture is not { PixelWidth: > 0, PixelHeight: > 0 } picture || ActualWidth <= 0 || ActualHeight <= 0)
            return Size.Empty;
        var fit = Math.Min(ActualWidth / picture.PixelWidth, ActualHeight / picture.PixelHeight);
        return new Size(picture.PixelWidth * fit * Zoom, picture.PixelHeight * fit * Zoom);
    }

    private Rect DrawRect()
    {
        var size = DrawSize();
        return size.IsEmpty ? Rect.Empty : new Rect(
            (ActualWidth - size.Width) / 2 + _pan.X,
            (ActualHeight - size.Height) / 2 + _pan.Y, size.Width, size.Height);
    }

    private void ClampPan()
    {
        var size = DrawSize();
        if (size.IsEmpty)
        {
            _pan = default;
            return;
        }
        var x = Math.Max(0, (size.Width - ActualWidth) / 2);
        var y = Math.Max(0, (size.Height - ActualHeight) / 2);
        _pan = new Vector(Math.Clamp(_pan.X, -x, x), Math.Clamp(_pan.Y, -y, y));
    }

    private void SetZoom(double zoom, Point anchor)
    {
        var previous = DrawRect();
        if (previous.IsEmpty || !double.IsFinite(zoom)) return;
        var x = Math.Clamp((anchor.X - previous.X) / previous.Width, 0, 1);
        var y = Math.Clamp((anchor.Y - previous.Y) / previous.Height, 0, 1);
        _zoom = Math.Clamp(zoom, 1, 4);
        var next = DrawSize();
        _pan = new Vector(anchor.X - ActualWidth / 2 + (0.5 - x) * next.Width,
            anchor.Y - ActualHeight / 2 + (0.5 - y) * next.Height);
        ClampPan();
        Cursor = Zoom > 1 ? Cursors.SizeAll : Cursors.Arrow;
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_picture is null) return;
        SetZoom(Zoom * Math.Pow(1.2, e.Delta / 120d), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (e.ClickCount == 2)
        {
            e.Handled = true;
            ExitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (Zoom <= 1 || !DrawRect().Contains(e.GetPosition(this)) || !CaptureMouse()) return;
        _lastPosition = e.GetPosition(this);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured) return;
        var position = e.GetPosition(this);
        _pan += position - _lastPosition;
        _lastPosition = position;
        ClampPan();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        e.Handled = true;
    }
}
