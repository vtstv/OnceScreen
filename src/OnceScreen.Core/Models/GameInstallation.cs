// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Models;

public enum GamePlatform
{
    Steam,
    LoadingBay,
    Custom
}

public sealed record GameInstallation(
    GamePlatform Platform,
    string GameRootPath,
    string PhotoLocalPath)
{
    public string DisplayName => Platform switch
    {
        GamePlatform.Steam => "Steam",
        GamePlatform.LoadingBay => "Loading Bay",
        _ => "Custom"
    };
}
