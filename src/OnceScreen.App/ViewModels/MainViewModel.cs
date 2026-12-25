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
    Collections,
    Backups,
    Settings,
    About
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;

    public ReplacerViewModel Replacer { get; }
    public BackupsViewModel Backups { get; }
    public CollectionsViewModel Collections { get; }
    public SettingsViewModel Settings { get; }
    public AboutViewModel About { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReplacerActive))]
    [NotifyPropertyChangedFor(nameof(IsBackupsActive))]
    [NotifyPropertyChangedFor(nameof(IsCollectionsActive))]
    [NotifyPropertyChangedFor(nameof(IsSettingsActive))]
    [NotifyPropertyChangedFor(nameof(IsAboutActive))]
    private AppSection _activeSection = AppSection.Replacer;

    public bool IsReplacerActive => ActiveSection == AppSection.Replacer;
    public bool IsBackupsActive => ActiveSection == AppSection.Backups;
    public bool IsCollectionsActive => ActiveSection == AppSection.Collections;
    public bool IsSettingsActive => ActiveSection == AppSection.Settings;
    public bool IsAboutActive => ActiveSection == AppSection.About;

    public MainViewModel(
        ISettingsService settingsService,
        ReplacerViewModel replacer,
        BackupsViewModel backups,
        CollectionsViewModel collections,
        SettingsViewModel settings,
        AboutViewModel about)
    {
        _settingsService = settingsService;
        Replacer = replacer;
        Backups = backups;
        Collections = collections;
        Settings = settings;
        About = about;
        Settings.IsLocalOperationBusy = () => Replacer.IsBusy || Backups.IsBusy || Collections.IsBusy;
        void NotifyBusyChanged()
        {
            Settings.NotifyLocalOperationStateChanged();
            NavigateCommand.NotifyCanExecuteChanged();
        }
        Replacer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ReplacerViewModel.IsBusy)) NotifyBusyChanged();
        };
        Backups.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BackupsViewModel.IsBusy)) NotifyBusyChanged();
        };
        Collections.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CollectionsViewModel.IsBusy)) NotifyBusyChanged();
        };
        Collections.GameFilesChangedAsync += async () =>
        {
            await Backups.RefreshBackupsAsync();
            await Replacer.RefreshSlotsCommand.ExecuteAsync(null);
        };
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.IsUpdating))
                NavigateCommand.NotifyCanExecuteChanged();
        };

        Replacer.BackupCreatedAsync += () =>
        {
            Collections.MarkDirty();
            return Backups.RefreshBackupsAsync();
        };
        Replacer.BatchCollectionSaved += Collections.MarkDirty;
        Backups.BackupRestoredAsync += () =>
        {
            Collections.MarkDirty();
            return Replacer.RefreshSlotsCommand.ExecuteAsync(null);
        };
        Backups.BackupDeletedAsync += () =>
        {
            Collections.MarkDirty();
            return Replacer.RefreshManagedMarkersAsync();
        };
        Replacer.DefaultScreenChangedAsync += Collections.ForgetAppliedAsync;
        Backups.IntentionalRestoreAsync += Collections.ForgetAppliedAsync;
        Replacer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ReplacerViewModel.ActiveFolder))
            {
                Collections.MarkDirty();
                _ = Collections.CheckPreviouslyAppliedAsync();
            }
        };
        Settings.SettingsSaved += updated =>
        {
            Replacer.SelectedPreset = updated.DefaultResolutionPreset;
            Replacer.SelectedFitMode = updated.DefaultFitMode;
            Replacer.EnableQuantization = updated.EnableQuantization;
        };
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var loadedSettings = await _settingsService.LoadAsync(cancellationToken);
        LocalizationService.Instance.InitializeLanguage(loadedSettings.LanguageCode);

        Settings.LoadFrom(loadedSettings);
        await Replacer.InitializeAsync(loadedSettings, cancellationToken);
        await Backups.RefreshBackupsAsync(cancellationToken);
        await Collections.CheckPreviouslyAppliedAsync();
    }

    private bool CanNavigate() => !Settings.IsUpdating && !Replacer.IsBusy && !Backups.IsBusy && !Collections.IsBusy;

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    private async Task NavigateAsync(AppSection section)
    {
        if (!CanNavigate()) return;
        ActiveSection = section;
        if (section == AppSection.Collections)
            await Collections.EnsureLoadedAsync();
    }
}