// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Text.RegularExpressions;
using Microsoft.Win32;
using OnceScreen.Core.Models;

namespace OnceScreen.Core.Services;

public sealed partial class GameDetectorService : IGameDetectorService
{
    private const string PhotoLocalRelativePath = @"Documents\res\photo_local";
    private const string SteamGameFolder = "Once Human";
    private const string LoadingBayGameFolder = "ONCE HUMAN";

    public IReadOnlyList<GameInstallation> DetectInstallations()
    {
        var results = new List<GameInstallation>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var steamInstall in DetectSteamInstallations())
        {
            if (seenPaths.Add(steamInstall.PhotoLocalPath))
            {
                results.Add(steamInstall);
            }
        }

        foreach (var lbInstall in DetectLoadingBayInstallations())
        {
            if (seenPaths.Add(lbInstall.PhotoLocalPath))
            {
                results.Add(lbInstall);
            }
        }

        return results;
    }

    public GameInstallation? CreateCustomInstallation(string selectedPath)
    {
        if (string.IsNullOrWhiteSpace(selectedPath) || !Directory.Exists(selectedPath))
        {
            return null;
        }

        var normalized = Path.GetFullPath(selectedPath);

        // User selected photo_local directly
        if (string.Equals(Path.GetFileName(normalized.TrimEnd(Path.DirectorySeparatorChar)), "photo_local", StringComparison.OrdinalIgnoreCase))
        {
            return new GameInstallation(GamePlatform.Custom, normalized, normalized);
        }

        // User selected the game root folder
        var nestedPhotoLocal = Path.Combine(normalized, PhotoLocalRelativePath);
        if (Directory.Exists(nestedPhotoLocal) || Directory.Exists(DefaultScreenFiles.ForGameRoot(normalized)))
        {
            return new GameInstallation(GamePlatform.Custom, normalized, nestedPhotoLocal);
        }

        // Allow pointing to any existing folder if user explicitly chose it
        return new GameInstallation(GamePlatform.Custom, normalized, normalized);
    }

    internal static IReadOnlyList<string> ParseSteamLibraryPaths(string vdfContent)
    {
        var paths = new List<string>();
        foreach (Match match in SteamLibraryPathRegex().Matches(vdfContent))
        {
            var rawPath = match.Groups[1].Value.Replace(@"\\", @"\");
            if (!string.IsNullOrWhiteSpace(rawPath))
            {
                paths.Add(rawPath);
            }
        }

        return paths;
    }

    private static IEnumerable<GameInstallation> DetectSteamInstallations()
    {
        var steamRoot = GetSteamRootFromRegistry();
        var libraryRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(steamRoot))
        {
            libraryRoots.Add(steamRoot);
            var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                try
                {
                    var content = File.ReadAllText(vdfPath);
                    foreach (var libPath in ParseSteamLibraryPaths(content))
                    {
                        libraryRoots.Add(libPath);
                    }
                }
                catch
                {
                    // Ignore unreadable VDF files.
                }
            }
        }

        // Fallback common Steam paths across fixed drives
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            libraryRoots.Add(Path.Combine(drive.RootDirectory.FullName, "SteamLibrary"));
            libraryRoots.Add(Path.Combine(drive.RootDirectory.FullName, "Program Files (x86)", "Steam"));
        }

        foreach (var library in libraryRoots)
        {
            var gameRoot = Path.Combine(library, "steamapps", "common", SteamGameFolder);
            var photoLocal = Path.Combine(gameRoot, PhotoLocalRelativePath);
            if (Directory.Exists(photoLocal) || Directory.Exists(DefaultScreenFiles.ForGameRoot(gameRoot)))
            {
                yield return new GameInstallation(GamePlatform.Steam, gameRoot, photoLocal);
            }
        }
    }

    private static IEnumerable<GameInstallation> DetectLoadingBayInstallations()
    {
        var candidateRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Check uninstall registry keys for Loading Bay / Once Human
        foreach (var regPath in GetLoadingBayPathsFromRegistry())
        {
            candidateRoots.Add(regPath);
        }

        // Check standard Loading Bay locations across all fixed drives
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var root = drive.RootDirectory.FullName;
            candidateRoots.Add(Path.Combine(root, "Loading Bay Games", LoadingBayGameFolder));
            candidateRoots.Add(Path.Combine(root, "Loading Bay Games", SteamGameFolder));
            candidateRoots.Add(Path.Combine(root, "Program Files", "Loading Bay Games", LoadingBayGameFolder));
            candidateRoots.Add(Path.Combine(root, "Program Files (x86)", "Loading Bay Games", LoadingBayGameFolder));
            candidateRoots.Add(Path.Combine(root, "Games", "Loading Bay Games", LoadingBayGameFolder));
            candidateRoots.Add(Path.Combine(root, "Games", LoadingBayGameFolder));
        }

        foreach (var gameRoot in candidateRoots)
        {
            var photoLocal = Path.Combine(gameRoot, PhotoLocalRelativePath);
            if (Directory.Exists(photoLocal) || Directory.Exists(DefaultScreenFiles.ForGameRoot(gameRoot)))
            {
                yield return new GameInstallation(GamePlatform.LoadingBay, gameRoot, photoLocal);
            }
        }
    }

    private static string? GetSteamRootFromRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var cuKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (cuKey?.GetValue("SteamPath") is string cuPath && Directory.Exists(cuPath))
            {
                return Path.GetFullPath(cuPath);
            }

            using var lmKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            if (lmKey?.GetValue("InstallPath") is string lmPath && Directory.Exists(lmPath))
            {
                return Path.GetFullPath(lmPath);
            }
        }
        catch
        {
            // Registry access may be restricted.
        }

        return null;
    }

    private static List<string> GetLoadingBayPathsFromRegistry()
    {
        var results = new List<string>();
        if (!OperatingSystem.IsWindows())
        {
            return results;
        }

        var uninstallKeys = new[]
        {
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        };

        foreach (var (hive, subKeyPath) in uninstallKeys)
        {
            RegistryKey? parent = null;
            try
            {
                parent = hive.OpenSubKey(subKeyPath);
                if (parent is null)
                {
                    continue;
                }

                foreach (var name in parent.GetSubKeyNames())
                {
                    try
                    {
                        using var appKey = parent.OpenSubKey(name);
                        var displayName = appKey?.GetValue("DisplayName") as string;
                        var installLocation = appKey?.GetValue("InstallLocation") as string;

                        if (string.IsNullOrWhiteSpace(installLocation) || !Directory.Exists(installLocation))
                        {
                            continue;
                        }

                        if (displayName is not null &&
                            (displayName.Contains("Once Human", StringComparison.OrdinalIgnoreCase) ||
                             displayName.Contains("Loading Bay", StringComparison.OrdinalIgnoreCase)))
                        {
                            results.Add(installLocation);
                            results.Add(Path.Combine(installLocation, LoadingBayGameFolder));
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible uninstall subkeys.
                    }
                }
            }
            catch
            {
                // Registry access may be restricted.
            }
            finally
            {
                parent?.Dispose();
            }
        }

        return results;
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamLibraryPathRegex();
}
