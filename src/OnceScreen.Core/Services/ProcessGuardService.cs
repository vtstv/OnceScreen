// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Diagnostics;

namespace OnceScreen.Core.Services;

public sealed class ProcessGuardService : IProcessGuardService
{
    private static readonly string[] KnownProcessNames =
    [
        "ONCE_HUMAN",
        "OnceHuman",
        "Once_Human",
        "OnceHuman_Win64_Shipping",
        "ONCE_HUMAN_Win64_Shipping"
    ];

    private readonly Func<IEnumerable<string>> _processNameProvider;

    public ProcessGuardService()
        : this(GetSystemProcessNames)
    {
    }

    public ProcessGuardService(Func<IEnumerable<string>> processNameProvider)
    {
        _processNameProvider = processNameProvider ?? throw new ArgumentNullException(nameof(processNameProvider));
    }

    public bool IsGameRunning() => GetRunningGameProcesses().Count > 0;

    public IReadOnlyList<string> GetRunningGameProcesses()
    {
        var active = new List<string>();
        foreach (var procName in _processNameProvider())
        {
            foreach (var known in KnownProcessNames)
            {
                if (string.Equals(procName, known, StringComparison.OrdinalIgnoreCase))
                {
                    active.Add(procName);
                    break;
                }
            }
        }

        return active;
    }

    private static IEnumerable<string> GetSystemProcessNames()
    {
        var processes = Process.GetProcesses();
        var names = new List<string>(processes.Length);
        foreach (var process in processes)
        {
            try
            {
                names.Add(process.ProcessName);
            }
            catch
            {
                // Ignore inaccessible system processes.
            }
            finally
            {
                process.Dispose();
            }
        }

        return names;
    }
}
