// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OnceScreen.App.Converters;
using OnceScreen.App.Services;
using OnceScreen.Core.Models;
using OnceScreen.Core.Services;

namespace OnceScreen.App.ViewModels;

public sealed partial class ReplacerViewModel : ObservableObject
{
    private readonly IGameDetectorService _gameDetector;
    private readonly IPhotoSlotService _photoSlotService;
    private readonly IScreenReplacerService _screenReplacer;
    private readonly ISettingsService _settingsService;
    private readonly IBackupService _backupService;
    private readonly IImageOptimizerService _optimizer;
    private readonly BatchScreenService _batchScreenService;
    private readonly CollectionService _collectionService;
    private CancellationTokenSource? _previewCancellation;
    private (string Source, long Modified, long Length, ImageOptimizationOptions Options)? _previewKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOriginalOnly))]
    private bool _showComparison;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReplace))]
    private BitmapSource? _replacementPreview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ComparisonNote))]
    private bool _isRenderingPreview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ComparisonNote))]
    private bool _previewFailed;

    public bool CanReplace => !IsBusy && SelectedSlot is not null && ReplacementPreview is not null;
    public bool ShowOriginalOnly => !ShowComparison;
    public string ComparisonNote => LocalizationService.Instance[IsRenderingPreview ? "PreviewRendering" :
        PreviewFailed ? "PreviewInvalid" : "PreviewNoPhoto"];

    partial void OnSourceImagePathChanged(string? value)
    {
        Crop = null;
        NotifyCropOptionsChanged();
        if (!string.IsNullOrEmpty(value))
            ShowComparison = true;
        _ = RefreshReplacementPreviewAsync();
    }

    partial void OnSelectedFitModeChanged(ImageFitMode value)
    {
        NotifyCropOptionsChanged();
        _ = RefreshReplacementPreviewAsync();
    }
    partial void OnSelectedPresetChanged(ResolutionPreset value)
    {
        NotifyCropOptionsChanged();
        _ = RefreshReplacementPreviewAsync();
    }
    partial void OnEnableQuantizationChanged(bool value) => _ = RefreshReplacementPreviewAsync();
    partial void OnSelectedSlotChanged(PhotoSlotItemViewModel? value)
    {
        OnPropertyChanged(nameof(CanReplace));
        if (!_isReplacing && UseDefaultScreens && SourceImagePath is not null)
            _ = RefreshReplacementPreviewAsync();
    }

    private bool _isReplacing;

    [RelayCommand]
    private void ViewOriginal() => ShowComparison = false;

    [RelayCommand]
    private void ViewComparison() => ShowComparison = true;

    private ImageOptimizationOptions BuildOptions()
    {
        var (w, h) = GetPhysicalPrimaryScreenSize();
        var alpha = UseDefaultScreens && SelectedSlot is { } slot
            && DefaultScreenFiles.HasAlphaChannel(slot.PrimaryFilePath);
        return new ImageOptimizationOptions(UseDefaultScreens ? ResolutionPreset.FullHd16x9 : SelectedPreset,
            SelectedFitMode, !UseDefaultScreens && EnableQuantization, w, h, alpha, Crop);
    }

    private async Task RefreshReplacementPreviewAsync(bool debounce = false)
    {
        var source = SourceImagePath;
        var options = BuildOptions();
        var file = string.IsNullOrEmpty(source) ? null : new FileInfo(source);
        var key = file is { Exists: true } ? (source!, file.LastWriteTimeUtc.Ticks, file.Length, options)
            : ((string, long, long, ImageOptimizationOptions)?)null;
        if (key is not null && _previewKey == key && (ReplacementPreview is not null || IsRenderingPreview))
            return;

        _previewCancellation?.Cancel();
        _previewKey = key;
        ReplacementPreview = null;
        PreviewFailed = false;
        IsRenderingPreview = false;
        if (string.IsNullOrEmpty(source))
            return;

        using var request = new CancellationTokenSource();
        _previewCancellation = request;
        var token = request.Token;
        IsRenderingPreview = true;
        try
        {
            if (debounce) await Task.Delay(100, token);
            var preview = await Task.Run(async () =>
            {
                var frame = await _optimizer.CreatePreviewAsync(source, options, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96,
                    PixelFormats.Bgra32, null, frame.Pixels, frame.Width * 4);
                bitmap.Freeze();
                return bitmap;
            }, token);
            if (!token.IsCancellationRequested)
                ReplacementPreview = preview;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
                PreviewFailed = true;
        }
        finally
        {
            if (ReferenceEquals(_previewCancellation, request))
            {
                _previewCancellation = null;
                IsRenderingPreview = false;
            }
        }
    }

    private IReadOnlyList<GallerySlotState> _galleryStates = [];
    private readonly Dictionary<string, PhotoSlotItemViewModel> _galleryRows = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _pinnedSlotIds = new(StringComparer.OrdinalIgnoreCase);
    private int _galleryRefreshVersion;
    private bool _suppressSelectionRefresh;
    private bool _isChoosingImage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAlbumGuide))]
    [NotifyPropertyChangedFor(nameof(ShowBatchToggle))]
    [NotifyPropertyChangedFor(nameof(ShowBatchPanel))]
    [NotifyPropertyChangedFor(nameof(ShowSinglePanel))]
    [NotifyPropertyChangedFor(nameof(IsModeDefaultSingle))]
    [NotifyPropertyChangedFor(nameof(IsModeDefaultBatch))]
    [NotifyPropertyChangedFor(nameof(IsModeAlbum))]
    [NotifyPropertyChangedFor(nameof(WorkflowStepsText))]
    [NotifyPropertyChangedFor(nameof(CanApplyBatch))]
    [NotifyPropertyChangedFor(nameof(CanSaveBatchToCollection))]
    [NotifyPropertyChangedFor(nameof(SlotHeader))]
    [NotifyPropertyChangedFor(nameof(SlotHint))]
    [NotifyPropertyChangedFor(nameof(EmptySlotsMessage))]
    private bool _useDefaultScreens = true;

    public bool IsModeDefaultSingle => UseDefaultScreens && !IsBatchMode;
    public bool IsModeDefaultBatch => UseDefaultScreens && IsBatchMode;
    public bool IsModeAlbum => !UseDefaultScreens;

    public string WorkflowStepsText => LocalizationService.Instance[
        IsModeAlbum ? "StepsAlbum" : IsModeDefaultBatch ? "StepsDefaultBatch" : "StepsDefaultSingle"];

    [RelayCommand]
    private void SelectDefaultSingleMode()
    {
        UseDefaultScreens = true;
        IsBatchMode = false;
    }

    [RelayCommand]
    private void SelectDefaultBatchMode()
    {
        UseDefaultScreens = true;
        IsBatchMode = true;
    }

    [RelayCommand]
    private void SelectAlbumMode()
    {
        UseDefaultScreens = false;
        IsBatchMode = false;
    }

    [RelayCommand]
    private void ShowDefaultScreens() => UseDefaultScreens = true;

    [RelayCommand]
    private void ShowAlbumScreens() => UseDefaultScreens = false;

    public string? ActiveFolder => SelectedInstallation is { } installation
        ? UseDefaultScreens ? DefaultScreenFiles.ForAlbumFolder(installation.PhotoLocalPath) : installation.PhotoLocalPath
        : null;

    public bool ShowAlbumGuide => !UseDefaultScreens;
    public string SlotHeader => LocalizationService.Instance[UseDefaultScreens ? "DefaultScreensLabel" : "AlbumSlotsHeader"];
    public string SlotHint => LocalizationService.Instance[UseDefaultScreens ? "DefaultScreensHint" : "AlbumSlotsHint"];

    partial void OnUseDefaultScreensChanged(bool value)
    {
        if (!value)
        {
            IsBatchMode = false;
        }

        _batchCheckedIds.Clear();
        OnPropertyChanged(nameof(ActiveFolder));
        NotifyCropOptionsChanged();
        ResetGallery();
        SelectedGalleryFilter = GalleryFilter.All;
        GallerySearch = string.Empty;
        _ = RefreshSlotsAsync();
        if (SourceImagePath is not null)
            _ = RefreshReplacementPreviewAsync();
        NotifyBatchPropertiesChanged();
    }

    public ObservableCollection<GameInstallation> Installations { get; } = [];
    [ObservableProperty]
    private ObservableCollection<PhotoSlotItemViewModel> _photoSlots = [];

    [ObservableProperty]
    private GameInstallation? _selectedInstallation;

    [ObservableProperty]
    private PhotoSlotItemViewModel? _selectedSlot;

    [ObservableProperty]
    private string? _sourceImagePath;

    [ObservableProperty]
    private ResolutionPreset _selectedPreset = ResolutionPreset.FullHd16x9;

    [ObservableProperty]
    private ImageFitMode _selectedFitMode = ImageFitMode.SmartCrop;

    [ObservableProperty]
    private bool _enableQuantization;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReplace))]
    [NotifyPropertyChangedFor(nameof(CanApplyBatch))]
    [NotifyPropertyChangedFor(nameof(CanSaveBatchToCollection))]
    [NotifyPropertyChangedFor(nameof(CanAdjustCrop))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isErrorStatus;

    [ObservableProperty]
    private bool _hasStatusBanner;

    [ObservableProperty]
    private GalleryFilter _selectedGalleryFilter = GalleryFilter.All;

    [ObservableProperty]
    private GallerySort _selectedGallerySort = GallerySort.Newest;

    [ObservableProperty]
    private string _gallerySearch = string.Empty;

    public int TotalSlotsCount => _galleryStates.Count;
    public bool HasNoInstallations => Installations.Count == 0;
    public bool HasNoSlots => PhotoSlots.Count == 0;
    public string VisibleSlotsSummary => LocalizationService.Instance.Format("GalleryCount", PhotoSlots.Count, TotalSlotsCount);

    public string EmptySlotsMessage => _galleryStates.Count > 0
        ? LocalizationService.Instance["GalleryNoResults"]
        : LocalizationService.Instance[UseDefaultScreens ? "DefaultScreensEmpty" : "NoSlotsFound"];

    partial void OnSelectedGalleryFilterChanged(GalleryFilter value) => ApplyGallery();
    partial void OnSelectedGallerySortChanged(GallerySort value) => ApplyGallery();
    partial void OnGallerySearchChanged(string value) => ApplyGallery();

    public event Func<Task>? BackupCreatedAsync;

    public ReplacerViewModel(
        IGameDetectorService gameDetector,
        IPhotoSlotService photoSlotService,
        IScreenReplacerService screenReplacer,
        ISettingsService settingsService,
        IBackupService backupService,
        IImageOptimizerService optimizer,
        BatchScreenService batchScreenService,
        CollectionService collectionService)
    {
        _gameDetector = gameDetector;
        _photoSlotService = photoSlotService;
        _screenReplacer = screenReplacer;
        _settingsService = settingsService;
        _backupService = backupService;
        _optimizer = optimizer;
        _batchScreenService = batchScreenService;
        _collectionService = collectionService;

        LocalizationService.Instance.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(VisibleSlotsSummary));
            OnPropertyChanged(nameof(EmptySlotsMessage));
            OnPropertyChanged(nameof(SlotHeader));
            OnPropertyChanged(nameof(SlotHint));
            OnPropertyChanged(nameof(ComparisonNote));
            OnPropertyChanged(nameof(WorkflowStepsText));
            NotifyBatchPropertiesChanged();
            foreach (var row in _galleryRows.Values)
                row.NotifyLocalizationChanged();
        };
    }

    public async Task InitializeAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        SelectedPreset = settings.DefaultResolutionPreset;
        SelectedFitMode = settings.DefaultFitMode;
        EnableQuantization = settings.EnableQuantization;
        _pinnedSlotIds = new HashSet<string>(settings.PinnedSlotIds ?? [], StringComparer.OrdinalIgnoreCase);

        Installations.Clear();
        foreach (var found in _gameDetector.DetectInstallations())
        {
            Installations.Add(found);
        }

        if (!string.IsNullOrWhiteSpace(settings.CustomPhotoLocalPath))
        {
            var custom = _gameDetector.CreateCustomInstallation(settings.CustomPhotoLocalPath);
            if (custom is not null &&
                !Installations.Any(i => string.Equals(i.PhotoLocalPath, custom.PhotoLocalPath, StringComparison.OrdinalIgnoreCase)))
            {
                Installations.Add(custom);
            }
        }

        OnPropertyChanged(nameof(HasNoInstallations));
        _suppressSelectionRefresh = true;
        try
        {
            SelectedInstallation = Installations.FirstOrDefault();
        }
        finally
        {
            _suppressSelectionRefresh = false;
        }

        if (SelectedInstallation is not null)
        {
            await RefreshSlotsAsync(cancellationToken);
        }
        else
        {
            ResetGallery();
        }
    }

    partial void OnSelectedInstallationChanged(GameInstallation? value)
    {
        _batchCheckedIds.Clear();
        OnPropertyChanged(nameof(ActiveFolder));
        if (_suppressSelectionRefresh)
        {
            return;
        }

        if (value is not null)
        {
            ResetGallery();
            _ = RefreshSlotsAsync();
        }
        else
        {
            ResetGallery();
        }
    }

    public Task RefreshManagedMarkersAsync(CancellationToken cancellationToken = default) => RefreshSlotsAsync(cancellationToken);

    [RelayCommand]
    private async Task TogglePinSlotAsync(PhotoSlotItemViewModel? item, CancellationToken cancellationToken = default)
    {
        if (item is null)
        {
            return;
        }

        var wasPinned = _pinnedSlotIds.Contains(item.SlotId);
        SetPinned(!wasPinned);
        try
        {
            var settings = await _settingsService.LoadAsync(cancellationToken);
            settings.PinnedSlotIds = _pinnedSlotIds.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
            await _settingsService.SaveAsync(settings, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { SetPinned(wasPinned); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetPinned(wasPinned);
            ShowStatus(LocalizationService.Instance.Format("ErrorWriteFailed", ex.Message), isError: true);
        }

        if (SelectedGalleryFilter is GalleryFilter.Pinned or GalleryFilter.OnceScreen)
            ApplyGallery();

        void SetPinned(bool pinned)
        {
            if (pinned) _pinnedSlotIds.Add(item.SlotId);
            else _pinnedSlotIds.Remove(item.SlotId);
            item.IsPinned = pinned;
            if (_galleryRows.TryGetValue(item.SlotId, out var current)) current.IsPinned = pinned;
        }
    }

    [RelayCommand]
    private async Task RefreshSlotsAsync(CancellationToken cancellationToken = default)
    {
        var folder = ActiveFolder;
        var revision = ++_galleryRefreshVersion;
        if (SelectedInstallation is null || folder is null)
        {
            ResetGallery();
            return;
        }

        IsBusy = true;
        try
        {
            var slots = await _photoSlotService.ScanSlotsAsync(folder, cancellationToken);
            IReadOnlyList<BackupEntry> backups;
            try { backups = await _backupService.GetBackupsAsync(cancellationToken); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { backups = []; }
            var states = await GalleryIndex.BuildAsync(folder, _backupService.BackupsRootDirectory, slots, backups, cancellationToken);
            if (revision != _galleryRefreshVersion || !string.Equals(folder, ActiveFolder, StringComparison.OrdinalIgnoreCase))
                return;
            _galleryStates = states;
            foreach (var oldRow in _galleryRows.Values)
                oldRow.PropertyChanged -= OnGalleryRowPropertyChanged;
            _galleryRows.Clear();
            _batchCheckedIds.IntersectWith(states.Select(s => s.Slot.SlotId));
            foreach (var state in states)
            {
                var row = new PhotoSlotItemViewModel(state.Slot,
                    isPinned: _pinnedSlotIds.Contains(state.Slot.SlotId), isManagedByOnceScreen: state.HasBackup,
                    modification: state.Modification)
                {
                    IsBatchChecked = _batchCheckedIds.Contains(state.Slot.SlotId)
                };
                row.PropertyChanged += OnGalleryRowPropertyChanged;
                _galleryRows.Add(state.Slot.SlotId, row);
            }
            ApplyGallery();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (revision == _galleryRefreshVersion)
            {
                ResetGallery();
                ShowStatus(LocalizationService.Instance.Format("ErrorWriteFailed", ex.Message), isError: true);
            }
        }
        finally
        {
            if (revision == _galleryRefreshVersion)
                IsBusy = false;
        }
    }

    private void ResetGallery()
    {
        foreach (var oldRow in _galleryRows.Values)
            oldRow.PropertyChanged -= OnGalleryRowPropertyChanged;
        _galleryStates = [];
        _galleryRows.Clear();
        ApplyGallery();
    }

    private void ApplyGallery()
    {
        var previousSelectedId = SelectedSlot?.SlotId;
        var visible = GalleryIndex.FilterAndSort(_galleryStates, _pinnedSlotIds, GallerySearch, SelectedGalleryFilter, SelectedGallerySort)
            .Select(state => _galleryRows[state.Slot.SlotId]).ToList();
        // Replace the collection in one notification to keep large searches inexpensive.
        PhotoSlots = new ObservableCollection<PhotoSlotItemViewModel>(visible);
        SelectedSlot = previousSelectedId is not null
            ? visible.FirstOrDefault(row => string.Equals(row.SlotId, previousSelectedId, StringComparison.OrdinalIgnoreCase)) ?? visible.FirstOrDefault()
            : visible.FirstOrDefault();
        OnPropertyChanged(nameof(TotalSlotsCount));
        OnPropertyChanged(nameof(HasNoSlots));
        OnPropertyChanged(nameof(VisibleSlotsSummary));
        OnPropertyChanged(nameof(EmptySlotsMessage));
        RebuildBatchPairs();
    }

    [RelayCommand]
    private async Task BrowseGameFolderAsync(CancellationToken cancellationToken = default)
    {
        var dialog = new OpenFolderDialog
        {
            Title = LocalizationService.Instance["BtnBrowseFolder"]
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var custom = _gameDetector.CreateCustomInstallation(dialog.FolderName);
        if (custom is null)
        {
            return;
        }

        var existing = Installations.FirstOrDefault(i =>
            string.Equals(i.PhotoLocalPath, custom.PhotoLocalPath, StringComparison.OrdinalIgnoreCase));

        if (existing is null)
        {
            Installations.Add(custom);
            SelectedInstallation = custom;
        }
        else
        {
            SelectedInstallation = existing;
        }

        OnPropertyChanged(nameof(HasNoInstallations));

        var settings = await _settingsService.LoadAsync(cancellationToken);
        settings.CustomPhotoLocalPath = custom.PhotoLocalPath;
        await _settingsService.SaveAsync(settings, cancellationToken);
    }

    [RelayCommand]
    private void ChooseImage()
    {
        if (_isChoosingImage)
        {
            return;
        }

        _isChoosingImage = true;
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = LocalizationService.Instance["BtnChooseImage"],
                Filter = "Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|All Files (*.*)|*.*",
                Multiselect = false
            };

            if (dialog.ShowDialog() == true)
            {
                SetSourceImage(dialog.FileName);
            }
        }
        finally
        {
            _isChoosingImage = false;
        }
    }

    public void SetSourceImage(string filePath)
    {
        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            // Re-selecting a file can mean it has been edited outside OnceScreen.
            // Invalidate both the optimized preview and the interactive crop source.
            if (string.Equals(SourceImagePath, filePath, StringComparison.OrdinalIgnoreCase))
                SourceImagePath = null;
            SourceImagePath = filePath;
            HasStatusBanner = false;
        }
    }

    [RelayCommand]
    private async Task ApplyReplacementAsync(CancellationToken cancellationToken = default)
    {
        var loc = LocalizationService.Instance;

        if (!CanReplace || SelectedInstallation is null || SelectedSlot is null || string.IsNullOrWhiteSpace(SourceImagePath))
        {
            ShowStatus(loc["ErrorSelectSlotAndImage"], isError: true);
            return;
        }

        var folder = ActiveFolder;
        var slot = SelectedSlot.Slot;
        var source = SourceImagePath;
        if (folder is null)
        {
            ShowStatus(loc["DefaultScreensEmpty"], isError: true);
            return;
        }

        IsBusy = true;
        ShowStatus(loc["StatusWorking"], isError: false);

        _isReplacing = true;

        try
        {
            var options = BuildOptions();

            var result = await _screenReplacer.ReplaceSlotAsync(
                slot,
                folder,
                source,
                options,
                cancellationToken);

            if (!result.Status.IsSuccess)
            {
                var errorText = result.Status.ErrorCode switch
                {
                    OperationErrorCode.GameIsRunning => $"{loc["ErrorGameRunningTitle"]}: {loc["ErrorGameRunningMessage"]}",
                    OperationErrorCode.BackupFailed => loc.Format("ErrorBackupFailed", result.Status.ErrorDetail ?? string.Empty),
                    OperationErrorCode.ImageProcessingFailed => loc.Format("ErrorImageFailed", result.Status.ErrorDetail ?? string.Empty),
                    _ => loc.Format("ErrorWriteFailed", result.Status.ErrorDetail ?? string.Empty)
                };

                ShowStatus(errorText, isError: true);
                AppDialog.ShowError(
                    result.Status.ErrorCode == OperationErrorCode.GameIsRunning ? loc["ErrorGameRunningTitle"] : loc["DialogErrorTitle"],
                    result.Status.ErrorCode == OperationErrorCode.GameIsRunning ? loc["ErrorGameRunningMessage"] : errorText,
                    detail: folder);
                return;
            }

            if (UseDefaultScreens && DefaultScreenChangedAsync is not null)
                await DefaultScreenChangedAsync.Invoke(folder, slot.DisplayName);
            var opt = result.Optimization!;
            ShowStatus(
                UseDefaultScreens ? loc["DefaultScreenWritten"] :
                    loc.Format("StatusReplaceSuccess", opt.FinalWidth, opt.FinalHeight, FileSizeConverter.FormatBytes(opt.FinalSizeBytes)),
                isError: false);

            await RefreshSlotsAsync(cancellationToken);

            if (BackupCreatedAsync is not null)
            {
                await BackupCreatedAsync.Invoke();
            }
        }
        finally
        {
            _isReplacing = false;
            IsBusy = false;
        }
    }

    private static (int Width, int Height) GetPhysicalPrimaryScreenSize()
    {
        var width = SystemParameters.PrimaryScreenWidth;
        var height = SystemParameters.PrimaryScreenHeight;

        var mainWindow = Application.Current?.MainWindow;
        var source = mainWindow is not null ? PresentationSource.FromVisual(mainWindow) : null;
        if (source?.CompositionTarget is not null)
        {
            var matrix = source.CompositionTarget.TransformToDevice;
            width *= matrix.M11;
            height *= matrix.M22;
        }

        return ((int)Math.Round(width), (int)Math.Round(height));
    }

    private void ShowStatus(string message, bool isError)
    {
        StatusMessage = message;
        IsErrorStatus = isError;
        HasStatusBanner = true;
    }
}
