using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework.Audio;

/// <summary>
/// Fixes for mods that cause frame hitches on the console.
/// Buff Framework: UpdateBuffs() invalidates and reloads its asset "aedenthorn.BuffFramework/dictionary" on every
/// in-game ten minutes and every warp. That reruns all Content Patcher edits on it (30-100 ms each time, every ~7 s).
/// Here the invalidation is allowed once per in-game day (the first request of the day); otherwise the cached asset
/// is used. Content Patcher still invalidates the asset itself when a condition of its edits changes.
/// The file 'game/no-modfixes' turns this off.
/// </summary>
static class ModFixes
{
    static readonly HashSet<string> OncePerDay = new(StringComparer.OrdinalIgnoreCase) { "aedenthorn.BuffFramework/dictionary" };
    static readonly Dictionary<string, string> lastAllowed = new(StringComparer.OrdinalIgnoreCase);
    static FieldInfo dayField, yearField;
    static PropertyInfo seasonProp;
    static int skipped;
    static bool installed;

    public static void Install()
    {
        foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            if (a.GetName().Name == "StardewModdingAPI") { Patch(a); return; }
        AppDomain.CurrentDomain.AssemblyLoad += (_, e) =>
        {
            if (e.LoadedAssembly.GetName().Name == "StardewModdingAPI")
                Patch(e.LoadedAssembly);
        };
    }

    static void Patch(Assembly smapi)
    {
        if (installed) return;
        installed = true;
        try { PatchCueSounds(); } catch (Exception e) { Boot.Log("mod fixes: cue sounds not patched: " + e.Message); }
        try
        {
            Type helper = smapi.GetType("StardewModdingAPI.Framework.ModHelpers.GameContentHelper");
            MethodInfo m = helper?.GetMethod("InvalidateCache", new[] { typeof(string) });
            if (m == null) { Boot.Log("mod fixes: GameContentHelper.InvalidateCache(string) not found"); return; }
            new Harmony("smapi-nx.modfixes").Patch(m, prefix: new HarmonyMethod(typeof(ModFixes), nameof(InvalidatePrefix)));
            Boot.Log("mod fixes: Buff Framework dictionary reload limited to once per in-game day");
        }
        catch (Exception e) { Boot.Log("mod fixes not installed: " + e.Message); }
    }

    static string Today()
    {
        try
        {
            if (dayField == null)
            {
                Type g = Type.GetType("StardewValley.Game1, Stardew Valley");
                dayField = g.GetField("dayOfMonth", BindingFlags.Public | BindingFlags.Static);
                yearField = g.GetField("year", BindingFlags.Public | BindingFlags.Static);
                seasonProp = g.GetProperty("currentSeason", BindingFlags.Public | BindingFlags.Static);
            }
            return $"{yearField?.GetValue(null)}-{seasonProp?.GetValue(null)}-{dayField?.GetValue(null)}";
        }
        catch { return null; }
    }

    static bool InvalidatePrefix(string key, ref bool __result)
    {
        if (key == null || !OncePerDay.Contains(key))
            return true;
        string today = Today();
        if (today == null || !lastAllowed.TryGetValue(key, out string last) || last != today)
        {
            if (today != null) lastAllowed[key] = today;
            return true;
        }
        __result = false;
        if (++skipped % 50 == 1)
            Boot.Log($"mod fixes: skipped reload of {key} ({skipped}x so far)");
        return false;
    }

    // ---- Data/AudioChanges: mods use one big file for several cues (Piano Valley: 25 MB per season, 3 cues each), and the
    // game loads it again for each: +4 s start time and +200 MB memory. Load each file once and share the sound.
    static readonly Dictionary<string, WeakReference<SoundEffect>> cueSounds = new();
    [ThreadStatic] static bool loadingCue;

    static void PatchCueSounds()
    {
        Type manager = Type.GetType("StardewValley.Audio.AudioCueModificationManager, Stardew Valley", true);
        var h = new Harmony("smapi-nx.cuesounds");
        h.Patch(AccessTools.Method(manager, "ApplyCueModification"), new HarmonyMethod(typeof(ModFixes), nameof(CuePrefix)), finalizer: new HarmonyMethod(typeof(ModFixes), nameof(CueFinalizer)));
        h.Patch(AccessTools.Method(typeof(SoundEffect), nameof(SoundEffect.FromStream), new[] { typeof(System.IO.Stream), typeof(bool) }),
            new HarmonyMethod(typeof(ModFixes), nameof(FromStreamPrefix)), new HarmonyMethod(typeof(ModFixes), nameof(FromStreamPostfix)));
    }

    static void CuePrefix() => loadingCue = true;
    static void CueFinalizer() => loadingCue = false;

    static bool FromStreamPrefix(System.IO.Stream stream, ref SoundEffect __result, out string __state)
    {
        __state = null;
        if (!loadingCue || stream is not System.IO.FileStream f) return true;
        __state = $"{f.Name}|{f.Length}";
        if (!cueSounds.TryGetValue(__state, out var known) || !known.TryGetTarget(out SoundEffect sound) || sound.IsDisposed) return true;
        __result = sound;
        __state = null;
        return false;
    }

    static void FromStreamPostfix(SoundEffect __result, string __state)
    {
        if (__state != null && __result != null) cueSounds[__state] = new WeakReference<SoundEffect>(__result);
    }
}
