// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnceScreen.Core.Models;

namespace OnceScreen.App.ViewModels;

public sealed partial class ReplacerViewModel
{
    [ObservableProperty]
    private ImageCrop? _crop;

    public double CropTargetAspect
    {
        get
        {
            var (w, h) = GetPhysicalPrimaryScreenSize();
            var target = new ImageOptimizationOptions(UseDefaultScreens ? ResolutionPreset.FullHd16x9 : SelectedPreset,
                MonitorWidth: w, MonitorHeight: h).GetTargetDimensions();
            return target is { } size ? (double)size.Width / size.Height : 0;
        }
    }

    public bool CanAdjustCrop => !IsBusy && !string.IsNullOrEmpty(SourceImagePath) &&
        SelectedFitMode == ImageFitMode.SmartCrop && CropTargetAspect > 0;

    private void NotifyCropOptionsChanged()
    {
        OnPropertyChanged(nameof(CropTargetAspect));
        OnPropertyChanged(nameof(CanAdjustCrop));
    }

    partial void OnCropChanged(ImageCrop? value) => _ = RefreshReplacementPreviewAsync(debounce: true);

    internal ImageOptimizationOptions GetViewerOptions() => BuildOptions();

    [RelayCommand]
    private void ResetCrop() => Crop = null;
}
