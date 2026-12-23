# Progress

## 2026-12-04 – Session 13: hardware measurements, XmlSerializer startup fix
Measured on hardware (sys-botbase automation `win/sw_tool.py`: kill/push/run/mirror/mv/ls/shot), 39 mods, handheld.
- Cause of the slow start: `Game1`'s static init (SMAPI version check), via `SerializableDictionary` →
  `SaveSerializer.GetSerializer`, initializes `SaveGame`, which builds the save XmlSerializers with Ref.Emit
  code generation. That takes 37 s on hardware.
- `runtime/SmapiNx.Boot/XmlHybrid.cs`:
  - serializers are built in reflection-only mode;
  - reading uses the reflection reader, with fixes for read-only fields, ambiguous `Add` overloads and
    read-only collection members (filled in place);
  - writing uses a code-generated twin, built on first save.
  - Ryujinx: a 3 MB save, read both ways, gives identical XML. The `game/xmlcodegen` file restores the old behaviour.
- Hardware: boot → title 153 s → 103 s; save list < 1 s (was minutes); save load ~51 s. In game ~52 FPS
  (update 4.2 ms, draw 15 ms). Of the draw time, 12.9 ms is the base game's `_draw`; mod events are negligible.
- SMAPI timing marks `[nx-mark]`; `game mode` / `title sub menu` lines in the boot log. SMAPI must be built with
  `-p:SmapiForSwitch=true`.
- Build the test turbo from `sw_tool.py mirror`, otherwise the mod AOT modules don't match.
- GL profiler (`native/launcher/source/smapinx_glprof*.{c,s}`, enabled by the file `/switch/smapi-nx/glprof`): timing
  trampolines for every GL function MonoGame loads through SDL_GL_GetProcAddress. Hardware, in game:
  - only ~2.3 ms per frame are spent in GL (glDrawElements ~1.05 ms at ~720 draws/frame, glClear 3×/frame ~0.7 ms);
  - the remaining ~13 ms of draw time is managed AOT code (game + SpriteBatch).
  The GL driver is not the bottleneck.
- Tried and dropped:
  - `mesa_glthread=true`: no effect;
  - mono AOT `-O=all` / `-O=abcrem`: assertion in decompose.c.
- Frame hitches (user priority). `SmapiNx.Boot` logs every update/draw over 30 ms as `HITCH` with GCs, interpreter
  compiles, uncached asset loads (with the mod that triggered them), location and menu. Causes found on hardware, and fixes:
  - Interpreter compiles on first use (opening the GameMenu: 285 methods, 0.6 s). Fix: a learned warm list
    (`home/interp-warm.txt`). Methods that took >= 1 ms to compile are saved as reflection descriptors; Harmony
    replacements are saved as `patch|<original>`. At the next title screen they are compiled (~165 methods, 2.4 s).
    GameMenu open: 1.6 s → 0.56 s. Compiling all 236 Harmony replacements up front took 17 s, so that was dropped.
    On a background thread it deadlocked with the GC.
  - Content Patcher time-dependent patches make SMAPI reload NPC dialogue every in-game 10 minutes (7 s real): a
    50–150 ms hitch. SMAPI now keeps unedited copies of simple data dictionaries (`GameContentManager.RawLoadCached`).
    Most of the cost is still the edits: CP's generic instances, e.g. `EditDataPatch.Edit<Dictionary<string,string>>`,
    run in the interpreter.
  - Open: generic instances over game types run interpreted even though the AOT modules contain them (likely the
    interpreter→AOT call path for gshared/GVM calls). This is the next big lever for both hitches and steady FPS.
- Session 13b (hardware, on the farm, 39 mods):
  - Interpreter entry profiler (runtime patch 16, file `/switch/smapi-nx/interpprof`): time per method that native code
    calls in the interpreter. Hot spots are Harmony-patched methods, whose replacement copies the original body into
    the interpreter.
  - Runtime patch 15: interpreted code may call AOT code of generic instances (upstream disables jit_call for inflated
    methods outside llvm-only; shared code gets a static rgctx trampoline; gsharedvt stays interpreted).
    `SMAPINX_NO_GENERIC_JITCALL=1` turns it off.
  - Runtime patch 17 + `Boot.UpdateWrapperPrefix`: "native originals". For methods patched without transpilers, a
    Harmony transpiler replaces the copied original body with a call to a stub that the interpreter jit-calls with the
    original's AOT code (131 methods with all mods). It only applies where an AOT gsharedvt out wrapper exists for the
    signature. Farm with all mods: draw 23.7 → 19.3 ms, update 17 → 14 ms (23 → 29 FPS).
  - DynamicShader is by far the biggest cost: its transpiled SpriteBatcher.DrawBatch, DrawTile etc. run in the
    interpreter. Farm without it: ~50 FPS (update 7.9 ms, draw 11.6 ms).
  - Major GC pause seen: 0.8 s (non-concurrent). Default is back to `major=marksweep-conc`.
  - Warm list compile at the title screen hung several times with patches 15/17 (different methods each time, likely a
    lock order with other threads). Off by default now (file `/switch/smapi-nx/warm-on` enables it); recording continues.
- Session 13c: DynamicShader removed at the user's request (moved to `/switch/smapi-nx/mods-disabled/`, also in the
  test mirror). Hitch fixes in SMAPI:
  - Cache invalidation by name checks the raw key before parsing it (`GameContentHelper.InvalidateCache`).
    Map paths are only parsed when the predicate matches. Parsed names are cached for predicate invalidations.
    Buff Framework's invalidation every 7 s: scan 10.7 → ~1.5 ms.
  - NPC dialogue is read into the raw cache at `LoadStage.SaveParsed` (52 files, 0.4 s during the load). The dialogue
    batches during play are gone (loads now 0.3 ms).
  - Remaining periodic hitch: Buff Framework, ~31–36 ms every 7 s (its dictionary reload and Content Patcher edit).
  - Farm without DynamicShader: ~48 FPS (update ~9 ms, draw ~12 ms).
- Session 13d: **LLVM AOT**.
  - `wsl/build_aotcross_llvm.sh`: cross compiler with `MonoAOTEnableLLVM` (LLVM sdk/tools packages; `opt`/`llc`
    bundled). The old compiler is kept as `mono-aot-cross.nollvm`.
  - Runtime patch 18: weak defaults for the launcher hooks, so the cross compiler links.
  - Runtime patch 19: `SMAPINX_LLVM_PIC=1` makes `llc` use `-relocation-model=pic`, because the NRO is a PIE.
  - `build_turbo.sh`: `TURBO_LLVM` (on by default when the kit has `llc`). Assemblies over 1.5 MB compile one at a time
    (Stardew Valley.dll needs ~5.2 GB, 7 min), the rest in parallel (`TURBO_JOBS`, default 4). `TURBO_RESUME=1`
    keeps the objects of an interrupted run. A full build takes ~25 min in WSL (7.5 GB RAM).
  - `0Harmony` fails in LLVM mode and stays interpreted.
  - Hardware, farm, all mods except DynamicShader: **~59 FPS** (update 5.6 ms, draw 10.6 ms; before: ~48 FPS,
    9.4/11.9 ms). Title screen 71 s after boot (was 81). NRO 298 MB (was 377).
- Next: Harmony in LLVM, Buff Framework hitch (~30 ms every 7 s), first menu open ~0.5 s, kit/package with LLVM.
- Former next big lever: mono LLVM AOT (done) (better code generation for the game's draw and update code).
- Open: mod load/entry time (~50 s), NRO launch ~45 s.

## 2026-12-03 – Session 12: turbo build for any mods
**User decisions:**
- Goal: 60 FPS handheld at stock clocks, mostly native, works with any mods.
- Chose a PC-side compile tool over a JIT on the console.
**Linux build:** no gain. The managed DLLs are different builds of the same code (no Netcode.dll), and the native libs
are x64.
**Completed:**
- `wsl/make_turbo_kit.sh` → `build/turbo-kit`:
  - `base.o`: `ld -r` of the launcher objects + mono runtime + ICU + SDL2/mesa/OpenAL, with the
    `mono_interp_transform_method` wrap applied.
  - mono-aot-cross (needs only libc).
  - Scripts: `turbo/build_turbo.sh`, `Build-Turbo.cmd`, `xna_alias.py` (a Python MonoGame→XNA identity alias, which
    replaces the Cecil tool), `gen_aot_register.sh`.
- `build_turbo.sh <SD smapi-nx>`: compiles CoreLib, framework libs, game, SMAPI, all mods and SMAPI's rewritten mod
  copies in parallel. Then it links `smapi_nx.nro` and writes it to the SD card (old one kept as
  `smapi_nx.standard.nro`). Takes 55 s on this PC: 88 modules, 366 MB.
- Launcher main.c: AOT registration through the weak `smapinx_aot_register()` (generated `aot_register.c`).
  `aot_compile.sh` export also writes `aot_register.o`.
- The package contains `turbo/`.
**Ryujinx (turbo from the kit, 36 mods):** after load, 0 interpreter compiles; 3 ms update + 8 ms draw. Boot to
title ~2 min (Ryujinx).
**Open:** hardware FPS and load-time profile. Memory: the 366 MB NRO leaves less heap (native 1460/1748 MB used in
game).

## 2026-12-03 – Session 11: hardware results, more AOT (libraries, SMAPI, mods)
**Hardware (user, 36 mods, handheld):**
- Build 4 standard: 1–9 FPS in game.
- Build 4 turbo (game DLLs AOT): 20–43 FPS. Update 9–34 ms, draw 12–19 ms. Still 50–500 interpreter compiles every
  10 s (0.3–4 s each 10 s) → stutter. Startup compiled 32k methods / 101 s.
**Ryujinx breakdown** (new `interpreter compiles by assembly` log line, every 30 s; `SMAPINX_INTERPTRACE=<assembly>`
lists the methods): SMAPI 35 s, CoreLib, Harmony, Cecil, System.Private.Xml, ContentPatcher, System.Linq, Newtonsoft.
**Completed:**
- `wsl/aot_game.sh` sets:
  - fw (shareable): + System.Linq/Xml/Collections/Regex/Text.Json/…, Harmony, Cecil, MonoMod, Newtonsoft, Pintail,
    SMAPI toolkit.
  - local: + SMAPI, TMXTile, all mod DLLs (plus the rewritten copies SMAPI saves).
- `wsl/aot_all.sh` recompiles everything, CoreLib first.
- SMAPI fork (`AssemblyLoader`, `SmapiNxAot`): rewritten mod assemblies get a deterministic new MVID and are saved to
  `$HOME/smapi-nx-aot`, so stale precompiled code is never used for rewritten IL.
- Runtime patches:
  - 12: AOT compiler puts the method address table in .text. Fixes R_AARCH64_CALL26 overflow above 128 MB of code.
  - 13: redirect in GC-unsafe mode (fixes "Cannot transition thread … STATE_BLOCKING").
  - 14: mismatching AOT modules are skipped (interpreted) instead of aborting.
- Launcher `smapinx_redirect` enters GC-unsafe mode too.
**Ryujinx (local turbo set, 36 mods):** after load, 0 interpreter compiles; 3 ms update + 8 ms draw; title 0.8 + 2 ms.
Turbo NRO 338 MB, package NRO ~180 MB.
**Open:** hardware run of the new builds. Draw time (GL/mesa) is now the larger part. Patched methods
(Microsoft.GeneratedCode) stay interpreted.

## 2026-12-03 – Session 10: mixed-mode AOT (native code) for the PC port
**Why:** hardware test of build 3 ran at about 5 FPS in game. All C# ran in the mono interpreter.
**Completed:**
- AOT cross compiler (Release, WSL) and `wsl/aot_compile.sh`: static AOT objects; `aot_modules.h` registration header.
- Launcher mixed mode `MONO_AOT_MODE_INTERP`, built with `AOTDIR`. Fallback `SD:/switch/smapi-nx/no-aot`.
  Runtime feature switches via `monovm_initialize`: EventSource/Meter off, `Switch.System.Reflection.ForceInterpretedInvoke`.
  `mono-options.txt` also takes `VAR=value` lines (environment).
- Runtime patches 3–11 in `wsl/patch_runtime.py` (rebuild: `wsl/rebuild_mono.sh`):
  - codeman write helpers in INTERP mode;
  - exception trace (`SMAPINX_EXCTRACE`);
  - interpret callees that have no AOT gsharedvt_out wrapper;
  - interp-entry → method map for delegates;
  - delegate diagnostics + stack dump;
  - no JIT calls for runtime-implemented methods;
  - delegate ctor with an interpreter function pointer;
  - **redirect**: Harmony-patched methods with AOT code run in the interpreter. GOT/PLT slots and vtables are
    retargeted, and lookups skip their AOT code. The launcher calls `smapinx_aot_redirect` after each body swap.
- CoreLib AOT needs more trampolines (`ntrampolines=65536,...`); it ran out at 4096.
- Game DLL AOT (`wsl/aot_game.sh`, `no-direct-calls`): Stardew Valley, GameData, xTile, MonoGame, Netcode.
  Netcode is compiled against `build/aot-alias/Microsoft.Xna.Framework.dll`, a MonoGame copy with the XNA identity and
  the same MVID (`tools/ildump --alias`).
- Two AOT sets in `%LOCALAPPDATA%/smapinx`:
  - `aot-fw` (CoreLib only): shareable, goes in the package.
  - `aot` (+ game DLLs): **local only**. `win/tasks/t_personal.ps1` → `dist/PERSONAL-do-not-share/smapi_nx.nro`.
  The package scripts refuse a launcher whose `build/launcher/aotset.txt` isn't `release` / `release+aot-fw`.
**Results (Ryujinx, not hardware):**
- CoreLib only: startup ~10 s faster; in-game frame time unchanged.
- Game AOT, vanilla: update 3.5→2.4 ms, draw 7.5→5.0 ms; title 0.7 + 2 ms.
- Game AOT + SMAPI + 36 mods: LOAD-menu save loads; in game 3.1 ms update + 9.4 ms draw at 60 FPS.
  Harmony patches on AOT methods take effect (loadtrace hooks fire).
- `-O=-inline` for game DLLs costs ~nothing in Ryujinx. Left off for now: a patched small method inlined into AOT
  callers would bypass the patch. Turn it on (`AOT_FLAGS`) if a mod patch seems ignored.
**Open:** hardware numbers for both launchers. Users can't build the turbo launcher themselves yet (needs WSL +
devkitA64 + mono-aot-cross). Netcode AOT validity on the device (alias MVID check) is unverified. Interface calls
already bound through IMT thunks with target_code aren't retargeted.

## 2026-12-02 – Session 9: PC port again – resolution, thread placement, SMAPI fixes
**Analysis of the hardware log:**
- Title screen at 60 FPS, in game 0–5 FPS.
- libnx's newlib `pthread_create` uses `threadCreate(..., prio 0x3B, cpuid -2)`. So every helper thread (mono, the
  SDL/OpenAL audio mixer, Mesa, SMAPI) ran on core 0 at a lower priority than the game thread, and cores 1 and 2
  were idle. Ryujinx hides this because the host CPU is much faster.

**Completed:**
- Launcher `smapinx_threads.c` (`-Wl,--wrap=threadCreate`):
  - threads created with core -2 go to cores 1/2 round-robin, with core mask 0x6; core 0 stays with the game thread;
  - the file `/switch/smapi-nx/single-core` disables this;
  - icalls `InterpDetour.ThreadStats` and `OperationMode`.
- Resolution like the native Switch version (the native game renders 1920x1080 docked; compared title screenshots):
  - Boot sizes the SDL window to 1920x1080 docked and 1280x720 handheld. SDL recreates the EGL surface for the
    window size; the old 720p lock is removed.
  - Dock changes are polled every 30 ticks and resize the window; Stardew gets the normal size-changed event.
  - The file `/switch/smapi-nx/force-720p` keeps 720p.
  - The launcher no longer forces `nwindowSetDimensions`.
- SMAPI fork:
  - `TryGetAssemblyVersion` falls back to the AssemblyName version (FileVersionInfo is unsupported; there were 37
    exceptions per start);
  - no "Patched game code without Harmony fix" warning on SMAPI-NX;
  - `CheckForBlacklistUpdates: false` (no HTTPS/OpenSSL on Switch).
- Boot:
  - GL info is now logged after PlatformSetup: Mesa 20.1.0-rc3, nouveau NV120, GL 4.3 compat;
  - the memory line also logs threads on cores 1/2 and GC count;
  - diagnostics repeat later during startup.

**Results (Ryujinx, not hardware):**
- Docked: window, drawable and back buffer 1920x1080; 58–60 FPS in game with the user's mods.
- Handheld: 1280x720, 59–60 FPS.
- 10 threads moved to cores 1/2, 0 failures.

**Next:** hardware test of the thread placement and 1080p performance; profile on hardware if it's still slow.

## 2026-12-02 – Session 8: first hardware test; Switch-native mod loader
**Hardware test (user, PC-runtime build, 37 mods):**
- Title screen at 60 FPS on the real Switch.
- In game 0–5 FPS. The mod set included SDV-Radiance, a heavy shader mod. Saving took 41 s.
- SAAT audio mods are rejected by SMAPI itself (broken against game 1.6).

The user's direction: mods must work with the **installed Switch game**, not a PC port.

**Completed:**
- `native/modloader`: **Stardew Mod Loader**, a C++/libnx homebrew app (`stardew-mod-loader.nro`). It is a port of
  `tools/nxpack`.
  - Reads mods from `SD:/switch/stardew-mod-loader/Mods` (SMAPI folder rules, dependency order).
  - Applies Content Patcher `Load`/`EditImage`/`Include` with config tokens, `HasMod` and static `When`.
  - Reads the base assets from the installed game (`romfsMountDataStorageFromProgram(0x0100E65002BB8000)`), or
    from a dumped romfs at `SD:/switch/stardew-mod-loader/romfs` if present.
  - Writes Switch XNBs (LZ4) to `SD:/atmosphere/contents/0100E65002BB8000/romfs`.
  - Keeps a manifest (`installed.txt`): reinstall and remove delete only its own files.
  - Lists C# mods as impossible.
  - No C++ exceptions: GCC 16's unwinder executes `mrs gcspr_el0`, which Ryujinx doesn't emulate. A
    `--wrap=__cxa_throw` hook logs any throw.
- `wsl/build_modloader.sh` builds it in WSL. It downloads nlohmann/json 3.11.3 and stb_image once.
- Tests:
  - `win/tasks/t_mltest1.ps1` runs the loader in Ryujinx and presses A.
  - `t_switchgame.ps1` runs the real Switch game (base + update NSP, firmware copied read-only from
    `%APPDATA%\Ryujinx`) with the output as a Ryujinx LayeredFS mod.
  - `t_mlpkg.ps1` builds `dist/Stardew-Mod-Loader-switch-<date>.zip`.

**Results (Ryujinx 1.4.0):**
- With the user's 13 content packs, the loader applied 146 patches in ~40 s. 153 were not supported (mostly
  `EditData`) and 133 files were written.
- The real Switch game 1.6.15.13 loaded the modded romfs ("Replaced 133 file(s)"). The test pack's red title logo
  was visible at 60 FPS (`win/logs/shot_90.png`).

**Issues:**
- Ryujinx doesn't implement `OpenDataStorageByProgramId` (fs cmd 201), so the direct read of the installed game
  is untested; tests use the dumped-romfs fallback.
- `EditData`, `EditMap` and runtime conditions aren't supported. C# mods can't run on the Switch version.

**Next:**
- User hardware test of the loader.
- `EditData` (needs an XNB object serializer generated from the game's data types).
- `EditMap`.

## 2026-12-02 – Session 7: Release runtime (WSL) + sound
**Completed:**
- WSL Ubuntu 26.04 build environment:
  - `wsl/setup.sh` installs apt dependencies, clang 21 and devkitPro switch-dev (devkitA64 gcc 16.1.0, the same
    version as the Windows msys2 toolchain).
  - `wsl/run.ps1` runs scripts detached from Windows; logs go to `wsl/logs/`.
- `wsl/build_runtime.sh` builds the mono-nx `dotnet_runtime` fork (`libnx` branch, commit 289cdaa5) in **Release**:
  ICU, then `mono.runtime+mono.corelib+libs.native+libs.sfx`. Build tree: `/opt/smapinx-build/mono-nx` inside WSL.
- `wsl/patch_runtime.py` (SMAPI-NX runtime patches, idempotent):
  1. Emulated TLS (`mono-tls.c`, HOST_LIBNX): skip destructors for NULL values (POSIX semantics). Without this, a
     thread that detached from mono asserts in `unregister_thread` (`mono-threads.c:589`) when it exits, then
     crashes.
  2. `SocketAsyncEngine.Libnx.cs` referenced `Console`, which fails the Release build.
- `wsl/gather_release.sh` copies the build to `%LOCALAPPDATA%\smapinx\sdk-release` (link SDK) and
  `build/runtime-release/mono` (SD card BCL).
- Launcher Makefile takes `MONO_CONFIG` (Debug/Release). Tasks use the Release runtime by default
  (`SMAPINX_RUNTIME=debug` switches back), always relink, deploy `/switch/smapi-nx/mono` and write a test
  `config.ini` with svc output.
- Sound:
  - Boot logs the audio state every 30 s: engine, OpenAL device/context, source states.
  - `win/audiometer.ps1` measures the Windows output peak. Task plans support `<t>:meter:<seconds>`.
  - The game uses MonoGame OpenAL through the mono-nx dlshim (FAudio-CS is only used for reverb).
  - With the Debug runtime, OpenAL sources barely advanced (the game thread starved the mixer). With the Release
    runtime, audio is output.
  - Diagnostic bug fixed: reading `OpenALSoundController.Instance` from the diagnostics thread created the
    controller off-thread; now only the `_instance` field is read.

**Results (Ryujinx, not hardware):**
| Setup | Debug runtime | Release runtime |
|---|---|---|
| Title screen reached | ~300 s | 110 s (no mods) / 170 s (33 mods) |
| FPS in game, no user mods | 40–47 | 59–60 (60 = cap) |
| FPS in game, user's mods | 31–42 | 57–60 |
| Windows audio peak (title / farm) | (not measured) | 0.33–0.58, all samples non-silent |

**Issues:** audio verified by output level only, not by listening. SpaceCore still fails (MemoryMappedFiles).
Not tested on hardware.

**Next:** user hardware test with the new package.

## 2026-12-02 – Session 6: more FPS work + first hardware test package
**Completed:**
- SMAPI fork:
  - World location trackers are queued when they change (`LocationTracker.OnDirty`). Update, snapshot, reset and
    the SCore event loop now touch only changed locations.
  - The missing-location scan runs only when the tracked set changes.
- Boot: Debug-BCL asserts no longer build and print stack traces. A Harmony prefix on `DebugProvider.Fail` logs
  each distinct assert once. Before, XmlSerializer hit about 1000 asserts per save load, each printing a full
  stack trace.
- Launcher, for hardware:
  - Uses `/switch/smapi-nx/config.ini` (self-contained runtime in `/switch/smapi-nx/mono`) if present, else
    `/mono/config.ini`.
  - Refuses applet mode with an error (title takeover needed; override with `/switch/smapi-nx/allow-applet`).
  - Native window is always 1280x720.
  - Creates `/tmp` and `home` on start.
- Hardware test package:
  - `package/` (README guide, `config.ini`, `Install-SMAPI-NX.ps1/.cmd`). The installer copies the user's own
    PC game DLLs and Content.
  - `win/tasks/t_package.ps1` builds `dist/SMAPI-NX-switch-test-<date>.zip` (~30 MB). It aborts if game files are
    found in the package.
  - `t_pkgtest.ps1` installs the zip with its own installer into the Ryujinx SD card and loads the test save.

**Results (Ryujinx, not hardware):**
- Watchers with mods: ~50 → 25 ms/s. With mods: 35–40 FPS about 3 min after load.
- Package test: fresh install, then the save loads through the LOAD menu with 33 mods.

**Issues:** not run on a real Switch yet. Release runtime not possible here (needs a Linux .NET cross-build with
network access).

**Next:** user hardware test. Collect `smapi-nx-boot.txt` (fps/memory lines), `SMAPI-latest.txt`,
`native-log.txt`.

## 2026-12-02 – Session 5: FPS (SMAPI + mods vs vanilla)
**Completed:**
- FPS counter in `SmapiNx.Boot` (postfixes on `Game.Tick`/`GraphicsDevice.Present`, logged every 10 s to
  `smapi-nx-console.txt`).
- Profiler, enabled with `SMAPINX_PROFILE=1` (task) or a `profile` file in the game folder:
  - `SmapiNxProfiler` in the SMAPI fork: time per mod event handler, plus sections for game Update, game `_draw`
    and SMAPI watchers;
  - `PatchProfile` in `SmapiNx.Runtime`: calls and inclusive time per Harmony-patched method, measured in the
    detour forwarder.
- Finding: SMAPI's world watchers were the main SMAPI cost (257 ms/s, i.e. 4.3 ms per tick on the interpreter).
  Fixes in the SMAPI fork, all marked "SMAPI-NX":
  - `WatcherCore`: the location watcher was updated twice per tick upstream; now once.
  - Location tracking is paused while no mod listens to any `World.*ListChanged` event. Chest tracking is paused
    while nobody listens to `ChestInventoryChanged`. On resume the tracker is rebuilt, so changes made while paused
    are not reported.
  - `LocationTracker`: net-collection watchers report changes (`BaseDisposableWatcher.OnChanged`), so unchanged
    locations are skipped in update, snapshot and reset.
- Launcher reads optional mono options from `/switch/smapi-nx/mono-options.txt` (`--interp=...` sets
  `mono_interp_opts_string`). Task variable: `SMAPINX_MONOOPTS`.

**Results (Ryujinx, same save `SMAPINX_455874590`, standing on the farm, about 3 min after load, not hardware):**

| Setup | Before | After |
|---|---|---|
| Vanilla (no SMAPI) | 45–55 FPS | – |
| SMAPI, no user mods | 25–31 FPS | 40–47 FPS (watchers 257 → 13 ms/s) |
| SMAPI + user's 25 C# mods / 7 packs | 16–26 FPS steady, 0.7–2.5 in the first minute | 33–41 FPS (watchers 194 → ~50 ms/s) |

- All setups start slowly after a load (about 1–3 FPS for 30–60 s) while the interpreter compiles and tiers up
  new methods. The earlier 0.7–2.5 FPS reading was taken in that window.
- `--interp=-tiering` doubled startup (title screen at 600 s instead of 315 s), so it is not used.

**Issues:**
- The game is still about 15–25% below vanilla with mods. Remaining costs per second (profile):
  - mod `UpdateTicked` handlers, ~35 ms (CJB Cheats Menu ~12, NPC Map Locations ~10, Deep Woods ~3);
  - Harmony-patched `SpriteBatch.Draw` (11k calls/s, ~48 ms inclusive) and `GameLocation.isCollidingPosition`
    (~20–140 ms inclusive);
  - remaining watcher iteration, ~50 ms.
- The runtime is the mono-nx Debug build.

**Next:**
- Release mono runtime.
- Cheaper Harmony call path (the forwarder adds one interpreted call per patched call).
- Iterate only changed locations in `SCore` and the snapshot.
- Check per-mod settings, e.g. the NPC Map Locations update rate.

## 2026-12-02 – Session 4: test save + LOAD-menu test
**Completed:**
- `runtime/SmapiNx.TestHelper` (test-only SMAPI mod): creates the test save once (`TitleMenu.createdNewCharacter`,
  player SmapiNxTest, farm SMAPINX) only if no valid save exists; reports `title ready` (TitleMenu interactive),
  `load menu ready` (LoadGameMenu listed saves), SaveLoaded/DayStarted/Saved to `testhelper-status.txt`.
- Harmony detour now redirects the original to a forwarder DynamicMethod (args → call replacement → ret); copying the
  replacement body caused a mono abort (`MINT_LDSTR_DYNAMIC` resolves through the running frame's method). Probe 8/8.
- Heap split native 60 % / managed 40 % (`native/shared/heap.c`, vendored from mono-nx): at 50/50 the native heap ran
  out (`Could not allocate 8192 bytes`). Measured in game: native ~1.35 GB, managed ~180 MB.
- XmlSerializer back to default code generation (reflection mode threw NullReferenceException when writing saves).
- Launcher/boot diagnostics: memory log every 30 s, `smapi-nx-quit` / `smapi-nx-dump` trigger files, `loadtrace`.
- Task runner: `+N` relative plan steps, `<sec>:until:<text>` waits on the helper status, `win/task.abort`.
**Results (Ryujinx):** test save `SMAPINX_455874590` created with 33 mods (Spring 1 Y1). Later runs load it through the
game's LOAD menu with controller input (title ready → Down, A → load menu ready → A → DayStarted), no new saves
(`docs/img/2026-12-02-loaded-save-via-load-menu.png`). Load ≈ 2.5 min.
**Issues:** in-game ~0.7–2.5 FPS (Debug interpreter) – performance is the main blocker; input sent during the title
intro is lost (test waits for `title ready`).
**Next:** performance: Release mono runtime (Docker build of the mono-nx fork), then AOT for game/SMAPI.

## 2026-12-02 – Session 3b: SMAPI + PC mods on Switch (Ryujinx)
**Completed:** SMAPI 4.5.2 fork in `smapi/` (Switch changes marked `SMAPI-NX`), built with `-p:SmapiForSwitch=true`
(Unix build on Windows). Deployed in PC layout into the SD game folder by `win/tasks/t_boot.ps1`
(`StardewModdingAPI.dll`, `smapi-internal/`, `Mods/`; Harmony = SMAPI-NX build in the game folder).
SMAPI changes: platform = Linux when `SMAPI_NX=1` (launcher env); `Console.Title`/`ReadKey` guarded; Cecil resolver
searches the runtime's framework folders; managed MD5 fallback (`ManagedMd5`); PNGs decoded with MonoGame's internal
StbImageSharp (`ManagedImageDecoder`) instead of native SkiaSharp. `config.user.json`: CheckForUpdates, ListenForConsoleInput,
FixHarmony, CheckContentIntegrity off. Boot: resolves `smapi-internal`, console tee to `smapi-nx-console.txt`.
Launcher: `--wrap=socket` rejects AF_UNIX (Ryujinx crashed on it).
**Results (Ryujinx 1.4.0, user's 35 mod folders from `D:\Downloads\Mods`):** SMAPI loads 25 C# mods + 7 content packs,
"Mods loaded and ready!", title screen with GMCM button (`docs/img/2026-12-02-smapi-mods-title-ryujinx.png`). Boot to
title with mods ~2 min in Ryujinx (Debug runtime).
**Issues:** SpaceCore entry fails (System.IO.MemoryMappedFiles unsupported); Json Assets `HoeDirt.dayUpdate` patch:
interpreter detour -4 (replacement transform fails with a type-resolution error); 4 mods skipped by SMAPI's own
compatibility list (same on PC); in-game play with mods not tested yet; no audio.
**Next:** new game / save with mods; fix detour -4 (log the failing token); SpaceCore memory-mapped-file fallback;
FAudio; Release runtime for speed; hardware test.

## 2026-12-02 – Session 3: display + controller
**Completed (runtime/SmapiNx.Boot, native/launcher):**
- Display: devkitPro SDL2 keeps a 1280x720 EGL surface while reporting 1920x1080 docked → the game rendered 1080p into a
  720p surface (cropped). Fix: window forced to 1280x720 windowed at (0,0), back buffer 1280x720 (Harmony on
  `SdlGameWindow.CreateWindow` and `GraphicsDeviceManager.ApplyChanges`). Docked 1080p = open item.
- Controller: SDL sees "Switch Controller" but never sends CONTROLLERDEVICEADDED → registered via MonoGame internal
  `GamePad.AddDevice(0)` after `Game.DoInitialize`; label layout mapping (A=b0 confirm, B=b1) via
  `SDL_GameControllerAddMapping`.
- Cursor: MonoGame SDL mouse uses global position + warp (no-op on Switch) → virtual cursor (prefix
  `Mouse.PlatformGetState`, postfix `PlatformSetPosition`), real touch/mouse still followed.
- Harmony fix: Cecil-generated DMD replacements failed on protected members (mono ignores IgnoresAccessChecksTo for
  family access) → launcher sets `MONOMOD_DMDType=dynamicmethod`; probe has a protected-member case (all 7 pass).
- Task runner: physical scan codes for Ryujinx keys (`t_boot.ps1` plan `SMAPINX_PLAN`, German layout safe);
  input diagnostics with `SMAPINX_INPUTDIAG=1` (logs SDL/MonoGame/Stardew input on the game thread).
**Results (Ryujinx):** full title screen at 1280x720 (`docs/img/2026-12-02-title-screen-ryujinx.png` superseded);
D-pad snapping + A opens LOAD (`docs/img/2026-12-02-load-menu-via-controller.png`).
**Issues:** pressing A during the title intro leaves the title menu non-interactive (titleInPosition never set;
not yet known if game behaviour or interpreter float-compare bug); calling MonoGame SDL delegates off the game
thread crashes in mono-nx trampolines (avoid); audio still missing.
**Next:** SMAPI Switch build (SMAPI-develop 4.5.2) started from SmapiNx.Boot, then the user's mods.

## 2026-12-02 – Session 2: PC runtime route, Harmony on Switch
**Completed:** user approved downloads + use of the PC. Found mono-nx (Mono .NET 9 for libnx). Windows task watcher
(`SMAPI-NX-watch.cmd`, `win/`), isolated Ryujinx profile `test/ryujinx-data`. Downloaded mono-nx rel-3 (sd files + SDK),
cloned mono-nx sources and the runtime fork's interpreter sources (`third_party/`). Built launcher NRO
`native/launcher` (SDL2+GL+OpenAL shims + interpreter detour icall). `runtime/SmapiNx.Runtime`, `tools/nxharmony`,
`tools/ildump`, `runtime/probe`.
**Results (Ryujinx 1.4.0, not hardware):** PC `Stardew Valley.dll` 1.6.15 loads; reflection, Cecil, DynamicMethod,
AssemblyBuilder OK; Harmony prefix/postfix/transpiler/already-executed virtual/game method/unpatch all OK.
Interpreter (Debug runtime): 10M int loop 0.78 s. Game P/Invoke census in TECHNICAL_ANALYSIS §10.
**Later in session 2:** launcher shims `native/launcher/source/smapinx_dl.c` (libdl dlopen/dlsym → dlshim, libc uname
"Linux", liblwjgl_lz4 → liblz4); `runtime/SmapiNx.Boot` (starts `StardewValley.Program.Main`; Debug-BCL asserts made
non-fatal via `DebugProvider.s_FailCore`; XmlSerializer forced to ReflectionOnly; Harmony prefix on MonoGame
`SdlGameWindow.CreateWindow` requests a desktop GL compat 3.0 context, because devkitPro SDL2 defaults to GLES).
**Result: PC Stardew Valley 1.6.15 reaches the title screen in Ryujinx** (`docs/img/2026-12-02-title-screen-ryujinx.png`,
Ryujinx reports ~60 FPS). Task: `win/tasks/t_boot.ps1` (deploys the user's PC game DLLs + Content into
`test/ryujinx-data/sdcard/switch/smapi-nx/game`; that copy must never be distributed).
**Issues:** title screen is cropped (window/back-buffer size vs 1280x720/1920x1080); `GL info` logging failed (null);
no audio (FAudio not built; game falls back); input untested; runtime is mono-nx's Debug build; SMAPI not ported;
`build/test*` leftovers (no delete permission).
**Next:** fix resolution/scaling → controller input → FAudio → SMAPI Switch build loading the user's test mods.

## 2026-12-02 – Session 1
**Completed:** Phase 1 analysis (`docs/TECHNICAL_ANALYSIS.md`); project skeleton + docs; milestone 1 `tools/nxpack` (LZ4, XNB, Texture2D, CP Load/EditImage/Include/config tokens/HasMod, SMAPI-style discovery, dependency check, Atmosphere + Ryujinx LayeredFS layouts, report log).
**Files:** `CLAUDE.md`, `docs/*.md`, `tools/nxpack/*`, `tools/analysis/nso_extract.py`, `tests/run_tests.py`, `native/bootstrap/README.md`.
**Status:** source implemented; tests 18/18 pass on Linux (Python 3, Pillow 12.3, numpy 2.2.6) against real Switch romfs. Not compiled code, no build needed.
**Ryujinx:** not tested (no baseline yet; Ryujinx not launchable from the analysis VM).
**Hardware:** not tested.
**Known issues:** none in code. `build/test/` is a leftover of the first test run (session cannot delete files); its `out/ryujinx/mods/contents/0100e65002bb8000/SMAPI-NX` is a ready Ryujinx test package (Abigail portrait replaced by solid green, Cursors top-left 16×16 tinted red).
**Blockers:** devkitA64/libnx/exlaunch not available (permission to download needed); Ryujinx baseline needs a Windows-side launch.
**Next:** Ryujinx baseline + portrait Load test; EditData serializer (ReflectiveReader) for static data packs.

## Session 13e – Start-up loading screen

- New: `smapi/src/SMAPI/Framework/NxLoadingScreen.cs` (only with `SMAPI_NX=1`). Instead of a black screen: sky
  gradient, game logo (`Minigames/TitleButtons`), beige menu box (`LooseSprites/Cursors` 384,373), text in
  `Fonts/SmallFont`, progress bar with a walking Junimo (`Characters/Junimo`). The graphics are loaded at runtime from
  the player's Content folder (separate ContentManager, unloaded afterwards); nothing is shipped.
- Phases: starting SMAPI → initializing game → reading mod list → loading mods (i/n + name) → starting mods
  (i/n + name) → preparing game content (asset name or "mod: event"). Drawn synchronously on the main thread at the
  progress points (max. ~8 frames/s), and instead of `Game1.Draw` until the title menu runs smoothly for 6 ticks.
- Hooks: SCore (RunInteractively, metadata, LoadMods loops, "Mods loaded"), SGame (Initialize, update duration,
  Draw override), ManagedEvent.Raise (without tick/render events), SmapiNxAot.AssetLoaded.
- Disable: file `/switch/smapi-nx/no-loadscreen`.
- Hardware (LLVM turbo): loading screen visible from ~2 s after the boot log until the title; title 73 s after boot
  (before: 71 s, ~2 s cost incl. 0.3 s asset loading). 60 FPS afterwards as before.
- Turbo resume: after a SMAPI change, all mod objects must be recompiled too (`wsl/loadscreen_turbo.sh`), otherwise
  an assertion in `decode_cached_class_info` while loading mods.
- Still black: the ~50 s in which hbloader loads the 311 MB NRO (before our code runs), plus ~5 s mono init.

## Session 13f – Builder, game icon, public release prep

- `builder/`: Windows GUI (PowerShell + WinForms, English) and `Build-Core.ps1` (CLI). It copies SMAPI-NX + the
  user's game files + mods to the SD card, makes the Homebrew Menu icon from the user's own `Stardew Valley.exe`
  (`NxTools.cs`: icon extraction, NRO asset rewrite) and runs the turbo build in WSL. "Install tools" installs
  WSL/Ubuntu and devkitPro (switch-dev) when missing.
- `turbo/build_turbo.sh`: `TURBO_SET=framework`, `TURBO_ICON`, `TURBO_OUT`, LD_LIBRARY_PATH for the kit's libc++,
  plain cross compiler (`mono-aot-cross.nollvm`) when LLVM is off.
- Standard launcher for releases: kit `base.o` + .NET framework AOT only (`wsl/make_standard_nro.sh`, 119 MB,
  no game code).
- Release check: every file is compared by hash against the PC game folder; packaging fails on a match.

## Session 14 (2026-12-16) – save never completed (loading screen hang)
- Logs from the console (`test/console-logs-1216`): saving failed with `ArgumentNullException xmlTypeMapping` in `XmlHybrid.SerializePrefix`
  (some serializers, e.g. the `SerializableDictionary<string,LocationWeather>` one and `StartupPreferences` on first try, have no `_mapping`).
  Result: the save folder held only a 0-byte `*_STARDEWVALLEYSAVETMP`; loading that entry hangs.
- Fix (`XmlHybrid.cs`): build the writer twin from `_rootType` when `_mapping` is null; otherwise fall back to the reflection writer.
- Also: SpaceCore "crashed on entry" (`MemoryMappedFiles is not supported`, PEReader in `GatherLocals`). Patch of
  `StreamMemoryBlockProvider.TryCreateMemoryMappedFileBlock` (returns false -> stream is read into memory).
- Built `build/boot-1216/SmapiNx.Boot.dll`, pushed to the console (old one: `SmapiNx.Boot.dll.bak-1216`) and the mirror. **Not yet tested on hardware.**
- Builder payload / `dist` still contain the old Boot DLL.
- Test 2: saving now works (3 MB save written). Loading failed: reflection reader can't read `SpaceCore_ExtraEquippables`
  (a member SpaceCore adds by patching the serializer code generator). Fix: SpaceCore's `SerializerManager.InitializeSerializer`
  runs with code generation (Harmony prefix/finalizer, patched on SpaceCore's assembly load). Pushed, not yet tested on hardware.
- Test 3 (hardware, handheld): fix of the SpaceCore reader. Serializers whose mapping has members that don't exist in the CLR type
  (SpaceCore_ExtraEquippables, Friendship.questionsAsked) are now read with a code-generated twin (the XmlSerializer mode is checked
  at call time, so Deserialize runs under the default mode). Save `qqqw_457087001` loads and plays (`game mode: playing`, screenshot
  `win/logs/switch/ingame1.jpg`). Cost: first load builds SaveGame/Farmer readers (~7 s + ~5 s) and reads in ~12 s.
- Open: the crash after "new game" reported by the user (log was overwritten by `sw_tool run`, which deletes the old logs first). Re-test saving with the new DLL.
- Open: `sw_tool.py run` opens LOAD with DDOWN,A; the title buttons start on NEW, so it needs DRIGHT,A.

## Session 14b (2026-12-16) – OunceDew-Valley features, performance log
- Source of ideas: github.com/DylanStrine/OunceDew-Valley (MIT; SMAPI patch LGPL). Runtime is CoreCLR/kaiHEN on Switch 2, so only SMAPI-level
  ideas apply. Split of its `patches/smapi/switch2.patch` per file: `build/od/split/`.
- Done in our SMAPI fork (backups in `build/smapi-bak-1216`): log file written by its own thread (`LogFileManager`, flush on errors),
  `JsonHelper.WriteJsonFile` skips unchanged files (in SMAPI.Toolkit.dll: **not yet in the mirror/turbo**, copy `smapi/src/SMAPI.Toolkit/bin/Release/net6.0/SMAPI.Toolkit.dll` to `smapi-internal` before the next turbo build).
- Already in our fork: the location-tracker "nothing changed" shortcut (the patch reported "previously applied").
- Not applicable / not done: GC compaction (needs a host native call), SwitchModCache/MapCache/PngDecoder (large, other runtime), TenMinuteSpreader (OunceDew
  has it off by default), SkipIntro, EarlySerializers (our twins are built on first use; see below).
- Turbo rebuilt (LLVM, 6 min), pushed with `StardewModdingAPI.dll` (**SMAPI dll on the console must match the NRO**: a mismatch hangs at "Loading mods").
- Builder package `dist/SMAPI-NX-Builder.zip` rebuilt with the fixed Boot DLL and the new SMAPI (no hardware test of the Builder result yet).
- Performance log: `docs/perf/2026-12-16.md`, tool `tools/perf_summary.py`. `sw_tool.py run` fixed (LOAD via DRIGHT, slots check) - backup `sw_tool.py.bak-1216`.
- Buff Framework hitch fixed (`ModFixes.cs`, Harmony prefix on SMAPI `GameContentHelper.InvalidateCache(string)`): dictionary reload once per
  in-game day. Hardware: no Buff Framework hitch in 180 s of play (before: 30-100 ms every ~7 s). Steady FPS still ~33 on the new farm.
- Session 14c: turbo flags (`build/turbo-kit/build_turbo.sh`, backup `build/build_turbo.sh.bak-1216`): MONO_INLINELIMIT=48
  (TURBO_INLINELIMIT), llvmllc=-mcpu=cortex-a57, direct calls for xTile/Netcode/GameData. Full LLVM rebuild 33 min.
  SMAPI `NxLocationSpread.cs`: locations without a player update every 3rd tick with 3x elapsed (`game/locspread` N, `game/no-locspread`).
  Boot: `SectionTimer.cs` (`game/sectiontimer`; never time MonoGame methods: freezes), `game/unpatch` list.
  Hardware, new farm: 33.5 -> 36.5 FPS median (update 10.2 -> 9.4 ms, draw ~18 ms unchanged). Draw is the bottleneck.

## Session 15 (2026-12-20) – SVPC-NX ideas: CPU boost, ARM64 JIT (not yet tested on hardware)
- Source: github.com/zxkzxx/SVPC-NX (MIT) and its runtime fork github.com/zxkzxx/mono-nx (`patch_jit.py`, MIT).
- CPU boost: launcher starts with `appletSetCpuBoostMode(FastLoad)`; icall `InterpDetour.SetCpuBoost`; Boot keeps it on
  until the title, while a save loads (`Game1.currentLoader`, game mode 6) and in `SaveGameMenu`. `game/no-boost`, `game/boost-always`.
- ARM64 JIT: `wsl/patch_jit.py` (zxkzxx) applied to the runtime (libnx JIT RW/RX fixes, 64 MB pool). Runtime patch 15
  (`wsl/patch_runtime.py`): full-AOT turbo images allowed in JIT mode (`SMAPINX_JIT`), `smapinx_jit_redirect` (Harmony
  replacement JIT-compiled; AOT GOT/PLT/vtable slots retargeted; JIT-compiled originals and old replacements get a branch),
  later compiles of a redirected method return the replacement. Launcher: file `/switch/smapi-nx/jit` → `MONO_AOT_MODE_NORMAL`.
  Default stays the interpreter. Backups: `build/patch_runtime.py.bak-1220`, `build/main.c.bak-1220`,
  `build/smapinx_interp.c.bak-1220`, `%LOCALAPPDATA%/smapinx/sdk-release.pre-jit`, `build/turbo-kit.bak-1220`.
- Rebuilt: runtime (mono.runtime only, CoreLib unchanged), launcher, turbo kit, turbo relink. Console not reachable → untested.
- Test plan: 1) without `jit` file (regression: interpreter mode + boost); 2) with `jit` file: boot log "AOT: JIT mode",
  `[smapinx] jit redirect` lines in native-log, title, load save, FPS; 3) JIT pool use (64 MB limit).
- Hardware results (2026-12-20):
  - Interpreter mode + CPU boost: title 46 s after boot (was ~85 s), save load 25 s (was 31–41 s); boost on during load
    via Harmony prefix on `SaveGame.getLoadEnumerator` (the load runs inside one long update, the tick check misses it).
  - JIT mode needs `--aot=hybrid` images (full-AOT images in normal mode: Data Abort at start). Hybrid turbo:
    `wsl/turbo_jit.sh` (work dir /root/turbo-jit, output `smapi_nx.jit.nro`, ~48 min).
  - JIT + verbose mono logging (`runtime_logging = true`, file `/switch/smapi-nx/log-flush`): boots, Harmony redirects work
    (`[smapinx] jit redirect` lines), SMAPI starts, then MonoGame fails: "requires ARB_framebuffer_object" = Boot's
    `SdlGameWindow.CreateWindow` patch not applied (first call resolved through the PLT with jit_only). Fixed in runtime
    patch 15 (no `jit_only` condition) – not yet verified.
  - JIT without verbose logging: process ends silently right after "Created single JIT pool" (no crash report) → likely a
    race/timing problem in early JIT use. Open.
  - The console was restored to the interpreter NRO.
- JIT session 2 (2026-12-20, hardware):
  - Silent exits were fatal mono errors without a log handler: `native/shared/core.c` now always logs mono warnings.
  - Vtable slots are filled through `mono_aot_get_method_from_token` (token only) → runtime patch 16 makes redirected
    methods return no AOT code there too. With it, all Harmony redirects work (CreateWindow, Present, …).
  - Boot: "native originals" off in JIT mode (`SMAPINX_JIT`), the JIT compiles patched bodies natively.
  - JIT mode reaches the title (52 s), loads the save (26–31 s) and plays: first sample **56.6 FPS, update 3.5 ms,
    draw 13.6 ms** (interpreter: ~39 FPS, update 8.3 ms, draw 16.3 ms on the same farm).
  - Crash ~10 s in game: `GameLocation.isCollidingPosition` (Harmony replacement, JIT) → `_TestCornersTiles` (AOT) →
    call through a null pointer (PC 0) — a delegate made in the JIT-compiled copy and invoked from AOT code. Happens
    also after unpatching (Harmony keeps a replacement). Open; `docs/perf/jit-crash-2026-12-20.log`.
  - Console restored to the interpreter NRO.
- JIT session 3 (2026-12-20, hardware): **crash fixed.** Disassembly at the crash: `_TestCornersTiles` (LLVM AOT) loads
  `invoke_impl` ([x20+24]) of its Func argument = 0. The argument was wrong, not the delegate: LLVM-AOT code and mono's
  JIT pass struct arguments (Vector2 / Nullable<Vector2>, float HFAs) differently, so a JIT-compiled Harmony replacement
  calling LLVM-AOT code hands over shifted arguments. Fix: JIT-mode turbo without LLVM (`wsl/turbo_jit_nollvm.sh`,
  `TURBO_LLVM=0 TURBO_AOTMODE=hybrid`, ~3 min build, `smapi_nx.jitm.nro`). Runtime patch 17 (no inline delegate ctor
  in JIT mode) kept as a safety measure.
  - Result (same farm, 3 min, no crash): **median 44.1 FPS (43–58.7), update 7.3 ms, draw 15.2 ms**; title 54 s,
    save load 31 s. Interpreter + LLVM: median 39.4 FPS, update 8.3, draw 16.3.
  - The console now runs the JIT build (`/switch/smapi-nx/jit` + `smapi_nx.jitm.nro` as `smapi_nx.nro`); interpreter
    build kept as `smapi_nx.interp.nro` (to go back: delete `jit`, rename the NRO back).
  - Next: LLVM for the JIT build needs the same struct calling convention as mono's JIT (or LLVM only for
    assemblies that JIT code never calls with float structs).
- JIT session 4 (2026-12-20, hardware): **LLVM back for the code JIT never calls with float structs.**
  - Mixed turbo (`wsl/turbo_jit_mix*.sh`): LLVM objects for some assemblies, plain hybrid for the rest. Results on the
    same farm (handheld, stock clock, 5 min each, no crash):

    | Build | FPS median | update | draw |
    |---|---|---|---|
    | 12-16 baseline (interpreter) | 33.5 | 10.2 ms | 19.6 ms |
    | interpreter + LLVM + CPU boost | 39.4 | 8.3 ms | 16.3 ms |
    | JIT, no LLVM | 44.1 | 7.3 ms | 15.2 ms |
    | JIT + LLVM framework (System*, Microsoft.*) | 50.0 | 6.4 ms | 13.5 ms |
    | **JIT + LLVM framework + MonoGame + xTile (mix2)** | **55.0 (40–60)** | **5.8 ms** | **12.3 ms** |
    | mix2 + Netcode/GameData/SMAPI LLVM (mix3) | 51.7 | – | – |

    mix2 is the best build (title 49 s, save load 26 s). Game, mods, Netcode and SMAPI stay non-LLVM (struct ABI).
  - `turbo/build_turbo.sh`: `TURBO_JIT=1` → `--aot=hybrid`, LLVM only for `^(System|Microsoft.Win32|Microsoft.CSharp|
    Microsoft.VisualBasic|MonoGame|xTile)`, writes the `jit` marker; LLVM bin dir symlinked when the kit path has spaces;
    all settings exported to the parallel `compile` workers; compiler stderr merged into stdout.
  - Builder: Turbo "Automatic" = JIT mode (default). Fixed: the builder ended silently mid-build when a compiler
    crashed (SAAT.API segfaults; stderr + `$ErrorActionPreference='Stop'`). The crashing assembly is now skipped.
- JIT session 5 (2026-12-20, hardware): open points.
  - **Saving was broken (also in JIT mode with SpaceCore):** nested serializer calls (SerializableDictionary keys:
    String/Int32) left `XmlHybrid`'s default-mode section and set the global mode back to ReflectionOnly while the outer
    code-generated SaveGame writer was still running; the nested Friendship serializer then used the reflection writer,
    which cannot write SpaceCore's injected `Friendship.questionsAsked`. Fix: nesting depth (`modeDepth`), the mode goes
    back to ReflectionOnly only when the outermost section ends. Hardware: day 1 → 2 saved, the saved game loads.
  - `StressTest.cs` (file `game/stresstest`): warps Town/Mountain/Beach/BusStop/Mine/FarmHouse, opens/closes the game
    menu, sleeps (new day + save), 2 rounds; closes dialogue/end-of-day menus and skips events. JIT build: all 18 steps
    ok, no crash; after reload 57 FPS median.
  - Standard launcher (no turbo, `build/standard`) rebuilt with the current kit (`wsl/make_standard_nro2.sh`). Known
    issue: it crashes right after a save is loaded (Data Abort in `mono_method_get_vtable_slot`, interpreter); the old
    12-04 standard NRO does the same, so not a regression. Turbo (Automatic/Classic) is required to play.
  - Builder end-to-end verified on hardware (Automatic = JIT): 53.9 FPS median.
- Builder session (2026-12-20): the builder makes only the JIT turbo build (best FPS). Removed: Turbo option, "Off"
  (plain launcher, crashes in game) and the classic interpreter modes; the tools are required (checked before
  copying); a failed turbo build removes `smapi_nx.nro`; no `smapi_nx.standard.nro` copy any more (an old one is
  deleted). Builder end-to-end test passed (13 min). `jit-experimental` merged into `main` (fast-forward).
- Stutter session (2026-12-21, hardware): JIT compiles were the main cause of in-game stutters.
  - Measuring: mono profiler JIT events (`smapinx_perf.c`) feed the HITCH lines (`jit N methods X ms`); mono-options.txt
    `SMAPINX_JITTRACE=slow:<ms>` logs slow compiles to native-log.txt. Even in JIT mode with AOT images, generic
    instances over game/mod types (Dictionary<Vector2, …>.TryInsert, Linq ToDictionary<…>, …) and every Harmony
    replacement (dynamic method) are JIT-compiled on first call: 50–150 ms per new area or menu.
  - Fix: background JIT warm-up at the title screen: (1) the learned list `/switch/smapi-nx/home/jit-warm.txt` (methods
    whose compile took ≥ 1 ms, saved every 10 s while playing), (2) all Harmony replacements. Compiled with the new icall
    `InterpDetour.JitCompile` (`mono_compile_method`; mono's RuntimeHelpers.PrepareMethod does nothing). Verified with
    pointers that the warmed code is reused. ~2800 methods in ~26 s on the background cores, done before a save loads.
  - Same stress window (warps Town/Mountain/Beach/BusStop/Mine, game menu): JIT time inside hitches 836 ms → 2 ms,
    hitches ≥ 100 ms 8 → 2, max 242 → 107 ms, sum 1756 → 960 ms. FPS median unchanged (60.1 on this farm).
  - Tried and rejected: compiling the XmlSerializer writers in the background. During loading it costs ~18 s, during
    play it caused 200–700 ms hitches (the main thread waits for the compiling thread at GC/JIT locks).
  - Core 3: the process core mask is 0xF; helper threads now spread over cores 1–3 (file `no-core3`: 1–2).
  - SaltyNX (`smapinx_saltynx.c`): writes NX-FPS statistics into SaltyNX's shared memory and applies FPSLocker targets
    when it can connect. On hardware the connection fails with LimitReached: this process' session limit is 1/1
    (title takeover), so the overlays can't show SMAPI-NX's FPS. SMAPI-NX runs normally with SaltyNX installed.
  - Remaining hitches (30–110 ms) are first-time asset loads per location (Data/Events/<Location>, tree textures,
    Data/WildTrees with Content Patcher edits) and the save screen (XmlSerializer codegen, ~4–6 s).
- Save hang fix (2026-12-23, hardware): the second save of a farm hung on "Saving...". Horizon's `rename()` fails with
  EEXIST when the target exists, so `File.Move(overwrite: true)` threw as soon as `<save>_old` was there; SaveGameMenu
  never finished. Fix: Harmony prefix on `File.Move(string, string, bool)` (`Program.cs`, `InstallMoveOverwrite`) deletes
  the target first; boot log line `file move overwrite fix: self-test ok`. Stress test: 2 sleeps + saves in a row ok.
  Not covered: `File.Replace` and native `rename()` callers. Save backup: `test/save-backup-1223`.
- Loading/saving session (2026-12-23, hardware, same farm, day 1 -> 3):
  - Save serializers (`XmlCache.cs`): the code XmlSerializer generates is saved with PersistedAssemblyBuilder as
    `home/smapi-nx-aot/SmapiNxXml_*.dll` (name = hash of mapping + assembly MVIDs), loaded in later sessions and compiled to
    native code by the builder. Work-arounds for .NET 9: IL copy bug at blob ends (one blob per method), missing
    RTSpecialName and duplicate default constructor. PC check: `tools/xmlcachetest`. Off: `game/no-xmlcache`.
    (Needed a second builder run after the first save until the next session's `tools/savecode`.)
  - `SpaceCoreLocals.cs` (home/spacecore-locals.txt), one load per cue sound file (`ModFixes.cs`, Piano Valley), faster
    member check (`XmlHybrid.cs`), `Preload.cs` (55 assets, 0.6 s, at LoadStage.Loaded; off: `game/no-preload`), starter warm
    list `package/jit-warm-start.txt` -> `game/jit-warm-start.txt`.
  - Longest blocking update, before -> after: save list 10.8 -> 2.3 s; load 19.7 -> 10.8 s; first save 13.6 -> 3.6 s;
    second night 9.9 -> 3.1 s. Title 50 -> 47 s. First visits: hitches >= 100 ms 0 (max 97 ms). 58-60 FPS, also on the farm.
  - "draw ms" includes waiting for the display: `glClear` blocks 2-9 ms per frame for the next buffer (glprof), more when
    there is less work. Real draw work is ~8 ms; FPS dips were first-time loads, not draw calls.
  - Diagnostics: `game/slowcalls` (`SlowCalls.cs`). `File.Copy` isn't implemented on the console; file times of open files
    can't be read. Stress test: festival days and forced closing of dialogues need `dialogueUp = false` outside events.
  - Open: SpaceCore entry still 5 s (2.7 s before its patches unexplained), asset loading ~5 s of the save load.
- Loading screen (2026-12-23, hardware): new "clean sky" design in `NxLoadingScreen.cs` (chosen by the user from five): smooth
  sky, drifting clouds (Minigames/Clouds), soft logo shadow, text without a panel, gold bar. The logo was cut 2 px short
  (398 of 400) and shows without the plank ends beside the ropes (`LogoParts`). A new SMAPI DLL needs a full builder run,
  since the mods' AOT code depends on its MVID. The HOME tile (forwarder) keeps the icon the NRO had when it was made.
- One build + steady 60 FPS (2026-12-23, hardware, farm `ssf`):
  - `tools/savecode` (win-x64 exe in the builder package, ~5-15 s, step "Save code"): makes on the PC what the console only
    saved during its first start, so the first turbo build already compiles it.
    1. Save serializers: runs `XmlCache` on the game; SpaceCore's extra fields/types are read from the mods' IL
       (`RegisterCustomProperty`, `RegisterSerializerType`) and registered with SpaceCore's own `SerializerManager`.
    2. Mods that SMAPI rewrites: runs SMAPI's own `AssemblyLoader` over all mods (retry for mods that need another one first).
       Output is byte-identical to the console's files (checked: CommunityCenterHelper, FriendsForever, LadderLocator).
    A wrong guess is harmless: the console looks files up by hash and makes a missing one itself.
  - The cache key uses the MVID only for game assemblies, name + version for the rest. Files: `SmapiNxXml2_*`.
  - Check: builder run without any `home/smapi-nx-aot`, installed on the console with that folder emptied: 0 serializers
    generated. First save 4.3 + 4.1 s, second 2.8 + 3.4 s.
  - GC: mono's nursery was capped at 4 MB by the heap's alignment. `heap.c` aligns the heap to 32 MB, `main.c` sets
    `nursery-size=32m`: frames with GC per test round 68/96 -> 13/13. `minor=simple-par` was not better.
  - The log wrote to the SD card on the game thread (~7 ms per line): while playing, the writer thread saves it now (<= 1 s).
    HITCH/stress lines no longer call `GC.GetTotalMemory` (~95 ms each).
  - Result: 58-60 FPS, places visited before 60 FPS with 0-2 late frames per 10 s. Left: 40-110 ms once per new place, first
    menu ~0.4 s, day change. `new GameMenu()` at LoadStage.Loaded fails (NullReferenceException); compiling AOT methods ahead
    brought nothing measurable. Both removed.
  - Test tools: the stress test only runs on the save named in `game/stresstest`. `sw_tool.py run` can't see a running
    forwarder game (empty title id): always `kill` first, after a screenshot shows that nobody plays.
- Builder paths (2026-12-23): `Find-Game` also reads Steam's folder from `HKCU\Software\Valve\Steam` (`SteamPath`) and its
  `libraryfolders.vdf`; the window fills in `<game folder>\Mods` (a chosen or cleared field stays). Check:
  `tools/test-builder-paths.ps1`. Fixed: with SMAPI installed on the PC, its `StardewModdingAPI.dll` replaced the Switch version.
  `ConsoleCommands`/`SaveBackup` are skipped; the package never contained them (now also not in `t_builderpkg.ps1`).
