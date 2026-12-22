// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Services;

public interface IProcessGuardService
{
    bool IsGameRunning();
    IReadOnlyList<string> GetRunningGameProcesses();
}
