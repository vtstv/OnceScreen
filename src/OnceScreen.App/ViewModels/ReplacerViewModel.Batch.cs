// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OnceScreen.App.Services;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;

namespace OnceScreen.App.ViewModels;

public sealed record BatchDiskPairItem(int Number, PhotoSlot TargetSlot, string SourcePath)
{
    public string TargetName => TargetSlot.DisplayName;
    public string TargetPath => TargetSlot.PrimaryFilePath;
    public string SourceName => Path.GetFileName(SourcePath);
}

public sealed partial class ReplacerViewModel
{
    private readonly List<string> _batchSourcePaths = [];
    private readonly HashSet<string> _batchCheckedIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _suppressBatchUpdates;
    private int _batchShuffleSeed = Random.Shared.Next();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSingleMode))]
    [NotifyPropertyChangedFor(nameof(ShowBatchPanel))]
    [NotifyPropertyChangedFor(nameof(ShowSinglePanel))]
    [NotifyPropertyChangedFor(nameof(IsModeDefaultSingle))]
    [NotifyPropertyChangedFor(nameof(IsModeDefaultBatch))]
    [NotifyPropertyChangedFor(nameof(IsModeAlbum))]
    [NotifyPropertyChangedFor(nameof(WorkflowStepsText))]
    [NotifyPropertyChangedFor(nameof(CanApplyBatch))]
    [NotifyPropertyChangedFor(nameof(CanSaveBatchToCollection))]
    private bool _isBatchMode;

    [ObservableProperty]
    private BatchFillMode _selectedBatchFillMode = BatchFillMode.FirstN;

    public event Action? BatchCollectionSaved;

    [ObservableProperty]
    private bool _isProgressVisible;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private double _progressMaximum = 100;

    private void StartProgress(int total)
    {
        ProgressMaximum = Math.Max(1, total);
        ProgressValue = 0;
        IsProgressVisible = true;
    }

    private void FinishProgress()
    {
        IsProgressVisible = false;
        ProgressValue = 0;
    }

    [ObservableProperty]
    private BatchDiskPairItem? _selectedBatchPair;

    public ObservableCollection<BatchDiskPairItem> BatchPairs { get; } = [];

    public bool IsSingleMode => !IsBatchMode;
    public bool ShowBatchToggle => UseDefaultScreens;
    public bool ShowBatchPanel => UseDefaultScreens && IsBatchMode;
    public bool ShowSinglePanel => !ShowBatchPanel;
    public bool HasBatchPairs => BatchPairs.Count > 0;
    public bool HasNoBatchPairs => BatchPairs.Count == 0;
    public bool HasBatchSourceImages => _batchSourcePaths.Count > 0;

    public int BatchCheckedCount => PhotoSlots.Count(r => r.IsBatchChecked);
    public int BatchSourceCount => _batchSourcePaths.Count;
    public bool CanSelectAllBatchTargets => PhotoSlots.Count > 0 && BatchCheckedCount < PhotoSlots.Count;
    public bool CanClearBatchTargets => BatchCheckedCount > 0;
    public bool CanApplyBatch => !IsBusy && UseDefaultScreens && IsBatchMode && ActiveFolder is not null && BatchPairs.Count > 0;
    public bool CanSaveBatchToCollection => CanApplyBatch;
    public bool ShowBatchShuffleButton =>
        UseDefaultScreens && IsBatchMode && SelectedBatchFillMode == BatchFillMode.RepeatRandomBalanced
        && BatchCheckedCount > BatchSourceCount && BatchSourceCount > 0;

    public string BatchTargetSelectionSummary =>
        LocalizationService.Instance.Format("PackSelectionCount", BatchCheckedCount, PhotoSlots.Count);

    public string BatchSummaryCounts =>
        LocalizationService.Instance.Format("BatchSummaryCounts", BatchCheckedCount, BatchSourceCount, BatchPairs.Count);

    public string BatchSummaryDetail
    {
        get
        {
            var loc = LocalizationService.Instance;
            if (BatchCheckedCount == 0)
            {
                return loc["BatchNoTargets"];
            }

            if (BatchSourceCount == 0)
            {
                return loc["BatchNoSources"];
            }

            if (BatchCheckedCount > BatchSourceCount)
            {
                return SelectedBatchFillMode switch
                {
                    BatchFillMode.RepeatRoundRobin => loc.Format("BatchRepeatRoundRobinNote", BatchCheckedCount, BatchSourceCount),
                    BatchFillMode.RepeatRandomBalanced => loc.Format("BatchRepeatRandomNote", BatchCheckedCount, BatchSourceCount),
                    _ => loc.Format("BatchPartialNote", BatchSourceCount, BatchCheckedCount - BatchSourceCount)
                };
            }

            if (BatchSourceCount > BatchCheckedCount)
            {
                return loc.Format("BatchExtraImagesNote", BatchCheckedCount, BatchSourceCount - BatchCheckedCount);
            }

            return string.Empty;
        }
    }

    public bool HasBatchSummaryDetail => !string.IsNullOrEmpty(BatchSummaryDetail);

    public string BatchApplyButtonText =>
        LocalizationService.Instance.Format("BtnApplyBatch", BatchPairs.Count);

    public string BatchEmptyHint => BatchCheckedCount == 0
        ? LocalizationService.Instance["BatchNoTargets"]
        : LocalizationService.Instance["BatchNoSources"];

    [RelayCommand]
    private void SetSingleMode() => IsBatchMode = false;

    [RelayCommand]
    private void SetBatchMode()
    {
        if (UseDefaultScreens)
        {
            IsBatchMode = true;
        }
    }

    partial void OnIsBatchModeChanged(bool value)
    {
        RebuildBatchPairs();
        NotifyCropOptionsChanged();
    }

    partial void OnSelectedBatchFillModeChanged(BatchFillMode value)
    {
        if (value == BatchFillMode.RepeatRandomBalanced)
        {
            _batchShuffleSeed = Random.Shared.Next();
        }

        RebuildBatchPairs();
    }

    [RelayCommand]
    private void ShuffleBatchPairs()
    {
        _batchShuffleSeed = Random.Shared.Next();
        RebuildBatchPairs();
    }

    [RelayCommand]
    private async Task SaveBatchToCollectionAsync(CancellationToken cancellationToken = default)
    {
        var loc = LocalizationService.Instance;
        if (!CanSaveBatchToCollection)
        {
            return;
        }

        var pairs = BatchPairs.ToList();
        if (pairs.Count > CollectionService.MaxScreens)
        {
            ShowStatus(loc["PackTooMany"], isError: true);
            return;
        }

        IReadOnlyList<CollectionManifest> existing;
        try
        {
            existing = await _collectionService.ListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowStatus(loc.Format("PackError", ex.Message), isError: true);
            AppDialog.ShowError(loc["DialogErrorTitle"], loc.Format("PackError", ex.Message));
            return;
        }

        var dialog = new CollectionSaveDialog(existing, pairs.Count);
        if (dialog.ShowDialog() != true || dialog.Result is not { } target)
        {
            return;
        }

        IsBusy = true;
        StartProgress(pairs.Count);
        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            var prepared = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var cache = new Dictionary<(string Path, bool Alpha), byte[]>();
            var (w, h) = GetPhysicalPrimaryScreenSize();
            long totalBytes = 0;

            for (var i = 0; i < pairs.Count; i++)
            {
                ShowStatus(OperationProgressFormatter.Format(i, pairs.Count, startedAt), isError: false);
                var pair = pairs[i];
                var alpha = DefaultScreenFiles.HasAlphaChannel(pair.TargetPath);
                var key = (pair.SourcePath, alpha);
                if (!cache.TryGetValue(key, out var png))
                {
                    var options = new ImageOptimizationOptions(
                        ResolutionPreset.FullHd16x9,
                        SelectedFitMode,
                        EnableQuantization: false,
                        MonitorWidth: w,
                        MonitorHeight: h,
                        PreserveAlpha: alpha);
                    png = (await _optimizer.OptimizeAsync(pair.SourcePath, options, cancellationToken)).PngBytes;
                    cache[key] = png;
                }

                totalBytes += png.LongLength;
                if (totalBytes > CollectionService.MaxTotalImageBytes)
                {
                    throw new InvalidDataException(loc["PackTooMany"]);
                }

                prepared[pair.TargetName] = png;
                ProgressValue = i + 1;
            }

            CollectionManifest pack;
            if (target.ExistingPackId is { } packId)
            {
                pack = await _collectionService.UpsertManyAsync(packId, prepared, cancellationToken);
            }
            else
            {
                var created = await _collectionService.CreateAsync(target.NewPackName!, cancellationToken);
                pack = await _collectionService.UpsertManyAsync(created.Id, prepared, cancellationToken);
            }

            ShowStatus(loc.Format("SaveBatchCollectionSuccess", prepared.Count, pack.Name), isError: false);
            BatchCollectionSaved?.Invoke();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ShowStatus(loc["PackCancelled"], isError: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            var err = loc.Format("PackError", ex.Message);
            ShowStatus(err, isError: true);
            AppDialog.ShowError(loc["DialogErrorTitle"], err);
        }
        finally
        {
            FinishProgress();
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void SelectAllBatchTargets()
    {
        if (IsBusy)
        {
            return;
        }

        _suppressBatchUpdates = true;
        try
        {
            foreach (var row in PhotoSlots)
            {
                row.IsBatchChecked = true;
                _batchCheckedIds.Add(row.SlotId);
            }
        }
        finally
        {
            _suppressBatchUpdates = false;
        }

        RebuildBatchPairs();
    }

    [RelayCommand]
    private void ClearBatchTargets()
    {
        if (IsBusy)
        {
            return;
        }

        _suppressBatchUpdates = true;
        try
        {
            foreach (var row in _galleryRows.Values)
            {
                row.IsBatchChecked = false;
            }

            _batchCheckedIds.Clear();
        }
        finally
        {
            _suppressBatchUpdates = false;
        }

        RebuildBatchPairs();
    }

    [RelayCommand]
    private void ChooseBatchImages()
    {
        if (IsBusy || _isChoosingImage)
        {
            return;
        }

        _isChoosingImage = true;
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = LocalizationService.Instance["BtnChooseBatchImages"],
                Filter = "Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|All Files (*.*)|*.*",
                Multiselect = true,
                CheckFileExists = true
            };

            if (dialog.ShowDialog() == true)
            {
                SetBatchSourcePaths(dialog.FileNames);
            }
        }
        finally
        {
            _isChoosingImage = false;
        }
    }

    [RelayCommand]
    private void ChooseBatchFolder()
    {
        if (IsBusy || _isChoosingImage)
        {
            return;
        }

        _isChoosingImage = true;
        try
        {
            var dialog = new OpenFolderDialog
            {
                Title = LocalizationService.Instance["BtnChooseBatchFolder"]
            };

            if (dialog.ShowDialog() == true)
            {
                SetBatchSourcePaths([dialog.FolderName]);
            }
        }
        finally
        {
            _isChoosingImage = false;
        }
    }

    [RelayCommand]
    private void ClearBatchImages()
    {
        if (IsBusy)
        {
            return;
        }

        _batchSourcePaths.Clear();
        RebuildBatchPairs();
    }

    public void SetBatchSourcePaths(IEnumerable<string> paths)
    {
        var collected = BatchDiskMatcher.CollectImages(paths);
        _batchSourcePaths.Clear();
        _batchSourcePaths.AddRange(collected);
        RebuildBatchPairs();
        HasStatusBanner = false;
    }

    [RelayCommand]
    private async Task ApplyBatchReplacementAsync(CancellationToken cancellationToken = default)
    {
        var loc = LocalizationService.Instance;
        if (!CanApplyBatch || ActiveFolder is not { } folder || SelectedInstallation is not { } installation)
        {
            return;
        }

        var pairs = BatchPairs.ToList();
        if (pairs.Count == 0)
        {
            return;
        }

        var confirmText = loc.Format("BatchApplyConfirm", pairs.Count, installation.DisplayName);
        if (!AppDialog.Confirm(loc["ModeBatch"], confirmText, detail: folder))
        {
            return;
        }

        IsBusy = true;
        StartProgress(pairs.Count);
        var startedAt = Stopwatch.GetTimestamp();
        ShowStatus(OperationProgressFormatter.Format(0, pairs.Count, startedAt), isError: false);
        _isReplacing = true;

        try
        {
            var items = pairs
                .Select(p => new BatchScreenItem(p.TargetName, p.SourcePath))
                .ToList();
            var (w, h) = GetPhysicalPrimaryScreenSize();
            var options = new ImageOptimizationOptions(
                ResolutionPreset.FullHd16x9,
                SelectedFitMode,
                EnableQuantization: false,
                MonitorWidth: w,
                MonitorHeight: h);

            var progress = new Progress<(int Completed, int Total)>(p =>
            {
                ProgressValue = p.Completed;
                ShowStatus(OperationProgressFormatter.Format(p.Completed, p.Total, startedAt), isError: false);
            });

            var result = await _batchScreenService.ApplyAsync(folder, items, options, progress, cancellationToken);
            if (!result.Status.IsSuccess)
            {
                var errorText = result.Status.ErrorCode switch
                {
                    OperationErrorCode.GameIsRunning => $"{loc["ErrorGameRunningTitle"]}: {loc["ErrorGameRunningMessage"]}",
                    OperationErrorCode.BackupFailed => loc.Format("ErrorBackupFailed", result.Status.ErrorDetail ?? string.Empty),
                    OperationErrorCode.ImageProcessingFailed => loc.Format("ErrorImageFailed", result.Status.ErrorDetail ?? string.Empty),
                    _ => result.RollbackFailed
                        ? loc.Format("PackRollbackError", result.Status.ErrorDetail ?? result.Status.ErrorCode.ToString())
                        : loc.Format("ErrorWriteFailed", result.Status.ErrorDetail ?? string.Empty)
                };

                ShowStatus(errorText, isError: true);
                AppDialog.ShowError(
                    result.Status.ErrorCode == OperationErrorCode.GameIsRunning ? loc["ErrorGameRunningTitle"] : loc["DialogErrorTitle"],
                    result.Status.ErrorCode == OperationErrorCode.GameIsRunning ? loc["ErrorGameRunningMessage"] : errorText,
                    detail: folder);
                return;
            }

            if (DefaultScreenChangedAsync is not null)
            {
                foreach (var pair in pairs)
                {
                    await DefaultScreenChangedAsync.Invoke(folder, pair.TargetName);
                }
            }

            ShowStatus(loc.Format("BatchApplySuccess", result.ChangedCount), isError: false);
            await RefreshSlotsAsync(cancellationToken);

            if (BackupCreatedAsync is not null)
            {
                await BackupCreatedAsync.Invoke();
            }
        }
        finally
        {
            FinishProgress();
            _isReplacing = false;
            IsBusy = false;
        }
    }

    private void OnGalleryRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppressBatchUpdates || e.PropertyName != nameof(PhotoSlotItemViewModel.IsBatchChecked) || sender is not PhotoSlotItemViewModel row)
        {
            return;
        }

        if (row.IsBatchChecked)
        {
            _batchCheckedIds.Add(row.SlotId);
        }
        else
        {
            _batchCheckedIds.Remove(row.SlotId);
        }

        RebuildBatchPairs();
    }

    private void RebuildBatchPairs()
    {
        var previousTarget = SelectedBatchPair?.TargetName;
        var checkedSlots = PhotoSlots.Where(r => r.IsBatchChecked).Select(r => r.Slot).ToList();
        var paired = BatchDiskMatcher.Pair(checkedSlots, _batchSourcePaths, SelectedBatchFillMode, _batchShuffleSeed);

        BatchPairs.Clear();
        for (var i = 0; i < paired.Count; i++)
        {
            BatchPairs.Add(new BatchDiskPairItem(i + 1, paired[i].TargetSlot, paired[i].SourceImagePath));
        }

        SelectedBatchPair = previousTarget is not null
            ? BatchPairs.FirstOrDefault(p => string.Equals(p.TargetName, previousTarget, StringComparison.OrdinalIgnoreCase))
                ?? BatchPairs.FirstOrDefault()
            : BatchPairs.FirstOrDefault();

        NotifyBatchPropertiesChanged();
    }

    private void NotifyBatchPropertiesChanged()
    {
        OnPropertyChanged(nameof(HasBatchPairs));
        OnPropertyChanged(nameof(HasNoBatchPairs));
        OnPropertyChanged(nameof(HasBatchSourceImages));
        OnPropertyChanged(nameof(BatchCheckedCount));
        OnPropertyChanged(nameof(BatchSourceCount));
        OnPropertyChanged(nameof(CanSelectAllBatchTargets));
        OnPropertyChanged(nameof(CanClearBatchTargets));
        OnPropertyChanged(nameof(CanApplyBatch));
        OnPropertyChanged(nameof(CanSaveBatchToCollection));
        OnPropertyChanged(nameof(ShowBatchShuffleButton));
        OnPropertyChanged(nameof(BatchTargetSelectionSummary));
        OnPropertyChanged(nameof(BatchSummaryCounts));
        OnPropertyChanged(nameof(BatchSummaryDetail));
        OnPropertyChanged(nameof(HasBatchSummaryDetail));
        OnPropertyChanged(nameof(BatchApplyButtonText));
        OnPropertyChanged(nameof(BatchEmptyHint));
    }
}
