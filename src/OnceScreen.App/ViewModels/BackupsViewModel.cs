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

public sealed partial class BackupRowViewModel(BackupEntry entry) : ObservableObject
{
    public BackupEntry Entry { get; } = entry;
    public string SlotDisplayName => Entry.SlotDisplayName;
    public string LocalTimestamp => Entry.LocalTimestamp;
    public string TargetPhotoLocalPath => Entry.TargetPhotoLocalPath;
    public string? ThumbnailPath { get; } = ResolveThumbnailPath(entry);

    private static string? ResolveThumbnailPath(BackupEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.BackupDirectory) || entry.Files is not { Count: > 0 })
        {
            return null;
        }

        var primary = entry.Files.FirstOrDefault(f => !PhotoSlotService.IsThumbnailFileName(f.OriginalFileName))
            ?? entry.Files[0];
        var candidate = Path.Combine(entry.BackupDirectory, primary.BackupFileName);
        return File.Exists(candidate) ? candidate : null;
    }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDeleteError))]
    private string? _deleteError;

    public bool HasDeleteError => !string.IsNullOrEmpty(DeleteError);
}

public sealed partial class BackupsViewModel : ObservableObject
{
    private readonly IBackupService _backupService;
    private readonly IScreenReplacerService _screenReplacer;
    private readonly BatchScreenService _batch;
    private readonly ReplacerViewModel _replacer;
    private bool _updatingSelection;

    public ObservableCollection<BackupRowViewModel> Backups { get; } = [];

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isErrorStatus;

    [ObservableProperty]
    private bool _hasStatusBanner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedCountText))]
    private int _selectedCount;

    public bool HasNoBackups => Backups.Count == 0;
    public string SelectedCountText => LocalizationService.Instance.Format("BackupsSelectedCount", SelectedCount);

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
        LocalizationService.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LocalizationService.CurrentLanguageCode))
                OnPropertyChanged(nameof(SelectedCountText));
        };
    }

    partial void OnIsBusyChanged(bool value) => NotifySelectionCommands();

    private bool CanSelectAll() => !IsBusy && SelectedCount < Backups.Count;
    private bool CanActOnSelection() => !IsBusy && SelectedCount > 0;

    private void NotifySelectionCommands()
    {
        SelectAllCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
        RestoreSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
    }

    private void UpdateSelectedCount()
    {
        SelectedCount = Backups.Count(r => r.IsSelected);
        NotifySelectionCommands();
    }

    private void RowPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_updatingSelection && e.PropertyName == nameof(BackupRowViewModel.IsSelected))
            UpdateSelectedCount();
    }

    [RelayCommand(CanExecute = nameof(CanSelectAll))]
    private void SelectAll() => SetAllRowsSelected(true);

    [RelayCommand(CanExecute = nameof(CanActOnSelection))]
    private void ClearSelection() => SetAllRowsSelected(false);

    private void SetAllRowsSelected(bool selected)
    {
        _updatingSelection = true;
        try
        {
            foreach (var row in Backups)
                row.IsSelected = selected;
        }
        finally
        {
            _updatingSelection = false;
            UpdateSelectedCount();
        }
    }

    private async Task ReloadRowsAsync(CancellationToken cancellationToken, bool preserveSelection = true)
    {
        var items = await _backupService.GetBackupsAsync(cancellationToken);
        var previous = Backups.ToDictionary(r => r.Entry.BackupId, StringComparer.OrdinalIgnoreCase);
        _updatingSelection = true;
        try
        {
            foreach (var row in Backups)
                row.PropertyChanged -= RowPropertyChanged;
            Backups.Clear();
            foreach (var item in items)
            {
                var old = previous.GetValueOrDefault(item.BackupId);
                var unchanged = old is not null && old.Entry.CreatedUtc == item.CreatedUtc
                    && string.Equals(old.Entry.BackupDirectory, item.BackupDirectory, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(old.Entry.TargetPhotoLocalPath, item.TargetPhotoLocalPath, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(old.Entry.SlotDisplayName, item.SlotDisplayName, StringComparison.OrdinalIgnoreCase)
                    && old.Entry.Files is not null && item.Files is not null && old.Entry.Files.SequenceEqual(item.Files);
                var row = new BackupRowViewModel(item)
                {
                    IsSelected = preserveSelection && unchanged && old!.IsSelected,
                    DeleteError = unchanged ? old!.DeleteError : null
                };
                row.PropertyChanged += RowPropertyChanged;
                Backups.Add(row);
            }
        }
        finally
        {
            _updatingSelection = false;
            OnPropertyChanged(nameof(HasNoBackups));
            UpdateSelectedCount();
        }
    }

    [RelayCommand]
    public async Task RefreshBackupsAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try { await ReloadRowsAsync(cancellationToken); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RestoreBackupAsync(BackupRowViewModel? row, CancellationToken cancellationToken = default)
    {
        if (row is null || IsBusy) return;

        var entry = row.Entry;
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

            await ReloadRowsAsync(cancellationToken);
            ShowStatus(loc["StatusRestoreSuccess"], isError: false);
            if (IntentionalRestoreAsync is not null) await IntentionalRestoreAsync.Invoke(entry.TargetPhotoLocalPath, entry.SlotDisplayName);
            if (BackupRestoredAsync is not null) await BackupRestoredAsync.Invoke();
        }
        catch (Exception ex) { ShowStatus(loc.Format("PackError", ex.Message), true); }
        finally { IsBusy = false; }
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
            if (!AppDialog.Confirm(loc["RestoreAll"], loc.Format("RestoreAllConfirm", count, source), detail: folder)) return;
            var result = await _batch.RestoreOriginalsAsync(folder, cancellationToken);
            if (result.Status.IsSuccess && IntentionalRestoreAsync is not null) await IntentionalRestoreAsync.Invoke(folder, null);
            await ReloadRowsAsync(CancellationToken.None);
            if (BackupRestoredAsync is not null) await BackupRestoredAsync.Invoke();
            if (result.Status.IsSuccess)
            {
                ShowStatus(loc.Format("RestoreAllDone", result.ChangedCount), false);
            }
            else
            {
                var error = FormatBatchError(result);
                ShowStatus(error, true);
                AppDialog.ShowError(loc["RestoreAll"], error, detail: folder);
            }
        }
        catch (Exception ex) { ShowStatus(loc.Format("PackError", ex.Message), true); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanActOnSelection))]
    private async Task RestoreSelectedAsync(CancellationToken cancellationToken = default)
    {
        if (!CanActOnSelection()) return;
        var loc = LocalizationService.Instance;
        if (_replacer.ActiveFolder is not { } folder)
        {
            ShowStatus(loc["PackNoInstallation"], true);
            return;
        }

        var entries = Backups.Where(r => r.IsSelected).Select(r => r.Entry).ToArray();
        IsBusy = true;
        try
        {
            var preflight = await _batch.InspectSelectedAsync(folder, entries, cancellationToken);
            if (!preflight.Status.IsSuccess)
            {
                ShowStatus(FormatBatchError(preflight), true);
                return;
            }
            if (preflight.ChangedCount == 0)
            {
                ShowStatus(loc["BackupsRestoreSelectedNoChanges"], false);
                return;
            }

            if (!AppDialog.Confirm(loc["BackupsRestoreSelected"],
                loc.Format("BackupsRestoreSelectedConfirm", entries.Length, preflight.ChangedCount), detail: folder))
                return;

            var result = await _batch.RestoreSelectedAsync(folder, entries, cancellationToken);
            // Refresh even on failure: preflight can succeed and persistent undo backups may have been created.
            await ReloadRowsAsync(CancellationToken.None, preserveSelection: !result.Status.IsSuccess);
            if (result.Status.IsSuccess && IntentionalRestoreAsync is not null)
                foreach (var entry in entries) await IntentionalRestoreAsync.Invoke(folder, entry.SlotDisplayName);
            if (BackupRestoredAsync is not null) await BackupRestoredAsync.Invoke();
            if (result.Status.IsSuccess)
            {
                ShowStatus(loc.Format("BackupsRestoreSelectedDone", result.ChangedCount), false);
            }
            else
            {
                var error = FormatBatchError(result);
                ShowStatus(error, true);
                AppDialog.ShowError(loc["BackupsRestoreSelected"], error, detail: folder);
            }
        }
        catch (Exception ex) { ShowStatus(loc.Format("PackError", ex.Message), true); }
        finally { IsBusy = false; }
    }

    private static string FormatBatchError(BatchScreenResult result)
    {
        var loc = LocalizationService.Instance;
        if (result.RollbackFailed)
            return loc.Format("PackRollbackError", result.Status.ErrorDetail ?? result.Status.ErrorCode.ToString());
        return result.Status.ErrorCode switch
        {
            OperationErrorCode.GameIsRunning => loc["ErrorGameRunningMessage"],
            OperationErrorCode.ConflictingBackups => loc["BackupsRestoreConflict"],
            OperationErrorCode.BackupScopeMismatch => loc["BackupsRestoreScope"],
            _ => loc.Format("PackError", result.Status.ErrorDetail ?? result.Status.ErrorCode.ToString())
        };
    }

    [RelayCommand]
    private Task DeleteBackupAsync(BackupRowViewModel? row, CancellationToken cancellationToken = default) =>
        row is null || IsBusy ? Task.CompletedTask : DeleteRowsAsync([row], cancellationToken);

    [RelayCommand(CanExecute = nameof(CanActOnSelection))]
    private Task DeleteSelectedAsync(CancellationToken cancellationToken = default) =>
        CanActOnSelection() ? DeleteRowsAsync(Backups.Where(r => r.IsSelected).ToArray(), cancellationToken) : Task.CompletedTask;

    private async Task DeleteRowsAsync(BackupRowViewModel[] rows, CancellationToken cancellationToken)
    {
        if (rows.Length == 0 || IsBusy) return;
        var loc = LocalizationService.Instance;
        if (!AppDialog.Confirm(loc["BackupsDeleteSelected"], loc.Format("BackupsDeleteConfirm", rows.Length),
            tone: AppDialogTone.Warning, isDanger: true))
            return;

        IsBusy = true;
        int removed = 0;
        try
        {
            foreach (var row in rows)
            {
                row.DeleteError = null;
                if (cancellationToken.IsCancellationRequested)
                {
                    row.DeleteError = loc["BackupsDeleteCancelled"];
                    continue;
                }

                try
                {
                    await _backupService.DeleteBackupAsync(row.Entry, cancellationToken);
                    row.PropertyChanged -= RowPropertyChanged;
                    Backups.Remove(row);
                    removed++;
                }
                catch (Exception ex)
                {
                    // Independent deletions: continue safely, keep failed rows visible with their specific errors.
                    row.DeleteError = ex is OperationCanceledException ? loc["BackupsDeleteCancelled"] : ex.Message;
                }
            }

            if (removed > 0 && BackupDeletedAsync is not null)
                await BackupDeletedAsync.Invoke();
            ShowStatus(removed == rows.Length ? loc.Format("BackupsDeleteDone", removed)
                : loc.Format("BackupsDeletePartial", removed, rows.Length - removed), removed != rows.Length);
        }
        catch (Exception ex) { ShowStatus(loc.Format("PackError", ex.Message), true); }
        finally
        {
            OnPropertyChanged(nameof(HasNoBackups));
            UpdateSelectedCount();
            IsBusy = false;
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
