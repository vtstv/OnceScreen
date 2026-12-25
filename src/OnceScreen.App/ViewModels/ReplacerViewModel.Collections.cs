// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Models;

namespace OnceScreen.App.ViewModels;

public sealed partial class ReplacerViewModel
{
    public event Func<string, string?, Task>? DefaultScreenChangedAsync;

    public bool CanSaveCurrentPreview => UseDefaultScreens && !IsBatchMode && CanReplace && SourceImagePath is not null;
    public async Task<(string FileName, byte[] Png)> PrepareCurrentPreviewAsync()
    {
        if (!CanSaveCurrentPreview || SelectedSlot is not { } slot || SourceImagePath is not { } path)
            throw new InvalidOperationException("Select a default screen and prepare an image first.");
        var result = await _optimizer.OptimizeAsync(path, BuildOptions());
        return (slot.DisplayName, result.PngBytes);
    }
}