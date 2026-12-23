using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Serialization;
using HarmonyLib;

/// <summary>
/// Keeps the code XmlSerializer generates (5-10 s for the save types on the console, plus its JIT compile time) as normal
/// assemblies in home/smapi-nx-aot. The builder makes the same files on the PC (tools/savecode runs this class) and compiles
/// them to native code; what it couldn't predict is generated here once and loaded in later sessions. The file name has a
/// hash of everything the code depends on, so a changed game, mod or set of mod save fields gets new code. The hash must be
/// the same on the PC and the console. The file 'game/no-xmlcache' turns this off.
/// </summary>
static class XmlCache
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static string dir;
    static MethodInfo generate;
    [ThreadStatic] static string persistName; // set while the generator runs for the cache
    static readonly HashSet<string> used = new();
    // copied unchanged from the PC game, so their exact build can be part of the hash (SMAPI rewrites mods, .NET differs)
    static readonly HashSet<string> GameAssemblies = new() { "Stardew Valley", "StardewValley.GameData", "Netcode", "MonoGame.Framework", "xTile" };

    public static void Install(Harmony h, string cacheDir)
    {
        dir = cacheDir;
        if (Directory.Exists(dir))
            foreach (string old in Directory.GetFiles(dir, "SmapiNxXml_*")) File.Delete(old); // first version of the hash
        Assembly xml = typeof(XmlSerializer).Assembly;
        generate = AccessTools.Method(xml.GetType("System.Xml.Serialization.TempAssembly"), "GenerateRefEmitAssembly");
        MethodInfo create = AccessTools.Method(xml.GetType("System.Xml.Serialization.CodeGenerator"), "CreateAssemblyBuilder");
        if (generate == null || create == null) throw new MissingMemberException("XmlSerializer generator changed");
        // called once per method right before its IL is copied; System.Reflection.Emit isn't AOT-compiled, so the patch applies
        MethodInfo blocks = AccessTools.Method(typeof(PersistedAssemblyBuilder).Assembly.GetType("System.Reflection.Emit.ILGeneratorImpl"), "AddExceptionBlocks");
        if (blocks == null) throw new MissingMemberException("PersistedAssemblyBuilder changed");
        h.Patch(blocks, prefix: new HarmonyMethod(typeof(XmlCache), nameof(OneBlobPrefix)));
        h.Patch(create, prefix: new HarmonyMethod(typeof(XmlCache), nameof(CreatePrefix)));
        h.Patch(generate, prefix: new HarmonyMethod(typeof(XmlCache), nameof(GeneratePrefix)));
    }

    /// <summary>.NET 9 bug: copying the IL fails ("start" out of range) when a 1-byte branch operand is the last byte of a
    /// blob, so give each method a single blob.</summary>
    static void OneBlobPrefix(object __instance)
    {
        FieldInfo field = AccessTools.Field(__instance.GetType(), "_il");
        var encoder = (InstructionEncoder)field.GetValue(__instance);
        var blob = new BlobBuilder(Math.Max(encoder.CodeBuilder.Count, 16));
        blob.WriteBytes(encoder.CodeBuilder.ToArray());
        field.SetValue(__instance, new InstructionEncoder(blob, encoder.ControlFlowBuilder));
    }

    /// <summary>The generator defines constructors with DefineMethod(".ctor"), without the RTSpecialName flag, and the
    /// builder then adds a second default constructor to such a class; Mono finds none in the saved file.</summary>
    static void FixConstructors(AssemblyBuilder built)
    {
        foreach (object type in (System.Collections.IEnumerable)Get(Get(built, "_module"), "_typeDefinitions"))
        {
            var methods = (System.Collections.IList)Get(type, "_methodDefinitions");
            bool hasDefault = false;
            for (int i = 0; i < methods.Count; i++)
            {
                var m = (MethodBuilder)methods[i];
                if (m.Name != ".ctor") continue;
                AccessTools.Field(m.GetType(), "_attributes").SetValue(m, m.Attributes | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
                bool isDefault = Get(m, "_parameterTypes") is not Type[] { Length: > 0 };
                if (isDefault && hasDefault) methods.RemoveAt(i--);
                hasDefault |= isDefault;
            }
        }
    }

    static bool CreatePrefix(ref AssemblyBuilder __result)
    {
        if (persistName == null) return true;
        __result = new PersistedAssemblyBuilder(new AssemblyName(persistName) { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        return false;
    }

    static bool GeneratePrefix(XmlMapping[] xmlMappings, Type[] types, ref Assembly __result)
    {
        if (persistName != null) return true; // our own call below
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string path = null;
        try
        {
            // serializers made from a mapping have no type here; with it they share the code of those made from the type
            if (xmlMappings.Length == 1 && types.All(t => t == null) && Get(Get(Get(Get(xmlMappings[0], "Accessor"), "Mapping"), "TypeDesc"), "Type") is Type mapped)
                types = new[] { mapped };
            string root = types.Length > 0 && types[0] != null ? types[0].ToString() : "mapping." + Get(Get(xmlMappings[0], "Accessor"), "Name");
            string prefix = "SmapiNxXml2_" + new string(root.Split('.').Last().Where(char.IsAsciiLetterOrDigit).Take(40).ToArray()) + "_" + Hash(root, 6) + "_";
            string name = prefix + Hash(Describe(xmlMappings, types), 16);
            path = Path.Combine(dir, name + ".dll");
            long tKey = sw.ElapsedMilliseconds;
            bool cached = File.Exists(path);
            if (!cached)
            {
                persistName = name;
                AssemblyBuilder built;
                try { built = (AssemblyBuilder)generate.Invoke(null, new object[] { xmlMappings, types }); }
                finally { persistName = null; }
                FixConstructors(built);
                Directory.CreateDirectory(dir);
                string tmp = path + ".tmp";
                using (var f = File.Create(tmp)) ((PersistedAssemblyBuilder)built).Save(f);
                File.Move(tmp, path, true); // complete file or none
            }
            Assembly a = Assembly.LoadFrom(path);
            if (a.GetName().Name != name) throw new BadImageFormatException("wrong assembly in " + path);
            // must work now, not only on the first read or write
            var contract = (XmlSerializerImplementation)Activator.CreateInstance(a.GetType("Microsoft.Xml.Serialization.GeneratedAssembly.XmlSerializerContract", true));
            _ = contract.Reader; _ = contract.Writer;
            if (contract.ReadMethods.Count == 0 || contract.WriteMethods.Count == 0) throw new BadImageFormatException("no methods in " + path);
            lock (used)
            {
                used.Add(path);
                if (!cached) // code for older game/mod versions
                    foreach (string old in Directory.GetFiles(dir, prefix + "*.dll"))
                        if (!used.Contains(old)) File.Delete(old);
            }
            __result = a;
            Boot.Log($"XmlSerializer: code for {root} {(cached ? "from the cache" : "generated and cached")} in {sw.ElapsedMilliseconds} ms (key {tKey} ms)");
            return false;
        }
        catch (Exception e)
        {
            Boot.Log("XmlSerializer: code cache not used: " + ((e as TargetInvocationException)?.InnerException ?? e));
            try { if (path != null && File.Exists(path)) File.Move(path, Path.Combine(dir, "bad.xmlcache"), true); } catch { }
            return true; // generate in memory as usual
        }
    }

    static string Hash(string s, int bytes) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)), 0, bytes);

    /// <summary>Everything the generated code depends on: the mapped types with their members, and the versions of the assemblies.</summary>
    static string Describe(XmlMapping[] mappings, Type[] types)
    {
        var lines = new List<string>();
        var assemblies = new HashSet<Assembly> { typeof(XmlSerializer).Assembly };
        foreach (Type t in types)
            if (t != null) { lines.Add("type " + t); assemblies.Add(t.Assembly); }
        foreach (XmlMapping m in mappings)
        {
            lines.Add("key " + Get(m, "Key"));
            Accessor(Get(m, "Accessor"), "root ", lines, assemblies);
        }
        foreach (object scope in mappings.Select(m => Get(m, "Scope")).Distinct())
            foreach (object mapping in (System.Collections.IEnumerable)Get(scope, "TypeMappings"))
            {
                object desc = Get(mapping, "TypeDesc");
                string head = $"{mapping.GetType().Name} {TypeText(desc, assemblies)} {Get(mapping, "TypeName")}|{Get(mapping, "Namespace")}|{Get(mapping, "IncludeInSchema")}|{TypeText(Get(Get(mapping, "BaseMapping"), "TypeDesc"), assemblies)}";
                lines.Add(head);
                if (Get(mapping, "Members") is System.Collections.IEnumerable members)
                    foreach (object mem in members)
                    {
                        lines.Add($"{head} . {Get(mem, "Name")} {TypeText(Get(mem, "TypeDesc"), assemblies)} {Get(mem, "ReadOnly")} {Get(mem, "CheckShouldPersist")} {Get(mem, "CheckSpecified")} {Get(mem, "SequenceId")} {MemberText(Get(mem, "MemberInfo") as MemberInfo)}");
                        foreach (string kind in new[] { "Elements", "Attribute", "Text" })
                        {
                            object v = Get(mem, kind);
                            if (v is System.Collections.IEnumerable list) foreach (object acc in list) Accessor(acc, $"{head} . {Get(mem, "Name")} {kind} ", lines, assemblies);
                            else if (v != null) Accessor(v, $"{head} . {Get(mem, "Name")} {kind} ", lines, assemblies);
                        }
                    }
                if (Get(mapping, "Elements") is System.Collections.IEnumerable items)
                    foreach (object acc in items) Accessor(acc, head + " item ", lines, assemblies);
                if (Get(mapping, "Constants") is System.Collections.IEnumerable constants)
                    foreach (object c in constants) lines.Add($"{head} = {Get(c, "Name")} {Get(c, "XmlName")} {Get(c, "Value")}");
            }
        foreach (Assembly a in assemblies)
        {
            AssemblyName n = a.GetName();
            lines.Add($"assembly {n.Name} {(GameAssemblies.Contains(n.Name) ? a.ManifestModule.ModuleVersionId : n.Version)}");
        }
        lines.Sort(StringComparer.Ordinal); // hash tables: the order isn't fixed
        return string.Join("\n", lines);
    }

    /// <summary>How the generated code reaches a member: field or property, and the methods behind a mod's extra field.</summary>
    static string MemberText(MemberInfo m) => m switch
    {
        null => "-",
        PropertyInfo p => $"property {MethodText(p.GetGetMethod(true))} {MethodText(p.GetSetMethod(true))}",
        _ => $"{m.MemberType} {m.DeclaringType}"
    };

    static string MethodText(MethodInfo m) => m == null ? "-" : $"{m.DeclaringType}.{m.Name}{(m.IsStatic ? " static" : "")}{(m.IsPublic ? "" : " private")}";

    static void Accessor(object acc, string prefix, List<string> lines, HashSet<Assembly> assemblies) =>
        lines.Add($"{prefix}{acc.GetType().Name} {Get(acc, "Name")}|{Get(acc, "Namespace")}|{Get(acc, "Form")}|{Get(acc, "IsNullable")}|{Get(acc, "Any")}|{Get(acc, "Default")} {TypeText(Get(Get(acc, "Mapping"), "TypeDesc"), assemblies)}");

    static string TypeText(object desc, HashSet<Assembly> assemblies)
    {
        if (desc == null) return "-";
        var t = Get(desc, "Type") as Type;
        if (t != null) assemblies.Add(t.Assembly);
        return Get(desc, "FullName") as string;
    }

    static readonly Dictionary<(Type, string), MemberInfo> members = new();
    internal static object Get(object o, string name)
    {
        if (o == null) return null;
        MemberInfo m;
        lock (members)
            if (!members.TryGetValue((o.GetType(), name), out m))
            {
                for (Type t = o.GetType(); t != null && m == null; t = t.BaseType)
                    m = (MemberInfo)t.GetProperty(name, Any | BindingFlags.DeclaredOnly) ?? t.GetField(name, Any | BindingFlags.DeclaredOnly);
                members[(o.GetType(), name)] = m;
            }
        return m is PropertyInfo p ? p.GetValue(o) : (m as FieldInfo)?.GetValue(o);
    }
}
