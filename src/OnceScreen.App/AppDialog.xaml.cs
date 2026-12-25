// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OnceScreen.App.Services;
using Wpf.Ui.Controls;

namespace OnceScreen.App;

public enum AppDialogTone
{
    Confirm,
    Warning,
    Error,
    Info
}

public partial class AppDialog : FluentWindow
{
    private const string QuestionGeometry = "M 9,7.5 C 9,5.5 10.6,4 12.6,4 C 14.6,4 16,5.4 16,7.1 C 16,8.7 14.9,9.6 13.7,10.3 C 12.7,10.9 12.3,11.6 12.3,12.8 M 12.3,16.6 L 12.3,16.8";
    private const string WarningGeometry = "M 12,3 L 21,19 H 3 Z M 12,9.2 V 13.2 M 12,16.2 V 16.4";
    private const string ErrorGeometry = "M 12,3 A 9,9 0 1 1 11.99,3 Z M 9,9 L 15,15 M 15,9 L 9,15";
    private const string InfoGeometry = "M 12,3 A 9,9 0 1 1 11.99,3 Z M 12,10.8 V 16.2 M 12,7.6 V 7.8";

    private readonly bool _isSingleButton;

    private AppDialog(
        string title,
        string message,
        AppDialogTone tone,
        bool isSingleButton,
        string confirmText,
        string? cancelText,
        string? detail,
        bool isDanger)
    {
        InitializeComponent();

        _isSingleButton = isSingleButton;
        Title = title;
        DialogTitleBar.Title = title;
        HeadingText.Text = title;
        MessageText.Text = message;

        if (!string.IsNullOrWhiteSpace(detail))
        {
            DetailText.Text = detail;
            DetailBorder.Visibility = Visibility.Visible;
        }

        ApplyTone(tone);

        ConfirmButton.Content = confirmText;
        ConfirmButton.Appearance = isDanger ? ControlAppearance.Danger : ControlAppearance.Primary;

        if (isSingleButton)
        {
            ConfirmButton.Margin = new Thickness(0);
            CancelButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            CancelButton.Content = cancelText;
        }

        var owner = ResolveOwner();
        if (owner is not null)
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
            if (_isSingleButton)
            {
                ConfirmButton.Focus();
            }
            else
            {
                // Keep Cancel/No focused by default to prevent accidental destructive confirmation.
                CancelButton.Focus();
            }
        };
    }

    public static bool Confirm(
        string title,
        string message,
        string? detail = null,
        string? confirmText = null,
        string? cancelText = null,
        AppDialogTone tone = AppDialogTone.Confirm,
        bool isDanger = false)
    {
        var loc = LocalizationService.Instance;
        var dialog = new AppDialog(
            title,
            message,
            tone,
            isSingleButton: false,
            confirmText ?? loc["BtnYes"],
            cancelText ?? loc["BtnNo"],
            detail,
            isDanger);
        return dialog.ShowDialog() == true;
    }

    public static void ShowError(string title, string message, string? detail = null, string? okText = null)
    {
        var loc = LocalizationService.Instance;
        var dialog = new AppDialog(
            title,
            message,
            AppDialogTone.Error,
            isSingleButton: true,
            okText ?? loc["BtnOk"],
            cancelText: null,
            detail,
            isDanger: false);
        dialog.ShowDialog();
    }

    public static void ShowInfo(string title, string message, string? detail = null, string? okText = null)
    {
        var loc = LocalizationService.Instance;
        var dialog = new AppDialog(
            title,
            message,
            AppDialogTone.Info,
            isSingleButton: true,
            okText ?? loc["BtnOk"],
            cancelText: null,
            detail,
            isDanger: false);
        dialog.ShowDialog();
    }

    private void ApplyTone(AppDialogTone tone)
    {
        var (brushKey, geometry) = tone switch
        {
            AppDialogTone.Warning => ("OnceWarningBrush", WarningGeometry),
            AppDialogTone.Error => ("OnceErrorBrush", ErrorGeometry),
            AppDialogTone.Info => ("OnceAccentBrush", InfoGeometry),
            _ => ("OnceAccentBrush", QuestionGeometry)
        };

        var stroke = (Brush)FindResource(brushKey);
        IconGlyph.Stroke = stroke;
        IconBadge.BorderBrush = stroke;
        IconGlyph.Data = Geometry.Parse(geometry);

        if (stroke is SolidColorBrush solid && !SystemParameters.HighContrast)
        {
            var tint = new SolidColorBrush(Color.FromArgb(0x28, solid.Color.R, solid.Color.G, solid.Color.B));
            tint.Freeze();
            IconBadge.Background = tint;
        }
        else
        {
            IconBadge.Background = (Brush)FindResource("OnceSurfaceBrush");
        }
    }

    private static Window? ResolveOwner()
    {
        var app = Application.Current;
        if (app is null)
        {
            return null;
        }

        foreach (Window window in app.Windows)
        {
            if (window.IsActive && window.IsVisible)
            {
                return window;
            }
        }

        return app.MainWindow is { IsVisible: true } main ? main : null;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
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
