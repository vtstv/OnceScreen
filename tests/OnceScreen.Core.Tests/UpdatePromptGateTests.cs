// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using OnceScreen.Core.Services;
using Xunit;

namespace OnceScreen.Core.Tests;

public sealed class UpdatePromptGateTests
{
    [Fact]
    public void NoRequestDoesNotOpenPrompt()
    {
        var gate = new UpdatePromptGate();
        Assert.False(gate.TryBegin(canShow: true));
    }

    [Fact]
    public void RequestWaitsUntilOwnerIsAvailable()
    {
        var gate = new UpdatePromptGate();
        gate.Request();
        Assert.False(gate.TryBegin(canShow: false));
        Assert.True(gate.IsPending);
        Assert.True(gate.TryBegin(canShow: true));
        Assert.False(gate.IsPending);
        Assert.True(gate.IsOpen);
    }

    [Fact]
    public void RepeatedRequestDoesNotCreateDuplicateOrReopenAfterDismissal()
    {
        var gate = new UpdatePromptGate();
        gate.Request();
        gate.Request();
        Assert.True(gate.TryBegin(canShow: true));
        gate.Request();
        Assert.False(gate.TryBegin(canShow: true));
        gate.End();
        Assert.False(gate.TryBegin(canShow: true));
        gate.Request();
        Assert.True(gate.TryBegin(canShow: true));
    }

    [Fact]
    public void NoLongerAvailableUpdateCanRemoveDeferredPrompt()
    {
        var gate = new UpdatePromptGate();
        gate.Request();
        Assert.False(gate.TryBegin(canShow: false));
        gate.ClearPending();
        Assert.False(gate.TryBegin(canShow: true));
    }
}
