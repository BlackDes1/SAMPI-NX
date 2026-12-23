using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Serialization;
using HarmonyLib;

/// <summary>
/// XmlSerializer without startup code generation. Serializers are constructed in reflection-only mode (cheap: just the
/// type mapping). Deserializing uses the framework's reflection-based reader, with a member setter that also handles
/// read-only fields (Stardew's NetFields). Serializing goes through a code-generated twin built from the same mapping
/// on first use, since the reflection writer doesn't handle Stardew's save graph.
/// </summary>
static class XmlHybrid
{
    static readonly Type Ser = typeof(XmlSerializer);
    static readonly PropertyInfo ModeProp = Ser.GetProperty("Mode", BindingFlags.NonPublic | BindingFlags.Static);
    static readonly FieldInfo TempAssembly = Ser.GetField("_tempAssembly", BindingFlags.NonPublic | BindingFlags.Instance);
    static readonly FieldInfo Typed = Ser.GetField("_typedSerializer", BindingFlags.NonPublic | BindingFlags.Instance);
    static readonly FieldInfo Primitive = Ser.GetField("_primitiveType", BindingFlags.NonPublic | BindingFlags.Instance);
    static readonly FieldInfo Mapping = Ser.GetField("_mapping", BindingFlags.NonPublic | BindingFlags.Instance);
    static readonly FieldInfo RootType = Ser.GetField("_rootType", BindingFlags.NonPublic | BindingFlags.Instance);
    static readonly FieldInfo IsReflection = Ser.GetField("_isReflectionBasedSerializer", BindingFlags.NonPublic | BindingFlags.Instance);
    static object reflectionOnly, defaultMode;
    static readonly object modeLock = new();
    // nesting depth of default-mode sections (under modeLock): a nested serializer call (SerializableDictionary keys)
    // must not switch back to reflection-only while the outer code-generated writer still runs
    static int modeDepth;
    static readonly ConditionalWeakTable<XmlSerializer, XmlSerializer> twins = new();
    static readonly ConcurrentDictionary<(Type, string), Action<object, object>> setters = new();

    public static void Install()
    {
        if (ModeProp == null || TempAssembly == null || Typed == null || Primitive == null || Mapping == null || IsReflection == null)
            throw new MissingMemberException("XmlSerializer internals changed");
        defaultMode = ModeProp.GetValue(null);
        reflectionOnly = Enum.Parse(ModeProp.PropertyType, "ReflectionOnly");
        var h = new Harmony("smapi-nx.xmlhybrid");
        h.Patch(AccessTools.Method(Ser, "Serialize", new[] { typeof(XmlWriter), typeof(object), typeof(XmlSerializerNamespaces), typeof(string), typeof(string) }),
            prefix: new HarmonyMethod(typeof(XmlHybrid), nameof(SerializePrefix)));
        h.Patch(AccessTools.Method(Ser, "Deserialize", new[] { typeof(XmlReader), typeof(string), typeof(XmlDeserializationEvents) }),
            prefix: new HarmonyMethod(typeof(XmlHybrid), nameof(DeserializePrefix)));
        var reader = Ser.Assembly.GetType("System.Xml.Serialization.ReflectionXmlSerializationReader");
        h.Patch(AccessTools.Method(reader, "GetSetMemberValueDelegate"), transpiler: new HarmonyMethod(typeof(XmlHybrid), nameof(ReflectionSettersTranspiler)));
        h.Patch(AccessTools.Method(reader, "WriteLiteralStructMethod"), transpiler: new HarmonyMethod(typeof(XmlHybrid), nameof(GetMethodTranspiler)));
        h.Patch(AccessTools.Method(reader, "WriteLiteralStructMethod"), transpiler: new HarmonyMethod(typeof(XmlHybrid), nameof(ExistingCollectionTranspiler)));
        h.Patch(AccessTools.Method(reader, "AddObjectsIntoTargetCollection"), prefix: new HarmonyMethod(typeof(XmlHybrid), nameof(AddObjectsPrefix)));
        ModeProp.SetValue(null, reflectionOnly);
        InstallPeReaderFix(h);
    }

    /// <summary>SpaceCore adds its own members to Stardew's types (e.g. Farmer.SpaceCore_ExtraEquippables) by patching the
    /// serializer code generator. The reflection reader can't see those members, so the serializers SpaceCore makes
    /// (SerializerManager.InitializeSerializer) are built with code generation, as on the PC.</summary>
    static void PatchSpaceCore(Harmony h, Assembly asm)
    {
        try
        {
            MethodInfo m = asm.GetType("SpaceCore.Framework.SerializerManager")?.GetMethod("InitializeSerializer", BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(Type), typeof(Type[]) }, null);
            if (m == null) { Boot.Log("SpaceCore: InitializeSerializer not found; its serializers use the reflection reader"); return; }
            h.Patch(m, prefix: new HarmonyMethod(typeof(XmlHybrid), nameof(CodegenPrefix)), finalizer: new HarmonyMethod(typeof(XmlHybrid), nameof(CodegenFinalizer)));
            Boot.Log("SpaceCore: its save serializers are built with code generation");
        }
        catch (Exception e) { Boot.Log("SpaceCore serializer patch failed: " + e.Message); }
    }

    static void CodegenPrefix(out bool __state)
    {
        System.Threading.Monitor.Enter(modeLock);
        __state = true;
        modeDepth++; ModeProp.SetValue(null, defaultMode);
    }

    static Exception CodegenFinalizer(bool __state, Exception __exception)
    {
        if (__state)
        {
            if (--modeDepth == 0) ModeProp.SetValue(null, reflectionOnly);
            System.Threading.Monitor.Exit(modeLock);
        }
        return __exception;
    }

    /// <summary>PEReader (used by SpaceCore.GatherLocals to read embedded PDBs) tries a memory-mapped file, which this
    /// platform doesn't support (PlatformNotSupportedException -> "SpaceCore crashed on entry"). Make the attempt report
    /// "not possible", so the reader falls back to reading the stream into memory.</summary>
    static void InstallPeReaderFix(Harmony h)
    {
        try
        {
            Type t = Type.GetType("System.Reflection.Internal.StreamMemoryBlockProvider, System.Reflection.Metadata");
            MethodInfo m = t == null ? null : AccessTools.Method(t, "TryCreateMemoryMappedFileBlock");
            if (m == null) { Boot.Log("PEReader fix: TryCreateMemoryMappedFileBlock not found"); return; }
            h.Patch(m, transpiler: new HarmonyMethod(typeof(XmlHybrid), nameof(NoMemoryMapTranspiler)));
            Boot.Log("PEReader: memory-mapped blocks disabled");
        }
        catch (Exception e) { Boot.Log("PEReader fix not installed: " + e.Message); }
    }

    static System.Collections.Generic.IEnumerable<CodeInstruction> NoMemoryMapTranspiler(System.Collections.Generic.IEnumerable<CodeInstruction> code)
    {
        // bool TryCreateMemoryMappedFileBlock(long start, int size, out MemoryMappedFileBlock block) { block = null; return false; }
        yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Ldarg_3);
        yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Ldnull);
        yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Stind_Ref);
        yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Ldc_I4_0);
        yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Ret);
    }

    static readonly ConcurrentDictionary<Type, MethodInfo> addMethods = new();

    /// <summary>The framework looks up the collection's Add method by name only, which is ambiguous for Stardew's
    /// net collections (several Add overloads). Pick the one matching the collection's element type.</summary>
    static bool AddObjectsPrefix(object targetCollection, System.Collections.Generic.List<object> sourceCollection, Type targetCollectionType)
    {
        if (targetCollection is System.Collections.IList)
            return true;
        MethodInfo add = addMethods.GetOrAdd(targetCollectionType, FindAdd);
        if (add == null)
            return true;
        object[] args = new object[1];
        foreach (object item in sourceCollection)
        {
            args[0] = item;
            add.Invoke(targetCollection, args);
        }
        return false;
    }

    /// <summary>Replace Type.GetMethod(name) with <see cref="GetMethodUnambiguous"/> (the reader looks up 'Add' by name).</summary>
    static System.Collections.Generic.IEnumerable<CodeInstruction> GetMethodTranspiler(System.Collections.Generic.IEnumerable<CodeInstruction> code)
    {
        MethodInfo getMethod = typeof(Type).GetMethod(nameof(Type.GetMethod), new[] { typeof(string) });
        MethodInfo replacement = AccessTools.Method(typeof(XmlHybrid), nameof(GetMethodUnambiguous));
        foreach (CodeInstruction ci in code)
        {
            if (ci.Calls(getMethod))
            {
                ci.opcode = System.Reflection.Emit.OpCodes.Call;
                ci.operand = replacement;
            }
            yield return ci;
        }
    }

    /// <summary>
    /// After reading an object's elements, the reflection reader fills collection members into a new collection
    /// (<c>object collection = null; SetCollectionObjectWithCollectionMember(ref collection, ...)</c>), which fails for
    /// read-only members whose type has no parameterless constructor (e.g. GameLocation.objects). The generated
    /// reader adds to the existing collection instead; do the same by starting from the member's current value.
    /// </summary>
    static System.Collections.Generic.IEnumerable<CodeInstruction> ExistingCollectionTranspiler(System.Collections.Generic.IEnumerable<CodeInstruction> instructions)
    {
        var code = new System.Collections.Generic.List<CodeInstruction>(instructions);
        MethodInfo setCollection = AccessTools.Method(typeof(XmlSerializer).Assembly.GetType("System.Xml.Serialization.ReflectionXmlSerializationReader"), "SetCollectionObjectWithCollectionMember");
        MethodInfo getType = typeof(object).GetMethod(nameof(GetType));
        MethodInfo existing = AccessTools.Method(typeof(XmlHybrid), nameof(ExistingMemberValue));
        int patched = 0;
        for (int i = 2; i < code.Count - 3; i++)
        {
            if (code[i].opcode != System.Reflection.Emit.OpCodes.Ldnull || !code[i + 1].IsStloc() || !code[i - 1].IsStloc())
                continue;
            int call = code.FindIndex(i, Math.Min(12, code.Count - i), c => c.Calls(setCollection));
            int gt = code.FindLastIndex(i, Math.Min(i, 12), c => c.Calls(getType));
            if (call < 0 || gt < 2)
                continue;
            // object: the instructions loading o before o.GetType(); member: the local stored just before ldnull
            var load = new System.Collections.Generic.List<CodeInstruction> { code[gt - 2].Clone(), code[gt - 1].Clone() };
            CodeInstruction memberStore = code[i - 1];
            CodeInstruction loadMember = new CodeInstruction(System.Reflection.Emit.OpCodes.Ldloc, memberStore.operand);
            var labels = code[i].labels;
            code.RemoveAt(i);
            var insert = new System.Collections.Generic.List<CodeInstruction>(load) { loadMember, new CodeInstruction(System.Reflection.Emit.OpCodes.Call, existing) };
            insert[0].labels.AddRange(labels);
            code.InsertRange(i, insert);
            patched++;
            // ...and the following setter call: skip it when the member still holds that same collection (get-only properties)
            int inv = code.FindIndex(i, Math.Min(30, code.Count - i), c => c.operand is MethodInfo m && m.Name == "Invoke" && m.DeclaringType.Name == "SetMemberValueDelegate");
            if (inv >= 0)
            {
                code[inv].opcode = System.Reflection.Emit.OpCodes.Call;
                code[inv].operand = AccessTools.Method(typeof(XmlHybrid), nameof(SetCollectionMember));
            }
            else
                Boot.Log("XmlSerializer: collection setter call not found");
        }
        if (patched == 0)
            Boot.Log("XmlSerializer: collection member pattern not found in WriteLiteralStructMethod");
        return code;
    }

    static void SetCollectionMember(Delegate setter, object o, object value)
    {
        try { setter.DynamicInvoke(o, value); }
        catch (TargetInvocationException e) when (e.InnerException is ArgumentException)
        {
            // get-only property: fine if it already holds the collection we filled
            if (!(setter.Target is PropertyInfo p && p.GetGetMethod(true) != null && ReferenceEquals(p.GetValue(o), value)))
                throw e.InnerException;
        }
    }

    static object ExistingMemberValue(object o, MemberInfo member)
    {
        try
        {
            if (member is FieldInfo f)
                return f.FieldType.IsArray ? null : f.GetValue(o);
            if (member is PropertyInfo p && p.GetGetMethod(true) != null && p.GetIndexParameters().Length == 0)
                return p.PropertyType.IsArray ? null : p.GetValue(o);
        }
        catch { }
        return null;
    }

    static MethodInfo GetMethodUnambiguous(Type type, string name) =>
        name == "Add" ? addMethods.GetOrAdd(type, FindAdd) : type.GetMethod(name);

    static MethodInfo FindAdd(Type type)
    {
        foreach (Type i in type.GetInterfaces())
        {
            if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(System.Collections.Generic.ICollection<>))
            {
                MethodInfo m = type.GetMethod("Add", new[] { i.GetGenericArguments()[0] }) ?? i.GetMethod("Add");
                if (m != null)
                    return m;
            }
        }
        MethodInfo getEnumerator = type.GetMethod("GetEnumerator", Type.EmptyTypes);
        Type current = getEnumerator?.ReturnType.GetProperty("Current")?.PropertyType;
        if (current != null && current != typeof(object))
        {
            MethodInfo m = type.GetMethod("Add", new[] { current });
            if (m != null)
                return m;
        }
        foreach (Type i in type.GetInterfaces())
        {
            if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(System.Collections.Generic.IEnumerable<>))
            {
                MethodInfo m = type.GetMethod("Add", new[] { i.GetGenericArguments()[0] });
                if (m != null)
                    return m;
            }
        }
        MethodInfo single = null;
        foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (m.Name == "Add" && m.GetParameters().Length == 1)
            {
                if (single != null)
                    return null;
                single = m;
            }
        }
        return single;
    }

    /// <summary>Diagnostics: read a file with the reflection reader and with the generated reader, write both with the
    /// generated writer and compare the XML.</summary>
    public static void CompareReaders(XmlSerializer s, string path)
    {
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            object viaReflection;
            using (var f = System.IO.File.OpenRead(path)) viaReflection = s.Deserialize(f);
            long tRefl = sw.ElapsedMilliseconds;
            string a = WriteToString(s, viaReflection);
            XmlSerializer twin;
            twins.TryGetValue(s, out twin);
            sw.Restart();
            object viaCodegen;
            lock (modeLock)
            {
                modeDepth++; ModeProp.SetValue(null, defaultMode);
                try { using var f = System.IO.File.OpenRead(path); viaCodegen = twin.Deserialize(f); }
                finally { if (--modeDepth == 0) ModeProp.SetValue(null, reflectionOnly); }
            }
            long tGen = sw.ElapsedMilliseconds;
            string b = WriteToString(s, viaCodegen);
            int diff = 0;
            while (diff < Math.Min(a.Length, b.Length) && a[diff] == b[diff]) diff++;
            Boot.Log(a == b
                ? $"xmltest: {System.IO.Path.GetFileName(path)}: reflection and generated reader give identical XML ({a.Length} chars); read {tRefl} ms reflection vs {tGen} ms generated (first use)"
                : $"xmltest: {System.IO.Path.GetFileName(path)}: DIFFERENT ({a.Length} vs {b.Length} chars) at {diff}: reflection '{Snip(a, diff)}' generated '{Snip(b, diff)}'");
        }
        catch (Exception e) { Boot.Log($"xmltest: {path} failed: {e}"); }
    }

    static string Snip(string s, int at) => s.Substring(Math.Max(0, at - 150), Math.Min(300, s.Length - Math.Max(0, at - 150)));

    static string WriteToString(XmlSerializer s, object o)
    {
        var sb = new System.Text.StringBuilder();
        using (var w = XmlWriter.Create(sb)) s.Serialize(w, o);
        return sb.ToString();
    }

    /// <summary>Constructed in reflection-only mode (no generated code, not a primitive or pre-generated serializer).</summary>
    static bool IsReflectionBuilt(XmlSerializer s) =>
        TempAssembly.GetValue(s) == null && Primitive.GetValue(s) == null && !(bool)Typed.GetValue(s);

    static readonly ConditionalWeakTable<XmlSerializer, object> needsCodegen = new(), seenWriters = new();
    const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static bool DeserializePrefix(XmlSerializer __instance, XmlReader xmlReader, string encodingStyle, ref object __result)
    {
        if (!IsReflectionBuilt(__instance))
            return true;
        if (!needsCodegen.TryGetValue(__instance, out object flag))
        {
            string missing = null;
            var check = System.Diagnostics.Stopwatch.StartNew();
            try { missing = FindMissingMember(__instance); } catch (Exception e) { Boot.Log("XmlSerializer: member check failed: " + e.Message); }
            flag = missing != null;
            needsCodegen.Add(__instance, flag);
            if (missing != null)
                Boot.Log($"XmlSerializer: {missing} is not a real member (added by a mod's serializer patch); reading with the code-generated reader (check {check.ElapsedMilliseconds} ms)");
        }
        if ((bool)flag)
        {
            XmlSerializer twin = GetTwin(__instance);
            if (twin != null)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                lock (modeLock)
                {
                    // the mode is checked when Deserialize runs, so it must be the default one for the whole call
                    modeDepth++; ModeProp.SetValue(null, defaultMode);
                    try { __result = twin.Deserialize(xmlReader, encodingStyle); }
                    finally { if (--modeDepth == 0) ModeProp.SetValue(null, reflectionOnly); }
                }
                Boot.Log($"XmlSerializer: code-generated read took {sw.ElapsedMilliseconds} ms");
                return false;
            }
        }
        // keep reading through reflection even while the mode is switched for a code-generated write
        if (!(bool)IsReflection.GetValue(__instance))
            IsReflection.SetValue(__instance, true);
        return true;
    }

    /// <summary>The code-generated counterpart of a reflection-built serializer (built once, in default mode).</summary>
    static XmlSerializer GetTwin(XmlSerializer inst)
    {
        lock (modeLock)
        {
            if (twins.TryGetValue(inst, out XmlSerializer twin))
                return twin;
            modeDepth++; ModeProp.SetValue(null, defaultMode);
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var mapping = (XmlTypeMapping)Mapping.GetValue(inst);
                Type root = RootType?.GetValue(inst) as Type;
                if (mapping != null) twin = new XmlSerializer(mapping);
                else if (root != null) twin = new XmlSerializer(root);
                else return null;
                twins.AddOrUpdate(inst, twin);
                Boot.Log($"XmlSerializer: built code-generated twin for {mapping?.TypeFullName ?? root.FullName} in {sw.ElapsedMilliseconds} ms");
                return twin;
            }
            finally { if (--modeDepth == 0) ModeProp.SetValue(null, reflectionOnly); }
        }
    }

    // ---- detection of members that exist only in the XML mapping (added by patches of the serializer generator) ----

    static object Get(object o, string name) => XmlCache.Get(o, name);

    static string FindMissingMember(XmlSerializer s)
    {
        object mapping = Get(Mapping.GetValue(s), "Mapping");
        return mapping == null ? null : Walk(mapping, new System.Collections.Generic.HashSet<object>(System.Collections.Generic.ReferenceEqualityComparer.Instance));
    }

    static string Walk(object mapping, System.Collections.Generic.HashSet<object> seen)
    {
        if (mapping == null || !seen.Add(mapping)) return null;
        string kind = mapping.GetType().Name;
        if (kind == "StructMapping")
        {
            Type clr = Get(Get(mapping, "TypeDesc"), "Type") as Type;
            if (Get(mapping, "Members") is System.Collections.IEnumerable members)
                foreach (object m in members)
                {
                    string name = Get(m, "Name") as string;
                    if (clr != null && name != null && !HasMember(clr, name))
                        return clr.Name + "." + name;
                    if (Get(m, "Elements") is System.Collections.IEnumerable els)
                        foreach (object e in els)
                        {
                            string r = Walk(Get(e, "Mapping"), seen);
                            if (r != null) return r;
                        }
                }
            for (object d = Get(mapping, "DerivedMappings"); d != null; d = Get(d, "NextDerivedMapping"))
            {
                string r = Walk(d, seen);
                if (r != null) return r;
            }
        }
        else if (kind == "ArrayMapping" && Get(mapping, "Elements") is System.Collections.IEnumerable items)
        {
            foreach (object e in items)
            {
                string r = Walk(Get(e, "Mapping"), seen);
                if (r != null) return r;
            }
        }
        return null;
    }

    static readonly ConcurrentDictionary<Type, System.Collections.Generic.HashSet<string>> memberNames = new();
    static bool HasMember(Type t, string name)
    {
        const BindingFlags all = AnyInst | BindingFlags.FlattenHierarchy;
        // inherited members are asked for once per derived type: remember the names per type
        for (Type x = t; x != null; x = x.BaseType)
        {
            if (!memberNames.TryGetValue(x, out var names))
            {
                names = new();
                foreach (FieldInfo f in x.GetFields(all | BindingFlags.DeclaredOnly)) names.Add(f.Name);
                foreach (PropertyInfo p in x.GetProperties(all | BindingFlags.DeclaredOnly)) names.Add(p.Name);
                memberNames[x] = names;
            }
            if (names.Contains(name)) return true;
        }
        return false;
    }

    static bool SerializePrefix(XmlSerializer __instance, XmlWriter xmlWriter, object o, XmlSerializerNamespaces namespaces, string encodingStyle, string id)
    {
        // DeserializePrefix switches code-generated serializers to reflection reading; their writes would then use the
        // reflection writer too, which fails on members added by mods (SpaceCore's Friendship.questionsAsked)
        bool refl = (bool)IsReflection.GetValue(__instance);
        if (!seenWriters.TryGetValue(__instance, out _))
        {
            seenWriters.AddOrUpdate(__instance, null);
            Boot.Log($"XmlSerializer: write {o?.GetType().Name}: reflection-built {IsReflectionBuilt(__instance)}, reflection {refl}, generated {TempAssembly.GetValue(__instance) != null}, typed {Typed.GetValue(__instance)}, mode {ModeProp.GetValue(null)}");
        }
        if (!IsReflectionBuilt(__instance) && !refl)
            return true;
        IsReflection.SetValue(__instance, true);
        lock (modeLock)
        {
            modeDepth++; ModeProp.SetValue(null, defaultMode);
            try
            {
                if (!twins.TryGetValue(__instance, out XmlSerializer twin))
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    // Some serializers (e.g. the ones of SerializableDictionary) have no mapping stored: build from the root type.
                    var mapping = (XmlTypeMapping)Mapping.GetValue(__instance);
                    Type root = RootType?.GetValue(__instance) as Type;
                    string what = mapping?.TypeFullName ?? root?.FullName;
                    if (mapping != null)
                        twin = new XmlSerializer(mapping);
                    else if (root != null)
                        twin = new XmlSerializer(root);
                    else
                    {
                        Boot.Log("XmlSerializer: no mapping and no root type; using the reflection writer");
                        return true;
                    }
                    twins.AddOrUpdate(__instance, twin);
                    Boot.Log($"XmlSerializer: built writer for {what} in {sw.ElapsedMilliseconds} ms");
                }
                twin.Serialize(xmlWriter, o, namespaces, encodingStyle, id);
            }
            finally { if (--modeDepth == 0) ModeProp.SetValue(null, reflectionOnly); }
        }
        return false;
    }

    /// <summary>The framework builds member setters with System.Linq.Expressions when dynamic code is supported, which
    /// rejects read-only fields (Stardew's NetFields) and compiles through the interpreter. Take its other branch
    /// (PropertyInfo/FieldInfo.SetValue) by replacing the RuntimeFeature.IsDynamicCodeSupported check with false.</summary>
    static System.Collections.Generic.IEnumerable<CodeInstruction> ReflectionSettersTranspiler(System.Collections.Generic.IEnumerable<CodeInstruction> code)
    {
        MethodInfo check = AccessTools.PropertyGetter(typeof(RuntimeFeature), nameof(RuntimeFeature.IsDynamicCodeSupported));
        int n = 0;
        foreach (CodeInstruction ci in code)
        {
            if (ci.Calls(check))
            {
                n++;
                var replacement = new CodeInstruction(System.Reflection.Emit.OpCodes.Ldc_I4_0);
                replacement.labels.AddRange(ci.labels);
                yield return replacement;
            }
            else
                yield return ci;
        }
        if (n == 0)
            Boot.Log("XmlSerializer: IsDynamicCodeSupported check not found in GetSetMemberValueDelegate");
    }
}
