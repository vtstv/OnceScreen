// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Windows;
using System.Windows.Input;
using OnceScreen.App.ViewModels;
using Wpf.Ui.Controls;

namespace OnceScreen.App;

public partial class UpdateDialog : FluentWindow
{
    private readonly SettingsViewModel _settings;

    public UpdateDialog(Window owner, SettingsViewModel settings)
    {
        _settings = settings;
        InitializeComponent();
        Owner = owner;
        DataContext = settings;
        Width = Math.Min(Width, Math.Max(MinWidth, owner.ActualWidth - 48));
        Height = Math.Min(Height, Math.Max(MinHeight, owner.ActualHeight - 36));
        Closing += (_, e) =>
        {
            // The updater must finish the verified worker handshake before the window can close.
            if (_settings.IsUpdating && !_settings.IsUpdateHandoffReady)
                e.Cancel = true;
        };
    }

    private void Later_Click(object sender, RoutedEventArgs e)
    {
        if (!_settings.IsUpdating)
            Close();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (!_settings.IsUpdating)
                Close();
        }
    }
}
