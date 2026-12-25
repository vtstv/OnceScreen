// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using OnceScreen.Core.Models;

namespace OnceScreen.App.Controls;

/// <summary>Lets preview images and dedicated buttons open the same full-screen viewer.</summary>
public static class ImageViewerBehavior
{
    // Track genuine mouse-down origins so a trailing MouseLeftButtonUp after closing
    // OpenFileDialog by double-clicking never pops open the full-screen viewer.
    private static readonly ConditionalWeakTable<Image, DownState> PendingClicks = new();
    private sealed class DownState { public bool IsDown; }
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(ImageViewerBehavior), new PropertyMetadata(false, OnEnabledChanged));
    public static readonly DependencyProperty FilePathProperty = DependencyProperty.RegisterAttached(
        "FilePath", typeof(string), typeof(ImageViewerBehavior));
    public static readonly DependencyProperty PreviewSourceProperty = DependencyProperty.RegisterAttached(
        "PreviewSource", typeof(BitmapSource), typeof(ImageViewerBehavior),
        new PropertyMetadata(null, OnPreviewSourceChanged));

    public static readonly DependencyProperty CaptionProperty = DependencyProperty.RegisterAttached(
        "Caption", typeof(string), typeof(ImageViewerBehavior));
    public static string? GetCaption(DependencyObject obj) => (string?)obj.GetValue(CaptionProperty);
    public static void SetCaption(DependencyObject obj, string? value) => obj.SetValue(CaptionProperty, value);

    public static bool GetEnabled(DependencyObject obj) => (bool)obj.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject obj, bool value) => obj.SetValue(EnabledProperty, value);
    public static string? GetFilePath(DependencyObject obj) => (string?)obj.GetValue(FilePathProperty);
    public static void SetFilePath(DependencyObject obj, string? value) => obj.SetValue(FilePathProperty, value);
    public static BitmapSource? GetPreviewSource(DependencyObject obj) => (BitmapSource?)obj.GetValue(PreviewSourceProperty);
    public static void SetPreviewSource(DependencyObject obj, BitmapSource? value) => obj.SetValue(PreviewSourceProperty, value);

    private static void OnEnabledChanged(DependencyObject obj, DependencyPropertyChangedEventArgs e)
    {
        if (obj is not FrameworkElement element) return;
        if ((bool)e.NewValue)
        {
            if (element is ButtonBase button)
            {
                button.Click += OnButtonClick;
                UpdateButton(button);
            }
            else if (element is Image)
            {
                element.Focusable = true;
                element.Cursor = Cursors.Hand;
                element.MouseLeftButtonDown += OnImageMouseDown;
                element.MouseLeftButtonUp += OnImageClick;
                element.MouseLeave += OnImageMouseLeave;
                element.KeyDown += OnImageKeyDown;
            }
        }
        else
        {
            if (element is ButtonBase button)
                button.Click -= OnButtonClick;
            else if (element is Image)
            {
                element.MouseLeftButtonDown -= OnImageMouseDown;
                element.MouseLeftButtonUp -= OnImageClick;
                element.MouseLeave -= OnImageMouseLeave;
                element.KeyDown -= OnImageKeyDown;
                element.ClearValue(UIElement.FocusableProperty);
                element.ClearValue(FrameworkElement.CursorProperty);
            }
        }
    }

    private static void OnPreviewSourceChanged(DependencyObject obj, DependencyPropertyChangedEventArgs e)
    {
        if (obj is ButtonBase button && GetEnabled(button))
            UpdateButton(button);
    }

    private static void UpdateButton(ButtonBase button) =>
        button.SetCurrentValue(UIElement.IsEnabledProperty, GetPreviewSource(button) is not null);

    private static void OnImageMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Image image)
            PendingClicks.GetOrCreateValue(image).IsDown = true;
    }

    private static void OnImageMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is Image image && PendingClicks.TryGetValue(image, out var state))
            state.IsDown = false;
    }

    private static void OnImageClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Image { Source: BitmapSource source } image) return;
        if (!PendingClicks.TryGetValue(image, out var state) || !state.IsDown) return;
        state.IsDown = false;
        e.Handled = true;
        Open(image, source, GetFilePath(image));
    }

    private static void OnImageKeyDown(object sender, KeyEventArgs e)
    {
        if ((e.Key is Key.Enter or Key.Space) && sender is Image { Source: BitmapSource source } image)
        {
            e.Handled = true;
            Open(image, source, GetFilePath(image));
        }
    }

    private static void OnButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ButtonBase button || GetPreviewSource(button) is not { } source) return;
        e.Handled = true;
        // The replacement button belongs to the replacer VM. Capture the precise
        // options used to produce the already visible preview before the modal opens.
        var options = (button.DataContext as ViewModels.ReplacerViewModel)?.GetViewerOptions();
        Open(button, source, GetFilePath(button), options);
    }

    internal static void Open(FrameworkElement origin, BitmapSource preview,
        string? path, ImageOptimizationOptions? options = null)
    {
        if (Window.GetWindow(origin) is not { IsVisible: true } owner) return;
        var viewer = new ImageViewerWindow(preview, path, options, GetCaption(origin))
        {
            Owner = owner
        };
        viewer.ShowDialog();
        origin.Focus();
    }
}
