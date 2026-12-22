// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Services;

/// <summary>Coalesces update-dialog requests while the owning window is busy or inactive.</summary>
/// <remarks>Called exclusively from the UI thread.</remarks>
public sealed class UpdatePromptGate
{
    public bool IsPending { get; private set; }
    public bool IsOpen { get; private set; }

    public void Request()
    {
        if (!IsOpen)
            IsPending = true;
    }

    public void ClearPending() => IsPending = false;

    public bool TryBegin(bool canShow)
    {
        if (!canShow || !IsPending || IsOpen)
            return false;

        IsPending = false;
        IsOpen = true;
        return true;
    }

    public void End() => IsOpen = false;
}
