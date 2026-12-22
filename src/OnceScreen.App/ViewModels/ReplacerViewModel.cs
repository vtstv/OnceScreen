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
        if (!string.IsNullOrEmpty(value))
            ShowComparison = true;
        _ = RefreshReplacementPreviewAsync();
    }

    partial void OnSelectedFitModeChanged(ImageFitMode value) => _ = RefreshReplacementPreviewAsync();
    partial void OnSelectedPresetChanged(ResolutionPreset value) => _ = RefreshReplacementPreviewAsync();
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
            SelectedFitMode, !UseDefaultScreens && EnableQuantization, w, h, alpha);
    }

    private async Task RefreshReplacementPreviewAsync()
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

    private List<PhotoSlot> _allSlots = [];
    private HashSet<string> _pinnedSlotIds = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _backedUpSlotIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _suppressSelectionRefresh;
    private bool _isChoosingImage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAlbumGuide))]
    [NotifyPropertyChangedFor(nameof(SlotHeader))]
    [NotifyPropertyChangedFor(nameof(SlotHint))]
    [NotifyPropertyChangedFor(nameof(EmptySlotsMessage))]
    private bool _useDefaultScreens = true;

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
        OnPropertyChanged(nameof(ActiveFolder));
        _allSlots.Clear();
        ShowOnlyOnceScreenSlots = false;
        ApplySlotFilterAndLimit();
        _ = RefreshSlotsAsync();
        if (SourceImagePath is not null)
            _ = RefreshReplacementPreviewAsync();
    }

    public ObservableCollection<GameInstallation> Installations { get; } = [];
    public ObservableCollection<PhotoSlotItemViewModel> PhotoSlots { get; } = [];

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
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isErrorStatus;

    [ObservableProperty]
    private bool _hasStatusBanner;

    [ObservableProperty]
    private int _maxVisibleSlots = 20;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHiddenSlots))]
    [NotifyPropertyChangedFor(nameof(ShowSlotSummary))]
    [NotifyPropertyChangedFor(nameof(VisibleSlotsSummary))]
    private int _totalSlotsCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllFilterActive))]
    [NotifyPropertyChangedFor(nameof(IsOnceScreenFilterActive))]
    [NotifyPropertyChangedFor(nameof(ShowSlotSummary))]
    [NotifyPropertyChangedFor(nameof(VisibleSlotsSummary))]
    [NotifyPropertyChangedFor(nameof(EmptySlotsMessage))]
    private bool _showOnlyOnceScreenSlots;

    public bool IsAllFilterActive => !ShowOnlyOnceScreenSlots;
    public bool IsOnceScreenFilterActive => ShowOnlyOnceScreenSlots;
    public bool HasNoInstallations => Installations.Count == 0;
    public bool HasNoSlots => PhotoSlots.Count == 0;
    public bool HasHiddenSlots => !ShowOnlyOnceScreenSlots && TotalSlotsCount > PhotoSlots.Count;
    public bool ShowSlotSummary => ShowOnlyOnceScreenSlots || HasHiddenSlots;

    public string VisibleSlotsSummary => ShowOnlyOnceScreenSlots
        ? LocalizationService.Instance.Format("FilteredSlotCountSummary", PhotoSlots.Count)
        : LocalizationService.Instance.Format("SlotCountSummary", PhotoSlots.Count, TotalSlotsCount);

    public string EmptySlotsMessage => UseDefaultScreens && PhotoSlots.Count == 0
        ? LocalizationService.Instance["DefaultScreensEmpty"]
        : ShowOnlyOnceScreenSlots
        ? LocalizationService.Instance["NoFilteredSlotsFound"]
        : LocalizationService.Instance["NoSlotsFound"];

    public event Func<Task>? BackupCreatedAsync;

    public ReplacerViewModel(
        IGameDetectorService gameDetector,
        IPhotoSlotService photoSlotService,
        IScreenReplacerService screenReplacer,
        ISettingsService settingsService,
        IBackupService backupService,
        IImageOptimizerService optimizer)
    {
        _gameDetector = gameDetector;
        _photoSlotService = photoSlotService;
        _screenReplacer = screenReplacer;
        _settingsService = settingsService;
        _backupService = backupService;
        _optimizer = optimizer;

        LocalizationService.Instance.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(VisibleSlotsSummary));
            OnPropertyChanged(nameof(EmptySlotsMessage));
            OnPropertyChanged(nameof(SlotHeader));
            OnPropertyChanged(nameof(SlotHint));
            OnPropertyChanged(nameof(ComparisonNote));
        };
    }

    public async Task InitializeAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        SelectedPreset = settings.DefaultResolutionPreset;
        SelectedFitMode = settings.DefaultFitMode;
        EnableQuantization = settings.EnableQuantization;
        MaxVisibleSlots = settings.MaxVisibleSlots > 0 ? settings.MaxVisibleSlots : 20;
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

        await RefreshBackedUpSlotIdsAsync(cancellationToken);

        if (SelectedInstallation is not null)
        {
            await RefreshSlotsAsync(cancellationToken);
        }
        else
        {
            _allSlots.Clear();
            ApplySlotFilterAndLimit();
        }
    }

    partial void OnSelectedInstallationChanged(GameInstallation? value)
    {
        OnPropertyChanged(nameof(ActiveFolder));
        if (_suppressSelectionRefresh)
        {
            return;
        }

        if (value is not null)
        {
            _ = RefreshSlotsAsync();
        }
        else
        {
            _allSlots.Clear();
            ApplySlotFilterAndLimit();
        }
    }

    partial void OnShowOnlyOnceScreenSlotsChanged(bool value)
    {
        ApplySlotFilterAndLimit();
    }

    public void ApplyMaxVisibleSlots(int maxVisibleSlots)
    {
        MaxVisibleSlots = Math.Clamp(maxVisibleSlots, 1, 500);
        ApplySlotFilterAndLimit();
    }

    public async Task RefreshManagedMarkersAsync(CancellationToken cancellationToken = default)
    {
        await RefreshBackedUpSlotIdsAsync(cancellationToken);
        ApplySlotFilterAndLimit();
    }

    [RelayCommand]
    private void ShowAllSlots() => ShowOnlyOnceScreenSlots = false;

    [RelayCommand]
    private void ShowOnceScreenSlots() => ShowOnlyOnceScreenSlots = true;

    [RelayCommand]
    private async Task TogglePinSlotAsync(PhotoSlotItemViewModel? item, CancellationToken cancellationToken = default)
    {
        if (item is null)
        {
            return;
        }

        if (_pinnedSlotIds.Contains(item.SlotId))
        {
            _pinnedSlotIds.Remove(item.SlotId);
            item.IsPinned = false;
        }
        else
        {
            _pinnedSlotIds.Add(item.SlotId);
            item.IsPinned = true;
        }

        var settings = await _settingsService.LoadAsync(cancellationToken);
        settings.PinnedSlotIds = _pinnedSlotIds.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
        await _settingsService.SaveAsync(settings, cancellationToken);

        if (ShowOnlyOnceScreenSlots)
        {
            ApplySlotFilterAndLimit();
        }
    }

    [RelayCommand]
    private async Task RefreshSlotsAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedInstallation is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await RefreshBackedUpSlotIdsAsync(cancellationToken);

            var folder = ActiveFolder;
            var slots = folder is null ? [] : await _photoSlotService.ScanSlotsAsync(folder, cancellationToken);
            if (!string.Equals(folder, ActiveFolder, StringComparison.OrdinalIgnoreCase))
                return;
            _allSlots = slots
                .OrderByDescending(s => s.LastModifiedUtc)
                .ThenByDescending(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            ApplySlotFilterAndLimit();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshBackedUpSlotIdsAsync(CancellationToken cancellationToken)
    {
        var backups = await _backupService.GetBackupsAsync(cancellationToken);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in backups)
        {
            if (!string.Equals(entry.TargetPhotoLocalPath, ActiveFolder, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(entry.SlotDisplayName))
            {
                ids.Add(PhotoSlotService.NormalizeSlotKey(entry.SlotDisplayName));
            }

            foreach (var file in entry.Files)
            {
                ids.Add(PhotoSlotService.NormalizeSlotKey(file.OriginalFileName));
            }
        }

        _backedUpSlotIds = ids;
    }

    private void ApplySlotFilterAndLimit()
    {
        var previousSelectedId = SelectedSlot?.SlotId;

        IEnumerable<PhotoSlot> query = _allSlots;
        if (ShowOnlyOnceScreenSlots)
        {
            query = query.Where(s =>
                _pinnedSlotIds.Contains(s.SlotId) || _backedUpSlotIds.Contains(s.SlotId));
        }

        var filtered = query.ToList();
        var limit = ShowOnlyOnceScreenSlots || UseDefaultScreens
            ? filtered.Count
            : (MaxVisibleSlots > 0 ? MaxVisibleSlots : filtered.Count);

        var visible = filtered
            .Take(limit)
            .Select(s => new PhotoSlotItemViewModel(
                s,
                isPinned: _pinnedSlotIds.Contains(s.SlotId),
                isManagedByOnceScreen: _backedUpSlotIds.Contains(s.SlotId)))
            .ToList();

        PhotoSlots.Clear();
        foreach (var item in visible)
        {
            PhotoSlots.Add(item);
        }

        TotalSlotsCount = _allSlots.Count;
        SelectedSlot = previousSelectedId is not null
            ? PhotoSlots.FirstOrDefault(s => string.Equals(s.SlotId, previousSelectedId, StringComparison.OrdinalIgnoreCase)) ?? PhotoSlots.FirstOrDefault()
            : PhotoSlots.FirstOrDefault();

        OnPropertyChanged(nameof(HasNoSlots));
        OnPropertyChanged(nameof(HasHiddenSlots));
        OnPropertyChanged(nameof(ShowSlotSummary));
        OnPropertyChanged(nameof(VisibleSlotsSummary));
        OnPropertyChanged(nameof(EmptySlotsMessage));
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
                return;
            }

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
