// SMAPI-NX runtime probe: checks what the mono-nx interpreter can do for SMAPI.
// Output: one line per check, flushed immediately (a crash keeps earlier lines).
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Collections.Generic;

static class Probe
{
    static StreamWriter log;
    static void W(string s) { Console.WriteLine(s); log?.WriteLine(s); log?.Flush(); }
    static void Check(string name, Func<string> f)
    {
        var sw = Stopwatch.StartNew();
        try { W($"OK   {name}: {f()} ({sw.ElapsedMilliseconds} ms)"); }
        catch (Exception e)
        {
            W($"FAIL {name}: ({sw.ElapsedMilliseconds} ms)");
            for (var x = e; x != null; x = x.InnerException)
                W($"     {x.GetType().FullName}: {x.Message.Split('\n')[0]}\n       at {string.Join("\n       at ", (x.StackTrace ?? "").Split('\n').Take(6).Select(l => l.Trim()))}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)] public static int Target(int x) => x * 2;
    static void Postfix(ref int __result) => __result += 1000;

    static int Main(string[] args)
    {
        string root = args.Length > 0 ? args[0] : "/switch/smapi-nx";
        try { log = new StreamWriter(Path.Combine(root, "probe-result.txt"), false); } catch { }
        W($"SMAPI-NX probe; runtime {RuntimeInformation.FrameworkDescription}; os {RuntimeInformation.OSDescription}; arch {RuntimeInformation.ProcessArchitecture}");
        W($"cwd {Environment.CurrentDirectory}; root {root}; 64bit {Environment.Is64BitProcess}; cpus {Environment.ProcessorCount}");

        Check("interp speed (int loop 10M)", () => { long s = 0; for (int i = 0; i < 10_000_000; i++) s += i ^ (i >> 3); return s.ToString(); });
        Check("alloc speed (1M objects)", () => { object o = null; for (int i = 0; i < 1_000_000; i++) o = new int[4]; return o.GetType().Name; });
        Check("DynamicMethod", () => {
            var dm = new DynamicMethod("add", typeof(int), new[] { typeof(int), typeof(int) });
            var il = dm.GetILGenerator(); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ret);
            return ((Func<int, int, int>)dm.CreateDelegate(typeof(Func<int, int, int>)))(2, 3).ToString();
        });
        Check("AssemblyBuilder", () => {
            var ab = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("dyn"), AssemblyBuilderAccess.Run);
            var tb = ab.DefineDynamicModule("dyn").DefineType("T", TypeAttributes.Public);
            return tb.CreateType().FullName;
        });
        Check("Cecil read self", () => Mono.Cecil.AssemblyDefinition.ReadAssembly(typeof(Probe).Assembly.Location).MainModule.Types.Count.ToString());

        string game = Path.Combine(root, "game");
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
            var p = Path.Combine(game, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(p) ? Assembly.LoadFrom(p) : null;
        };
        Assembly sdv = null;
        Check("load Stardew Valley.dll", () => { sdv = Assembly.LoadFrom(Path.Combine(game, "Stardew Valley.dll")); return sdv.FullName; });
        Check("Stardew types", () => sdv.GetTypes().Length.ToString());
        Check("Game1 static ctor fields", () => sdv.GetType("StardewValley.Game1").GetFields(BindingFlags.Static | BindingFlags.Public).Length.ToString());
        Check("MonoGame types", () => Assembly.LoadFrom(Path.Combine(game, "MonoGame.Framework.dll")).GetTypes().Length.ToString());
        Check("Cecil read Stardew", () => Mono.Cecil.AssemblyDefinition.ReadAssembly(Path.Combine(game, "Stardew Valley.dll")).MainModule.Types.Count.ToString());

        Check("Harmony postfix", () => {
            var h = new HarmonyLib.Harmony("smapi.nx.probe");
            h.Patch(typeof(Probe).GetMethod(nameof(Target)), postfix: new HarmonyLib.HarmonyMethod(typeof(Probe).GetMethod(nameof(Postfix), BindingFlags.NonPublic | BindingFlags.Static)));
            return $"Target(1) = {Target(1)} (expect 1002)";
        });
        Check("Harmony on game method", () => {
            var h = new HarmonyLib.Harmony("smapi.nx.probe2");
            var m = sdv.GetType("StardewValley.Utility").GetMethod("getSeasonNameFromNumber", BindingFlags.Public | BindingFlags.Static);
            h.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(Probe).GetMethod(nameof(SeasonPrefix), BindingFlags.NonPublic | BindingFlags.Static)));
            return (string)m.Invoke(null, new object[] { 0 }) + " (expect PATCHED)";
        });
        Check("Harmony instance method (already executed)", () => {
            var c = new Counter(); int before = c.Next();
            new HarmonyLib.Harmony("smapi.nx.probe3").Patch(typeof(Counter).GetMethod(nameof(Counter.Next)),
                prefix: new HarmonyLib.HarmonyMethod(typeof(Probe).GetMethod(nameof(CounterPrefix), BindingFlags.NonPublic | BindingFlags.Static)));
            return $"before {before}, after {c.Next()} (expect 1, -5)";
        });
        Check("Harmony transpiler", () => {
            new HarmonyLib.Harmony("smapi.nx.probe4").Patch(typeof(Probe).GetMethod(nameof(Constant)),
                transpiler: new HarmonyLib.HarmonyMethod(typeof(Probe).GetMethod(nameof(ConstTranspiler), BindingFlags.NonPublic | BindingFlags.Static)));
            return $"Constant() = {Constant()} (expect 99)";
        });
        Check("Harmony on method calling protected/private members", () => {
            var d = new ProtectedDerived();
            new HarmonyLib.Harmony("smapi.nx.probe5").Patch(typeof(ProtectedDerived).GetMethod(nameof(ProtectedDerived.Run)),
                postfix: new HarmonyLib.HarmonyMethod(typeof(Probe).GetMethod(nameof(RunPostfix), BindingFlags.NonPublic | BindingFlags.Static)));
            return $"Run() = {d.Run()} (expect 15)";
        });
        Check("Harmony transpiler with string literal (ldstr in replacement)", () => {
            new HarmonyLib.Harmony("smapi.nx.probe6").Patch(typeof(Probe).GetMethod(nameof(Text)),
                transpiler: new HarmonyLib.HarmonyMethod(typeof(Probe).GetMethod(nameof(StrTranspiler), BindingFlags.NonPublic | BindingFlags.Static)));
            return $"Text() = {Text()} (expect PATCHED-STR)";
        });
        Check("Harmony unpatch", () => {
            new HarmonyLib.Harmony("smapi.nx.probe").UnpatchAll("smapi.nx.probe");
            return $"Target(1) = {Target(1)} (expect 2)";
        });
        W("probe done");
        return 0;
    }
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Constant() => 7;
    static IEnumerable<HarmonyLib.CodeInstruction> ConstTranspiler(IEnumerable<HarmonyLib.CodeInstruction> ins)
    {
        foreach (var i in ins) { if (i.opcode == OpCodes.Ldc_I4_7) i.operand = null; yield return i.opcode == OpCodes.Ldc_I4_7 ? new HarmonyLib.CodeInstruction(OpCodes.Ldc_I4_S, (sbyte)99) : i; }
    }
    [MethodImpl(MethodImplOptions.NoInlining)] public static string Text() => "abc";
    static IEnumerable<HarmonyLib.CodeInstruction> StrTranspiler(IEnumerable<HarmonyLib.CodeInstruction> ins)
    {
        foreach (var i in ins) { if (i.opcode == OpCodes.Ldstr) i.operand = "PATCHED-STR"; yield return i; }
    }
    static void RunPostfix(ref int __result) => __result += 10;
    static bool CounterPrefix(ref int __result) { __result = -5; return false; }
    static bool SeasonPrefix(ref string __result) { __result = "PATCHED"; return false; }
}
public class Counter { int n; [MethodImpl(MethodImplOptions.NoInlining)] public virtual int Next() => ++n; }
public class ProtectedBase { protected virtual int Hidden() => 2; private int secret = 3; protected int Secret() => secret; }
public class ProtectedDerived : ProtectedBase { [MethodImpl(MethodImplOptions.NoInlining)] public int Run() => Hidden() + Secret(); }
