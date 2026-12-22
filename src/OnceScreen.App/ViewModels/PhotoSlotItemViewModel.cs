// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using CommunityToolkit.Mvvm.ComponentModel;
using OnceScreen.Core.Models;

namespace OnceScreen.App.ViewModels;

public sealed partial class PhotoSlotItemViewModel : ObservableObject
{
    public PhotoSlot Slot { get; }

    public string SlotId => Slot.SlotId;
    public string PrimaryFilePath => Slot.PrimaryFilePath;
    public string DisplayName => Slot.DisplayName;
    public string LocalTimestamp => Slot.LocalTimestamp;
    public int FileCount => Slot.FileCount;
    public long TotalSizeBytes => Slot.TotalSizeBytes;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private bool _isManagedByOnceScreen;

    public PhotoSlotItemViewModel(PhotoSlot slot, bool isPinned, bool isManagedByOnceScreen)
    {
        Slot = slot;
        _isPinned = isPinned;
        _isManagedByOnceScreen = isManagedByOnceScreen;
    }
}
