using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;

/// <summary>
/// Diagnostics (file 'game/sectiontimer'): inclusive time per frame in large game draw/update methods, on the main
/// thread, reported every 10 s as "sections:" in the boot log. Methods that don't exist are skipped.
/// </summary>
static class SectionTimer
{
    static readonly string[] Specs =
    {
        "StardewValley.Game1:_draw", "StardewValley.Game1:_update",
        "StardewValley.Game1:DrawWorld", "StardewValley.Game1:drawHUD", "StardewValley.Game1:drawOverlays",
        "StardewValley.Game1:DrawLighting", "StardewValley.Game1:drawWeather", "StardewValley.Game1:DrawCharacters",
        "StardewValley.Game1:DrawFarmBuildings", "StardewValley.Game1:DrawLightmapOnScreen", "StardewValley.Game1:DrawAfterMap",
        "StardewValley.Game1:DrawOnScreenMenus", "StardewValley.Game1:DrawHudAndMenus", "StardewValley.Game1:drawMouseCursor",
        "StardewValley.GameLocation:draw", "StardewValley.GameLocation:drawBackground", "StardewValley.GameLocation:drawFloorDecorations",
        "StardewValley.GameLocation:drawAboveFrontLayer", "StardewValley.GameLocation:drawAboveAlwaysFrontLayer", "StardewValley.GameLocation:drawWater",
        "StardewValley.GameLocation:drawLightGlows", "StardewValley.GameLocation:drawOverlays", "StardewValley.Farm:draw",
        "StardewValley.Farmer:draw", "StardewValley.Menus.Toolbar:draw", "StardewValley.Menus.DayTimeMoneyBox:draw",
        "xTile.Layers.Layer:Draw", "xTile.Display.IDisplayDevice:DrawTile",
        "StardewValley.Game1:UpdateLocations", "StardewValley.Game1:UpdateCharacters", "StardewValley.Game1:UpdateOther",
        "StardewValley.Game1:UpdateControlInput", "StardewValley.Game1:updateMusic", "StardewValley.Game1:UpdateGameClock",
        "StardewValley.GameLocation:UpdateWhenCurrentLocation", "StardewValley.GameLocation:updateEvenIfFarmerIsntHere",
        "StardewValley.GameLocation:updateEvenIfFarmerIsntHere", "StardewValley.Farmer:Update", "StardewValley.Farmer:UpdateItemStow",
        "StardewModdingAPI.Framework.SCore:OnPlayerInstanceUpdating", "StardewModdingAPI.Framework.SGame:Update", "StardewModdingAPI.Framework.SGame:Draw",
        "StardewModdingAPI.Framework.WatcherCore:Update", "StardewModdingAPI.Framework.SnapshotDiff`1:Update",
        "StardewModdingAPI.Framework.SModHooks:OnRendering", "StardewModdingAPI.Framework.SModHooks:OnRendered",
        "StardewValley.Character:DrawShadow", "StardewValley.Background:draw", "StardewValley.Event:draw",
        "StardewValley.Farm:drawBackground", "StardewValley.Farm:drawFloorDecorations", "StardewValley.Farm:drawAboveAlwaysFrontLayer",
        "StardewValley.Farm:drawAboveFrontLayer", "StardewValley.Farm:UpdateWhenCurrentLocation", "StardewValley.Farm:updateEvenIfFarmerIsntHere",
        "StardewValley.TerrainFeatures.Grass:draw", "StardewValley.TerrainFeatures.Tree:draw", "StardewValley.Object:draw",
        "StardewValley.TerrainFeatures.Grass:tickUpdate", "StardewValley.TerrainFeatures.Tree:tickUpdate",
        "StardewValley.Game1:_UpdateLocation", "StardewValley.Utility:ForEachLocation", "StardewValley.Locations.MineShaft:UpdateMines",
        "StardewValley.Game1:drawWeather", "StardewValley.Game1:DrawSplitScreenWindow",
    };

    static readonly Dictionary<MethodBase, int> index = new();
    static string[] names = Array.Empty<string>();
    static long[] ticks = Array.Empty<long>();
    static int[] calls = Array.Empty<int>();
    static int frames, mainThread;
    static long lastReport;

    public static void Install()
    {
        var h = new Harmony("smapi-nx.sectiontimer");
        var pre = new HarmonyMethod(typeof(SectionTimer), nameof(Prefix)) { priority = Priority.First };
        var post = new HarmonyMethod(typeof(SectionTimer), nameof(Postfix)) { priority = Priority.Last };
        var list = new List<string>();
        var done = new HashSet<string>();
        foreach (string spec in Specs)
        {
            if (!done.Add(spec)) continue;
            int c = spec.LastIndexOf(':');
            Type t = AccessTools.TypeByName(spec[..c]);
            if (t == null) continue;
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (m.Name != spec[(c + 1)..] || m.IsAbstract || m.ContainsGenericParameters) continue;
                try
                {
                    lock (index) { index[m] = list.Count; list.Add(t.Name + "." + m.Name + (list.Contains(t.Name + "." + m.Name) ? "#" + list.Count : "")); names = list.ToArray(); ticks = new long[names.Length]; calls = new int[names.Length]; }
                    h.Patch(m, prefix: pre, postfix: post);
                }
                catch (Exception e) { Boot.Log($"sectiontimer: {spec} not patched: {e.Message}"); }
            }
        }
        Boot.Log($"sectiontimer: {list.Count} methods timed");
    }

    static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();

    static void Postfix(long __state, MethodBase __originalMethod)
    {
        int tid = Environment.CurrentManagedThreadId;
        if (mainThread == 0) mainThread = tid;
        if (tid != mainThread || __originalMethod == null || !index.TryGetValue(__originalMethod, out int i)) return;
        long now = Stopwatch.GetTimestamp();
        ticks[i] += now - __state;
        calls[i]++;
        if (names[i] == "Game1._draw")
        {
            frames++;
            if (lastReport == 0) lastReport = now;
            if (now - lastReport > Stopwatch.Frequency * 10) Report(now);
        }
    }

    static void Report(long now)
    {
        var sb = new System.Text.StringBuilder($"sections ({frames} frames, ms/frame inclusive, calls/frame):");
        var order = new List<int>();
        for (int i = 0; i < names.Length; i++) if (calls[i] > 0) order.Add(i);
        order.Sort((a, b) => ticks[b].CompareTo(ticks[a]));
        foreach (int i in order)
            sb.Append($" {names[i]} {ticks[i] * 1000.0 / Stopwatch.Frequency / Math.Max(1, frames):0.00} ({(double)calls[i] / Math.Max(1, frames):0.#});");
        Boot.Log(sb.ToString());
        Array.Clear(ticks); Array.Clear(calls); frames = 0; lastReport = now;
    }
}
