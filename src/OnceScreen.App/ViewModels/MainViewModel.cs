// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnceScreen.App.Services;
using OnceScreen.Core.Services;

namespace OnceScreen.App.ViewModels;

public enum AppSection
{
    Replacer,
    Backups,
    Settings,
    About
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;

    public ReplacerViewModel Replacer { get; }
    public BackupsViewModel Backups { get; }
    public SettingsViewModel Settings { get; }
    public AboutViewModel About { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReplacerActive))]
    [NotifyPropertyChangedFor(nameof(IsBackupsActive))]
    [NotifyPropertyChangedFor(nameof(IsSettingsActive))]
    [NotifyPropertyChangedFor(nameof(IsAboutActive))]
    private AppSection _activeSection = AppSection.Replacer;

    public bool IsReplacerActive => ActiveSection == AppSection.Replacer;
    public bool IsBackupsActive => ActiveSection == AppSection.Backups;
    public bool IsSettingsActive => ActiveSection == AppSection.Settings;
    public bool IsAboutActive => ActiveSection == AppSection.About;

    public MainViewModel(
        ISettingsService settingsService,
        ReplacerViewModel replacer,
        BackupsViewModel backups,
        SettingsViewModel settings,
        AboutViewModel about)
    {
        _settingsService = settingsService;
        Replacer = replacer;
        Backups = backups;
        Settings = settings;
        About = about;
        Settings.IsLocalOperationBusy = () => Replacer.IsBusy || Backups.IsBusy;
        Replacer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ReplacerViewModel.IsBusy))
                Settings.ApplyUpdateCommand.NotifyCanExecuteChanged();
        };
        Backups.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BackupsViewModel.IsBusy))
                Settings.ApplyUpdateCommand.NotifyCanExecuteChanged();
        };
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.IsUpdating))
                NavigateCommand.NotifyCanExecuteChanged();
        };

        Replacer.BackupCreatedAsync += () => Backups.RefreshBackupsAsync();
        Backups.BackupRestoredAsync += () => Replacer.RefreshSlotsCommand.ExecuteAsync(null);
        Backups.BackupDeletedAsync += () => Replacer.RefreshManagedMarkersAsync();
        Settings.SettingsSaved += updated =>
        {
            Replacer.SelectedPreset = updated.DefaultResolutionPreset;
            Replacer.SelectedFitMode = updated.DefaultFitMode;
            Replacer.EnableQuantization = updated.EnableQuantization;
            Replacer.ApplyMaxVisibleSlots(updated.MaxVisibleSlots);
        };
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var loadedSettings = await _settingsService.LoadAsync(cancellationToken);
        LocalizationService.Instance.InitializeLanguage(loadedSettings.LanguageCode);

        Settings.LoadFrom(loadedSettings);
        await Replacer.InitializeAsync(loadedSettings, cancellationToken);
        await Backups.RefreshBackupsAsync(cancellationToken);
    }

    private bool CanNavigate() => !Settings.IsUpdating;

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    private void Navigate(AppSection section)
    {
        if (CanNavigate())
            ActiveSection = section;
    }
}
