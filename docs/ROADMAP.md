# Roadmap

Main track: PC runtime route (docs/ARCHITECTURE.md). Tier-1 content baker stays as fallback.

| # | Milestone | Status |
|---|---|---|
| 1 | Phase 1 analysis | done |
| 2 | nxpack content baker (fallback) | done, Linux tests 18/18 |
| 3 | Windows task watcher + isolated Ryujinx profile (`test/ryujinx-data`) | done |
| 4 | mono-nx in Ryujinx; PC `Stardew Valley.dll` loads; Cecil, Emit OK | done (Ryujinx) |
| 5 | Launcher NRO with interpreter detour icall; Harmony prefix/postfix/transpiler/unpatch | done (Ryujinx) |
| 6 | Native shims: libdl, uname, lwjgl_lz4 (done); FAudio, Galaxy/Skia/TextCopy stubs (open) | partly |
| 7 | Boot PC game (no SMAPI) to title screen in Ryujinx | **done (Ryujinx)**; scaling, input, audio open |
| 8 | SMAPI Switch build (based on SMAPI-develop 4.5.2 + Cinderbox ideas: report Linux, paths, launcher entry) | planned |
| 9 | Load user's 36 test mods (`D:\Downloads\Mods`): CP packs, ContentPatcher, GMCM, SpaceCore, StardewHack | planned |
| 10 | Performance: Release mono runtime (Docker build), then AOT of game/SMAPI with interpreter fallback; detour for AOT methods | planned |
| 11 | Controller/input, docked/handheld resolution, save paths, sleep/resume | planned |
| 12 | Hardware test (title takeover, W^X, memory) | needs user hardware |
| 13 | Installer/packaging (user copies own PC game files) | planned |
