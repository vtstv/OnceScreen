// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using OnceScreen.App.ViewModels;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;
using Wpf.Ui.Controls;

namespace OnceScreen.App;

public partial class MainWindow : FluentWindow
{
    private ISettingsService? _settingsService;
    private DispatcherTimer? _boundsSaveTimer;
    private bool _boundsReady;

    public MainWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ScheduleBoundsSave();
        LocationChanged += (_, _) => ScheduleBoundsSave();
        StateChanged += (_, _) => ScheduleBoundsSave();
        Closing += (_, e) =>
        {
            if (DataContext is MainViewModel vm && (vm.Collections.IsBusy || vm.Backups.IsBusy || vm.Replacer.IsBusy))
            {
                e.Cancel = true;
                return;
            }

            _boundsSaveTimer?.Stop();
            _ = PersistWindowBoundsAsync();
        };
    }

    public void AttachSettingsPersistence(ISettingsService settingsService, AppSettings settings)
    {
        _settingsService = settingsService;
        ApplyWindowBounds(settings);
        _boundsSaveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _boundsSaveTimer.Tick += (_, _) =>
        {
            _boundsSaveTimer.Stop();
            _ = PersistWindowBoundsAsync();
        };
        _boundsReady = true;
    }

    private void ScheduleBoundsSave()
    {
        if (!_boundsReady || _boundsSaveTimer is null || WindowState == WindowState.Minimized)
        {
            return;
        }

        _boundsSaveTimer.Stop();
        _boundsSaveTimer.Start();
    }

    private void ApplyWindowBounds(AppSettings settings)
    {
        var vLeft = SystemParameters.VirtualScreenLeft;
        var vTop = SystemParameters.VirtualScreenTop;
        var vWidth = SystemParameters.VirtualScreenWidth;
        var vHeight = SystemParameters.VirtualScreenHeight;

        if (settings.WindowWidth is { } w && double.IsFinite(w) && w >= MinWidth)
        {
            Width = Math.Min(w, Math.Max(MinWidth, vWidth));
        }

        if (settings.WindowHeight is { } h && double.IsFinite(h) && h >= MinHeight)
        {
            Height = Math.Min(h, Math.Max(MinHeight, vHeight));
        }

        if (settings.WindowLeft is { } left && settings.WindowTop is { } top &&
            double.IsFinite(left) && double.IsFinite(top))
        {
            var maxLeft = vLeft + vWidth - Math.Min(Width, vWidth);
            var maxTop = vTop + vHeight - Math.Min(Height, vHeight);
            // Only restore saved coordinates if the window remains reachable on screen.
            if (left >= vLeft - 80 && left <= vLeft + vWidth - 80 &&
                top >= vTop - 20 && top <= vTop + vHeight - 80)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = Math.Clamp(left, vLeft, Math.Max(vLeft, maxLeft));
                Top = Math.Clamp(top, vTop, Math.Max(vTop, maxTop));
            }
        }

        if (settings.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private async Task PersistWindowBoundsAsync()
    {
        if (!_boundsReady || _settingsService is null || WindowState == WindowState.Minimized)
        {
            return;
        }

        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;
        var maximized = WindowState == WindowState.Maximized;

        try
        {
            var current = await _settingsService.LoadAsync();
            if (double.IsFinite(bounds.Width) && bounds.Width >= MinWidth &&
                double.IsFinite(bounds.Height) && bounds.Height >= MinHeight)
            {
                current.WindowWidth = Math.Round(bounds.Width);
                current.WindowHeight = Math.Round(bounds.Height);
            }

            if (double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top))
            {
                current.WindowLeft = Math.Round(bounds.Left);
                current.WindowTop = Math.Round(bounds.Top);
            }

            current.WindowMaximized = maximized;
            await _settingsService.SaveAsync(current);
        }
        catch
        {
            // Never interrupt closing or resizing if persisting window bounds fails.
        }
    }

    private void ImageDropZone_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void ImageDropZone_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            vm.Replacer.SetSourceImage(files[0]);
        }
    }

    private void ImageDropZone_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 1 || DataContext is not MainViewModel vm)
        {
            return;
        }

        e.Handled = true;
        vm.Replacer.ChooseImageCommand.Execute(null);
    }

    private void BatchDropZone_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void BatchDropZone_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.Replacer.ShowBatchPanel || vm.Replacer.IsBusy)
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            vm.Replacer.SetBatchSourcePaths(files);
        }
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        new HelpDialog(this).ShowDialog();
    }
}
