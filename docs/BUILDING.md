# Building and testing

## nxpack (tier 1)
Requires Python ≥ 3.10, Pillow, numpy. No build step.

```
cd SMAPI-NX/tools
python -m nxpack build --game "<SAMPIPORt>/stardewswitch/romfs" --mods "<your Mods folder>" --out "../build/out"
python -m nxpack inspect "<file.xnb>"
python -m nxpack topng "<file.xnb>" out.png
```
Options: `--target atmosphere|ryujinx|both` (default both), `--no-compress`, `-v`.
Output: `build/out/nxpack-log.txt`, `build/out/sd/atmosphere/contents/0100E65002BB8000/romfs/…`, `build/out/ryujinx/mods/contents/0100e65002bb8000/SMAPI-NX/romfs/…`.
Do not share the output: it contains game-derived assets.

Tests (read-only on the dump, temp output):
```
python tests/run_tests.py "<SAMPIPORt>/stardewswitch/romfs"
```

## Ryujinx workflow
1. Baseline: start Stardew (base + update `v1310720`) unmodified; keep log from `%APPDATA%\Ryujinx\Logs`.
2. Test: copy `build/out/ryujinx/mods/contents/0100e65002bb8000/SMAPI-NX` into `%APPDATA%\Ryujinx\mods\contents\0100e65002bb8000\` (or right-click game → Open Mods Directory).
3. Record per test: game version 1.6.15.13 / build ID `e7f84509…`, Ryujinx version, firmware, log file.
4. Remove the folder to return to baseline. The dump and Ryujinx config stay untouched.
Prefer an isolated portable Ryujinx data folder for tests (not created yet).

## Native bootstrap (tier 2) – not buildable yet
Needs devkitA64 + libnx (devkitPro) and an exlaunch-style template. Not installed in the analysis environment; download needs user approval.

## PC runtime route (session 2)
Windows side runs through a task watcher: start `SAMPIPORt\SMAPI-NX-watch.cmd` once (minimised PowerShell window).
The agent writes `SMAPI-NX\win\task.ps1` + `task.go`; output goes to `win\logs\task.log`, status to `task.done`.
Helper (agent VM): `win/go.sh <task.ps1> [wait s]`. Task bodies: `win/tasks/t_*.ps1`.
- `t_census.ps1`: tool census, downloads mono-nx rel-3 (`third_party/mono-nx/rel-3`).
- `t_native.ps1`: builds `native/launcher` → `build/launcher/smapi_nx.nro` (copies sources to `%LOCALAPPDATA%\smapinx`, no spaces; devkitPro msys2 make).
- `t_probe.ps1`: builds SmapiNx.Runtime, nxharmony, rewritten Harmony, probe; prepares `test/ryujinx-data` (isolated Ryujinx profile with copied keys); runs the NRO in Ryujinx; prints `probe-result.txt`.
Requirements found on this PC: devkitPro (devkitA64 r30, GCC 16.1, libnx 4.12, switch-sdl2, switch-mesa), .NET SDK 8 + 10, Docker Desktop, WSL Ubuntu, Python 3.14.
Ryujinx runs with `--root-data-dir test/ryujinx-data`; the user's Ryujinx config is untouched (its log folder `ryujinx/Logs` receives the logs).

## Test save workflow (session 4)
- Create once: `win/tasks/t_create.ps1` (no save → test helper creates `SMAPINX_*`; waits for `Saved:`/end).
- Every other test: `win/tasks/t_load.ps1` – loads the existing save through the LOAD menu, never creates one.
- Saves live in `test/ryujinx-data/sdcard/switch/smapi-nx/home/.config/StardewValley/Saves` (kept between runs).
- Abort a running test: create `SMAPI-NX/win/task.abort` (and `smapi-nx-quit` in the SD game folder to end the game).

## Hardware test package (session 6)
1. Build everything: `~/go.sh ~/t_buildpkg.ps1` (VM side), or run `win/tasks/t_build.ps1`, then `t_package.ps1`.
2. Output: `dist/SMAPI-NX-switch-test-<date>.zip`. It contains SMAPI-NX, SMAPI, Harmony/MonoMod/Cecil and the
   mono-nx runtime. It contains no game files; the packaging step checks this.
3. Verify: `t_pkgtest.ps1` unpacks the zip, runs `Install-SMAPI-NX.ps1` against the Ryujinx SD card (the user's PC
   game and mods) and loads the test save. The previous game folder is renamed to `game-before-pkgtest-*`.
4. User guide: `package/README.md`, copied into the zip.

## Release runtime (WSL Ubuntu, session 7)
1. One-time setup: run `win/tasks/t_wsl_setup.ps1` (Windows task), which runs `wsl/setup.sh` as root in WSL Ubuntu.
2. Build: `t_wsl_runtime.ps1` runs `wsl/build_runtime.sh`, which clones mono-nx and the `dotnet_runtime` libnx
   branch to `/opt/smapinx-build`, applies `wsl/patch_runtime.py` and builds Release (~1 h the first time).
   For a runtime-only rebuild: `SUBSET=mono.runtime bash build_runtime.sh`.
3. Gather: `bash wsl/gather_release.sh /mnt/c/Users/<user>/AppData/Local/smapinx/sdk-release "<repo>/build/runtime-release/mono"`.
4. The launcher build uses it automatically (`SMAPINX_RUNTIME=release`, the default). `t_package.ps1` ships
   `build/runtime-release/mono`.

## Mixed-mode AOT (session 10)
1. AOT cross compiler: `wsl/build_aotcross.sh` (once).
2. Runtime with SMAPI-NX patches: `wsl/rebuild_mono.sh` (mono native runtime only; CoreLib unchanged).
3. Framework AOT: in `wsl/`, run
   `AOT_NOEXPORT=1 AOT_OPTS=ntrampolines=65536,nrgctx-trampolines=65536,nimt-trampolines=8192,ngsharedvt-trampolines=16384,nftnptr-arg-trampolines=65536,nunbox-arbitrary-trampolines=8192 bash aot_compile.sh System.Private.CoreLib`.
   Then export the shareable set with
   `AOT_WIN=/mnt/c/Users/<user>/AppData/Local/smapinx/aot-fw AOT_EXCLUDE="Stardew_Valley StardewValley.GameData xTile Netcode MonoGame.Framework" bash aot_compile.sh`.
4. Game AOT (local only): first build the XNA alias (`tools/ildump --alias`, see `win/tasks/t_ps.ps1`), then
   `bash wsl/aot_game.sh`. It exports everything to `%LOCALAPPDATA%/smapinx/aot`.
5. Launcher: tasks use `SMAPINX_AOTSET` (`aot` default, `aot-fw` for packages); `SMAPINX_AOT=0` disables AOT.
   Package: `win/tasks/t_buildpkg_fw.ps1`. Personal turbo launcher: `win/tasks/t_personal.ps1`.
