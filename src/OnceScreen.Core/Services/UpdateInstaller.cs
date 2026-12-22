// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Diagnostics;
using System.IO;

namespace OnceScreen.Core.Services;

/// <summary>Applies an already-verified single-file update after the original process exits.</summary>
public static class UpdateInstaller
{
    public const string WorkerArgument = "--once-screen-update-worker";
    public const string ReadyArgument = "--once-screen-update-ready";
    private const string TempPrefix = "OnceScreen.Update.";

    internal static async Task<bool> StartWorkerAsync(string staged, CancellationToken cancellationToken)
    {
        var token = Path.GetFileName(Path.GetDirectoryName(staged))?[TempPrefix.Length..];
        if (!Guid.TryParseExact(token, "N", out _))
            return false;

        using var prepared = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(token!, "prepared"));
        using var worker = Process.Start(StartInfo(staged, WorkerArgument, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), token!));
        if (worker is null)
            return false;
        try
        {
            var ready = await WaitAsync(prepared, worker, TimeSpan.FromSeconds(25), cancellationToken).ConfigureAwait(false);
            if (!ready && !worker.HasExited)
            {
                worker.Kill();
                await worker.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            return ready;
        }
        catch (OperationCanceledException)
        {
            if (!worker.HasExited)
                worker.Kill();
            throw;
        }
    }

    public static async Task<bool> RunWorkerAsync(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[1], out var parentId) || !Guid.TryParseExact(args[2], "N", out _))
            return false;
        var token = args[2];
        var staged = Path.Combine(StageDirectory(token), GitHubUpdateService.PayloadName);
        if (!string.Equals(Environment.ProcessPath, staged, StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            using var parent = Process.GetProcessById(parentId);
            var target = parent.MainModule?.FileName;
            if (string.IsNullOrEmpty(target) || !string.Equals(Path.GetFileName(target),
                    GitHubUpdateService.PayloadName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(target, staged, StringComparison.OrdinalIgnoreCase))
                return false;

            using var prepared = EventWaitHandle.OpenExisting(EventName(token, "prepared"));
            prepared.Set();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await parent.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(token, "ready"));
            return await ReplaceAndVerifyAsync(staged, target, async () =>
            {
                using var launched = Process.Start(StartInfo(target, ReadyArgument, token,
                    Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if (launched is null)
                    return false;
                if (await WaitAsync(ready, launched, TimeSpan.FromSeconds(35), CancellationToken.None).ConfigureAwait(false))
                    return true;
                if (!launched.HasExited)
                {
                    launched.Kill();
                    await launched.WaitForExitAsync().ConfigureAwait(false);
                }
                return false;
            }, () =>
            {
                using var restart = Process.Start(StartInfo(target, ReadyArgument, token,
                    Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    internal static async Task<bool> ReplaceAndVerifyAsync(
        string staged, string target, Func<Task<bool>> verifyStartup, Action restartPrevious)
    {
        var stem = target + "." + Guid.NewGuid().ToString("N");
        var candidate = stem + ".pending";
        var backup = stem + ".previous";
        var replaced = false;
        var verified = false;
        try
        {
            // File.Replace requires the candidate and destination to be on the same volume.
            File.Copy(staged, candidate, overwrite: false);
            File.Replace(candidate, target, backup, ignoreMetadataErrors: false);
            replaced = true;
            verified = await verifyStartup().ConfigureAwait(false);
            return verified;
        }
        finally
        {
            DeleteIfPossible(candidate);
            if (verified)
                DeleteIfPossible(backup);
            else
            {
                // If restoration itself fails, the backup remains adjacent to the target.
                if (replaced)
                    File.Replace(backup, target, null, ignoreMetadataErrors: false);
                restartPrevious();
            }
        }
    }

    public static void NotifyReady(string[] args)
    {
        if (args.Length != 3 || args[0] != ReadyArgument || !Guid.TryParseExact(args[1], "N", out _) ||
            !int.TryParse(args[2], out var workerId))
            return;
        var token = args[1];
        try
        {
            using var ready = EventWaitHandle.OpenExisting(EventName(token, "ready"));
            ready.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // The updater may have already exited after rolling back.
        }
        _ = Task.Run(() => CleanStagingAsync(token, workerId));
    }

    private static async Task CleanStagingAsync(string token, int workerId)
    {
        var directory = StageDirectory(token);
        var staged = Path.Combine(directory, GitHubUpdateService.PayloadName);
        try
        {
            using var worker = Process.GetProcessById(workerId);
            if (string.Equals(worker.MainModule?.FileName, staged, StringComparison.OrdinalIgnoreCase))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                await worker.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            else
                return;
        }
        catch (ArgumentException) { } // Worker has already exited.
        catch (InvalidOperationException) { } // Worker exited while we inspected it.
        catch (Exception ex) when (ex is OperationCanceledException or System.ComponentModel.Win32Exception) { return; }
        try
        {
            if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0)
            {
                DeleteIfPossible(staged);
                Directory.Delete(directory, recursive: false);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string StageDirectory(string token) => Path.Combine(Path.GetTempPath(), TempPrefix + token);
    private static string EventName(string token, string purpose) => $"Local\\OnceScreen.Update.{token}.{purpose}";

    private static ProcessStartInfo StartInfo(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        return info;
    }

    private static async Task<bool> WaitAsync(EventWaitHandle signal, Process process, TimeSpan limit,
        CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < limit)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (signal.WaitOne(0))
                return true;
            if (process.HasExited)
                return false;
            await Task.Delay(75, cancellationToken).ConfigureAwait(false);
        }
        return false;
    }

    private static void DeleteIfPossible(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

