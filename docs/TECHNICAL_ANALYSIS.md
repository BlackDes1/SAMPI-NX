# SMAPI-NX – Technical Analysis (Phase 1)

Date: 2026-12-02. All findings are from the supplied files unless marked *unverified*.
Scripts: `tools/analysis/nso_extract.py` (NSO → flat image), `python -m nxpack inspect` (XNB).

## 1. Switch game (`stardewswitch/`)

| Item | Value | Source |
|---|---|---|
| Title ID | `0100E65002BB8000` (update `0100E65002BB8800`, v1310720) | `meta/*.cnmt`, NSP names |
| Display version | `1.6.15.13` | `control/control.nacp` @0x3060 |
| Executable | `exefs/main` NSO, 85 MB packed; text 0x7C45CF0, ro 0x3DCD3E8, data 0xE74D28 (LZ4) | NSO header |
| Build ID (main) | `e7f845093e8cbc68dacf011ccb620d6667b5a20b` | NSO header @0x40 |
| Other exefs | `rtld`, `sdk`, `main.npdm`; **no subsdk** (subsdk0–9 free) | listing |
| romfs | `Content/` only: 4095 `.xnb`, XACT audio (`.xwb/.xsb/.xgs`), `manifest.txt` (3549 entries). **No DLLs.** | listing |
| Code branch | `stardew_console_mobile_1_6` | path string in `main` |

### 1.1 Runtime: Sickhead BRUTE (IL → C++ AOT)
Evidence in `main` strings:
- `D:/Projects/Stardew/MonoGame/Switch/Brute/mono/mscorlib/System/String.icall.cpp`, `.../Threading/ThreadPool.icall.cpp`, `.../1nternal/SyncBlock.cpp`
- `D:\Projects\Stardew\stardew_console_mobile_1_6\Brute\Switch\bin\NX64\Release\StardewValley.nss` (symbol file, **not shipped**)
- `BRUTE_AllocConstString`, `[BRUTE] ThreadPool_Worker%d`

Negative evidence (0 hits): `mono_*` exports, `il2cpp`, `System.Private.CoreLib`, `Reflection.Emit`, `DynamicMethod`, `HarmonyLib`.
Dynamic symbol table: 706 symbols, 69 exported, all Nintendo SDK / libc++. **No game symbols.**

Conclusion: all managed code (game, MonoGame, xTile, Mono-derived mscorlib) is compiled to native ARM64. There is no CLR, no JIT, no IL interpreter and no IL in the package.

### 1.2 Retained metadata
UTF-16 type-name strings with assembly tags (counts): `<StardewValley>` 97,631; `<mscorlib>` 92,470; `<MonoGame.Framework>` 17,535; `<StardewValley.GameData>` 16,778; `<System>` 2,683; `<xTile>` 1,143. Field names partly present (e.g. `m_NextActivator`); most method names absent (`checkForLevelUp` 0 hits). A pointer table of these strings exists near data offset `0xBDEEA10`. BRUTE's type-info layout is **not yet decoded**.

### 1.3 Content format
| | Switch | PC 1.6.15 |
|---|---|---|
| XNB header | `XNB` `S` v5 flags `0x40` (LZ4, Reach) | `XNB` `w` v5 flags `0x81` (LZX, HiDef) |
| Type readers | identical names (`ReflectiveReader<StardewValley.GameData.*>`, `xTile.Pipeline.TideReader`) | same |
| Textures | SurfaceFormat.Color, 1 mip, premultiplied alpha | same format |
| `Content/Data` | 289 files; legacy extras: `ObjectInformation`, `BigCraftablesInformation`, `Blueprints`, `NPCDispositions`, `weapons`, `fruitTrees`, `eventConditions`, `MineRooms` | 193 files |
Some textures differ from PC (e.g. `Portraits/Abigail` file differs; Switch 128×320).
Switch XNB re-encode is byte-identical for `Texture2D` bodies (tested).

## 2. PC game (`Stardew Valley/`)
1.6.15.24356, .NET 6 (`win-x64`), MonoGame.Framework.DesktopGL 3.8.0.1641, managed `Stardew Valley.dll`, `StardewValley.GameData.dll`, `xTile`, `Lidgren.Network`, Galaxy/Steam natives. Same content version as Switch → PC asset paths and data models are the right reference for content mods.

## 3. Original SMAPI (`SMAPI-develop`, 4.5.2, min game 1.6.14)
Requires: .NET 6 CLR, loading of IL assemblies (`Assembly.Load`), Mono.Cecil assembly rewriting, Harmony (runtime IL patching through MonoMod / native detours of JIT output), reflection over game types. Every one of these requires a managed runtime with the game's IL. **None exist on Switch.**
Reusable as-is: design and behaviour (mod discovery rules, manifest schema, dependency ordering, log format, content pipeline semantics). Not reusable as binaries.

## 4. Android implementations
- *SMAPI-For-Cinderbox*: SMAPI 4.5.2 fork with `#if SMAPI_FOR_ANDROID`; reports Linux so PC mods take desktop code paths; redirects content paths; rewrites mobile APIs with Cecil.
- *SMAPI-Android-Launcher*: extracts managed assemblies from the Play Store APK (Xamarin assembly store), Harmony-patches them, boots a custom `libmonosgen-2.0.so`.
Both depend on the Android game shipping **managed IL + Mono**. Switch ships neither, so their runtime approach does **not** transfer. Transferable: path-redirection ideas, mobile-API rewrite tables (Switch is the same console/mobile branch), log handling.

## 5. Switch plugin references
- *SaltyNX*: sysmodule (`saltysd_proc`) injects `saltysd_core` + plugins into game processes; needs Atmosphere. Generic hooking by symbol; Stardew exports no game symbols. Not available in Ryujinx (no sysmodules). Its README itself recommends exlaunch for game-specific work.
- *feth-overlays*: Tesla overlays editing game memory from **another process** (dmnt-style). Useful for debug viewers on hardware only; not a loader.
- Best foundation: **exlaunch-style subsdk injection** (`exefs/subsdk0` + hooks). Works with Atmosphere exefs/LayeredFS and is the mechanism Ryujinx supports for exefs mods. *(Ryujinx support of added subsdk for this title: unverified.)*

## 6. Ryujinx
`ryujinx/`: v1.4.0 (log `Ryujinx_1.4.0_2026-12-01_16-45-57.log`), Launch Mode `UserProfile` (data in `%APPDATA%\Ryujinx`, not visible from this session), MemoryManagerMode `HostMappedUnsafe`. Stardew is in the game list (metadata created for `0100e65002bb8000`); **no Stardew launch log yet → no baseline yet.**
Mod paths (Ryujinx docs, *to verify*): `<data>/mods/contents/<tid>/<name>/romfs|exefs`. No sysmodules → SaltyNX unusable in emulator.
Limitation of this session: commands run in a Linux VM; Ryujinx.exe cannot be started from it (needs Windows-side launch or computer use).

## 7. Answers
1. **Runtime**: Sickhead BRUTE native AOT (C++ from IL), Mono-derived BCL. No CLR/JIT/IL.
2. **PC SMAPI assemblies loadable?** No. Nothing can execute IL.
3. **PC C# mods execute?** No, not without a new managed runtime plus a game bridge (see §8).
4. **Harmony?** Not as-is: no IL of game methods exists to rewrite. A native hook framework (exlaunch) can hook functions once their addresses are known; mapping Harmony patches onto that is research-grade.
5. **Reuse from Android**: concepts and mobile API mapping tables only; runtime approach not applicable.
6. **SaltyNX/FETH**: confirms in-process injection is viable on hardware; use exlaunch-style subsdk instead (emulator-compatible, game-specific).
7. **Ryujinx**: LayeredFS romfs mods (primary test path now), exefs mods, logs (`OutputDebugString` → Guest log). No sysmodules.
8. **Switch-specific components**: content baker (XNB/LZ4), LayeredFS packager, native bootstrap (subsdk), BRUTE function locator, SD-card log/config, later a managed runtime host.
9. **Best realistic compatibility**: Hybrid — offline content baking now (content packs), native bootstrap for runtime hooks next; managed C# mods only via long-term interpreter + bridge research.
10. **Biggest obstacles**: no IL / no runtime; no symbols; undocumented BRUTE ABI (object layout, vtables, GC, strings); legacy console data formats; Data XNB serialization must match Switch types exactly.
11. **Smallest viable PoC**: (a) *done*: bake a Content Patcher image pack into Switch XNB + LayeredFS; (b) next: subsdk0 bootstrap that writes `sdmc:/smapi-nx/log.txt` and hooks one known function.

## 8. Architecture evaluation
| Approach | Feasible | PC mod compat | Cost | Verdict |
|---|---|---|---|---|
| A Native SMAPI runtime (re-port SMAPI to C++) | partly | content only; C# mods none | high | subset only |
| B Bootstrap + managed runtime (Mono interp for Horizon + generated bridge to BRUTE natives) | unproven | highest possible | very high (bridge per game method, GC interop) | long-term research |
| C Native compatibility layer (C++ reimplementing CP/frameworks) | yes | content packs, selected frameworks | medium-high | good for content |
| D Hybrid (offline baker + native bootstrap + optional runtime later) | yes, incremental | content now, more later | staged | **recommended** |

## 9. Compatibility overview (realistic)
- Static content packs (Load/EditImage/EditData without game-state conditions): **achievable now/soon** (offline).
- Dynamic content (season/day/weather tokens, `When` on game state): needs native runtime hooks into asset loading (Phase 4).
- Maps (`.tmx/.tbin`): needs xTile TIDE writer (feasible, offline).
- Audio: XACT banks; feasible only for replacing whole banks.
- C# SMAPI mods, Harmony mods, frameworks with code (SpaceCore, GMCM, Json Assets runtime, Alternative Textures): **not achievable** without approach B.

## 10. Addendum (session 2): PC-runtime route ("Cinderbox for Switch")
The BRUTE build cannot run C# mods, but the **PC game's managed assemblies can run on Switch** through
[mono-nx](https://github.com/exelix11/mono-nx) (MIT): Mono .NET 9 runtime ported to libnx, interpreter mode, static
P/Invoke shims (SDL2, OpenGL/mesa, OpenAL). This is the same idea as Cinderbox on Android: the user supplies the PC
game (Steam/GOG), SMAPI runs on top, PC mods load unchanged.

Measured in Ryujinx 1.4.0 (probe `runtime/probe`, mono-nx rel-3 Debug runtime):
| Check | Result |
|---|---|
| Load `Stardew Valley.dll` 1.6.15.24356 (PC), reflect 1873 types, MonoGame 1070 types | OK |
| Mono.Cecil read of the game (SMAPI rewriter prerequisite) | OK, 0.7 s |
| `DynamicMethod`, `AssemblyBuilder` | OK |
| Harmony 2.4.2 prefix / postfix / transpiler / virtual already-executed method / game method / unpatch | **OK** with SMAPI-NX interpreter detour |
| Interpreter speed: 10M-iteration int loop | 0.78 s (Debug runtime, emulator) |

Harmony on the interpreter: MonoMod.Core has no libnx platform and no JIT exists on Switch (W^X). SMAPI-NX adds an
icall in its launcher (`native/launcher/source/smapinx_interp.c`) that transforms Harmony's replacement in optimized
mode and copies its compiled interpreter state into the original's `InterpMethod` (callers, vtables and delegates keep
pointing at that record). `tools/nxharmony` rewrites `0Harmony.dll`: `PatchTools.DetourMethod` →
`SmapiNx.Runtime.HarmonyBridge.DetourMethod`, `AccessTools.Identifiable` → identity.
Known limits: callers that already inlined a tiny original keep the old body; in-flight frames finish with old code.

Game native dependencies (P/Invoke census): SDL2 (clipboard), MonoGame → `libdl.so.2` `dlopen/dlsym`, `libc` `uname`,
SDL2/GL/OpenAL loaded dynamically; `FAudio` (155 entry points, XACT audio); `liblwjgl_lz4` (3 LZ4 calls);
`GalaxyCSharpGlue` (GOG SDK), `libSkiaSharp`, TextCopy clipboard, Imm32/user32 (Windows only).

Boot result (same session): with the shims and `runtime/SmapiNx.Boot`, the PC game 1.6.15.24356 runs
`Program.Main` → `GameRunner` → `Game.Run` and shows the title screen in Ryujinx. Required fixes: managed game DLLs
beyond the BCL (`System.Data.HashFunction.*` etc.), non-fatal Debug-BCL asserts, XmlSerializer reflection mode,
desktop-GL context request (devkitPro SDL2 defaults to GLES → MonoGame "requires ARB_framebuffer_object").
