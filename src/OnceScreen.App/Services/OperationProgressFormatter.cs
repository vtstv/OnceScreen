// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Diagnostics;

namespace OnceScreen.App.Services;

internal static class OperationProgressFormatter
{
    public static string Format(int current, int total, long startTimestamp)
    {
        var loc = LocalizationService.Instance;
        if (total <= 0)
        {
            return loc["StatusWorking"];
        }

        var clamped = Math.Clamp(current, 0, total);
        var elapsed = Stopwatch.GetElapsedTime(startTimestamp);
        if (clamped >= 1 && clamped < total && elapsed.TotalSeconds >= 0.15)
        {
            var secondsLeft = elapsed.TotalSeconds / clamped * (total - clamped);
            var eta = FormatEta(secondsLeft);
            return loc.Format("ProgressPreparingEta", clamped, total, eta);
        }

        return loc.Format("PackPreparing", Math.Max(1, Math.Min(total, clamped)), total);
    }

    private static string FormatEta(double seconds)
    {
        var rounded = Math.Max(1, (int)Math.Ceiling(seconds));
        if (rounded < 60)
        {
            return $"{rounded} s";
        }

        var mins = rounded / 60;
        var secs = rounded % 60;
        return $"{mins} m {secs:D2} s";
    }
}
