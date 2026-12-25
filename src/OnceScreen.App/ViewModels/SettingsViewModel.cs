// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnceScreen.App.Services;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;

namespace OnceScreen.App.ViewModels;

public sealed record LanguageOption(string Code, string NativeName);

public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IUpdateService? _updateService;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private bool _isLoading;
    internal Func<bool>? IsLocalOperationBusy { get; set; }

    public IReadOnlyList<LanguageOption> Languages { get; } =
    [
        new("en", "English"),
        new("de", "Deutsch"),
        new("ru", "Русский")
    ];

    public static string CurrentVersion => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    [ObservableProperty]
    private LanguageOption _selectedLanguage;

    [ObservableProperty]
    private ResolutionPreset _defaultResolutionPreset = ResolutionPreset.FullHd16x9;

    [ObservableProperty]
    private ImageFitMode _defaultFitMode = ImageFitMode.SmartCrop;

    [ObservableProperty]
    private bool _enableQuantization;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _hasStatusBanner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyCanExecuteChangedFor(nameof(ApplyUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowUpdateDetailsCommand))]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyCanExecuteChangedFor(nameof(ApplyUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowUpdateDetailsCommand))]
    [NotifyPropertyChangedFor(nameof(ShowsUpdateDialogStatus))]
    private bool _isUpdating;

    [ObservableProperty]
    private double _updateDownloadProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateStatus))]
    private string _updateStatusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoUpdatePackage))]
    [NotifyCanExecuteChangedFor(nameof(ShowUpdateDetailsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyUpdateCommand))]
    private bool _hasUpdate;

    [ObservableProperty]
    private string? _latestVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReleaseNotes))]
    private string? _releaseNotes;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyUpdateCommand))]
    [NotifyPropertyChangedFor(nameof(HasNoUpdatePackage))]
    private string? _downloadUrl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsUpdateDialogStatus))]
    private bool _isUpdateError;

    public bool HasUpdateStatus => !string.IsNullOrWhiteSpace(UpdateStatusMessage);
    public bool CanCheckForUpdates => !IsCheckingForUpdates && !IsUpdating;
    public bool CanShowUpdateDialog => HasUpdate && !IsCheckingForUpdates && !IsUpdating &&
        IsLocalOperationBusy?.Invoke() != true;
    public bool HasNoUpdatePackage => HasUpdate && string.IsNullOrWhiteSpace(DownloadUrl);
    public bool HasReleaseNotes => !string.IsNullOrWhiteSpace(ReleaseNotes);
    public bool ShowsUpdateDialogStatus => IsUpdating || IsUpdateError;
    public bool IsUpdateHandoffReady { get; private set; }

    public event Action? UpdateDialogRequested;

    internal void NotifyLocalOperationStateChanged()
    {
        ApplyUpdateCommand.NotifyCanExecuteChanged();
        ShowUpdateDetailsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanShowUpdateDialog))]
    private void ShowUpdateDetails() => UpdateDialogRequested?.Invoke();

    [ObservableProperty]
    private AppearanceMode _appearance = AppearanceMode.System;

    [ObservableProperty]
    private ThemePreset _themePreset = ThemePreset.Teal;

    public event Action<AppSettings>? SettingsSaved;

    partial void OnAppearanceChanged(AppearanceMode value)
    {
        ThemePalette.SetMode(value);
        if (!_isLoading)
        {
            _ = SaveSettingsAsync();
        }
    }

    partial void OnThemePresetChanged(ThemePreset value)
    {
        ThemePalette.SetPreset(value);
        if (!_isLoading)
        {
            _ = SaveSettingsAsync();
        }
    }

    partial void OnDefaultResolutionPresetChanged(ResolutionPreset value)
    {
        if (!_isLoading)
        {
            _ = SaveSettingsAsync();
        }
    }

    partial void OnDefaultFitModeChanged(ImageFitMode value)
    {
        if (!_isLoading)
        {
            _ = SaveSettingsAsync();
        }
    }

    partial void OnEnableQuantizationChanged(bool value)
    {
        if (!_isLoading)
        {
            _ = SaveSettingsAsync();
        }
    }

    public SettingsViewModel(ISettingsService settingsService, IUpdateService? updateService = null)
    {
        _settingsService = settingsService;
        _updateService = updateService;
        _selectedLanguage = Languages[0];
    }

    public void LoadFrom(AppSettings settings)
    {
        _isLoading = true;
        try
        {
            var activeCode = LocalizationService.Instance.CurrentLanguageCode;
            SelectedLanguage = Languages.FirstOrDefault(l =>
                string.Equals(l.Code, activeCode, StringComparison.OrdinalIgnoreCase)) ?? Languages[0];

            Appearance = Enum.IsDefined(settings.Appearance) ? settings.Appearance : AppearanceMode.System;
            ThemePreset = Enum.IsDefined(settings.ThemePreset) ? settings.ThemePreset : ThemePreset.Teal;
            DefaultResolutionPreset = settings.DefaultResolutionPreset;
            DefaultFitMode = settings.DefaultFitMode;
            EnableQuantization = settings.EnableQuantization;
        }
        finally
        {
            _isLoading = false;
        }
    }

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        if (value is not null)
        {
            LocalizationService.Instance.SetLanguage(value.Code);
            HasStatusBanner = false;
            UpdateStatusMessage = string.Empty;
            if (!_isLoading)
            {
                _ = SaveSettingsAsync();
            }
        }
    }

    [RelayCommand]
    private async Task SaveSettingsAsync(CancellationToken cancellationToken = default)
    {
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            var current = await _settingsService.LoadAsync(cancellationToken);
            current.LanguageCode = SelectedLanguage.Code;
            current.Appearance = Appearance;
            current.ThemePreset = ThemePreset;
            current.DefaultResolutionPreset = DefaultResolutionPreset;
            current.DefaultFitMode = DefaultFitMode;
            current.EnableQuantization = EnableQuantization;

            await _settingsService.SaveAsync(current, cancellationToken);

            StatusMessage = LocalizationService.Instance["StatusSettingsAutoSaved"];
            HasStatusBanner = true;

            SettingsSaved?.Invoke(current);
        }
        catch
        {
            // Keep UI responsive even if saving fails transiently.
        }
        finally
        {
            _saveGate.Release();
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        if (_updateService is null || IsCheckingForUpdates || IsUpdating)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        IsCheckingForUpdates = true;
        HasUpdate = false;
        DownloadUrl = null;
        LatestVersion = null;
        ReleaseNotes = null;
        IsUpdateError = false;
        UpdateStatusMessage = loc["UpdateChecking"];

        try
        {
            var info = await _updateService.CheckForUpdatesAsync(cancellationToken);
            LatestVersion = info.LatestVersion;
            ReleaseNotes = info.ReleaseNotes;
            DownloadUrl = info.DownloadUrl;
            HasUpdate = info.HasUpdate;

            if (info.HasUpdate)
            {
                UpdateStatusMessage = loc.Format("UpdateAvailable", info.LatestVersion);
            }
            else if (info.IsNotFoundOnGitHub)
            {
                UpdateStatusMessage = loc["UpdateNoReleases"];
            }
            else
            {
                UpdateStatusMessage = loc["UpdateUpToDate"];
            }
        }
        catch
        {
            IsUpdateError = true;
            UpdateStatusMessage = loc["UpdateError"];
        }
        finally
        {
            IsCheckingForUpdates = false;
        }

        // Dispatch only after the check completes so the Update button is ready.
        if (HasUpdate)
            UpdateDialogRequested?.Invoke();
    }

    private bool CanApplyUpdate() => CanShowUpdateDialog && !string.IsNullOrWhiteSpace(DownloadUrl);

    [RelayCommand(CanExecute = nameof(CanApplyUpdate))]
    private async Task ApplyUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (_updateService is null || DownloadUrl is not { } downloadUrl || !CanApplyUpdate())
        {
            return;
        }

        var loc = LocalizationService.Instance;
        IsUpdateHandoffReady = false;
        IsUpdating = true;
        IsUpdateError = false;
        UpdateDownloadProgress = 0;
        UpdateStatusMessage = loc.Format("UpdateDownloading", 0);

        try
        {
            var progress = new Progress<double>(p =>
            {
                if (!IsUpdating || IsUpdateHandoffReady) return;
                var percent = (int)Math.Clamp(p * 100, 0, 100);
                UpdateDownloadProgress = percent;
                UpdateStatusMessage = percent == 100 ? loc["UpdatePreparingInstall"] : loc.Format("UpdateDownloading", percent);
            });

            var success = await _updateService.DownloadAndApplyUpdateAsync(downloadUrl, progress, cancellationToken);
            if (success)
            {
                IsUpdateHandoffReady = true;
                System.Windows.Application.Current.Shutdown();
            }
            else
            {
                IsUpdateError = true;
                UpdateStatusMessage = loc["UpdateError"];
                IsUpdating = false;
            }
        }
        catch
        {
            IsUpdateError = true;
            UpdateStatusMessage = loc["UpdateError"];
            IsUpdating = false;
        }
    }

    public void Dispose() => _saveGate.Dispose();
}
