// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnceScreen.App.Services;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;

namespace OnceScreen.App.ViewModels;

public sealed partial class BackupsViewModel : ObservableObject
{
    private readonly IBackupService _backupService;
    private readonly IScreenReplacerService _screenReplacer;
    private readonly BatchScreenService _batch;
    private readonly ReplacerViewModel _replacer;

    public ObservableCollection<BackupEntry> Backups { get; } = [];

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isErrorStatus;

    [ObservableProperty]
    private bool _hasStatusBanner;

    public bool HasNoBackups => Backups.Count == 0;

    public event Func<Task>? BackupRestoredAsync;
    public event Func<Task>? BackupDeletedAsync;
    public event Func<string, string?, Task>? IntentionalRestoreAsync;

    public BackupsViewModel(
        IBackupService backupService,
        IScreenReplacerService screenReplacer, BatchScreenService batch, ReplacerViewModel replacer)
    {
        _backupService = backupService;
        _screenReplacer = screenReplacer;
        _batch = batch;
        _replacer = replacer;
    }

    [RelayCommand]
    public async Task RefreshBackupsAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            var items = await _backupService.GetBackupsAsync(cancellationToken);
            Backups.Clear();
            foreach (var item in items)
            {
                Backups.Add(item);
            }

            OnPropertyChanged(nameof(HasNoBackups));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreBackupAsync(BackupEntry? entry, CancellationToken cancellationToken = default)
    {
        if (entry is null || IsBusy)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        IsBusy = true;

        try
        {
            var result = await _screenReplacer.RestoreBackupGuardedAsync(entry, cancellationToken);
            if (!result.IsSuccess)
            {
                var errorText = result.ErrorCode switch
                {
                    OperationErrorCode.GameIsRunning => $"{loc["ErrorGameRunningTitle"]}: {loc["ErrorGameRunningMessage"]}",
                    OperationErrorCode.BackupNotFound => loc.Format("ErrorBackupNotFound", result.ErrorDetail ?? string.Empty),
                    _ => loc.Format("ErrorWriteFailed", result.ErrorDetail ?? string.Empty)
                };

                ShowStatus(errorText, isError: true);
                return;
            }

            var refreshed = await _backupService.GetBackupsAsync(cancellationToken);
            Backups.Clear();
            foreach (var item in refreshed) Backups.Add(item);
            OnPropertyChanged(nameof(HasNoBackups));
            ShowStatus(loc["StatusRestoreSuccess"], isError: false);
            if (IntentionalRestoreAsync is not null) await IntentionalRestoreAsync.Invoke(entry.TargetPhotoLocalPath, entry.SlotDisplayName);

            if (BackupRestoredAsync is not null)
            {
                await BackupRestoredAsync.Invoke();
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreAllAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy) return;
        var loc = LocalizationService.Instance;
        if (_replacer.ActiveFolder is not { } folder)
        {
            ShowStatus(loc["PackNoInstallation"], true);
            return;
        }

        IsBusy = true;
        try
        {
            var states = await _batch.InspectOriginalsAsync(folder, cancellationToken);
            if (states.Any(s => s.State is BatchScreenState.Missing or BatchScreenState.Invalid))
            {
                ShowStatus(loc["RestoreAllBlocked"], true);
                return;
            }
            var count = states.Count(s => s.State == BatchScreenState.Changed);
            if (count == 0)
            {
                ShowStatus(loc["RestoreAllNoChanges"], false);
                return;
            }
            var source = loc[_replacer.UseDefaultScreens ? "DefaultScreensLabel" : "ScreenSourceAlbum"];
            if (System.Windows.MessageBox.Show(loc.Format("RestoreAllConfirm", count, source) + Environment.NewLine + folder, loc["RestoreAll"],
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var result = await _batch.RestoreOriginalsAsync(folder, cancellationToken);
            if (result.Status.IsSuccess && IntentionalRestoreAsync is not null) await IntentionalRestoreAsync.Invoke(folder, null);
            var refreshed = await _backupService.GetBackupsAsync(cancellationToken);
            Backups.Clear();
            foreach (var item in refreshed) Backups.Add(item);
            OnPropertyChanged(nameof(HasNoBackups));
            if (BackupRestoredAsync is not null) await BackupRestoredAsync.Invoke();
            ShowStatus(result.Status.IsSuccess ? loc.Format("RestoreAllDone", result.ChangedCount) :
                result.Status.ErrorCode == OperationErrorCode.GameIsRunning ? loc["ErrorGameRunningMessage"] :
                loc.Format(result.RollbackFailed ? "PackRollbackError" : "PackError", result.Status.ErrorDetail ?? result.Status.ErrorCode.ToString()),
                !result.Status.IsSuccess);
        }
        catch (Exception ex) { ShowStatus(loc.Format("PackError", ex.Message), true); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task DeleteBackupAsync(BackupEntry? entry, CancellationToken cancellationToken = default)
    {
        if (entry is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _backupService.DeleteBackupAsync(entry, cancellationToken);
            Backups.Remove(entry);
            OnPropertyChanged(nameof(HasNoBackups));
            ShowStatus(LocalizationService.Instance["StatusBackupDeleted"], isError: false);
            if (BackupDeletedAsync is not null) await BackupDeletedAsync.Invoke();
        }
        catch (Exception ex) { ShowStatus(LocalizationService.Instance.Format("PackError", ex.Message), true); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenBackupsFolder()
    {
        Directory.CreateDirectory(_backupService.BackupsRootDirectory);
        Process.Start(new ProcessStartInfo
        {
            FileName = _backupService.BackupsRootDirectory,
            UseShellExecute = true
        });
    }

    private void ShowStatus(string message, bool isError)
    {
        StatusMessage = message;
        IsErrorStatus = isError;
        HasStatusBanner = true;
    }
}
