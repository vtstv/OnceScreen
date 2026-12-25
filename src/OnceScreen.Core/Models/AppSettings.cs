// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Models;

public enum AppearanceMode { System, Light, Dark }

public enum ThemePreset { Teal, Catppuccin, Nord, TokyoNight, Dracula }

public sealed class AppSettings
{
    public AppearanceMode Appearance { get; set; } = AppearanceMode.System;
    public ThemePreset ThemePreset { get; set; } = ThemePreset.Teal;
    public string? LanguageCode { get; set; }
    public string? CustomPhotoLocalPath { get; set; }
    public ResolutionPreset DefaultResolutionPreset { get; set; } = ResolutionPreset.FullHd16x9;
    public ImageFitMode DefaultFitMode { get; set; } = ImageFitMode.SmartCrop;
    public bool EnableQuantization { get; set; }
    public int MaxVisibleSlots { get; set; } = 20;
    public List<string> PinnedSlotIds { get; set; } = [];
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
}
