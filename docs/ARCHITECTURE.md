# SMAPI-NX Architecture

> **Session 2 decision:** the main track is now the **PC runtime route** (below). It runs the PC game + real SMAPI +
> unchanged PC C# mods on Switch via mono-nx, like Cinderbox on Android. The tiers further down remain as the
> content-only fallback for users without the PC game.

## Main track – PC runtime (homebrew NRO, title takeover)
```
sdmc:/switch/smapi-nx/smapi_nx.nro        launcher: mono-nx runtime + SMAPI-NX icalls (native/launcher)
sdmc:/mono/                               .NET 9 BCL, ICU data, config.ini (mono-nx sd files)
sdmc:/switch/smapi-nx/game/               user's PC Stardew Valley 1.6.15 DLLs + Content (not distributed)
sdmc:/switch/smapi-nx/smapi/              SMAPI (Switch build) + 0Harmony (nxharmony-rewritten) + SmapiNx.Runtime
sdmc:/switch/smapi-nx/Mods/               PC mods, unchanged
```
| Component | Path | Status |
|---|---|---|
| Launcher NRO (mono-nx interpreter, SDL2/GL/OpenAL shims, detour icall) | `native/launcher` | builds; runs in Ryujinx |
| `SmapiNx.Runtime` (InterpDetour, HarmonyBridge) | `runtime/SmapiNx.Runtime` | works in Ryujinx |
| Harmony rewriter | `tools/nxharmony` | works |
| Native shims: `libdl.so.2`, `libc uname`, FAudio, lwjgl_lz4, Galaxy/Skia stubs | `native/launcher` | next |
| SMAPI Switch build (platform paths, report Linux, launcher entry) | `smapi/` (planned, from SMAPI-develop 4.5.2) | planned |
| Performance: Release mono runtime, later AOT of game + SMAPI with interpreter for mods/patches | Docker build | planned |

Basis: `docs/TECHNICAL_ANALYSIS.md` (Switch build = BRUTE native AOT, no IL runtime).

```
PC (user's machine)                         Switch / Ryujinx
------------------------------------------  ---------------------------------------------
Mods/ (unchanged PC folder layout)          sdmc:/atmosphere/contents/0100E65002BB8000/
  └─ nxpack (Python)                          romfs/Content/*.xnb   (LayeredFS, tier 1)
       ├─ discovery + manifest + deps         exefs/subsdk0 + main.npdm   (tier 2, planned)
       ├─ Content Patcher subset (static)   sdmc:/smapi-nx/  config, log, runtime mods (tier 2)
       ├─ XNB codec (LZ4, platform 'S')
       └─ LayeredFS packager (Atmosphere + Ryujinx)
```

## Tier 1 – Offline content baking (implemented, `tools/nxpack`)
| Module | Role |
|---|---|
| `lz4block.py` | LZ4 block codec (XNB flag 0x40, NSO) |
| `xnb.py` | XNB container, type-reader table, Texture2D codec |
| `image.py` | PNG ↔ premultiplied RGBA, EditImage Replace/Overlay, texture growth |
| `jsonlenient.py` | Newtonsoft-lenient JSON, case-insensitive keys |
| `contentpatcher.py` | CP subset: Load, EditImage, Include, Enabled, config tokens, `When` on config/HasMod |
| `__main__.py` | CLI, SMAPI discovery rules, dependency order, report log, output layouts |

Rules: unsupported features are reported per patch (`WARN`/`ERROR`), never skipped silently. Output contains game-derived assets → built locally by each user, never distributed.

## Tier 2 – Native bootstrap (planned, `native/bootstrap`)
exlaunch-style `subsdk0` loaded by rtld before `main`. Responsibilities: SD log, config, crash handler, hook installation, BRUTE function locator (signature/string-xref based, keyed by build ID `e7f84509…`). First runtime feature: hook the asset load path to apply dynamic CP patches (game-state tokens).

## Tier 3 – Managed mods (research)
Option B from the analysis: host an IL interpreter on Horizon, generate proxy assemblies from PC reference assemblies whose bodies call BRUTE natives. Gate: decode BRUTE object/type layout first. No commitment before a measured spike.

## Platform abstraction
Paths: PC `Mods/` → baked LayeredFS; runtime `sdmc:/smapi-nx/`. Logging: tier 1 file log (`nxpack-log.txt`), tier 2 `sdmc:/smapi-nx/log.txt` + `svcOutputDebugString` (visible in Ryujinx guest log).
