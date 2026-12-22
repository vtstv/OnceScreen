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

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly IUpdateService? _updateService;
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
    private int _maxVisibleSlots = 20;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _hasStatusBanner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyCanExecuteChangedFor(nameof(ApplyUpdateCommand))]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyCanExecuteChangedFor(nameof(ApplyUpdateCommand))]
    private bool _isUpdating;

    [ObservableProperty]
    private double _updateDownloadProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateStatus))]
    private string _updateStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _hasUpdate;

    [ObservableProperty]
    private string? _latestVersion;

    [ObservableProperty]
    private string? _releaseNotes;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyUpdateCommand))]
    private string? _downloadUrl;

    [ObservableProperty]
    private bool _showUpdateAvailablePanel;

    [ObservableProperty]
    private bool _isUpdateError;

    public bool HasUpdateStatus => !string.IsNullOrWhiteSpace(UpdateStatusMessage);
    public bool CanCheckForUpdates => !IsCheckingForUpdates && !IsUpdating;

    [ObservableProperty]
    private AppearanceMode _appearance = AppearanceMode.System;

    public event Action<AppSettings>? SettingsSaved;

    partial void OnAppearanceChanged(AppearanceMode value) => ThemePalette.SetMode(value);

    public SettingsViewModel(ISettingsService settingsService, IUpdateService? updateService = null)
    {
        _settingsService = settingsService;
        _updateService = updateService;
        _selectedLanguage = Languages[0];
    }

    public void LoadFrom(AppSettings settings)
    {
        var activeCode = LocalizationService.Instance.CurrentLanguageCode;
        SelectedLanguage = Languages.FirstOrDefault(l =>
            string.Equals(l.Code, activeCode, StringComparison.OrdinalIgnoreCase)) ?? Languages[0];

        Appearance = Enum.IsDefined(settings.Appearance) ? settings.Appearance : AppearanceMode.System;
        DefaultResolutionPreset = settings.DefaultResolutionPreset;
        DefaultFitMode = settings.DefaultFitMode;
        EnableQuantization = settings.EnableQuantization;
        MaxVisibleSlots = Math.Clamp(settings.MaxVisibleSlots, 1, 500);
    }

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        if (value is not null)
        {
            LocalizationService.Instance.SetLanguage(value.Code);
            HasStatusBanner = false;
            UpdateStatusMessage = string.Empty;
        }
    }

    [RelayCommand]
    private async Task SaveSettingsAsync(CancellationToken cancellationToken = default)
    {
        MaxVisibleSlots = Math.Clamp(MaxVisibleSlots, 1, 500);

        var current = await _settingsService.LoadAsync(cancellationToken);
        current.LanguageCode = SelectedLanguage.Code;
        current.Appearance = Appearance;
        current.DefaultResolutionPreset = DefaultResolutionPreset;
        current.DefaultFitMode = DefaultFitMode;
        current.EnableQuantization = EnableQuantization;
        current.MaxVisibleSlots = MaxVisibleSlots;

        await _settingsService.SaveAsync(current, cancellationToken);

        StatusMessage = LocalizationService.Instance["StatusSettingsSaved"];
        HasStatusBanner = true;

        SettingsSaved?.Invoke(current);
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
        ShowUpdateAvailablePanel = false;
        IsUpdateError = false;
        UpdateStatusMessage = loc["UpdateChecking"];

        try
        {
            var info = await _updateService.CheckForUpdatesAsync(cancellationToken);
            HasUpdate = info.HasUpdate;
            LatestVersion = info.LatestVersion;
            ReleaseNotes = info.ReleaseNotes;
            DownloadUrl = info.DownloadUrl;

            if (info.HasUpdate)
            {
                UpdateStatusMessage = loc.Format("UpdateAvailable", info.LatestVersion);
                ShowUpdateAvailablePanel = !string.IsNullOrWhiteSpace(info.DownloadUrl);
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
    }

    private bool CanApplyUpdate() => !IsCheckingForUpdates && !IsUpdating &&
        !string.IsNullOrWhiteSpace(DownloadUrl) && IsLocalOperationBusy?.Invoke() != true;

    [RelayCommand(CanExecute = nameof(CanApplyUpdate))]
    private async Task ApplyUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (_updateService is null || DownloadUrl is not { } downloadUrl || !CanApplyUpdate())
        {
            return;
        }

        var loc = LocalizationService.Instance;
        IsUpdating = true;
        IsUpdateError = false;
        UpdateDownloadProgress = 0;
        UpdateStatusMessage = loc.Format("UpdateDownloading", 0);

        try
        {
            var progress = new Progress<double>(p =>
            {
                var percent = (int)Math.Clamp(p * 100, 0, 100);
                UpdateDownloadProgress = percent;
                UpdateStatusMessage = loc.Format("UpdateDownloading", percent);
            });

            var success = await _updateService.DownloadAndApplyUpdateAsync(downloadUrl, progress, cancellationToken);
            if (success)
                System.Windows.Application.Current.Shutdown();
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
}
