// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OnceScreen.App.Services;
using OnceScreen.Core.Models;
using Wpf.Ui.Controls;

namespace OnceScreen.App;

public sealed record CollectionSaveTarget(Guid? ExistingPackId, string? NewPackName);

public partial class CollectionSaveDialog : FluentWindow
{
    private readonly bool _hasExisting;

    public CollectionSaveTarget? Result { get; private set; }

    public CollectionSaveDialog(IReadOnlyList<CollectionManifest> existingPacks, int screenCount)
    {
        InitializeComponent();

        var loc = LocalizationService.Instance;
        SubtitleText.Text = loc.Format("SaveBatchCollectionHint", screenCount);
        _hasExisting = existingPacks.Count > 0;
        ExistingCombo.ItemsSource = existingPacks;
        if (_hasExisting)
        {
            ExistingCombo.SelectedIndex = 0;
        }
        else
        {
            ExistingRadio.IsEnabled = false;
        }

        NewNameBox.Text = loc.Format("SaveBatchCollectionDefaultName", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        UpdateState();

        var owner = Application.Current?.MainWindow;
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Loaded += (_, _) =>
        {
            NewNameBox.Focus();
            NewNameBox.SelectAll();
        };
    }

    private void Mode_Changed(object sender, RoutedEventArgs e) => UpdateState();
    private void Input_Changed(object sender, RoutedEventArgs e) => UpdateState();
    private void Input_Changed(object sender, TextChangedEventArgs e) => UpdateState();
    private void Input_Changed(object sender, SelectionChangedEventArgs e) => UpdateState();

    private void UpdateState()
    {
        if (NewRadio is null || ExistingCombo is null || NewNameBox is null || SaveButton is null)
        {
            return;
        }

        var useNew = NewRadio.IsChecked == true;
        NewNameBox.IsEnabled = useNew;
        ExistingCombo.IsEnabled = !useNew && _hasExisting;
        SaveButton.IsEnabled = useNew
            ? !string.IsNullOrWhiteSpace(NewNameBox.Text)
            : ExistingCombo.SelectedItem is CollectionManifest;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (NewRadio.IsChecked == true)
        {
            var name = NewNameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            Result = new CollectionSaveTarget(null, name);
        }
        else if (ExistingCombo.SelectedItem is CollectionManifest pack)
        {
            Result = new CollectionSaveTarget(pack.Id, null);
        }
        else
        {
            return;
        }

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
            Close();
        }
    }
}
