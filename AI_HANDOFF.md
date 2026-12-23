# AI handoff – continue SMAPI-NX

Read this first if you are an AI agent (or a new developer) taking over the project. Then read `docs/PROGRESS.md`
(newest sessions at the end), `docs/ARCHITECTURE.md` and `docs/BUILDING.md`.

## 1. Goal

Run the **PC** version of Stardew Valley 1.6.15 + SMAPI 4.5.2 + normal C# mods on a Nintendo Switch (Atmosphère,
homebrew NRO, title takeover). Targets: 60 FPS handheld at stock clocks, no hitches, short load times, and a Windows
builder that lets any user build everything from **their own** game files.

## 2. Hard rules

- Never commit or distribute game files, game code or game graphics (incl. AOT objects or NROs built from game DLLs).
  Releases contain only our code, the runtime, the standard launcher (framework AOT only) and the turbo kit.
- Never ship the user's personal paths, FTP passwords or console IPs.
- Say "works" only for what was tested on **real hardware**; Ryujinx results are marked as such.
- Back up saves before every hardware test. Do not start a NEW GAME on the user's console without asking.
- Commits: no Co-Authored-By / AI session lines (owner's wish).
- Append a section to `docs/PROGRESS.md` after every session.

## 3. Components

| Path | What |
|---|---|
| `native/launcher` | The NRO: mono-nx runtime (mixed AOT + interpreter), SDL2/GL (Mesa nouveau)/OpenAL, interpreter detour for Harmony (GOT/PLT redirect, "native originals"), GL profiler. |
| `runtime/SmapiNx.Boot` | Managed boot: window/docked mode, input, XmlSerializer hybrid (`XmlHybrid.cs`), hitch logger, mod fixes (`ModFixes.cs`), diagnostics (`SectionTimer.cs`, `game/unpatch`, `game/patchlist`). **Not AOT compiled** (runs in the interpreter) – keep hot code out of it. |
| `smapi/` | SMAPI 4.5.2 fork; changes marked `SMAPI-NX`; build with `-p:SmapiForSwitch=true`. AOT compiled → put hot-path code here (e.g. `NxLocationSpread.cs`, `NxLoadingScreen.cs`). |
| `turbo/build_turbo.sh` | Turbo build: `mono-aot-cross --aot=full,interp,static[,llvm]` for every assembly, links with prebuilt `base.o`. Flags: `no-direct-calls` (needed so Harmony redirects work) except xTile/Netcode/GameData; `MONO_INLINELIMIT=48`; `llvmllc=-mcpu=cortex-a57`. |
| `builder/` | Windows GUI (`Builder.ps1`, WinForms, English) + CLI `Build-Core.ps1`, icon tools `NxTools.cs`, WSL/devkitPro setup scripts. |
| `wsl/` | Scripts to build runtime, AOT cross compilers (incl. LLVM) and the turbo kit from source (hours). |
| `tools/` | `perf_summary.py` (summarise `smapi-nx-boot.txt`), `ildump` (IL/refs dumper, Cecil), `nxharmony`, `nxpack` (separate LayeredFS content track). |

Console layout: `/switch/smapi-nx/{smapi_nx.nro, game/, home/, mono/}`; saves in
`home/.config/StardewValley/Saves`; logs `game/smapi-nx-boot.txt`, `game/smapi-nx-console.txt`,
`home/.config/StardewValley/ErrorLogs/SMAPI-latest.txt`, `native-log.txt`.

## 4. Development loop (what the previous agent used)

The owner's PC runs a file-watcher (`win/`, local only, not in git) that executes PowerShell tasks queued by the agent,
and a Python tool (`sw_tool.py`) that talks to the console over LAN via **sys-botbase** (port 6000: kill app, press
buttons, screenshots, file read/write) and **sys-ftpd**. If you rebuild this:
1. Build SMAPI (`dotnet build smapi/src/SMAPI/SMAPI.csproj -c Release -p:SmapiForSwitch=true`) and Boot.
2. Copy them into a local *mirror* of the console folder; build the turbo NRO **from that mirror** (the AOT images must
   match the exact DLLs on the console – a mismatched `StardewModdingAPI.dll` hangs at "Loading mods").
3. After any SMAPI change, recompile all mod objects too (they reference SMAPI).
4. Push NRO + DLLs, start via HOME menu (title takeover), open LOAD (title buttons start on NEW → DPAD-RIGHT, A),
   wait for `game mode: playing` in the boot log, play ~2 min, collect logs, run `tools/perf_summary.py`.
- Full LLVM build: ~33 min, needs ~7 GB RAM in WSL (`TURBO_JOBS=3`). Resume builds (`TURBO_RESUME=1`) reuse objects.
- A Boot-only change needs no turbo rebuild (Boot is interpreted).

## 5a. State (2026-12-20) – ARM64 JIT mode

- `/switch/smapi-nx/jit` present → launcher uses `MONO_AOT_MODE_NORMAL` + ARM64 JIT (zxkzxx `patch_jit.py`), env
  `SMAPINX_JIT=1`. Harmony replacements are JIT-compiled and AOT slots retargeted (`wsl/patch_runtime.py` patches 15–17).
- **LLVM/JIT struct ABI mismatch:** LLVM-AOT code and mono's JIT pass float structs (Vector2, Nullable<Vector2>)
  differently → JIT replacements calling LLVM game code crash. Rule: in JIT mode LLVM only for
  `System*|Microsoft.Win32|Microsoft.CSharp|Microsoft.VisualBasic|MonoGame|xTile`; game, mods, Netcode, SMAPI non-LLVM
  (`turbo/build_turbo.sh`, `TURBO_JIT=1`, `--aot=hybrid`).
- Builder "Automatic" = JIT mode (verified end-to-end on hardware 2026-12-20: 53.9 FPS median, 5 min, no crash).
- Best measured: 55.0 FPS median on the weed-heavy fresh farm (update 5.8 ms, draw 12.3 ms); interpreter+LLVM 39.4.
- Pitfall: a compiler segfault (SAAT.API) writes to stderr; the builder runs with `$ErrorActionPreference='Stop'`, so
  the wsl call is wrapped in `'Continue'`. Any new native call in Build-Core needs the same care.
- Saving fixed (`XmlHybrid.modeDepth`, nested serializers); `StressTest.cs` (`game/stresstest`) covers warps, menu,
  sleep + save: all ok in JIT mode.
- Standard launcher (no turbo) crashes after a save loads (pre-existing, interpreter path; PROGRESS JIT session 5):
  the builder now makes only the JIT turbo build (no Turbo option, no 'Off'/classic modes in the GUI or Build-Core);
  tools are required and a failed turbo build removes `smapi_nx.nro`. Classic interpreter turbo still exists in
  `turbo/build_turbo.sh` (TURBO_JIT=0) for development.
- Stutters: JIT warm-up (jit-warm.txt + Harmony replacements, background, `InterpDetour.WarmJitInBackground` /
  `JitCompileInBackground`, icall `JitCompile`); details and numbers in PROGRESS "Stutter session". Don't compile on a
  background thread while the game is playing (lock/GC contention causes worse hitches than the compile).
- Helper threads use cores 1-3 (process core mask 0xF). SaltyNX can't be reached (process session limit 1/1).
- Open: JIT pool usage (64 MB), remove diagnostic g_warnings
  ("SMAPI-NX diag") from the runtime source, draw ~12 ms is the main cost toward 60 FPS.

## 5. State (2026-12-16)

Fixed this session (hardware-verified):
- **Saves never written** → endless loading screen. `XmlHybrid` built the code-generated writer from `_mapping`, which
  is null for some serializers (`SerializableDictionary`): now falls back to `_rootType`.
- **SpaceCore crashed on entry** (`MemoryMappedFiles not supported`): PEReader's memory-map attempt is disabled.
- **SpaceCore saves unreadable** (`SpaceCore_ExtraEquippables`, `Friendship.questionsAsked`): members injected by
  patching the serializer generator don't exist in the CLR type, so the reflection reader fails. `XmlHybrid` walks the
  type mapping, detects such members and reads with a code-generated twin (the XmlSerializer *mode* must be the default
  mode during the whole Deserialize call). Cost: ~12 s once per start on first load.
- **Buff Framework hitch** (30–100 ms every ~7 s): it invalidated + reloaded its asset on every 10-minute tick/warp;
  `ModFixes.cs` allows that once per in-game day.
- SMAPI log on its own thread, unchanged JSON not rewritten (ideas from OunceDew-Valley).
- Locations without a player update every 3rd tick with 3× elapsed time (`NxLocationSpread.cs`) – gameplay side
  effects off-screen not yet tested.

Performance (fresh farm with many weeds/stones, handheld): ~36 FPS median; update ~9 ms/tick, draw ~18 ms/frame.
Established farm: ~59 FPS. Breakdown (`SectionTimer`): `DrawWorld` 13–15 ms = map layers 3.4–3.9 + `GameLocation.draw`
2.5–2.8 + ~7 ms not attributed (likely SpriteBatch flushes: 17 Begin/End pairs per frame; GL itself only ~2.3 ms).
Harmony wrappers on hot methods (SpaceCore `SpriteBatch.Draw`, mods on `Object.draw` …) run in the interpreter but
cost only ~1.5 ms in total. Patching MonoGame methods for timing **freezes the game** – measure them natively instead.

## 6. Next steps (in order)

1. Attribute the missing ~7 ms in `DrawWorld`: native timestamps in the launcher (GL calls, present) and timing inside
   the SMAPI/MonoGame code paths without Harmony.
2. Reduce draw cost: SpriteBatch batching (fewer Begin/End, sort mode), culling of off-screen objects/terrain features,
   or caching static map layers to a render target.
3. Optional CPU boost (`appletSetCpuBoostMode`) during loading only, as a file switch (needs a launcher rebuild).
4. Test the builder output end-to-end on hardware (icon, texts, save load) and "Install tools" on a clean PC.
5. Remaining hitches: first opening of map/menus (~0.5 s), first warp into areas (asset loads), Content Patcher
   re-checks on warp.
6. Test `NxLocationSpread` side effects (animals, machines, NPC schedules in other locations).

## 7. Known pitfalls

- `XmlSerializer` mode is checked at call time; switching it needs the lock in `XmlHybrid`.
- Members added by mods via serializer patches → reflection reader cannot read them (handled, see above).
- Harmony on AOT methods works through GOT/PLT redirection; with direct calls inside an assembly, patches on methods
  of that assembly are bypassed for internal callers (why MonoGame keeps `no-direct-calls`: Boot patches
  `SdlGameWindow.CreateWindow`).
- Transpiled methods run fully in the interpreter; prefix/postfix-only patches keep a native original body.
- `game/profile` (SMAPI profiler) and timing MonoGame methods stop the game shortly after load.
- hbloader needs ~50 s to read the ~300 MB NRO; nothing of ours runs before that.
