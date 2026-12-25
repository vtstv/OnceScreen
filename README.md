# OnceScreen

Replace Once Human loading screens with your own images on Windows.

[Download the latest release](https://github.com/vtstv/OnceScreen/releases/latest) · [Project website](https://oh.murr.li/)

![OnceScreen - original and replacement loading screen preview](docs/screenshots/once-screen.png)

## Download

| Edition | Requirements |
| --- | --- |
| Portable | Windows x64. No additional runtime. |
| Framework-dependent | Windows x64 with the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0). Smaller download. |

Windows 11 and [supported Windows 10 editions](https://learn.microsoft.com/dotnet/core/install/windows) are supported. Extract the ZIP to a writable folder and run `OnceScreen.exe`. No installer is needed. The app checks GitHub Releases on startup. When an update is available, a centered dialog shows the changelog and lets you update or defer. Reopen it from Settings or check manually. Your edition and data are preserved. Settings and backups are kept in `%AppData%\OnceScreen`.

## Change a loading screen

1. Close Once Human.
2. Open OnceScreen and select your Steam or Loading Bay installation.
3. In **Default screens**, select an existing image in the list.
4. Choose or drop your own PNG, JPG, WebP or BMP. Review the before/after preview.
5. Click **Backup & Replace Loading Screen**, then launch the game.

The original is backed up automatically. Open **Backups** to restore it.

Default screens are selected from the game's local image cache. The cache also contains other artwork, and the game chooses which image to show. Updates may restore the originals.

### Batch replacement from disk

Switch to **Batch (Default)** to replace multiple loading screens directly from disk without creating a collection first. Check the target screens (or click **Select all**), choose multiple images, pick a folder, or drag and drop them into the window. Files are paired by natural filename order. When you have fewer images than checked screens (for example, 5 images for 25 screens), choose:

- **First N only** — replaces only the first *N* screens and leaves the rest untouched.
- **Repeat in order** — cycles through your images (`1, 2, 3, 1, 2…`) so only your images appear.
- **Repeat randomly (balanced)** — fills every checked screen evenly and randomly (with a **Shuffle** button).

Click **Save to collection** to keep the prepared batch as a reusable collection, or click **Help** in the top bar for a quick overview of all modes. All originals are backed up before replacement, and the game must be closed.

### Album mode

For photos taken inside the game, use **Album**. Take a photo in Once Human, save it to the album, and mark it as a loading screen with the hourglass icon. Close the game, then select and replace the album photo in OnceScreen.

## Collections and sharing

Open **Collections** to create a named set of default loading screens. Check the intended stock screens; this cache also contains other game artwork. Add one image to all checked screens, or add the same number of images (paired by filename order). Review the previews and select which saved images to apply. Both lists have Select all and Clear controls. Click a preview for a full-screen viewer (double-click the editable crop preview), then press Esc to return. You can also save an adjusted preview from Loading Screens into a collection.

Export a set as a single `.oncescreen` file and send it directly to another player. Importing only saves the collection locally; it never changes the game. A collection contains the prepared PNG images and an integrity-checked manifest, not your original game images, installation paths, or backups. Images must match existing compatible full-HD default screens on the other installation.

You can also click **Capture modified from game** inside **Collections** to save all default screens already replaced in **Loading Screens** (Single or Batch mode) into a collection at once, making them easy to export or reapply after updates.

OnceScreen checks previously applied collection images for differences and missing files on startup and refresh. Review the saved set to reapply it after a game update; changes are never applied automatically. In **Backups**, select individual backup revisions or use Select all and Clear. Restore selected accepts one revision per screen in the current installation and source; Delete selected requires explicit confirmation. Restore Originals restores the earliest available local backup for each screen in the currently selected installation and source mode. It is not necessarily the factory image. All current files are backed up before a batch applies or restores.

## Features

- Steam and Loading Bay detection; manual folder selection.
- Before/after preview with interactive drag and zoom, crop or fit, resolution presets.
- Search, sort, filter and pin the full gallery.
- Named collections, batch replacement, and portable .oncescreen import/export.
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


