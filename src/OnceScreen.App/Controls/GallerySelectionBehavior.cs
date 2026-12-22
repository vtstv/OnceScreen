// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OnceScreen.App.Controls;

public static class GallerySelectionBehavior
{
    public static readonly DependencyProperty KeepVisibleProperty = DependencyProperty.RegisterAttached(
        "KeepVisible", typeof(bool), typeof(GallerySelectionBehavior), new PropertyMetadata(false, OnKeepVisibleChanged));

    public static void SetKeepVisible(DependencyObject target, bool value) => target.SetValue(KeepVisibleProperty, value);
    public static bool GetKeepVisible(DependencyObject target) => (bool)target.GetValue(KeepVisibleProperty);

    private static void OnKeepVisibleChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not ListBox list) return;
        if (args.NewValue is true) list.SelectionChanged += OnSelectionChanged;
        else list.SelectionChanged -= OnSelectionChanged;
    }

    private static void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (sender is not ListBox list || !ReferenceEquals(args.OriginalSource, list) || list.SelectedItem is not { } selected)
            return;
        // ItemsSource may have just been replaced by a search or mode switch; wait until layout.
        list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (ReferenceEquals(list.SelectedItem, selected)) list.ScrollIntoView(selected);
        }));
    }
}
