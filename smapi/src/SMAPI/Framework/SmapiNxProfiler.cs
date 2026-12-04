using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace StardewModdingAPI.Framework;

/// <summary>SMAPI-NX: lightweight profiler for mod event handlers (enabled with SMAPI_NX_PROFILE=1). Reports the
/// biggest consumers every 10 seconds to the console/log.</summary>
internal static class SmapiNxProfiler
{
    public static readonly bool Enabled = Environment.GetEnvironmentVariable("SMAPI_NX_PROFILE") == "1";

    private static readonly Dictionary<string, (long Ticks, int Calls)> Entries = new();
    private static readonly object Sync = new();
    private static Timer? ReportTimer;

    public static long Start() => Enabled ? Stopwatch.GetTimestamp() : 0;

    public static void Stop(long start, string eventName, IModMetadata mod)
    {
        if (!Enabled)
            return;
        long elapsed = Stopwatch.GetTimestamp() - start;
        Section(start, $"{mod.DisplayName} :: {eventName}");
    }

    /// <summary>Record elapsed time for an arbitrary named section.</summary>
    public static void Section(long start, string key)
    {
        if (!Enabled)
            return;
        long elapsed = Stopwatch.GetTimestamp() - start;
        lock (Sync)
        {
            Entries.TryGetValue(key, out var entry);
            Entries[key] = (entry.Ticks + elapsed, entry.Calls + 1);
            ReportTimer ??= new Timer(_ => Report(), null, 10000, 10000);
        }
    }

    private static void Report()
    {
        List<KeyValuePair<string, (long Ticks, int Calls)>> top;
        lock (Sync)
        {
            top = Entries.OrderByDescending(p => p.Value.Ticks).Take(22).ToList();
            Entries.Clear();
        }
        Console.WriteLine($"[SMAPI-NX profile] sections + mod events, last 10 s");
        foreach (var (key, value) in top)
            Console.WriteLine($"[SMAPI-NX profile]   {value.Ticks * 1000.0 / Stopwatch.Frequency / 10,7:0.0} ms/s {value.Calls / 10.0,7:0.0} calls/s  {key}");
    }
}
