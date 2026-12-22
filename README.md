# OnceScreen

Replace Once Human loading screens with your own images on Windows.

[Download the latest release](https://github.com/vtstv/OnceScreen/releases/latest) · [Project website](https://oh.murr.li/)

![OnceScreen - original and replacement loading screen preview](docs/screenshots/once-screen.png)

## Download

| Edition | Requirements |
| --- | --- |
| Portable | Windows x64. No additional runtime. |
| Framework-dependent | Windows x64 with the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0). Smaller download. |

Windows 11 and [supported Windows 10 editions](https://learn.microsoft.com/dotnet/core/install/windows) are supported. Extract the ZIP to a writable folder and run `OnceScreen.exe`. No installer is needed. The app checks GitHub Releases on startup. If an update is available, open Settings and choose Update Now; your edition and data are preserved. You can also check manually. Settings and backups are kept in `%AppData%\OnceScreen`.

## Change a loading screen

1. Close Once Human.
2. Open OnceScreen and select your Steam or Loading Bay installation.
3. In **Default screens**, select an existing image in the list.
4. Choose or drop your own PNG, JPG, WebP or BMP. Review the before/after preview.
5. Click **Backup & Replace Loading Screen**, then launch the game.

The original is backed up automatically. Open **Backups** to restore it.

Default screens are selected from the game's local image cache. The cache also contains other artwork, and the game chooses which image to show. Updates may restore the originals.

### Album mode

For photos taken inside the game, use **Album**. Take a photo in Once Human, save it to the album, and mark it as a loading screen with the hourglass icon. Close the game, then select and replace the album photo in OnceScreen.

## Features

- Steam and Loading Bay detection; manual folder selection.
- Before/after preview, crop or fit, resolution presets.
- Automatic backups and restore; replacement blocked while the game is running.
- Light, dark and Windows theme; English, German and Russian.

OnceScreen only changes selected local image files. It does not modify game executables, anti-cheat files or archives. It is an independent fan utility, not affiliated with Starry Studio or NetEase Games.

## Build from source

Requires the .NET 10 SDK on Windows.

```powershell
dotnet build OnceScreen.sln -c Release
dotnet test OnceScreen.sln -c Release --no-build
.\scripts\build-release.ps1
```

The release script builds both ZIP editions and SHA-256 checksums in `release\`.

## License

[MIT](LICENSE). Copyright 2026 Murr. Third-party components retain their own licenses (see the notices included in each release).


