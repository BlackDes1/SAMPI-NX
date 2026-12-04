// nxharmony <0Harmony.dll in> <SmapiNx.Runtime.dll> <0Harmony.dll out>
// Rewrites HarmonyLib.AccessTools.Identifiable (identity) and HarmonyLib.PatchTools.DetourMethod(MethodBase, MethodBase) to call
// SmapiNx.Runtime.HarmonyBridge.DetourMethod, so Harmony patches use the interpreter detour.
using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(args[0])));
var harmony = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters { AssemblyResolver = resolver });
var bridgeAsm = AssemblyDefinition.ReadAssembly(args[1]);
var bridge = bridgeAsm.MainModule.GetType("SmapiNx.Runtime.HarmonyBridge").Methods.Single(m => m.Name == "DetourMethod");
var target = harmony.MainModule.GetType("HarmonyLib.PatchTools").Methods
    .Single(m => m.Name == "DetourMethod" && m.Parameters.Count == 2);
var body = target.Body;
body.Instructions.Clear();
body.ExceptionHandlers.Clear();
body.Variables.Clear();
var il = body.GetILProcessor();
il.Emit(OpCodes.Ldarg_0);
il.Emit(OpCodes.Ldarg_1);
il.Emit(OpCodes.Call, harmony.MainModule.ImportReference(bridge));
il.Emit(OpCodes.Ret);
// AccessTools.Identifiable asks MonoMod.Core's PlatformTriple, which has no libnx platform.
// On mono the reflection object is already the identifiable one, so return it unchanged.
var ident = harmony.MainModule.GetType("HarmonyLib.AccessTools").Methods.Single(m => m.Name == "Identifiable" && m.Parameters.Count == 1);
ident.Body.Instructions.Clear(); ident.Body.ExceptionHandlers.Clear(); ident.Body.Variables.Clear();
var il2 = ident.Body.GetILProcessor();
il2.Emit(OpCodes.Ldarg_0);
il2.Emit(OpCodes.Ret);
Console.WriteLine($"rewrote {ident.FullName} -> identity");
harmony.Write(args[2]);
Console.WriteLine($"rewrote {target.FullName} -> {bridge.FullName}");
