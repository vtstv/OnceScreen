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
    private sealed record PaletteSpec(
        string Window,
        string Surface,
        string Card,
        string Border,
        string Accent,
        string AccentHover,
        string AccentPressed,
        string AccentText,
        string AccentDisabled,
        string MutedText,
        string Text,
        string Canvas,
        string Selected,
        string Success,
        string Warning,
        string Error,
        string Media,
        string OnAccent = "#FFFFFF");

    private static AppearanceMode _mode;
    private static ThemePreset _preset = ThemePreset.Teal;

    private static (PaletteSpec Light, PaletteSpec Dark) GetPreset(ThemePreset preset) => preset switch
    {
        ThemePreset.Catppuccin => (
            Light: new(
                Window: "#EFF1F5", Surface: "#E6E9EF", Card: "#FFFFFF", Border: "#BCC0CC",
                Accent: "#8839EF", AccentHover: "#752BD6", AccentPressed: "#6222B8", AccentText: "#752BD6", AccentDisabled: "#C4A7E7",
                MutedText: "#5C5F77", Text: "#4C4F69", Canvas: "#DCE0E8", Selected: "#E8DCF8",
                Success: "#40A02B", Warning: "#DF8E1D", Error: "#D20F39", Media: "#1E1E2E"),
            Dark: new(
                Window: "#181825", Surface: "#1E1E2E", Card: "#252637", Border: "#45475A",
                Accent: "#B48EF7", AccentHover: "#C2A1FA", AccentPressed: "#9B71EA", AccentText: "#CBA6F7", AccentDisabled: "#4A3F66",
                MutedText: "#A6ADC8", Text: "#CDD6F4", Canvas: "#11111B", Selected: "#312C4A",
                Success: "#A6E3A1", Warning: "#F9E2AF", Error: "#F38BA8", Media: "#0E0E16", OnAccent: "#181825")),

        ThemePreset.Nord => (
            Light: new(
                Window: "#ECEFF4", Surface: "#E5E9F0", Card: "#FFFFFF", Border: "#C9D1DC",
                Accent: "#4C6E91", AccentHover: "#3E5D7E", AccentPressed: "#324D6B", AccentText: "#436182", AccentDisabled: "#A7B9CB",
                MutedText: "#4C566A", Text: "#2E3440", Canvas: "#D8DEE9", Selected: "#D7E3F0",
                Success: "#4F7D56", Warning: "#9A6B2F", Error: "#A63D4A", Media: "#242933"),
            Dark: new(
                Window: "#242933", Surface: "#2E3440", Card: "#353C4A", Border: "#4C566A",
                Accent: "#5E81AC", AccentHover: "#6F93BF", AccentPressed: "#4E6E96", AccentText: "#88C0D0", AccentDisabled: "#3E4C5E",
                MutedText: "#B4BECE", Text: "#ECEFF4", Canvas: "#1D2129", Selected: "#3B4A5E",
                Success: "#A3BE8C", Warning: "#EBCB8B", Error: "#BF616A", Media: "#171A21")),

        ThemePreset.TokyoNight => (
            Light: new(
                Window: "#E9ECF2", Surface: "#DFE3EC", Card: "#FFFFFF", Border: "#C2C8D6",
                Accent: "#34548A", AccentHover: "#2A4675", AccentPressed: "#21385F", AccentText: "#34548A", AccentDisabled: "#9AA9C5",
                MutedText: "#565A6E", Text: "#24283B", Canvas: "#D5D9E4", Selected: "#D4E0F5",
                Success: "#387068", Warning: "#8F5E15", Error: "#8C4351", Media: "#16161E"),
            Dark: new(
                Window: "#16161E", Surface: "#1A1B26", Card: "#222436", Border: "#3B4261",
                Accent: "#5B7FD1", AccentHover: "#7194E0", AccentPressed: "#4A6CB8", AccentText: "#7AA2F7", AccentDisabled: "#364160",
                MutedText: "#A9B1D6", Text: "#C0CAF5", Canvas: "#101018", Selected: "#283457",
                Success: "#9ECE6A", Warning: "#E0AF68", Error: "#F7768E", Media: "#0B0B10")),

        ThemePreset.Dracula => (
            Light: new(
                Window: "#F4F2F7", Surface: "#EBE6F2", Card: "#FFFFFF", Border: "#CFC7DC",
                Accent: "#6F42C1", AccentHover: "#5E35A8", AccentPressed: "#4E2A8F", AccentText: "#6F42C1", AccentDisabled: "#B9A5DD",
                MutedText: "#5A5468", Text: "#282A36", Canvas: "#E2DCEB", Selected: "#E6DBF7",
                Success: "#2B7A4B", Warning: "#9A6700", Error: "#B4233C", Media: "#1D1F28"),
            Dark: new(
                Window: "#1E1F29", Surface: "#282A36", Card: "#303341", Border: "#4D5066",
                Accent: "#8A6AD1", AccentHover: "#9D80DF", AccentPressed: "#7454BC", AccentText: "#BD93F9", AccentDisabled: "#4A4166",
                MutedText: "#B7B4C9", Text: "#F8F8F2", Canvas: "#16171F", Selected: "#3D3559",
                Success: "#50FA7B", Warning: "#F1FA8C", Error: "#FF5555", Media: "#111218")),

        _ => (
            Light: new(
                Window: "#F6F8F9", Surface: "#EBF0F2", Card: "#FFFFFF", Border: "#C7D4D8",
                Accent: "#0F766E", AccentHover: "#0D6760", AccentPressed: "#0B5852", AccentText: "#0F766E", AccentDisabled: "#93B7B4",
                MutedText: "#4B5E65", Text: "#172529", Canvas: "#E3ECEE", Selected: "#D3F0EC",
                Success: "#166534", Warning: "#92400E", Error: "#991B1B", Media: "#1C2428"),
            Dark: new(
                Window: "#14191D", Surface: "#1A2126", Card: "#20282E", Border: "#3E4E56",
                Accent: "#2C9D94", AccentHover: "#38B2AC", AccentPressed: "#268A82", AccentText: "#4FD1C5", AccentDisabled: "#2B4645",
                MutedText: "#A9BDC4", Text: "#ECF4F5", Canvas: "#0F1418", Selected: "#1C3B3A",
                Success: "#86EFAC", Warning: "#FCD34D", Error: "#FCA5A5", Media: "#0B0F12"))
    };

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

    public static void SetPreset(ThemePreset preset)
    {
        _preset = Enum.IsDefined(preset) ? preset : ThemePreset.Teal;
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

        var (light, darkPalette) = GetPreset(_preset);
        var p = dark ? darkPalette : light;

        if (highContrast)
        {
            foreach (var key in new[]
            {
                "OnceWindowBrush", "OnceSurfaceBrush", "OnceCardBrush", "OnceCanvasBrush", "OnceSelectedBrush",
                "OnceCardBorderBrush", "OnceAccentBrush", "OnceMutedTextBrush", "OnceTextBrush",
                "OnceSuccessBrush", "OnceWarningBrush", "OnceErrorBrush", "OnceMediaBrush"
            })
            {
                app.Resources[key] = key switch
                {
                    "OnceTextBrush" or "OnceMutedTextBrush" or "OnceSuccessBrush" or "OnceErrorBrush" or "OnceWarningBrush" => SystemColors.WindowTextBrush,
                    "OnceAccentBrush" => SystemColors.HotTrackBrush,
                    "OnceCardBorderBrush" => SystemColors.WindowTextBrush,
                    "OnceMediaBrush" => Brushes.Black,
                    _ => SystemColors.WindowBrush
                };
            }
            return;
        }

        SetBrush(app, "OnceWindowBrush", p.Window);
        SetBrush(app, "OnceSurfaceBrush", p.Surface);
        SetBrush(app, "OnceCardBrush", p.Card);
        SetBrush(app, "OnceCardBorderBrush", p.Border);
        SetBrush(app, "OnceAccentBrush", p.AccentText);
        SetBrush(app, "OnceMutedTextBrush", p.MutedText);
        SetBrush(app, "OnceTextBrush", p.Text);
        SetBrush(app, "OnceCanvasBrush", p.Canvas);
        SetBrush(app, "OnceSelectedBrush", p.Selected);
        SetBrush(app, "OnceSuccessBrush", p.Success);
        SetBrush(app, "OnceWarningBrush", p.Warning);
        SetBrush(app, "OnceErrorBrush", p.Error);
        SetBrush(app, "OnceMediaBrush", p.Media);

        SetColor(app, "SystemAccentColor", p.Accent);
        SetColor(app, "SystemAccentColorPrimary", p.Accent);
        SetColor(app, "SystemAccentColorSecondary", p.AccentHover);
        SetColor(app, "SystemAccentColorTertiary", p.AccentPressed);

        SetBrush(app, "AccentFillColorDefaultBrush", p.Accent);
        SetBrush(app, "AccentFillColorSecondaryBrush", p.AccentHover);
        SetBrush(app, "AccentFillColorTertiaryBrush", p.AccentPressed);
        SetBrush(app, "AccentFillColorDisabledBrush", p.AccentDisabled);
        SetBrush(app, "AccentTextFillColorPrimaryBrush", p.AccentText);
        SetBrush(app, "AccentTextFillColorSecondaryBrush", p.AccentHover);
        SetBrush(app, "AccentTextFillColorTertiaryBrush", p.AccentPressed);
        SetBrush(app, "TextOnAccentFillColorPrimaryBrush", p.OnAccent);
        SetBrush(app, "TextOnAccentFillColorSecondaryBrush", p.OnAccent);
        SetBrush(app, "SystemAccentColorBrush", p.Accent);
        SetBrush(app, "SystemAccentColorPrimaryBrush", p.Accent);
        SetBrush(app, "SystemAccentColorSecondaryBrush", p.AccentHover);
        SetBrush(app, "SystemAccentColorTertiaryBrush", p.AccentPressed);
        SetBrush(app, "AccentButtonBackground", p.Accent);
        SetBrush(app, "AccentButtonBackgroundPointerOver", p.AccentHover);
        SetBrush(app, "AccentButtonBackgroundPressed", p.AccentPressed);
        SetBrush(app, "ControlFillColorInputActiveBrush", p.Card);
    }

    private static void SetColor(Application app, string key, string hex) =>
        app.Resources[key] = (Color)ColorConverter.ConvertFromString(hex);

    private static void SetBrush(Application app, string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        app.Resources[key] = brush;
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
