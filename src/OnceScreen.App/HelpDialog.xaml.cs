// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Windows;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace OnceScreen.App;

public partial class HelpDialog : FluentWindow
{
    public HelpDialog(Window owner)
    {
        InitializeComponent();
        Owner = owner;
        Width = Math.Min(Width, Math.Max(MinWidth, owner.ActualWidth - 48));
        Height = Math.Min(Height, Math.Max(MinHeight, owner.ActualHeight - 36));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
