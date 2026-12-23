using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

/// <summary>
/// SpaceCore.GatherLocals reads the local variable names of every game method from the game's debug data at each start
/// (~5 s on the console). The result only depends on the two DLLs, so keep it in home/spacecore-locals.txt.
/// </summary>
static class SpaceCoreLocals
{
    const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly string CacheFile = Path.Combine(Environment.GetEnvironmentVariable("HOME") ?? ".", "spacecore-locals.txt");
    static FieldInfo locals, ambiguous;
    static string header;

    public static void Install() => AppDomain.CurrentDomain.AssemblyLoad += (_, e) =>
    {
        if (e.LoadedAssembly.GetName().Name != "SpaceCore" || header != null) return;
        try
        {
            Type t = e.LoadedAssembly.GetType("SpaceCore.SpaceCore");
            MethodInfo gather = t?.GetMethod("GatherLocals", Static | BindingFlags.Instance);
            locals = t?.GetField("locals", Static);
            ambiguous = t?.GetField("ambiguousMethods", Static);
            if (gather == null || ambiguous?.FieldType != typeof(HashSet<string>) || locals?.FieldType != typeof(Dictionary<string, Dictionary<string, List<int>>>))
            { Boot.Log("SpaceCore locals cache: this version works differently, not used"); return; }
            Assembly game = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "Stardew Valley");
            header = $"1 {game.ManifestModule.ModuleVersionId} {e.LoadedAssembly.ManifestModule.ModuleVersionId}";
            new Harmony("smapi-nx.spacecorelocals").Patch(gather, new HarmonyMethod(typeof(SpaceCoreLocals), nameof(Prefix)), new HarmonyMethod(typeof(SpaceCoreLocals), nameof(Postfix)));
        }
        catch (Exception ex) { Boot.Log("SpaceCore locals cache not installed: " + ex.Message); }
    };

    static bool Prefix(out bool __state)
    {
        __state = false;
        try
        {
            if (File.Exists(CacheFile))
            {
                string[] lines = File.ReadAllLines(CacheFile);
                if (lines[0] == header && lines[^1] == "end") // else: other version or cut off
                {
                    var (map, amb) = Parse(lines);
                    locals.SetValue(null, map);
                    ambiguous.SetValue(null, amb);
                    Boot.Log($"SpaceCore: local variables of {map.Count} methods from the cache");
                    return false;
                }
            }
        }
        catch (Exception e) { Boot.Log("SpaceCore locals cache not read: " + e.Message); }
        return __state = true;
    }

    static void Postfix(bool __state)
    {
        if (!__state) return;
        try
        {
            var map = (Dictionary<string, Dictionary<string, List<int>>>)locals.GetValue(null);
            File.WriteAllLines(CacheFile, Format(map, (HashSet<string>)ambiguous.GetValue(null)));
            Boot.Log($"SpaceCore: local variables of {map.Count} methods cached for the next start");
        }
        catch (Exception e) { Boot.Log("SpaceCore locals cache not written: " + e.Message); }
    }

    // method \t name \t 1,2 \t name \t 3 ...;  "?method" = ambiguous
    static IEnumerable<string> Format(Dictionary<string, Dictionary<string, List<int>>> map, HashSet<string> amb) =>
        new[] { header }.Concat(amb.Select(a => "?" + a))
            .Concat(map.Select(m => m.Key + string.Concat(m.Value.Select(v => $"\t{v.Key}\t{string.Join(',', v.Value)}"))))
            .Append("end");

    static (Dictionary<string, Dictionary<string, List<int>>>, HashSet<string>) Parse(string[] lines)
    {
        var map = new Dictionary<string, Dictionary<string, List<int>>>(lines.Length);
        var amb = new HashSet<string>();
        for (int i = 1; i < lines.Length - 1; i++)
        {
            if (lines[i][0] == '?') { amb.Add(lines[i][1..]); continue; }
            string[] p = lines[i].Split('\t');
            var vars = new Dictionary<string, List<int>>(p.Length / 2);
            for (int k = 1; k < p.Length; k += 2) vars[p[k]] = p[k + 1].Split(',').Select(int.Parse).ToList();
            map[p[0]] = vars;
        }
        return (map, amb);
    }
}
