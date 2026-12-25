// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using OnceScreen.Core.Models;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace OnceScreen.App.Services;

internal static class ThemePalette
{
    private static AppearanceMode _mode;
    private static readonly (string Key, string Light, string Dark)[] Colors =
    [
        ("OnceWindowBrush", "#F6F8F9", "#14191D"),
        ("OnceSurfaceBrush", "#EBF0F2", "#1A2126"),
        ("OnceCardBrush", "#FFFFFF", "#20282E"),
        ("OnceCardBorderBrush", "#C7D4D8", "#3E4E56"),
        ("OnceAccentBrush", "#0F766E", "#4FD1C5"),
        ("OnceMutedTextBrush", "#4B5E65", "#A9BDC4"),
        ("OnceTextBrush", "#172529", "#ECF4F5"),
        ("OnceCanvasBrush", "#E3ECEE", "#0F1418"),
        ("OnceSelectedBrush", "#D3F0EC", "#1C3B3A"),
        ("OnceSuccessBrush", "#166534", "#86EFAC"),
        ("OnceWarningBrush", "#92400E", "#FCD34D"),
        ("OnceErrorBrush", "#991B1B", "#FCA5A5"),
        ("OnceMediaBrush", "#1C2428", "#0B0F12"),
    ];

    private static readonly (string Key, string Light, string Dark)[] FluentAccentBrushes =
    [
        ("AccentFillColorDefaultBrush", "#0F766E", "#2C9D94"),
        ("AccentFillColorSecondaryBrush", "#0D6760", "#38B2AC"),
        ("AccentFillColorTertiaryBrush", "#0B5852", "#268A82"),
        ("AccentFillColorDisabledBrush", "#93B7B4", "#2B4645"),
        ("AccentTextFillColorPrimaryBrush", "#0F766E", "#5EEAD4"),
        ("AccentTextFillColorSecondaryBrush", "#0D6760", "#4FD1C5"),
        ("AccentTextFillColorTertiaryBrush", "#115E59", "#38B2AC"),
        ("TextOnAccentFillColorPrimaryBrush", "#FFFFFF", "#FFFFFF"),
        ("TextOnAccentFillColorSecondaryBrush", "#E6FFFA", "#E6FFFA"),
        ("SystemAccentColorBrush", "#0F766E", "#2C9D94"),
        ("SystemAccentColorPrimaryBrush", "#0F766E", "#2C9D94"),
        ("SystemAccentColorSecondaryBrush", "#0D6760", "#38B2AC"),
        ("SystemAccentColorTertiaryBrush", "#0B5852", "#268A82"),
        ("AccentButtonBackground", "#0F766E", "#2C9D94"),
        ("AccentButtonBackgroundPointerOver", "#0D6760", "#38B2AC"),
        ("AccentButtonBackgroundPressed", "#0B5852", "#268A82"),
        ("ControlFillColorInputActiveBrush", "#FFFFFF", "#1B2328"),
    ];

    private static readonly (string Key, string Light, string Dark)[] FluentAccentColors =
    [
        ("SystemAccentColor", "#0F766E", "#2C9D94"),
        ("SystemAccentColorPrimary", "#0F766E", "#2C9D94"),
        ("SystemAccentColorSecondary", "#0D6760", "#38B2AC"),
        ("SystemAccentColorTertiary", "#0B5852", "#268A82"),
    ];

    public static void Start()
    {
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        Apply();
    }

    public static void Stop()
    {
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
    }

    public static void SetMode(AppearanceMode mode)
    {
        _mode = mode;
        Apply();
    }

    private static void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) => ScheduleApply();

    private static void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            ScheduleApply();
    }

    private static void ScheduleApply()
    {
        if (Application.Current?.Dispatcher is { HasShutdownStarted: false } dispatcher)
            _ = dispatcher.BeginInvoke((Action)Apply);
    }

    private static void Apply()
    {
        if (Application.Current is not { } app)
            return;

        var highContrast = SystemParameters.HighContrast;
        var dark = _mode == AppearanceMode.Dark
            || (_mode == AppearanceMode.System && WindowsPrefersDark());
        ApplicationThemeManager.Apply(highContrast ? ApplicationTheme.HighContrast :
            dark ? ApplicationTheme.Dark : ApplicationTheme.Light, WindowBackdropType.None, false);

        foreach (var (key, light, darkColor) in Colors)
        {
            if (highContrast)
            {
                app.Resources[key] = key switch
                {
                    "OnceTextBrush" or "OnceMutedTextBrush" or "OnceSuccessBrush" or "OnceErrorBrush" or "OnceWarningBrush" => SystemColors.WindowTextBrush,
                    "OnceAccentBrush" => SystemColors.HotTrackBrush,
                    "OnceCardBorderBrush" => SystemColors.WindowTextBrush,
                    "OnceMediaBrush" => Brushes.Black,
                    _ => SystemColors.WindowBrush
                };
                continue;
            }

            var color = (Color)ColorConverter.ConvertFromString(dark ? darkColor : light);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            app.Resources[key] = brush;
        }

        if (!highContrast)
        {
            foreach (var (key, light, darkColor) in FluentAccentColors)
            {
                app.Resources[key] = (Color)ColorConverter.ConvertFromString(dark ? darkColor : light);
            }

            foreach (var (key, light, darkColor) in FluentAccentBrushes)
            {
                var color = (Color)ColorConverter.ConvertFromString(dark ? darkColor : light);
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                app.Resources[key] = brush;
            }
        }
    }

    private static bool WindowsPrefersDark()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
