// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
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

    public BackupsViewModel(
        IBackupService backupService,
        IScreenReplacerService screenReplacer)
    {
        _backupService = backupService;
        _screenReplacer = screenReplacer;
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
        if (entry is null)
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

            ShowStatus(loc["StatusRestoreSuccess"], isError: false);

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
    private async Task DeleteBackupAsync(BackupEntry? entry, CancellationToken cancellationToken = default)
    {
        if (entry is null)
        {
            return;
        }

        await _backupService.DeleteBackupAsync(entry, cancellationToken);
        Backups.Remove(entry);
        OnPropertyChanged(nameof(HasNoBackups));
        ShowStatus(LocalizationService.Instance["StatusBackupDeleted"], isError: false);

        if (BackupDeletedAsync is not null)
        {
            await BackupDeletedAsync.Invoke();
        }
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
