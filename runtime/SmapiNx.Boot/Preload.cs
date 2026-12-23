using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using HarmonyLib;

/// <summary>
/// Loads assets while the save still loads that the game otherwise reads on the first visit to a place or during the first
/// night (10-250 ms each = visible stutters). On the game thread, since content loading isn't thread-safe.
/// The file 'game/no-preload' turns this off.
/// </summary>
static class Preload
{
    static readonly string[] Trees = { "tree1", "tree2", "tree3", "tree8", "mushroom_tree", "tree_palm" };
    static bool done;

    /// <summary>After the save is loaded and the mods had their SaveLoaded/DayStarted events (end of SMAPI's load stages).</summary>
    public static void Install()
    {
        void Loaded(Assembly a)
        {
            if (a.GetName().Name != "StardewModdingAPI") return;
            MethodInfo m = AccessTools.Method(a.GetType("StardewModdingAPI.Framework.SCore"), "OnLoadStageChanged");
            if (m == null) { Boot.Log("preload: SCore.OnLoadStageChanged not found"); return; }
            new Harmony("smapi-nx.preload").Patch(m, postfix: new HarmonyMethod(typeof(Preload), nameof(StagePostfix)));
        }
        AppDomain.CurrentDomain.AssemblyLoad += (_, e) => Loaded(e.LoadedAssembly);
        foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies()) Loaded(a);
    }

    static void StagePostfix(object[] __args)
    {
        if (__args[0]?.ToString() is "None" or "ReturningToTitle") done = false;
        if (done || __args[0]?.ToString() != "Loaded") return;
        done = true;
        var sw = Stopwatch.StartNew();
        int n = 0, failed = 0;
        void Try(Action load) { try { load(); n++; } catch { failed++; } } // not every place has events, not every tree a season
        try
        {
            Type game1 = AccessTools.TypeByName("StardewValley.Game1");
            object content = AccessTools.Field(game1, "content").GetValue(null);
            Type data = AccessTools.TypeByName("StardewValley.DataLoader");
            foreach (string name in new[] { "Mail", "SpecialOrders" })
                Try(() => AccessTools.Method(data, name).Invoke(null, new[] { content }));
            Try(() => AccessTools.Method(AccessTools.TypeByName("StardewValley.TerrainFeatures.Tree"), "GetWildTreeDataDictionary").Invoke(null, null));

            MethodInfo load = AccessTools.FirstMethod(AccessTools.TypeByName("StardewValley.LocalizedContentManager"), m => m.Name == "Load" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
            MethodInfo texture = load.MakeGenericMethod(typeof(Microsoft.Xna.Framework.Graphics.Texture2D)), strings = load.MakeGenericMethod(typeof(Dictionary<string, string>));
            string root = Path.Combine(AppContext.BaseDirectory, "Content");
            void Asset(MethodInfo type, string name)
            {
                if (File.Exists(Path.Combine(root, name.Replace('\\', '/') + ".xnb"))) Try(() => type.Invoke(content, new object[] { name }));
            }
            Asset(texture, "TileSheets\\critters");
            Asset(strings, "Strings\\SpecialOrderStrings");
            string season = AccessTools.Property(game1, "currentSeason")?.GetValue(null) as string ?? AccessTools.Field(game1, "currentSeason")?.GetValue(null) as string;
            foreach (string tree in Trees)
            {
                Asset(texture, $"TerrainFeatures\\{tree}_{season}");
                Asset(texture, $"TerrainFeatures\\{tree}");
            }
            foreach (string name in new[] { "TerrainFeatures\\grass", "Buildings\\Mailbox", "Buildings\\Shipping Bin", "Buildings\\houses_PaintMask" })
                Asset(texture, name);
            foreach (string name in new[] { "Gunther", "Marlon", "Bouncer" })
                Asset(strings, "Characters\\Dialogue\\" + name);
            foreach (object location in (IEnumerable)AccessTools.Property(game1, "locations").GetValue(null))
                Asset(strings, "Data\\Events\\" + AccessTools.Property(location.GetType(), "Name").GetValue(location));
        }
        catch (Exception e) { Boot.Log("preload failed: " + e); }
        Boot.Log($"preload: {n} assets in {sw.ElapsedMilliseconds} ms ({failed} failed)");
    }
}
