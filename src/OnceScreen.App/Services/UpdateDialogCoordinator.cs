// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Windows;
using System.Windows.Threading;
using OnceScreen.App.ViewModels;
using OnceScreen.Core.Services;

namespace OnceScreen.App.Services;

/// <summary>Opens an update dialog only when its owner is active and all local operations are idle.</summary>
public sealed class UpdateDialogCoordinator : IDisposable
{
    private readonly Window _owner;
    private readonly SettingsViewModel _settings;
    private readonly UpdatePromptGate _gate = new();
    private bool _queued;
    private bool _disposed;

    public UpdateDialogCoordinator(Window owner, SettingsViewModel settings)
    {
        _owner = owner;
        _settings = settings;
        _settings.UpdateDialogRequested += OnPromptRequested;
        _settings.ShowUpdateDetailsCommand.CanExecuteChanged += OnCanShowChanged;
        _settings.PropertyChanged += OnSettingsChanged;
        _owner.Activated += OnOwnerActivated;
        _owner.Loaded += OnOwnerLoaded;
        _owner.Closed += OnOwnerClosed;
    }

    private void OnPromptRequested()
    {
        _gate.Request();
        Schedule();
    }

    private void OnCanShowChanged(object? sender, EventArgs e) => Schedule();
    private void OnOwnerActivated(object? sender, EventArgs e) => Schedule();
    private void OnOwnerLoaded(object sender, RoutedEventArgs e) => Schedule();
    private void OnOwnerClosed(object? sender, EventArgs e) => Dispose();
    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.HasUpdate) && !_settings.HasUpdate)
            _gate.ClearPending();
    }

    private void Schedule()
    {
        if (_disposed || _queued || !_gate.IsPending || _gate.IsOpen ||
            _owner.Dispatcher.HasShutdownStarted || _owner.Dispatcher.HasShutdownFinished)
            return;

        _queued = true;
        _ = _owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(TryShow));
    }

    private void TryShow()
    {
        _queued = false;
        if (_disposed || !_gate.TryBegin(_owner.IsVisible && _owner.IsActive && _owner.IsEnabled &&
            _owner.WindowState != WindowState.Minimized && _settings.CanShowUpdateDialog))
            return;

        try
        {
            var dialog = new UpdateDialog(_owner, _settings);
            dialog.ShowDialog();
        }
        finally
        {
            _gate.End();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _gate.ClearPending();
        _settings.UpdateDialogRequested -= OnPromptRequested;
        _settings.ShowUpdateDetailsCommand.CanExecuteChanged -= OnCanShowChanged;
        _settings.PropertyChanged -= OnSettingsChanged;
        _owner.Activated -= OnOwnerActivated;
        _owner.Loaded -= OnOwnerLoaded;
        _owner.Closed -= OnOwnerClosed;
    }
}
