using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Xml;
using System.Xml.Serialization;
using HarmonyLib;

static class Boot { public static void Log(string s) => Console.WriteLine(s); }

public static class Program
{
    static int Main(string[] a)
    {
        string game = a[0], cache = a[1], save = a[2];
        AssemblyLoadContext.Default.Resolving += (c, n) =>
        {
            foreach (string d in new[] { game, Path.Combine(game, "smapi-internal") })
                if (File.Exists(Path.Combine(d, n.Name + ".dll"))) return c.LoadFromAssemblyPath(Path.Combine(d, n.Name + ".dll"));
            return null;
        };
        Assembly sdv = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(game, "Stardew Valley.dll"));
        Type saveGame = sdv.GetType("StardewValley.SaveGame"), farmer = sdv.GetType("StardewValley.Farmer");
        // needs a running game (Game1.content)
        new Harmony("stub").Patch(AccessTools.Method(sdv.GetType("StardewValley.BellsAndWhistles.PlayerStatusList"), "AddSpriteDefinition"), prefix: new HarmonyMethod(typeof(Program), nameof(Skip)));
        int bad = TestTypes(cache);
        foreach ((Type t, string file) in new[] { (farmer, "SaveGameInfo"), (saveGame, Path.GetFileName(save)) })
        {
            var plain = new XmlSerializer(t);
            string want = null;
            try { want = RoundTrip(plain, Path.Combine(save, file)); } catch (Exception e) { Console.WriteLine("no round trip on the PC: " + e.GetBaseException().Message + e.GetBaseException().StackTrace.Split('\n')[0]); }
            var h = new Harmony("test"); XmlCache.Install(h, cache);
            foreach (string f in Directory.Exists(cache) ? Directory.GetFiles(cache, $"SmapiNxXml_{t.Name}_*") : Array.Empty<string>()) File.Delete(f);
            for (int i = 0; i < 2; i++) // generated, then from the file; new Type[0] keeps XmlSerializer's own cache out
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var cached = new XmlSerializer(t, new Type[0]);
                if (want == null) continue;
                string got = RoundTrip(cached, Path.Combine(save, file));
                bool ok = got == want; if (!ok) bad++;
                Console.WriteLine($"{t.Name} run {i + 1}: {(ok ? "identical" : "DIFFERENT")} ({got.Length} chars, {sw.ElapsedMilliseconds} ms)");
            }
            h.UnpatchAll("test");
        }
        Console.WriteLine($"{Prepare(cache)} cached methods compile");
        return bad;
    }

    public class Base { public int A = 1; public string S = "x"; }
    public class Child : Base { public double D = 2.5; public DayOfWeek Day = DayOfWeek.Friday; [XmlAttribute] public string Attr = "at"; }
    public class Root { public System.Collections.Generic.List<Base> Items = new() { new Base(), new Child(), null }; public int[] Numbers = { 1, 2 }; public Child One { get; set; } = new(); [XmlElement("e")] public string[] Many = { "a", "b" }; public int? Maybe = 3; }

    /// <summary>Full round trip with cached code (the game's own types need a running game to be created).</summary>
    static int TestTypes(string cache)
    {
        var plain = new XmlSerializer(typeof(Root), new[] { typeof(Child) });
        string input = Text(plain, new Root()), want = Text(plain, plain.Deserialize(new StringReader(input)));
        var h = new Harmony("test0"); XmlCache.Install(h, cache);
        if (Directory.Exists(cache)) foreach (string f in Directory.GetFiles(cache)) File.Delete(f);
        int bad = 0;
        for (int i = 0; i < 2; i++)
        {
            var s = new XmlSerializer(typeof(Root), new[] { typeof(Child) });
            string got = Text(s, s.Deserialize(new StringReader(input)));
            Console.WriteLine($"own types run {i + 1}: {(got == want ? "identical" : "DIFFERENT")} ({got.Length} chars)");
            if (got != want) bad++;
        }
        h.UnpatchAll("test0");
        if (Directory.GetFiles(cache, "*.dll").Length != 1) { Console.WriteLine("BAD: cache not written once"); bad++; }
        return bad;
    }

    static string Text(XmlSerializer s, object o) { var w = new StringWriter(); s.Serialize(w, o); return w.ToString(); }

    static bool Skip() => false;

    /// <summary>Compile every method of the cached code: all its references must resolve.</summary>
    static int Prepare(string cache)
    {
        int n = 0;
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            if (asm.GetName().Name.StartsWith("SmapiNxXml_"))
                foreach (Type t in asm.GetTypes())
                    foreach (MethodInfo m in t.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                        if (!m.IsAbstract) { System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(m.MethodHandle); n++; }
        return n;
    }

    static string RoundTrip(XmlSerializer s, string path)
    {
        object o; using (var f = File.OpenRead(path)) o = s.Deserialize(f);
        var w = new StringWriter(); using (var x = XmlWriter.Create(w)) s.Serialize(x, o);
        return w.ToString();
    }
}
