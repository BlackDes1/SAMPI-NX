using System;
using System.IO;
using System.Linq;
using System.Reflection;

// Hardware stability test (file switch game/stresstest, content: the save folder it may use): after the save is loaded it warps through several maps, opens
// the game menu and sleeps (new day + save), two rounds. Every step is logged as "stress: ..." in smapi-nx-boot.txt.
static class StressTest
{
    const string Switch = "/switch/smapi-nx/game/stresstest";
    static readonly string[] Steps = { "warp Town", "menu", "close", "warp Mountain", "warp Beach", "warp BusStop", "warp Mine", "warp Farm 64 20", "warp FarmHouse", "sleep" };
    const int Rounds = 2, Gap = 600; // ticks between steps (~10 s)

    static bool active, done;
    static int step, wait = Gap, startDay = -1, busyChecks;
    static Type game1;
    static MethodInfo tryHandle;
    static PropertyInfo menuProp;

    public static void MaybeInstall(Action<string> log)
    {
        if (active || done || !File.Exists(Switch)) return;
        var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Stardew Valley");
        game1 = asm?.GetType("StardewValley.Game1");
        tryHandle = asm?.GetType("StardewValley.DebugCommands")?.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(m => m.Name == "TryHandle" && m.GetParameters().FirstOrDefault()?.ParameterType == typeof(string[]));
        menuProp = game1?.GetProperty("activeClickableMenu", BindingFlags.Public | BindingFlags.Static);
        if (tryHandle == null || menuProp == null) { log("stress: not started (DebugCommands.TryHandle or activeClickableMenu not found)"); done = true; return; }
        // it sleeps and saves: only on the save folder named in the file, never on whatever farm happens to be loaded
        string farm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "StardewModdingAPI")?.GetType("StardewModdingAPI.Constants")
            ?.GetProperty("SaveFolderName", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as string;
        string wanted = File.ReadAllText(Switch).Trim();
        if (wanted.Length == 0 || farm != wanted) { log($"stress: REFUSED, loaded '{farm}', the file allows '{wanted}'"); done = true; return; }
        active = true;
        startDay = Day();
        log($"stress: started, day {startDay}, {Rounds} rounds of {Steps.Length} steps");
    }

    static object G(string name) =>
        (object)game1.GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
        ?? game1.GetProperty(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null);

    static int Day() => Convert.ToInt32(G("dayOfMonth") ?? -1);

    /// <summary>End-of-day and other menus wait for a button press: press it for them (never during saving).</summary>
    static void Unblock(Action<string> log)
    {
        const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        object menu = menuProp.GetValue(null);
        if (menu == null)
        {
            object ev = G("CurrentEvent");
            if (ev != null && Convert.ToBoolean(G("eventUp") ?? false)) { ev.GetType().GetMethod("skipEvent", any)?.Invoke(ev, null); log("stress: skipped event"); busyChecks = 0; }
            return;
        }
        var t = menu.GetType();
        if (t.Name == "SaveGameMenu") return;
        if (t.Name == "ShippingMenu")
        {
            if (!Convert.ToBoolean(t.GetField("savedYet", any)?.GetValue(menu) ?? true)) return; // it saves in its own update
            t.GetMethod("okClicked", any, null, Type.EmptyTypes, null)?.Invoke(menu, null);
        }
        else t.GetMethod("exitThisMenu", any)?.Invoke(menu, new object[] { true });
        if (!Convert.ToBoolean(G("eventUp") ?? false)) game1.GetField("dialogueUp", BindingFlags.Public | BindingFlags.Static)?.SetValue(null, false); // else the next warp stays black; in events it would repeat the line
        log($"stress: closed {t.Name}");
        busyChecks = 0;
    }

    /// <summary>Called every update tick from Program.CountTick (main thread).</summary>
    public static void Tick(Action<string> log)
    {
        if (!active || --wait > 0) return;
        try
        {
            // only act in normal gameplay: no fade, no event, no dialogue/menu (except our own "close" step)
            string cmd = Steps[step % Steps.Length];
            bool busy = Convert.ToBoolean(G("eventUp") ?? false) || Convert.ToBoolean(G("fadeToBlack") ?? false)
                || Convert.ToInt32(G("gameMode") ?? 3) != 3 || (cmd != "close" && menuProp.GetValue(null) != null);
            if (busy) { wait = 60; if (++busyChecks >= 5) Unblock(log); return; }
            busyChecks = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string result;
            if (cmd == "menu")
            {
                var t = game1.Assembly.GetType("StardewValley.Menus.GameMenu");
                var ctor = t.GetConstructors().OrderBy(c => c.GetParameters().Length).First();
                menuProp.SetValue(null, ctor.Invoke(ctor.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray()));
                result = "opened GameMenu";
            }
            else if (cmd == "close") { menuProp.SetValue(null, null); result = "closed menu"; }
            else
            {
                var ps = tryHandle.GetParameters();
                var args = new object[ps.Length]; args[0] = cmd.Split(' ');
                for (int i = 1; i < ps.Length; i++) args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
                result = Convert.ToBoolean(tryHandle.Invoke(null, args)) ? "ok" : "UNKNOWN COMMAND";
            }
            object loc = G("currentLocation");
            string locName = loc?.GetType().GetProperty("NameOrUniqueName")?.GetValue(loc) as string;
            log($"stress: {step + 1}/{Steps.Length * Rounds} '{cmd}' {result} in {sw.ElapsedMilliseconds} ms (day {Day()}, at {locName})");
            step++;
            wait = cmd == "sleep" ? Gap * 3 : Gap; // the new day (and its save) needs longer
            if (step >= Steps.Length * Rounds) { active = false; done = true; log($"stress: done, day {startDay} -> {Day()}"); }
        }
        catch (Exception e)
        {
            log("stress: step failed: " + (e.InnerException ?? e));
            step++; wait = Gap;
        }
    }
}
