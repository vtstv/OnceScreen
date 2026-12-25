// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;

namespace OnceScreen.App.Controls;

public partial class ImageViewerWindow : Window
{
    private readonly string? _path;
    private readonly ImageOptimizationOptions _options;
    private CancellationTokenSource? _detailsRequest;

    public ImageViewerWindow(BitmapSource preview, string? path, ImageOptimizationOptions? options, string? caption = null)
    {
        InitializeComponent();
        _path = path;
        _options = options ?? new ImageOptimizationOptions(ResolutionPreset.KeepOriginal, PreserveAlpha: true);
        Caption.Text = !string.IsNullOrWhiteSpace(caption) ? caption : string.IsNullOrEmpty(path) ? string.Empty : Path.GetFileName(path);
        Caption.Visibility = string.IsNullOrEmpty(Caption.Text) ? Visibility.Collapsed : Visibility.Visible;

        Surface.SetPicture(preview);
        Surface.ViewChanged += (_, _) => RefreshZoomButtons();
        Surface.ExitRequested += (_, _) => Close();
        RefreshZoomButtons();
        Loaded += (_, _) =>
        {
            // Center on the owning window's monitor first, then maximize the
            // borderless modal on that monitor instead of assuming the primary.
            WindowState = WindowState.Maximized;
            Surface.Focus();
            if (!string.IsNullOrWhiteSpace(_path))
                _ = LoadDetailedPreviewAsync(_path);
        };
        Closed += (_, _) => _detailsRequest?.Cancel();
    }

    private async Task LoadDetailedPreviewAsync(string path)
    {
        using var request = new CancellationTokenSource();
        _detailsRequest = request;
        var token = request.Token;
        try
        {
            // Show the existing preview immediately. Upgrade to a bounded 4K
            // image in the background without changing the displayed crop.
            var frame = await ImageOptimizerService.CreateDetailedPreviewAsync(path, _options, token);
            token.ThrowIfCancellationRequested();
            var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96,
                PixelFormats.Bgra32, null, frame.Pixels, frame.Width * 4);
            bitmap.Freeze();
            Surface.SetPicture(bitmap);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            // The original, already validated on-screen preview remains usable
            // if the backing file has disappeared or detail decoding fails.
        }
        finally
        {
            if (ReferenceEquals(_detailsRequest, request)) _detailsRequest = null;
        }
    }

    private void RefreshZoomButtons()
    {
        ZoomLabel.Text = Surface.Zoom.ToString("P0", CultureInfo.CurrentCulture);
        ZoomOutButton.IsEnabled = Surface.Zoom > 1;
        ZoomInButton.IsEnabled = Surface.Zoom < 4;
        FitButton.IsEnabled = Surface.Zoom > 1;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        switch (e.Key)
        {
            case Key.Escape:
            case Key.F11:
                e.Handled = true;
                Close();
                return;
            case Key.Add:
            case Key.OemPlus:
                Surface.ZoomBy(1.2);
                break;
            case Key.Subtract:
            case Key.OemMinus:
                Surface.ZoomBy(1 / 1.2);
                break;
            case Key.Home:
            case Key.D0:
            case Key.NumPad0:
                Surface.ResetView();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Surface.ZoomBy(1 / 1.2);
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Surface.ZoomBy(1.2);
    private void Fit_Click(object sender, RoutedEventArgs e) => Surface.ResetView();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
