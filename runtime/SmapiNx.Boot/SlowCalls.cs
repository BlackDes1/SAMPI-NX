using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;

/// <summary>
/// Diagnostics (file 'game/slowcalls', one "Assembly|Full.Type:Method" or "Assembly|Full.Type:*" per line): logs each call
/// that takes 50 ms or more ("ms:<n>" on a line of its own: n ms), with its first argument.
/// </summary>
static class SlowCalls
{
    [ThreadStatic] static int depth;
    static double limit = 50;

    public static void Install(string[] specs)
    {
        foreach (string s in specs.Where(s => s.StartsWith("ms:"))) limit = double.Parse(s[3..]);
        void Loaded(Assembly a)
        {
            string name = a.GetName().Name;
            foreach (string spec in specs.Where(s => s.StartsWith(name + "|")))
                try
                {
                    string[] p = spec[(name.Length + 1)..].Trim().Split(':');
                    foreach (MethodInfo m in a.GetType(p[0], true).GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if ((p[1] == "*" || m.Name == p[1]) && !m.IsAbstract && !m.ContainsGenericParameters)
                            new Harmony("smapi-nx.slowcalls").Patch(m, new HarmonyMethod(typeof(SlowCalls), nameof(Prefix)), finalizer: new HarmonyMethod(typeof(SlowCalls), nameof(Finalizer)));
                }
                catch (Exception e) { Boot.Log($"slowcalls: {spec}: {e.Message}"); }
        }
        AppDomain.CurrentDomain.AssemblyLoad += (_, e) => Loaded(e.LoadedAssembly);
        foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies()) Loaded(a);
    }

    static void Prefix(out long __state) { depth++; __state = Stopwatch.GetTimestamp(); }

    static void Finalizer(long __state, MethodBase __originalMethod, object[] __args)
    {
        depth--;
        double ms = Stopwatch.GetElapsedTime(__state).TotalMilliseconds;
        if (ms >= limit) Boot.Log($"slow: {new string(' ', depth * 2)}{__originalMethod.DeclaringType.Name}.{__originalMethod.Name}({(__args.Length > 0 ? __args[0] : "")}) {ms:0} ms");
    }
}
