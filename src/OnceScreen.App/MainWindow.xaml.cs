// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Windows;
using System.Windows.Input;
using OnceScreen.App.ViewModels;
using Wpf.Ui.Controls;

namespace OnceScreen.App;

public partial class MainWindow : FluentWindow
{
    public MainWindow()
    {
        InitializeComponent();
        Closing += (_, e) =>
        {
            if (DataContext is MainViewModel vm && (vm.Collections.IsBusy || vm.Backups.IsBusy || vm.Replacer.IsBusy))
                e.Cancel = true;
        };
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
