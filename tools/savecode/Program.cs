// Makes on the PC what the console would otherwise only save during its first start (SMAPI-NX builder), so that one build
// compiles everything: the game's save serializers and the mods that SMAPI rewrites.
// Usage: savecode <game folder> <mods folder> <...\home\smapi-nx-aot>
// The console looks the files up by a hash of what the code depends on (XmlCache), so a wrong guess here is never used:
// the console then generates that serializer itself.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Xml.Serialization;
using HarmonyLib;

static class Boot { public static void Log(string s) => Console.WriteLine("  " + s); }

/// <summary>Stand-in for SMAPI's interfaces: every call does nothing and returns the default value.</summary>
public class Dummy : DispatchProxy
{
    protected override object Invoke(MethodInfo m, object[] args) => m.ReturnType.IsValueType && m.ReturnType != typeof(void) ? Activator.CreateInstance(m.ReturnType) : null;
}

public static class Program
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    static Dictionary<string, string> files;

    public static int Main(string[] a)
    {
        string game = Path.GetFullPath(a[0]), mods = Path.GetFullPath(a[1]);
        files = new(StringComparer.OrdinalIgnoreCase);
        var dirs = new List<string> { game, Path.Combine(game, "smapi-internal") };
        var modFiles = Directory.Exists(mods) ? Directory.GetFiles(mods, "*.dll", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(mods, f).Split(Path.DirectorySeparatorChar).Any(d => d.StartsWith('.'))).ToArray() : Array.Empty<string>(); // ".mod" = off
        foreach (string f in dirs.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.dll")).Concat(modFiles))
            files.TryAdd(Path.GetFileNameWithoutExtension(f), f);
        AssemblyLoadContext.Default.Resolving += (c, n) => files.TryGetValue(n.Name, out string f) ? c.LoadFromAssemblyPath(f) : null;
        if (a.Length > 3) return RewriteMods(mods, Path.GetFullPath(a[2]));
        // in its own process: SMAPI's loader skips mods that are already loaded
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false };
        foreach (string arg in a.Append("rewrite")) start.ArgumentList.Add(arg);
        start.Environment["SMAPI_NX"] = "1";
        start.Environment["HOME"] = Path.GetDirectoryName(Path.GetFullPath(a[2]));
        int rewrite;
        using (var p = System.Diagnostics.Process.Start(start)) { p.WaitForExit(); rewrite = p.ExitCode; }

        Assembly sdv = Load("Stardew Valley");
        Type T(string name) => sdv.GetType(name, true);
        Type ser = typeof(XmlSerializer);
        PropertyInfo mode = ser.GetProperty("Mode", BindingFlags.NonPublic | BindingFlags.Static);
        FieldInfo mapping = ser.GetField("_mapping", BindingFlags.NonPublic | BindingFlags.Instance);
        object normal = mode.GetValue(null);
        mode.SetValue(null, Enum.Parse(mode.PropertyType, "ReflectionOnly")); // no code while the game's classes set themselves up

        // a class can keep the game's own serializer from before SpaceCore replaces it
        var original = (XmlTypeMapping)mapping.GetValue(T("StardewValley.SaveGame").GetField("descriptionElementSerializer").GetValue(null));
        Func<Type, XmlSerializer> spaceCore = null;
        if (files.ContainsKey("SpaceCore"))
            try { spaceCore = SetUpSpaceCore(modFiles); }
            catch (Exception e) { Console.WriteLine("  SpaceCore's save fields not found (the console makes this code itself): " + e.GetBaseException().Message); }

        Type saveGame = T("StardewValley.SaveGame");
        var todo = new List<XmlTypeMapping>();
        foreach (string f in new[] { "serializer", "farmerSerializer", "descriptionElementSerializer" })
            todo.Add((XmlTypeMapping)mapping.GetValue(saveGame.GetField(f).GetValue(null)));
        if (!todo.Contains(original)) todo.Add(original);
        var seen = new HashSet<Type> { saveGame, T("StardewValley.Farmer"), T("StardewValley.GameLocation"), T("StardewValley.Quests.DescriptionElement") };
        var types = new Queue<Type>(new[] { T("StardewValley.StartupPreferences"), T("StardewValley.Options"), typeof(long), typeof(string) });
        // keys and values of the dictionaries in the save have their own serializers
        void Find(XmlTypeMapping m) { foreach (Type t in ScopeTypes(m)) DictionaryTypes(t, types); }
        todo.ToList().ForEach(Find);
        while (types.TryDequeue(out Type t))
        {
            if (!seen.Add(t)) continue;
            try
            {
                XmlTypeMapping m = new XmlReflectionImporter().ImportTypeMapping(t);
                Find(m);
                // the game makes the simple ones before the mods start; the others come from SpaceCore, which adds the mods' types
                bool early = t.IsPrimitive || t == typeof(string) || t.Name is "StartupPreferences" or "Options";
                if (early || spaceCore == null) todo.Add(m);
                if (spaceCore != null && t.Name is not ("StartupPreferences" or "Options")) todo.Add((XmlTypeMapping)mapping.GetValue(spaceCore(t)));
            }
            catch (Exception e) { Console.WriteLine($"  {t}: {e.GetBaseException().Message}"); }
        }

        mode.SetValue(null, normal);
        Directory.CreateDirectory(a[2]);
        XmlCache.Install(new Harmony("savecode"), Path.GetFullPath(a[2]));
        foreach (XmlTypeMapping m in todo)
            new XmlSerializer(m);
        int made = Directory.GetFiles(a[2], "SmapiNxXml2_*.dll").Length;
        Console.WriteLine($"  {made} save serializers for {todo.Count} types");
        return made >= todo.Count ? rewrite : 2;
    }

    /// <summary>Run every mod through SMAPI's own loader, which saves the ones it has to change (SmapiNxAot.SaveRewritten).</summary>
    static int RewriteMods(string mods, string output)
    {
        Directory.CreateDirectory(output);
        foreach (string f in Directory.GetFiles(output, "*.dll").Where(f => !Path.GetFileName(f).StartsWith("SmapiNxXml")))
            File.Delete(f); // from older versions of the mods
        Assembly smapi = Load("StardewModdingAPI");
        Type loaderType = smapi.GetType("StardewModdingAPI.Framework.ModLoading.AssemblyLoader", true);
        object platform = AccessTools.Property(smapi.GetType("StardewModdingAPI.Constants", true), "Platform")?.GetValue(null)
            ?? AccessTools.Field(smapi.GetType("StardewModdingAPI.Constants", true), "Platform").GetValue(null);
        object loader = Activator.CreateInstance(loaderType, platform, Proxy(smapi, "StardewModdingAPI.IMonitor"), false, true, false);
        object mod = Proxy(smapi, "StardewModdingAPI.Framework.IModMetadata");
        MethodInfo load = AccessTools.Method(loaderType, "Load");
        var todo = new List<string>();
        foreach (string manifest in Directory.Exists(mods) ? Directory.GetFiles(mods, "manifest.json", SearchOption.AllDirectories) : Array.Empty<string>())
        {
            var entry = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(manifest), "\"EntryDll\"\\s*:\\s*\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            string dll = entry.Success ? Path.Combine(Path.GetDirectoryName(manifest), entry.Groups[1].Value) : null;
            if (dll == null || !File.Exists(dll) || Path.GetRelativePath(mods, dll).Split(Path.DirectorySeparatorChar).Any(d => d.StartsWith('.'))) continue;
            todo.Add(dll);
        }
        // a mod can need another one to be loaded first: try the failed ones again as long as that helps
        var errors = new List<string>();
        for (int before = int.MaxValue; todo.Count > 0 && todo.Count < before;)
        {
            before = todo.Count;
            errors.Clear();
            todo.RemoveAll(dll =>
            {
                try { load.Invoke(loader, new object[] { mod, new FileInfo(dll), true }); return true; }
                catch (Exception e) { errors.Add($"  {Path.GetFileName(dll)}: {e.GetBaseException().Message}"); return false; }
            });
        }
        errors.ForEach(Console.WriteLine);
        string[] made = Directory.GetFiles(output, "*.dll").Select(Path.GetFileNameWithoutExtension).Where(n => !n.StartsWith("SmapiNxXml")).ToArray();
        Console.WriteLine($"  {made.Length} mods rewritten by SMAPI" + (made.Length > 0 ? ": " + string.Join(", ", made) : ""));
        return todo.Count == 0 ? 0 : 3;
    }

    static object Proxy(Assembly smapi, string name) => typeof(DispatchProxy).GetMethod("Create", 2, Type.EmptyTypes).MakeGenericMethod(smapi.GetType(name, true), typeof(Dummy)).Invoke(null, null);

    static Assembly Load(string name) => AssemblyLoadContext.Default.LoadFromAssemblyPath(files[name]);

    static IEnumerable<Type> ScopeTypes(object xmlMapping)
    {
        object scope = XmlCache.Get(xmlMapping, "Scope");
        return ((IDictionary)XmlCache.Get(scope, "_typeDescs")).Keys.Cast<Type>().ToList();
    }

    static readonly HashSet<Type> walked = new();
    static void DictionaryTypes(Type t, Queue<Type> found)
    {
        if (!walked.Add(t)) return; // NetField<T, TSelf> refers to itself
        for (Type x = t; x != null; x = x.BaseType)
            if (x.IsGenericType)
                foreach (Type arg in x.GetGenericArguments())
                {
                    if (arg.IsGenericType) DictionaryTypes(arg, found);
                    if (x.Name == "SerializableDictionary`2" && !arg.IsGenericParameter) found.Enqueue(arg);
                }
    }

    /// <summary>Mods add fields and types to the save through SpaceCore's API when the game starts. Read those calls from
    /// their code, register the same here and let SpaceCore set up the serializers.</summary>
    static Func<Type, XmlSerializer> SetUpSpaceCore(string[] modFiles)
    {
        Assembly core = Load("SpaceCore");
        Type main = core.GetType("SpaceCore.SpaceCore", true), info = core.GetType("SpaceCore.Framework.CustomPropertyInfo", true);
        var properties = (IDictionary)AccessTools.Field(main, "CustomProperties").GetValue(null);
        var modTypes = (IList)(AccessTools.Field(main, "ModTypes")?.GetValue(null) ?? AccessTools.Property(main, "ModTypes").GetValue(null));
        byte[] call = System.Text.Encoding.UTF8.GetBytes("RegisterSerializerType"), call2 = System.Text.Encoding.UTF8.GetBytes("RegisterCustomProperty");
        foreach (string f in modFiles)
        {
            byte[] bytes = File.ReadAllBytes(f);
            if (bytes.AsSpan().IndexOf(call) < 0 && bytes.AsSpan().IndexOf(call2) < 0) continue;
            Type[] all;
            try { all = AssemblyLoadContext.Default.LoadFromAssemblyPath(f).GetTypes(); }
            catch (ReflectionTypeLoadException e) { all = e.Types.Where(t => t != null).ToArray(); }
            catch { continue; }
            foreach (MethodInfo m in all.Where(t => !t.ContainsGenericParameters).SelectMany(t => t.GetMethods(All)).Where(m => !m.IsAbstract && !m.ContainsGenericParameters))
                Scan(m, info, properties, modTypes);
        }
        var h = new Harmony("savecode.spacecore");
        Type model = AccessTools.TypeByName("System.Xml.Serialization.StructModel"), patcher = core.GetType("SpaceCore.Patches.SerializationPatcher", true);
        h.Patch(AccessTools.Method(model, "GetMemberInfos"), postfix: new HarmonyMethod(AccessTools.Method(patcher, "After_GetMemberInfos")));
        h.Patch(AccessTools.Method(model, "GetPropertyModel"), postfix: new HarmonyMethod(AccessTools.Method(patcher, "After_GetPropertyModel")));

        Assembly smapi = Load("StardewModdingAPI");
        Type log = core.GetType("SpaceShared.Log", true);
        object monitor = Proxy(smapi, "StardewModdingAPI.IMonitor");
        if (AccessTools.Field(log, "Monitor") is FieldInfo lf) lf.SetValue(null, monitor); else AccessTools.Property(log, "Monitor").SetValue(null, monitor);
        Type manager = core.GetType("SpaceCore.Framework.SerializerManager", true);
        object sm = Activator.CreateInstance(manager, All, null, new[] { Proxy(smapi, "StardewModdingAPI.IModRegistry") }, null);
        AccessTools.Method(manager, "InitializeSerializers").Invoke(sm, null);
        Console.WriteLine($"  SpaceCore: {properties.Values.Cast<IDictionary>().Sum(d => d.Count)} extra save fields, {modTypes.Count} mod types");
        MethodInfo initialize = AccessTools.Method(manager, "InitializeSerializer");
        return t => (XmlSerializer)initialize.Invoke(sm, new object[] { t, null });
    }

    static void Scan(MethodInfo method, Type info, IDictionary properties, IList modTypes)
    {
        List<KeyValuePair<OpCode, object>> code;
        try { code = PatchProcessor.ReadMethodBody(method).ToList(); } catch { return; }
        if (!code.Any(c => c.Value is MethodInfo { Name: "RegisterSerializerType" or "RegisterCustomProperty" })) return;
        var stack = new List<object>(); // constants pushed one after another; anything else starts over
        foreach ((OpCode op, object value) in code)
        {
            if (op == OpCodes.Ldtoken || op == OpCodes.Ldstr || op == OpCodes.Ldnull) { stack.Add(value); continue; }
            if (value is MethodInfo c)
            {
                if (c.Name == "GetTypeFromHandle") continue;
                if (c.DeclaringType.Name == "AccessTools" && c.Name == "Method" && stack.Count >= 4 && stack[^4] is Type owner && stack[^3] is string name)
                {
                    stack.RemoveRange(stack.Count - 4, 4);
                    stack.Add(AccessTools.Method(owner, name));
                    continue;
                }
                if (c.Name == "RegisterCustomProperty" && stack.Count >= 5 && stack[^5] is Type declaring && stack[^4] is string field && stack[^3] is Type type && stack[^2] is MethodInfo getter)
                {
                    if (!properties.Contains(declaring)) properties.Add(declaring, Activator.CreateInstance(properties.GetType().GetGenericArguments()[1]));
                    object p = Activator.CreateInstance(info);
                    foreach ((string n, object v) in new[] { ("DeclaringType", (object)declaring), ("Name", field), ("PropertyType", type), ("Getter", getter), ("Setter", stack[^1]) })
                        AccessTools.Property(info, n).SetValue(p, v);
                    ((IDictionary)properties[declaring])[field] = p;
                }
                else if (c.Name == "RegisterSerializerType")
                {
                    // the type itself, or (loops, lists) every type of this method that is marked for it
                    var found = stack.Count > 0 && stack[^1] is Type one ? new[] { one }
                        : code.Where(x => x.Key == OpCodes.Ldtoken).Select(x => x.Value).OfType<Type>().ToArray();
                    foreach (Type t in found)
                        if (t.GetCustomAttribute<XmlTypeAttribute>()?.TypeName?.StartsWith("Mods_") == true && !modTypes.Contains(t)) modTypes.Add(t);
                }
            }
            stack.Clear();
        }
    }
}
