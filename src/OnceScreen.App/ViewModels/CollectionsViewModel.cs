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

public interface ICollectionChoiceRow : INotifyPropertyChanged
{
    bool Chosen { get; set; }
}

/// <summary>Tracks checked rows independently of the focused ListBox row. Counts are live
/// even for recycled/off-screen containers; mass changes notify the header once.</summary>
public sealed class CheckedCollectionRows<T> : ObservableCollection<T> where T : class, ICollectionChoiceRow
{
    private bool _massChanging;

    public int SelectedCount => this.Count(row => row.Chosen);
    public bool CanSelectAll => SelectedCount < Count;
    public bool HasSelection => SelectedCount > 0;
    public string SelectionSummary => LocalizationService.Instance.Format("PackSelectionCount", SelectedCount, Count);

    public void SetAll(bool selected)
    {
        _massChanging = true;
        try
        {
            foreach (var row in this)
                row.Chosen = selected;
        }
        finally
        {
            _massChanging = false;
            NotifySelectionChanged();
        }
    }

    protected override void InsertItem(int index, T item)
    {
        base.InsertItem(index, item);
        item.PropertyChanged += RowChanged;
        NotifySelectionChanged();
    }

    protected override void RemoveItem(int index)
    {
        this[index].PropertyChanged -= RowChanged;
        base.RemoveItem(index);
        NotifySelectionChanged();
    }

    protected override void SetItem(int index, T item)
    {
        this[index].PropertyChanged -= RowChanged;
        base.SetItem(index, item);
        item.PropertyChanged += RowChanged;
        NotifySelectionChanged();
    }

    protected override void ClearItems()
    {
        foreach (var row in this) row.PropertyChanged -= RowChanged;
        base.ClearItems();
        NotifySelectionChanged();
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_massChanging && e.PropertyName == nameof(ICollectionChoiceRow.Chosen))
            NotifySelectionChanged();
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedCount)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CanSelectAll)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(HasSelection)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectionSummary)));
    }
}

public sealed partial class CollectionCandidate(PhotoSlot slot, SlotModificationState modification = SlotModificationState.Unknown) : ObservableObject, ICollectionChoiceRow
{
    public PhotoSlot Slot { get; } = slot;
    public string Name => Slot.DisplayName;
    public string CurrentPath => Slot.PrimaryFilePath;
    public SlotModificationState Modification { get; } = modification;
    public bool IsModified => Modification == SlotModificationState.Modified;
    public string ModificationLabel => Modification switch
    {
        SlotModificationState.Modified => LocalizationService.Instance["GalleryModified"],
        SlotModificationState.Original => LocalizationService.Instance["GalleryOriginal"],
        _ => string.Empty
    };
    public bool HasModificationLabel => !string.IsNullOrEmpty(ModificationLabel);
    public void NotifyLocalizationChanged() => OnPropertyChanged(nameof(ModificationLabel));
    [ObservableProperty] private bool _chosen;
}

public sealed partial class CollectionEntryRow(CollectionScreen screen, string imagePath, PhotoSlot? current, BatchScreenState state) : ObservableObject, ICollectionChoiceRow
{
    public CollectionScreen Screen { get; } = screen;
    public string Name => Screen.SlotFileName;
    public string ImagePath { get; } = imagePath;
    public string? CurrentPath => current?.PrimaryFilePath;
    public BatchScreenState State { get; } = state;
    public string Status => LocalizationService.Instance["PackState" + State];
    [ObservableProperty] private bool _chosen = true;
}

public sealed partial class CollectionsViewModel(
    CollectionService store,
    AppliedCollectionTracker tracker,
    BatchScreenService batch,
    IPhotoSlotService slots,
    IBackupService backups,
    IImageOptimizerService optimizer,
    ReplacerViewModel replacer) : ObservableObject
{
    private static LocalizationService Loc => LocalizationService.Instance;
    public ObservableCollection<CollectionManifest> Packs { get; } = [];
    public CheckedCollectionRows<CollectionCandidate> Candidates { get; } = [];
    public CheckedCollectionRows<CollectionEntryRow> Entries { get; } = [];
    public string? Folder => replacer.SelectedInstallation is { } installation
        ? DefaultScreenFiles.ForAlbumFolder(installation.PhotoLocalPath) : null;
    public string InstallationLabel => replacer.SelectedInstallation?.DisplayName ?? Loc["PackNoInstallation"];
    public event Func<Task>? GameFilesChangedAsync;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isProgressVisible;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private double _progressMaximum = 100;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _packName = "";
    [ObservableProperty] private BatchFillMode _selectedFillMode = BatchFillMode.FirstN;
    [ObservableProperty] private CollectionManifest? _selectedPack;
    [ObservableProperty] private CollectionCandidate? _selectedCandidate;
    [ObservableProperty] private CollectionEntryRow? _selectedEntry;
    [ObservableProperty] private string? _currentPreviewPath;
    [ObservableProperty] private string? _plannedPreviewPath;
    private bool _selecting;
    private Guid? _loadedPackId;
    private bool _isLoaded;
    private bool _isDirty = true;
    private string? _lastFolder;
    private int _reapplyCheckVersion;
    private Guid? _reapplyPack;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReapplyNotice))]
    private string _reapplyNotice = "";
    public bool HasReapplyNotice => !string.IsNullOrEmpty(ReapplyNotice);
    public int ModifiedCandidatesCount => Candidates.Count(c => c.IsModified);
    public bool HasModifiedCandidates => ModifiedCandidatesCount > 0;
    public bool CanAddCandidateToCollection => Candidates.HasSelection || SelectedCandidate is not null;
    public string AddModifiedButtonText => HasModifiedCandidates
        ? Loc.Format("PackAddModifiedCount", ModifiedCandidatesCount)
        : Loc["PackAddModified"];

    private bool _localizationHooked;

    private void EnsureLocalizationHook()
    {
        if (_localizationHooked) return;
        _localizationHooked = true;
        LocalizationService.Instance.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(InstallationLabel));
            OnPropertyChanged(nameof(AddModifiedButtonText));
            foreach (var candidate in Candidates)
                candidate.NotifyLocalizationChanged();
        };
        Candidates.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CanAddCandidateToCollection));
    }

    public async Task CheckPreviouslyAppliedAsync()
    {
        var version = ++_reapplyCheckVersion;
        ReapplyNotice = "";
        _reapplyPack = null;
        if (Folder is not { } folder) return;
        try
        {
            var differences = await tracker.DetectDifferencesAsync(folder);
            if (differences.Count == 0) return;
            var packs = (await store.ListAsync()).ToDictionary(p => p.Id);
            var active = differences.Where(d => packs.TryGetValue(d.Expectation.PackId, out var pack)
                && pack.Screens.Any(s => s.SlotFileName.Equals(d.Expectation.FileName, StringComparison.OrdinalIgnoreCase)
                    && s.Sha256.Equals(d.Expectation.Sha256, StringComparison.OrdinalIgnoreCase))).ToList();
            if (version != _reapplyCheckVersion || !string.Equals(folder, Folder, StringComparison.OrdinalIgnoreCase) || active.Count == 0) return;
            _reapplyPack = active[0].Expectation.PackId;
            ReapplyNotice = Loc.Format("PackReapplyNotice", active.Count);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    [RelayCommand]
    private Task ShowReapplyAsync() => RunAsync(async () =>
    {
        if (_reapplyPack is { } id) await ReloadAsync(id);
    });

    [RelayCommand]
    private Task DismissReapplyAsync() => RunAsync(async () =>
    {
        if (Folder is { } folder) await tracker.ForgetAsync(folder);
        await CheckPreviouslyAppliedAsync();
    });

    public async Task ForgetAppliedAsync(string folder, string? fileName)
    {
        if (!Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)).Equals("images", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            await tracker.ForgetAsync(folder, fileName);
            await CheckPreviouslyAppliedAsync();
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    partial void OnSelectedCandidateChanged(CollectionCandidate? value)
    {
        OnPropertyChanged(nameof(CanAddCandidateToCollection));
        if (value is null) return;
        SelectedEntry = null;
        CurrentPreviewPath = value.CurrentPath;
        PlannedPreviewPath = Entries.FirstOrDefault(e => e.Name.Equals(value.Name, StringComparison.OrdinalIgnoreCase))?.ImagePath;
    }

    partial void OnSelectedEntryChanged(CollectionEntryRow? value)
    {
        if (value is null) return;
        SelectedCandidate = null;
        CurrentPreviewPath = value.CurrentPath;
        PlannedPreviewPath = value.ImagePath;
    }

    partial void OnSelectedPackChanged(CollectionManifest? value)
    {
        if (_selecting) return;
        Entries.Clear();
        PackName = value?.Name ?? "";
        _ = RunAsync(async () => await LoadEntriesAsync());
    }

    [RelayCommand]
    private void SelectAllCandidates() { if (!IsBusy) Candidates.SetAll(true); }

    [RelayCommand]
    private void ClearCandidateSelection() { if (!IsBusy) Candidates.SetAll(false); }

    [RelayCommand]
    private void SelectAllEntries() { if (!IsBusy) Entries.SetAll(true); }

    [RelayCommand]
    private void ClearEntrySelection() { if (!IsBusy) Entries.SetAll(false); }

    private async Task RunAsync(Func<Task> operation)
    {
        if (IsBusy) return;
        IsBusy = true;
        Status = "";
        try { await operation(); }
        catch (OperationCanceledException) { Status = Loc["PackCancelled"]; }
        catch (Exception ex) { Status = Loc.Format("PackError", ex.Message); }
        finally
        {
            IsProgressVisible = false;
            ProgressValue = 0;
            IsBusy = false;
        }
    }

    private void StartProgress(int total)
    {
        ProgressMaximum = Math.Max(1, total);
        ProgressValue = 0;
        IsProgressVisible = true;
    }

    public void MarkDirty() => _isDirty = true;

    public async Task EnsureLoadedAsync()
    {
        if (!_isLoaded || _isDirty || !string.Equals(_lastFolder, Folder, StringComparison.OrdinalIgnoreCase))
        {
            await RefreshAsync();
        }
    }

    [RelayCommand]
    public Task RefreshAsync() => RunAsync(async () =>
    {
        EnsureLocalizationHook();
        OnPropertyChanged(nameof(Folder));
        OnPropertyChanged(nameof(InstallationLabel));
        await LoadCandidatesAsync();
        await CheckPreviouslyAppliedAsync();
        await ReloadAsync(SelectedPack?.Id ?? _reapplyPack);
        _isLoaded = true;
        _isDirty = false;
        _lastFolder = Folder;
    });

    private async Task LoadCandidatesAsync()
    {
        var checkedNames = Candidates.Where(c => c.Chosen).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Candidates.Clear();
        SelectedCandidate = null;
        if (Folder is not { } folder)
        {
            NotifyModifiedCandidatesChanged();
            return;
        }
        var found = await slots.ScanSlotsAsync(folder);
        IReadOnlyList<BackupEntry> allBackups;
        try { allBackups = await backups.GetBackupsAsync(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { allBackups = []; }
        var states = (await GalleryIndex.BuildAsync(folder, backups.BackupsRootDirectory, found, allBackups))
            .ToDictionary(s => s.Slot.SlotId, s => s.Modification, StringComparer.OrdinalIgnoreCase);
        foreach (var slot in found.OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            var mod = states.GetValueOrDefault(slot.SlotId, SlotModificationState.Unknown);
            Candidates.Add(new CollectionCandidate(slot, mod) { Chosen = checkedNames.Contains(slot.DisplayName) });
        }
        NotifyModifiedCandidatesChanged();
    }

    private void NotifyModifiedCandidatesChanged()
    {
        OnPropertyChanged(nameof(ModifiedCandidatesCount));
        OnPropertyChanged(nameof(HasModifiedCandidates));
        OnPropertyChanged(nameof(CanAddCandidateToCollection));
        OnPropertyChanged(nameof(AddModifiedButtonText));
    }

    private async Task ReloadAsync(Guid? selectId = null)
    {
        var items = await store.ListAsync();
        _selecting = true;
        try
        {
            Packs.Clear();
            foreach (var item in items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
                Packs.Add(item);
            SelectedPack = Packs.FirstOrDefault(p => p.Id == selectId) ?? Packs.FirstOrDefault();
            PackName = SelectedPack?.Name ?? "";
        }
        finally { _selecting = false; }
        await LoadEntriesAsync();
    }

    private async Task LoadEntriesAsync()
    {
        var preserveChecks = _loadedPackId is not null && _loadedPackId == SelectedPack?.Id;
        var priorName = preserveChecks ? SelectedEntry?.Name : null;
        var priorChecks = preserveChecks
            ? Entries.ToDictionary(e => e.Name, e => e.Chosen, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        Entries.Clear();
        SelectedEntry = null;
        CurrentPreviewPath = null;
        PlannedPreviewPath = null;
        _loadedPackId = null;
        if (SelectedPack is not { } pack) return;
        var inputs = new List<BatchScreenItem>();
        foreach (var screen in pack.Screens)
        {
            var path = await store.GetVerifiedImagePathAsync(pack.Id, screen.SlotFileName);
            inputs.Add(new BatchScreenItem(screen.SlotFileName, path, screen.Sha256));
        }
        var states = Folder is { } folder
            ? (await batch.InspectAsync(folder, inputs)).ToDictionary(s => s.FileName, s => s.State, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, BatchScreenState>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs)
        {
            var screen = pack.Screens.First(s => s.SlotFileName.Equals(input.FileName, StringComparison.OrdinalIgnoreCase));
            var slot = Candidates.FirstOrDefault(c => c.Name.Equals(input.FileName, StringComparison.OrdinalIgnoreCase))?.Slot;
            var state = states.GetValueOrDefault(input.FileName, BatchScreenState.Missing);
            Entries.Add(new CollectionEntryRow(screen, input.SourceImagePath, slot, state)
            { Chosen = priorChecks.GetValueOrDefault(input.FileName, true) });
        }
        _loadedPackId = pack.Id;
        SelectedEntry = Entries.FirstOrDefault(e => e.Name == priorName) ?? Entries.FirstOrDefault();
    }

    [RelayCommand]
    private Task CreateAsync() => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(PackName)) { Status = Loc["PackEnterName"]; return; }
        var created = await store.CreateAsync(PackName.Trim());
        await ReloadAsync(created.Id);
        Status = Loc["PackSaved"];
    });

    [RelayCommand]
    private Task RenameAsync() => RunAsync(async () =>
    {
        if (SelectedPack is not { } pack || string.IsNullOrWhiteSpace(PackName)) { Status = Loc["PackEnterName"]; return; }
        await store.RenameAsync(pack.Id, PackName.Trim());
        await ReloadAsync(pack.Id);
        Status = Loc["PackSaved"];
    });

    [RelayCommand]
    private Task DeleteAsync() => RunAsync(async () =>
    {
        if (SelectedPack is not { } pack) return;
        if (!AppDialog.Confirm(Loc["NavCollections"], Loc.Format("PackDeleteConfirm", pack.Name),
            tone: AppDialogTone.Warning, isDanger: true)) return;
        await store.DeleteAsync(pack.Id);
        await tracker.ForgetPackAsync(pack.Id);
        await CheckPreviouslyAppliedAsync();
        await ReloadAsync();
        Status = Loc["PackDeleted"];
    });

    [RelayCommand]
    private Task ImportAsync() => RunAsync(async () =>
    {
        var dialog = new OpenFileDialog { Filter = "OnceScreen (*.oncescreen)|*.oncescreen", CheckFileExists = true };
        if (dialog.ShowDialog() != true) return;
        var imported = await store.ImportAsync(dialog.FileName);
        await ReloadAsync(imported.Id);
        Status = Loc["PackImported"];
    });

    [RelayCommand]
    private Task ExportAsync() => RunAsync(async () =>
    {
        if (SelectedPack is not { } pack) return;
        var filename = string.Concat(pack.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(filename)) filename = "OnceScreen";
        var dialog = new SaveFileDialog { Filter = "OnceScreen (*.oncescreen)|*.oncescreen", DefaultExt = ".oncescreen",
            AddExtension = true, FileName = filename + ".oncescreen", OverwritePrompt = false };
        if (dialog.ShowDialog() != true) return;
        if (File.Exists(dialog.FileName)) { Status = Loc["PackExportExists"]; return; }
        await store.ExportAsync(pack.Id, dialog.FileName);
        Status = Loc["PackExported"];
    });

    [RelayCommand]
    private Task AddCurrentPreviewAsync() => RunAsync(async () =>
    {
        if (SelectedPack is not { } pack) { Status = Loc["PackChooseCollection"]; return; }
        if (!replacer.CanSaveCurrentPreview) { Status = Loc["PackNoPreview"]; return; }
        var (name, png) = await replacer.PrepareCurrentPreviewAsync();
        if (!Candidates.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { Status = Loc["PackIncompatible"]; return; }
        await store.UpsertAsync(pack.Id, name, png);
        await ReloadAsync(pack.Id);
        SelectedEntry = Entries.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        Status = Loc["PackAdded"];
    });

    [RelayCommand]
    private Task AddSelectedCandidatesToCollectionAsync() => RunAsync(async () =>
    {
        if (SelectedPack is not { } pack) { Status = Loc["PackChooseCollection"]; return; }
        var targets = Candidates.Where(c => c.Chosen).ToList();
        if (targets.Count == 0 && SelectedCandidate is { } active)
            targets.Add(active);
        if (targets.Count == 0) { Status = Loc["PackChooseTargets"]; return; }
        if (targets.Count > CollectionService.MaxScreens) { Status = Loc["PackTooMany"]; return; }

        StartProgress(targets.Count);
        var startedAt = Stopwatch.GetTimestamp();
        var prepared = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        for (int i = 0; i < targets.Count; i++)
        {
            Status = OperationProgressFormatter.Format(i, targets.Count, startedAt);
            var candidate = targets[i];
            var png = await CollectionService.ReadPreparedOrReencodeAsync(
                candidate.CurrentPath, optimizer, replacer.SelectedFitMode);
            total += png.LongLength;
            if (total > CollectionService.MaxTotalImageBytes) throw new InvalidDataException(Loc["PackTooMany"]);
            prepared.Add(candidate.Name, png);
            ProgressValue = i + 1;
        }

        await store.UpsertManyAsync(pack.Id, prepared);
        await ReloadAsync(pack.Id);
        Candidates.SetAll(false);
        Status = Loc.Format("PackAddedCount", prepared.Count);
    });

    [RelayCommand]
    private Task AddModifiedFromGameAsync() => RunAsync(async () =>
    {
        if (SelectedPack is not { } pack) { Status = Loc["PackChooseCollection"]; return; }
        if (Folder is not { } folder) { Status = Loc["PackNoInstallation"]; return; }
        var modified = Candidates.Where(c => c.IsModified).ToList();
        if (modified.Count == 0) { Status = Loc["PackNoModified"]; return; }
        if (modified.Count > CollectionService.MaxScreens) { Status = Loc["PackTooMany"]; return; }
        if (!AppDialog.Confirm(Loc["NavCollections"],
                Loc.Format("PackAddModifiedConfirm", modified.Count, pack.Name),
                detail: folder))
            return;

        StartProgress(modified.Count);
        var startedAt = Stopwatch.GetTimestamp();
        var prepared = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        for (int i = 0; i < modified.Count; i++)
        {
            Status = OperationProgressFormatter.Format(i, modified.Count, startedAt);
            var candidate = modified[i];
            var png = await CollectionService.ReadPreparedOrReencodeAsync(
                candidate.CurrentPath, optimizer, replacer.SelectedFitMode);
            total += png.LongLength;
            if (total > CollectionService.MaxTotalImageBytes) throw new InvalidDataException(Loc["PackTooMany"]);
            prepared.Add(candidate.Name, png);
            ProgressValue = i + 1;
        }

        var updated = await store.UpsertManyAsync(pack.Id, prepared);
        var savedScreens = updated.Screens
            .Where(s => prepared.ContainsKey(s.SlotFileName))
            .ToList();
        string? trackerError = null;
        try { await tracker.RecordAsync(folder, pack.Id, savedScreens); }
        catch (Exception ex) { trackerError = ex.Message; }
        await CheckPreviouslyAppliedAsync();
        await ReloadAsync(pack.Id);
        Status = Loc.Format("PackAddedModified", prepared.Count) +
            (trackerError is null ? "" : " " + Loc.Format("PackTrackingFailed", trackerError));
    });

    [RelayCommand]
    private Task AddImagesAsync() => RunAsync(async () =>
    {
        if (SelectedPack is not { } pack) { Status = Loc["PackChooseCollection"]; return; }
        var chosen = Candidates.Where(c => c.Chosen).ToList();
        if (chosen.Count == 0) { Status = Loc["PackChooseTargets"]; return; }
        if (chosen.Count > CollectionService.MaxScreens) { Status = Loc["PackTooMany"]; return; }
        var dialog = new OpenFileDialog { Filter = "PNG, JPG, WebP, BMP|*.png;*.jpg;*.jpeg;*.webp;*.bmp",
            Multiselect = true, CheckFileExists = true };
        if (dialog.ShowDialog() != true) return;
        var sources = BatchDiskMatcher.CollectImages(dialog.FileNames);
        if (sources.Count == 0) { Status = Loc["PackNoSources"]; return; }
        var effectiveMode = sources.Count == 1 ? BatchFillMode.RepeatRoundRobin : SelectedFillMode;
        var paired = BatchDiskMatcher.PairItems(chosen, sources, effectiveMode);
        StartProgress(paired.Count);
        var startedAt = Stopwatch.GetTimestamp();
        var prepared = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var cache = new Dictionary<(string Path, bool Alpha), byte[]>();
        long total = 0;
        for (int i = 0; i < paired.Count; i++)
        {
            Status = OperationProgressFormatter.Format(i, paired.Count, startedAt);
            var (candidate, sourcePath) = paired[i];
            var alpha = DefaultScreenFiles.HasAlphaChannel(candidate.CurrentPath);
            var key = (sourcePath, alpha);
            if (!cache.TryGetValue(key, out var png))
            {
                var fit = replacer.SelectedFitMode;
                var options = new ImageOptimizationOptions(ResolutionPreset.FullHd16x9, fit, false,
                    PreserveAlpha: alpha);
                png = (await optimizer.OptimizeAsync(sourcePath, options)).PngBytes;
                cache[key] = png;
            }
            total += png.LongLength;
            if (total > CollectionService.MaxTotalImageBytes) throw new InvalidDataException(Loc["PackTooMany"]);
            prepared.Add(candidate.Name, png);
            ProgressValue = i + 1;
        }
        await store.UpsertManyAsync(pack.Id, prepared);
        await ReloadAsync(pack.Id);
        Candidates.SetAll(false);
        Status = Loc.Format("PackAddedCount", prepared.Count);
    });

    [RelayCommand]
    private Task RemoveSelectedEntriesAsync() => RunAsync(async () =>
    {
        if (SelectedPack is not { } pack) { Status = Loc["PackChooseCollection"]; return; }
        var names = Entries.Where(row => row.Chosen).Select(row => row.Name).ToArray();
        if (names.Length == 0) { Status = Loc["PackChooseEntries"]; return; }
        if (!AppDialog.Confirm(Loc["NavCollections"], Loc.Format("PackRemoveSelectedConfirm", names.Length, pack.Name),
            tone: AppDialogTone.Warning, isDanger: true)) return;

        await store.RemoveScreensAsync(pack.Id, names);
        string? trackerError = null;
        try { await tracker.ForgetPackScreensAsync(pack.Id, names); }
        catch (Exception ex) { trackerError = ex.Message; }
        await CheckPreviouslyAppliedAsync();
        await ReloadAsync(pack.Id);
        Status = Loc.Format("PackRemovedSelected", names.Length) +
            (trackerError is null ? "" : " " + Loc.Format("PackTrackingFailed", trackerError));
    });
    [RelayCommand]
    private Task ApplyAsync() => RunAsync(async () =>
    {
        if (SelectedPack is not { } pack || Folder is not { } folder) { Status = Loc["PackNoInstallation"]; return; }
        var checkedRows = Entries.Where(e => e.Chosen).ToList();
        if (checkedRows.Count == 0) { Status = Loc["PackChooseEntries"]; return; }
        var inputs = new List<BatchScreenItem>();
        foreach (var row in checkedRows)
        {
            var path = await store.GetVerifiedImagePathAsync(pack.Id, row.Name);
            inputs.Add(new BatchScreenItem(row.Name, path, row.Screen.Sha256));
        }
        var states = await batch.InspectAsync(folder, inputs);
        if (states.Any(s => s.State is BatchScreenState.Invalid or BatchScreenState.Missing))
        { await LoadEntriesAsync(); Status = Loc["PackIncompatible"]; return; }
        var count = states.Count(s => s.State != BatchScreenState.Applied);
        if (count == 0)
        {
            await tracker.RecordAsync(folder, pack.Id, checkedRows.Select(e => e.Screen).ToList());
            await CheckPreviouslyAppliedAsync();
            Status = Loc["PackAlreadyApplied"];
            return;
        }
        if (!AppDialog.Confirm(Loc["NavCollections"], Loc.Format("PackApplyConfirm", count, InstallationLabel), detail: folder)) return;
        StartProgress(inputs.Count);
        var applyStart = Stopwatch.GetTimestamp();
        var applyProgress = new Progress<(int Completed, int Total)>(p =>
        {
            ProgressValue = p.Completed;
            Status = OperationProgressFormatter.Format(p.Completed, p.Total, applyStart);
        });
        var result = await batch.ApplyAsync(folder, inputs, progress: applyProgress);
        string? trackerError = null;
        if (result.Status.IsSuccess)
        {
            try { await tracker.RecordAsync(folder, pack.Id, checkedRows.Select(e => e.Screen).ToList()); }
            catch (Exception ex) { trackerError = ex.Message; }
        }
        await CheckPreviouslyAppliedAsync();
        await LoadCandidatesAsync();
        await LoadEntriesAsync();
        if (GameFilesChangedAsync is not null) await GameFilesChangedAsync.Invoke();
        if (result.Status.IsSuccess)
        {
            Status = Loc.Format("PackApplied", result.ChangedCount) + (trackerError is null ? "" : " " + Loc.Format("PackTrackingFailed", trackerError));
        }
        else
        {
            var error = result.Status.ErrorCode == OperationErrorCode.GameIsRunning ? Loc["ErrorGameRunningMessage"] :
                Loc.Format(result.RollbackFailed ? "PackRollbackError" : "PackError", result.Status.ErrorDetail ?? result.Status.ErrorCode.ToString());
            Status = error;
            AppDialog.ShowError(result.Status.ErrorCode == OperationErrorCode.GameIsRunning ? Loc["ErrorGameRunningTitle"] : Loc["DialogErrorTitle"], error, detail: folder);
        }
    });
}
