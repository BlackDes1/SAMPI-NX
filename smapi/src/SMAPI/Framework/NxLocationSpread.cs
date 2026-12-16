using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewValley;

namespace StardewModdingAPI.Framework;

/// <summary>
/// SMAPI-NX: the game updates every location each tick (GameLocation.updateEvenIfFarmerIsntHere, ~93 locations, ~3 ms
/// per tick on the console). Locations without a player are updated every Nth tick instead (staggered, so about 1/N of
/// them run per tick), with N times the elapsed time, so timers keep their pace. The current location and any location
/// with a farmer update every tick. N = 3, or the number in 'game/locspread'; the file 'game/no-locspread' turns it off.
/// </summary>
internal static class NxLocationSpread
{
    private static int N = 3;
    [ThreadStatic] private static int Depth;
    private static int CachedTick = -1;
    private static GameTime? Cached, CachedSource;

    public static void Install(IMonitor monitor)
    {
        try
        {
            string dir = AppContext.BaseDirectory;
            if (File.Exists(Path.Combine(dir, "no-locspread")) || File.Exists("/switch/smapi-nx/game/no-locspread"))
                return;
            foreach (string f in new[] { Path.Combine(dir, "locspread"), "/switch/smapi-nx/game/locspread" })
                if (File.Exists(f) && int.TryParse(File.ReadAllText(f).Trim(), out int n) && n >= 1 && n <= 8) { N = n; break; }
            if (N <= 1)
                return;

            var harmony = new Harmony("smapi-nx.locspread");
            var prefix = new HarmonyMethod(typeof(NxLocationSpread), nameof(Prefix)) { priority = Priority.First };
            var postfix = new HarmonyMethod(typeof(NxLocationSpread), nameof(Postfix)) { priority = Priority.Last };
            int patched = 0;
            foreach (Type t in typeof(GameLocation).Assembly.GetTypes())
            {
                if (!typeof(GameLocation).IsAssignableFrom(t))
                    continue;
                MethodInfo? m = t.GetMethod(nameof(GameLocation.updateEvenIfFarmerIsntHere), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, new[] { typeof(GameTime), typeof(bool) }, null);
                if (m == null || m.IsAbstract)
                    continue;
                harmony.Patch(m, prefix: prefix, postfix: postfix);
                patched++;
            }
            monitor.Log($"SMAPI-NX: locations without a player update every {N} ticks ({patched} methods).", LogLevel.Trace);
        }
        catch (Exception ex)
        {
            monitor.Log($"SMAPI-NX: location update spreading not installed: {ex.Message}", LogLevel.Warn);
        }
    }

    private static bool Prefix(GameLocation __instance, ref GameTime time, out bool __state)
    {
        __state = false;
        if (Depth > 0)
            return true; // base call from an override: already decided
        if (__instance == Game1.currentLocation || __instance.farmers.Count > 0 || !Context.IsWorldReady || Game1.IsMultiplayer)
        {
            Depth++;
            __state = true;
            return true;
        }
        int h = RuntimeHelpers.GetHashCode(__instance) & 0x7fffffff;
        if ((Game1.ticks + h) % N != 0)
            return false;
        Depth++;
        __state = true;
        if (CachedTick != Game1.ticks || !ReferenceEquals(CachedSource, time))
        {
            CachedTick = Game1.ticks;
            CachedSource = time;
            Cached = new GameTime(time.TotalGameTime, TimeSpan.FromTicks(time.ElapsedGameTime.Ticks * N), time.IsRunningSlowly);
        }
        time = Cached!;
        return true;
    }

    private static void Postfix(bool __state)
    {
        if (__state)
            Depth--;
    }
}
