// ildump <assembly> <Type::Method substring>...  : prints IL of matching methods.
// ildump --pinvoke <assembly>...                   : lists P/Invoke module/entry points.
using System; using System.Linq; using Mono.Cecil;
if (args[0] == "--alias")
{
  // --alias <in> <out> <name> <publicKeyToken hex>: copy of an assembly under another identity (same MVID and tokens).
  // Used only as an AOT-compile reference (e.g. Microsoft.Xna.Framework -> MonoGame.Framework); never deployed.
  var a = AssemblyDefinition.ReadAssembly(args[1]);
  a.Name.Name = args[3];
  a.MainModule.Name = args[3] + ".dll";
  a.Name.PublicKey = Array.Empty<byte>();
  a.Name.PublicKeyToken = Convert.FromHexString(args[4]);
  a.Name.HasPublicKey = false;
  a.Name.Version = new Version(4, 0, 0, 0);
  var mvid = a.MainModule.Mvid;
  a.Write(args[2]);
  Console.WriteLine($"alias {args[3]} mvid {mvid} -> {AssemblyDefinition.ReadAssembly(args[2]).MainModule.Mvid}");
  return;
}
if (args[0] == "--refs")
{
  // --refs <assembly> [scope]: assembly references; with scope, the types/members imported from that assembly and their users
  var a = AssemblyDefinition.ReadAssembly(args[1]);
  foreach (var r in a.MainModule.AssemblyReferences) Console.WriteLine($"ref {r.FullName}");
  if (args.Length > 2)
  {
    foreach (var tr in a.MainModule.GetTypeReferences().Where(t => t.Scope?.Name == args[2])) Console.WriteLine($"type {tr.FullName}");
    foreach (var t in a.MainModule.GetTypes())
      foreach (var m in t.Methods.Where(m => m.HasBody))
        foreach (var i in m.Body.Instructions)
          if (i.Operand is MemberReference mr && (mr.DeclaringType?.Scope?.Name == args[2] || (mr is TypeReference trr && trr.Scope?.Name == args[2])))
          { Console.WriteLine($"use {m.FullName} 0x{m.MetadataToken.ToUInt32():x} -> {mr.FullName}"); break; }
  }
  return;
}
if (args[0] == "--types")
{
  var a = AssemblyDefinition.ReadAssembly(args[1]);
  foreach (var t in a.MainModule.GetTypes().Where(t => t.FullName.Contains(args[2])))
    Console.WriteLine($"{(t.IsPublic || t.IsNestedPublic ? "public" : "internal")} {t.FullName} :: {string.Join(", ", t.Methods.Where(m => m.IsStatic && m.IsPublic).Select(m => m.Name).Distinct().Take(10))}");
  return;
}
if (args[0] == "--pinvoke-full")
{
  var a = AssemblyDefinition.ReadAssembly(args[1]);
  foreach (var m in a.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.IsPInvokeImpl && m.PInvokeInfo?.Module.Name == args[2]))
    Console.WriteLine($"{m.FullName} entry={m.PInvokeInfo.EntryPoint} cc={m.PInvokeInfo.Attributes}");
  return;
}
if (args[0] == "--pinvoke")
{
  foreach (var path in args.Skip(1))
  {
    var a = AssemblyDefinition.ReadAssembly(path);
    foreach (var g in a.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.IsPInvokeImpl && m.PInvokeInfo != null).GroupBy(m => m.PInvokeInfo.Module.Name))
      Console.WriteLine($"{System.IO.Path.GetFileName(path)} -> {g.Key}: {g.Count()} ({string.Join(" ", g.Select(m => m.PInvokeInfo.EntryPoint).Distinct().Take(12))}{(g.Count() > 12 ? " ..." : "")})");
  }
  return;
}
var asm = AssemblyDefinition.ReadAssembly(args[0]);
foreach (var t in asm.MainModule.GetTypes())
  foreach (var m in t.Methods.Where(m => m.HasBody))
  {
    var name = $"{t.FullName}::{m.Name}";
    if (!args.Skip(1).Any(a => name.Contains(a))) continue;
    Console.WriteLine($"== {m.FullName}");
    foreach (var i in m.Body.Instructions) Console.WriteLine($"  {i}");
  }
