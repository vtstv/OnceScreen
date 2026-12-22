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
        ("OnceWindowBrush", "#F7F9FC", "#161A20"),
        ("OnceSurfaceBrush", "#EEF2F6", "#1C2128"),
        ("OnceCardBrush", "#FFFFFF", "#212731"),
        ("OnceCardBorderBrush", "#CDD5DF", "#485363"),
        ("OnceAccentBrush", "#214F87", "#9BC4FF"),
        ("OnceMutedTextBrush", "#4E6073", "#B7C4D5"),
        ("OnceTextBrush", "#1B2837", "#EDF2F9"),
        ("OnceCanvasBrush", "#E7EDF3", "#11161D"),
        ("OnceSelectedBrush", "#DCEBFB", "#273A55"),
        ("OnceSuccessBrush", "#215B43", "#9EE5C7"),
        ("OnceWarningBrush", "#7B4B08", "#F3CA81"),
        ("OnceErrorBrush", "#922F31", "#FFADAE"),
        ("OnceMediaBrush", "#222932", "#0D1015"),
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
