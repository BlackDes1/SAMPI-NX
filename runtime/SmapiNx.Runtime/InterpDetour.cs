using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SmapiNx.Runtime
{
    /// <summary>Method redirection for the mono interpreter, implemented natively by the SMAPI-NX launcher (smapinx_interp.c).</summary>
    public static class InterpDetour
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        private static extern int Redirect(IntPtr original, IntPtr replacement);

        [MethodImpl(MethodImplOptions.InternalCall)]
        private static extern int NativeAvailable();

        /// <summary>Write the managed stacks of all threads to the debug output (svc / Ryujinx log).</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void DumpThreads();

        [MethodImpl(MethodImplOptions.InternalCall)]
        private static extern void NativeHeapInfo(out long used, out long size, out long managedSize);

        /// <summary>Native (libnx/newlib) heap use and size, and the managed heap region size, in bytes.</summary>
        /// <summary>1 = docked (TV), 0 = handheld (launcher icall).</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern int OperationMode();

        /// <summary>CPU boost mode (FastLoad) on/off (launcher icall).</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void SetCpuBoost(int on);

        /// <summary>Interpreter transforms (IL compiled to interpreter code) so far, and their total time.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void InterpStats(out long count, out long microseconds);

        /// <summary>Interpreter compile work per assembly since the last call: "name count (ms), ..." (top 10 by time).</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern string InterpByAssembly();

    /// <summary>GL profiler (file /switch/smapi-nx/glprof): time in GL calls since the last call, top functions.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.InternalCall)]
    public static extern string GlStats();

        /// <summary>Threads the launcher moved to cores 1/2, and placement failures.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void ThreadStats(out int spread, out int failed);

        /// <summary>Process core mask (low 8 bits) and number of background cores (bits 8+): 2 = cores 1-2, 3 = cores 1-3.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern int CoreInfo();

        /// <summary>JIT-compile a method now (mono doesn't implement RuntimeHelpers.PrepareMethod). 1 = native code exists.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        private static extern int JitCompile(IntPtr method);

        public static (long nativeUsed, long nativeSize, long managedSize) GetHeapInfo()
        {
            NativeHeapInfo(out long used, out long size, out long managed);
            return (used, size, managed);
        }

        /// <summary>Whether the running launcher provides the detour icall.</summary>
        public static bool IsAvailable
        {
            get
            {
                try { return NativeAvailable() == 1; }
                catch (MissingMethodException) { return false; }
                catch (System.Security.SecurityException) { return false; }
            }
        }

        /// <summary>Make calls to <paramref name="original"/> run <paramref name="replacement"/>.</summary>
        /// <remarks>
        /// The original's interpreter record receives the compiled body of a small forwarder (load arguments, call the
        /// replacement, return), not the replacement's own body: some interpreter ops resolve data through the method of
        /// the running frame (e.g. ldstr in a DynamicMethod), so the replacement must run in its own frame.
        /// </remarks>
        public static void Apply(MethodBase original, MethodBase replacement)
        {
            MethodInfo forwarder = CreateForwarder(original, (MethodInfo)replacement);
            Forwarders[original] = forwarder; // keep alive (the interpreter code is owned by the DynamicMethod)
            int result = Redirect(GetMonoMethod(original), GetMonoMethod(forwarder));
            if (result != 0)
                throw new NotSupportedException($"SMAPI-NX interpreter detour failed ({result}) for {original.DeclaringType?.FullName}.{original.Name}");
            ReplacementToOriginal[GetMonoMethod(replacement)] = original;
            lock (OriginalToReplacement)
                OriginalToReplacement[original] = replacement;
        }

        private static readonly Dictionary<MethodBase, MethodInfo> Forwarders = new();

        [MethodImpl(MethodImplOptions.InternalCall)]
        private static extern long Pretransform(IntPtr method);

        [MethodImpl(MethodImplOptions.InternalCall)]
        private static extern long[] TakeSlowMethods();

        [MethodImpl(MethodImplOptions.InternalCall)]
        private static extern int RegisterNativeStub(IntPtr stub, IntPtr original);

        private static readonly Dictionary<MethodBase, MethodInfo> NativeStubs = new();
        public static int NativeStubCount;

        /// <summary>
        /// A static DynamicMethod with the original's signature (instance methods: 'this' first) that the interpreter
        /// calls as the original method's AOT code (runtime patch 17), or null if the original has no AOT code or isn't
        /// supported (generic, value-type instance, static constructor, too many parameters).
        /// </summary>
        public static MethodInfo GetNativeStub(MethodBase original)
        {
            lock (NativeStubs)
            {
                if (NativeStubs.TryGetValue(original, out MethodInfo existing))
                    return existing;
                MethodInfo stub = null;
                try
                {
                    Type declaring = original.DeclaringType;
                    bool ok = declaring != null && !declaring.IsValueType && !declaring.ContainsGenericParameters && !declaring.IsGenericType
                        && !original.IsGenericMethod && !original.IsAbstract && !(original.IsConstructor && original.IsStatic)
                        && original.GetParameters().Length + (original.IsStatic ? 0 : 1) <= 10;
                    if (ok)
                    {
                        var parameters = new List<Type>();
                        if (!original.IsStatic)
                            parameters.Add(declaring);
                        foreach (ParameterInfo p in original.GetParameters())
                            parameters.Add(p.ParameterType);
                        Type ret = original is MethodInfo mi ? mi.ReturnType : typeof(void);
                        var dm = new System.Reflection.Emit.DynamicMethod($"SmapiNx_Native_{declaring.Name}_{original.Name}", ret, parameters.ToArray(), typeof(InterpDetour).Module, true);
                        var il = dm.GetILGenerator();
                        il.Emit(System.Reflection.Emit.OpCodes.Ldstr, "SMAPI-NX native stub called in the interpreter");
                        il.Emit(System.Reflection.Emit.OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor(new[] { typeof(string) }));
                        il.Emit(System.Reflection.Emit.OpCodes.Throw);
                        if (RegisterNativeStub(GetMonoMethod(dm), GetMonoMethod(original)) == 1)
                        {
                            stub = dm;
                            NativeStubCount++;
                        }
                    }
                }
                catch { stub = null; }
                NativeStubs[original] = stub;
                return stub;
            }
        }

        /// <summary>Interpreter entry profiler (file /switch/smapi-nx/interpprof): hottest interpreted entry points since the last call.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern string InterpProf();

        [MethodImpl(MethodImplOptions.InternalCall)]
        private static extern IntPtr MethodClassType(IntPtr method);

        private static readonly Dictionary<IntPtr, MethodBase> ReplacementToOriginal = new();
        private static readonly Dictionary<MethodBase, MethodBase> OriginalToReplacement = new();
        private static readonly HashSet<string> WarmKnown = new();

        /// <summary>Learned warm list: append the methods the interpreter compiled slowly (>= 1 ms) since the last call,
        /// as reflection descriptors (Harmony replacements as "patch" of their original). Returns how many were new.</summary>
        public static int WarmSave(string path)
        {
            var lines = new List<string>();
            foreach (long p in TakeSlowMethods())
            {
                string d = null;
                try { d = Describe((IntPtr)p); } catch { }
                if (d != null)
                    lock (WarmKnown)
                        if (WarmKnown.Add(d))
                            lines.Add(d);
            }
            if (lines.Count > 0)
                System.IO.File.AppendAllLines(path, lines);
            return lines.Count;
        }

        /// <summary>Compile the methods of the warm list for the interpreter now. Game thread only (title screen).</summary>
        public static int WarmLoad(string path, out int failed)
        {
            failed = 0;
            if (!System.IO.File.Exists(path))
                return 0;
            int compiled = 0;
            var loaded = new HashSet<string>();
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                loaded.Add(a.GetName().Name);
            var budget = System.Diagnostics.Stopwatch.StartNew();
            bool trace = System.IO.File.Exists("/switch/smapi-nx/warmtrace");
            foreach (string line in System.IO.File.ReadAllLines(path))
            {
                if (!WarmKnown.Add(line))
                    continue;
                // generic instances are skipped before resolving them: resolving/compiling them at the title screen hung
                // on hardware (List<ParsedItemData>, Dictionary<Vector2, Object>); they mostly run as AOT code (patch 15)
                string[] parts = line.Split('|');
                bool generic = parts.Length > 2 && (parts[1].IndexOf('`') >= 0 || (parts.Length > 3 && parts[3].Length > 0));
                if (generic || budget.ElapsedMilliseconds > 8000 || !AssembliesLoaded(line, loaded))
                {
                    failed++;
                    continue;
                }
                if (trace)
                    Console.WriteLine("[warm] " + line);
                try
                {
                    MethodBase m = Resolve(line.Substring(line.IndexOf('|') + 1));
                    if (m != null && line.StartsWith("patch|"))
                    {
                        // a replacement that calls the native original is small; compiling it here hung on hardware
                        lock (NativeStubs)
                        {
                            if (NativeStubs.TryGetValue(m, out MethodInfo stub) && stub != null)
                            {
                                failed++;
                                continue;
                            }
                        }
                        OriginalToReplacement.TryGetValue(m, out m);
                    }
                    // generic instances: compiling them ahead of time hung on hardware (Dictionary<Vector2, Object>); they
                    // mostly run as AOT code now anyway (runtime patch 15)
                    if (m == null || m.IsAbstract || m.ContainsGenericParameters || m.IsGenericMethod || (m.DeclaringType?.IsGenericType ?? false))
                    {
                        failed++;
                        continue;
                    }
                    long us = Pretransform(GetMonoMethod(m));
                    if (us > 0)
                        compiled++;
                }
                catch { failed++; }
            }
            return compiled;
        }

        /// <summary>JIT mode: compile the methods of the learned warm list (JIT compiles that took >= 1 ms in earlier
        /// sessions) on a low-priority background thread, so their first call in game doesn't stall a frame. Mono's JIT
        /// is thread-safe; the thread runs on the background cores (core 3 when the process may use it).</summary>
        public static void WarmJitInBackground(string path, Action<string> log)
        {
            if (!System.IO.File.Exists(path))
                return;
            var thread = new System.Threading.Thread(() =>
            {
                int compiled = 0, failed = 0;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var loaded = new HashSet<string>();
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                    loaded.Add(a.GetName().Name);
                foreach (string line in System.IO.File.ReadAllLines(path))
                {
                    lock (WarmKnown)
                        if (!WarmKnown.Add(line))
                            continue;
                    if (!line.StartsWith("method|") || !AssembliesLoaded(line, loaded))
                    {
                        failed++;
                        continue;
                    }
                    try
                    {
                        MethodBase m = Resolve(line.Substring(7));
                        if (m == null || m.IsAbstract || m.ContainsGenericParameters)
                        {
                            failed++;
                            continue;
                        }
                        if (JitCompile(m.MethodHandle.Value) == 1)
                            compiled++;
                        else
                            failed++;
                    }
                    catch { failed++; }
                }
                log($"jit warm-up: compiled {compiled} methods from the warm list in {sw.ElapsedMilliseconds} ms ({failed} skipped)");
            })
            { IsBackground = true, Priority = System.Threading.ThreadPriority.Lowest, Name = "SMAPI-NX JIT warm-up" };
            thread.Start();
        }

        /// <summary>JIT mode only: compile the given methods on a low-priority background thread (background cores), so
        /// their first call doesn't stall a frame. Used for Harmony replacements and generated XmlSerializer writers,
        /// which can't be in the warm list (dynamic methods / dynamic assemblies).</summary>
        public static void JitCompileInBackground(IList<MethodBase> methods, string what, Action<string> log)
        {
            if (Environment.GetEnvironmentVariable("SMAPINX_JIT") != "1" || methods.Count == 0)
                return;
            var thread = new System.Threading.Thread(() =>
            {
                int compiled = 0;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                foreach (MethodBase m in methods)
                {
                    try
                    {
                        if (!m.IsAbstract && !m.ContainsGenericParameters && JitCompile(GetMonoMethod(m)) == 1)
                            compiled++;
                    }
                    catch { }
                }
                log($"jit warm-up: compiled {compiled}/{methods.Count} {what} in {sw.ElapsedMilliseconds} ms");
            })
            { IsBackground = true, Priority = System.Threading.ThreadPriority.Lowest, Name = "SMAPI-NX JIT warm-up" };
            thread.Start();
        }

        /// <summary>The Harmony replacement methods (dynamic methods) applied so far.</summary>
        public static List<MethodBase> Replacements()
        {
            lock (OriginalToReplacement)
                return new List<MethodBase>(OriginalToReplacement.Values);
        }

        /// <summary>Whether every assembly named in a descriptor (", Name, Version=" in assembly-qualified names) is loaded,
        /// so resolving it can't trigger assembly loading (a removed mod).</summary>
        private static bool AssembliesLoaded(string line, HashSet<string> loaded)
        {
            int i = 0;
            while ((i = line.IndexOf(", Version=", i, StringComparison.Ordinal)) > 0)
            {
                int start = line.LastIndexOf(", ", i - 1, StringComparison.Ordinal);
                if (start < 0)
                    return false;
                if (!loaded.Contains(line.Substring(start + 2, i - start - 2)))
                    return false;
                i += 10;
            }
            return true;
        }

        private static string Describe(IntPtr method)
        {
            if (ReplacementToOriginal.TryGetValue(method, out MethodBase original))
            {
                string o = DescribeMethod(original);
                return o == null ? null : "patch|" + o;
            }
            var mh = (RuntimeMethodHandle)typeof(RuntimeMethodHandle).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(IntPtr) }, null).Invoke(new object[] { method });
            var th = (RuntimeTypeHandle)typeof(RuntimeTypeHandle).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(IntPtr) }, null).Invoke(new object[] { MethodClassType(method) });
            MethodBase m = MethodBase.GetMethodFromHandle(mh, th);
            if (m == null || m is System.Reflection.Emit.DynamicMethod || m.DeclaringType == null || m.Module.Assembly.IsDynamic)
                return null;
            string d = DescribeMethod(m);
            return d == null ? null : "method|" + d;
        }

        private static string DescribeMethod(MethodBase m)
        {
            Type t = m.DeclaringType;
            if (t == null || t.AssemblyQualifiedName == null || t.ContainsGenericParameters)
                return null;
            string args = m.IsGenericMethod ? string.Join(";", Array.ConvertAll(m.GetGenericArguments(), a => a.AssemblyQualifiedName)) : "";
            return $"{t.AssemblyQualifiedName}|{m.MetadataToken:x8}|{args}";
        }

        private static MethodBase Resolve(string descriptor)
        {
            string[] parts = descriptor.Split('|');
            if (parts.Length != 3)
                return null;
            Type t = FindType(parts[0]);
            int token = Convert.ToInt32(parts[1], 16);
            if (t == null)
                return null;
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            MethodBase found = null;
            foreach (MethodInfo mi in t.GetMethods(all))
                if (mi.MetadataToken == token) { found = mi; break; }
            if (found == null)
                foreach (ConstructorInfo ci in t.GetConstructors(all))
                    if (ci.MetadataToken == token) { found = ci; break; }
            if (found is MethodInfo gm && gm.IsGenericMethodDefinition)
            {
                if (parts[2].Length == 0)
                    return null;
                Type[] args = Array.ConvertAll(parts[2].Split(';'), FindType);
                if (Array.IndexOf(args, null) >= 0)
                    return null;
                found = gm.MakeGenericMethod(args);
            }
            return found;
        }

        private static Type FindType(string aqn) =>
            Type.GetType(aqn, name =>
            {
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                    if (a.GetName().Name == name.Name)
                        return a;
                return null;
            }, null, false);

        private static readonly List<MethodBase> PretransformQueue = new();
        public static long PretransformedCount, PretransformedMicros;

        /// <summary>Remember a Harmony replacement to compile for the interpreter ahead of its first call (see
        /// <see cref="RunPretransforms"/>). Otherwise the first call compiles it mid-game: big patched methods (menus,
        /// location code) took 100-270 ms on hardware.</summary>
        public static void QueuePretransform(MethodBase method)
        {
            lock (PretransformQueue)
                PretransformQueue.Add(method);
        }

        /// <summary>Compile the queued replacements now. Call on the game thread at a point where a pause doesn't matter
        /// (title screen, save loading); on another thread the compile can deadlock with a garbage collection.</summary>
        public static int RunPretransforms()
        {
            MethodBase[] methods;
            lock (PretransformQueue)
            {
                methods = PretransformQueue.ToArray();
                PretransformQueue.Clear();
            }
            foreach (MethodBase m in methods)
            {
                try
                {
                    long us = Pretransform(GetMonoMethod(m));
                    if (us > 0)
                    {
                        PretransformedCount++;
                        PretransformedMicros += us;
                    }
                }
                catch { }
            }
            return methods.Length;
        }

        /// <summary>Create a static DynamicMethod with the replacement's signature that forwards to it.</summary>
        private static MethodInfo CreateForwarder(MethodBase original, MethodInfo replacement)
        {
            Type[] parameters = Array.ConvertAll(replacement.GetParameters(), p => p.ParameterType);
            var forwarder = new System.Reflection.Emit.DynamicMethod(
                $"SmapiNx_Forward_{original.DeclaringType?.Name}_{original.Name}",
                replacement.ReturnType,
                parameters,
                typeof(InterpDetour).Module,
                skipVisibility: true
            );
            var il = forwarder.GetILGenerator();
            if (PatchProfile.Enabled)
            {
                // timestamp, call, record (id, elapsed)
                int id = PatchProfile.Register($"{original.DeclaringType?.FullName}.{original.Name}");
                var start = il.DeclareLocal(typeof(long));
                var result = replacement.ReturnType == typeof(void) ? null : il.DeclareLocal(replacement.ReturnType);
                il.Emit(System.Reflection.Emit.OpCodes.Call, typeof(System.Diagnostics.Stopwatch).GetMethod(nameof(System.Diagnostics.Stopwatch.GetTimestamp)));
                il.Emit(System.Reflection.Emit.OpCodes.Stloc, start);
                for (int i = 0; i < parameters.Length; i++)
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg, (short)i);
                il.Emit(System.Reflection.Emit.OpCodes.Call, replacement);
                if (result != null)
                    il.Emit(System.Reflection.Emit.OpCodes.Stloc, result);
                il.Emit(System.Reflection.Emit.OpCodes.Ldc_I4, id);
                il.Emit(System.Reflection.Emit.OpCodes.Ldloc, start);
                il.Emit(System.Reflection.Emit.OpCodes.Call, typeof(PatchProfile).GetMethod(nameof(PatchProfile.Record)));
                if (result != null)
                    il.Emit(System.Reflection.Emit.OpCodes.Ldloc, result);
                il.Emit(System.Reflection.Emit.OpCodes.Ret);
                return forwarder;
            }
            for (int i = 0; i < parameters.Length; i++)
                il.Emit(System.Reflection.Emit.OpCodes.Ldarg, (short)i);
            il.Emit(System.Reflection.Emit.OpCodes.Call, replacement);
            il.Emit(System.Reflection.Emit.OpCodes.Ret);
            return forwarder;
        }

        /// <summary>Get the runtime's MonoMethod* for a method, including mono DynamicMethods.</summary>
        internal static IntPtr GetMonoMethod(MethodBase method)
        {
            if (method is System.Reflection.Emit.DynamicMethod)
            {
                // mono creates the runtime method lazily (CreateDynMethod); force it without running it.
                method.GetType().GetMethod("CreateDynMethod", BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes)?.Invoke(method, null);
                foreach (var f in method.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
                {
                    if (f.FieldType == typeof(RuntimeMethodHandle))
                        return ((RuntimeMethodHandle)f.GetValue(method)).Value;
                    if (f.FieldType == typeof(IntPtr) && f.Name.IndexOf("mhandle", StringComparison.OrdinalIgnoreCase) >= 0)
                        return (IntPtr)f.GetValue(method);
                }
                throw new NotSupportedException("can't get the runtime handle of a DynamicMethod");
            }
            return method.MethodHandle.Value;
        }
    }

    /// <summary>Called by the rewritten Harmony (PatchTools.DetourMethod) instead of MonoMod.Core.</summary>
    public static class HarmonyBridge
    {
        private static readonly Dictionary<MethodBase, MethodBase> Detours = new();

        /// <summary>The method Harmony patched most recently, with its current replacement.</summary>
        public static IReadOnlyDictionary<MethodBase, MethodBase> Current => Detours;

        public static void DetourMethod(MethodBase original, MethodBase replacement)
        {
            lock (Detours)
            {
                InterpDetour.Apply(original, replacement);
                Detours[original] = replacement;
            }
        }
    }
}

namespace SmapiNx.Runtime
{
    /// <summary>Profiles Harmony-patched methods (enabled with SMAPI_NX_PROFILE=1): calls and inclusive time per
    /// patched original, reported every 10 s to the console.</summary>
    public static class PatchProfile
    {
        public static readonly bool Enabled = Environment.GetEnvironmentVariable("SMAPI_NX_PROFILE") == "1";
        private static readonly List<string> Names = new();
        private static long[] ticks = new long[256];
        private static int[] calls = new int[256];
        private static System.Threading.Timer timer;

        public static int Register(string name)
        {
            lock (Names)
            {
                Names.Add(name);
                if (Names.Count > ticks.Length)
                {
                    Array.Resize(ref ticks, ticks.Length * 2);
                    Array.Resize(ref calls, calls.Length * 2);
                }
                timer ??= new System.Threading.Timer(_ => Report(), null, 10000, 10000);
                return Names.Count - 1;
            }
        }

        public static void Record(int id, long start)
        {
            ticks[id] += System.Diagnostics.Stopwatch.GetTimestamp() - start;
            calls[id]++;
        }

        private static void Report()
        {
            var rows = new List<(string Name, long Ticks, int Calls)>();
            lock (Names)
            {
                for (int i = 0; i < Names.Count; i++)
                {
                    if (calls[i] > 0)
                        rows.Add((Names[i], ticks[i], calls[i]));
                    ticks[i] = 0;
                    calls[i] = 0;
                }
            }
            rows.Sort((a, b) => b.Ticks.CompareTo(a.Ticks));
            double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency / 10;
            Console.WriteLine($"[SMAPI-NX profile] patched methods (inclusive), last 10 s, {rows.Count} active:");
            foreach (var row in rows.GetRange(0, Math.Min(15, rows.Count)))
                Console.WriteLine($"[SMAPI-NX profile]   {row.Ticks * f,7:0.0} ms/s {row.Calls / 10.0,8:0.0} calls/s  {row.Name}");
        }
    }
}
