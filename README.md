# SMAPI-NX

**Stardew Valley (PC) + SMAPI + C# mods on a Nintendo Switch with custom firmware.**

SMAPI-NX runs the **PC version** of Stardew Valley 1.6.15 with [SMAPI](https://github.com/Pathoschild/SMAPI) 4.5.2 and normal PC mods (C# SMAPI mods and Content Patcher packs) on the Switch. It uses [mono-nx](https://github.com/exelix11/mono-nx), a port of the .NET/Mono runtime to Switch homebrew. A *turbo* build compiles the game, SMAPI and your mods to native ARM64 code on your PC.

> **No game files are included in this repository or in any release.** You need your own legal PC copy of Stardew Valley (Steam or GOG). The builder reads the game files from your installation and writes them to your SD card. Do not share what the builder produces (`smapi_nx.nro`, the `game` folder): it contains game code and assets.

## Status (experimental)

Measured on real hardware (Switch, handheld, stock clocks) with 54 mod folders (C# mods and content packs), one builder run, on a test route: Town, Mountain, Beach, Bus Stop, Mine, Farm, farmhouse, menu, sleep:

| | |
|---|---|
| **Places you have visited in this session** | **59–60 FPS**, 0–2 late frames per 10 s |
| First visit to a place | 56–60 FPS, with one or two stutters of 40–110 ms |
| Launch → title screen | ~1 min |
| Loading a save | ~21 s |
| Day change (saving) | the game stands still for ~8 s the first night, ~6 s after that |

Your numbers depend on your mods and your farm. An earlier version ran at ~54–55 FPS on the hardest case, a fresh farm full of weeds and stones; that case was not measured again.

What works: SMAPI mod loading, events, content API and Harmony patches; **saving and loading (also with SpaceCore)**; sound; controller; docked and handheld; a loading screen that shows which mod is loading.

Known issues: short stutters when you visit a place for the first time, ~0.4 s when the menu opens for the first time, a pause at the day change, long start-up. Details: [docs/PROGRESS.md](docs/PROGRESS.md), measurements: [docs/perf](docs/perf).

## What you need

- A Switch with **Atmosphère** custom firmware and the Homebrew Menu (hbmenu).
- **Stardew Valley for PC, version 1.6.15** (Steam or GOG), installed on a **Windows 10/11** PC.
- 8 GB RAM or more in the PC (the turbo build is required). The builder installs everything else it needs.
- About 1.5 GB free on the SD card, plus your mods.

## Step-by-step: using the builder

### 1. Download
Download **`SMAPI-NX-Builder.zip`** from [Releases](../../releases/latest) and unzip it to a folder **without special characters**, e.g. `C:\SMAPI-NX-Builder`.

### 2. Start the builder
Double-click **`SMAPI-NX Builder.cmd`**. A window opens. If Windows asks whether to run it, choose *More info → Run anyway* (the builder is a PowerShell script, it is not signed).

### 3. Fill in the four fields (top to bottom)
| Field | What to choose |
|---|---|
| **1. Stardew Valley folder** | Your PC game folder, the one that contains `Stardew Valley.dll`. Found automatically for Steam (any drive) and GOG (standard folder); *Browse…* chooses another one. Steam: right-click the game → *Manage → Browse local files*. The builder shows *"Found: version 1.6.15 ✓"* when it is right. |
| **2. Mods folder** (optional) | The folder with your SMAPI mods. `<game folder>\Mods` is filled in when it exists; *Browse…* chooses another one. Clear it for no mods. SMAPI's own `ConsoleCommands` and `SaveBackup` are skipped. **Mods must be extracted** (see below) – `.zip` files are ignored. |
| **3. Target** | Your **SD card** (e.g. `E:\`) or any empty folder that you copy to the SD card later. |
| **4. Options** | Keep *Use the game icon* checked. |

> **Important: unzip your mods first.** Mods downloaded from Nexus or elsewhere come as `.zip` files. The builder and SMAPI do **not** read `.zip` files. Extract every mod so that each mod has its own folder with a `manifest.json` inside:
>
> ```
> Mods\
>   ContentPatcher\
>     manifest.json
>     ContentPatcher.dll
>   [CP] Some Content Pack\
>     manifest.json
>     content.json
> ```
>
> Wrong: `Mods\ContentPatcher.zip` (not extracted) or `Mods\ContentPatcher\ContentPatcher\manifest.json` (one folder too deep). Some zips contain several mods – extract all of them into `Mods`.

The builder makes one build only: the **turbo build in ARM64 JIT mode** (the game, SMAPI and your mods are compiled to native ARM code on your PC; Harmony patches run as native code). It takes 10–20 minutes. With 7 GB+ RAM for WSL the .NET framework and xTile are additionally compiled with LLVM (with less RAM the build still works, ~20 % slower). The tools (step 4) are required.

### 4. Install the tools (first time only)
Box **5. Tools** shows whether the turbo tools are installed. If it says *Missing*, click **Install tools**:
- WSL with Ubuntu (from Microsoft; needs administrator rights and maybe a **restart** – after a restart just start the builder again);
- the devkitPro Switch toolchain.

When the box shows a green ✓, continue.

### 5. Build
Click **Build** and wait. The progress line shows each step. The builder:
- copies SMAPI-NX and your own game files to `\switch\smapi-nx` on the target (existing **saves are kept**);
- makes the Homebrew Menu icon from your game;
- prepares the code for loading and saving, and the mods that SMAPI has to adapt, so **one build is enough**;
- compiles the turbo launcher.

When it says **Done!**, eject the SD card safely.

### 6. Play
On the Switch: **hold R** while starting any installed game (title takeover – the album/applet mode does not have enough memory), then choose **smapi_nx** in the Homebrew Menu. The first start takes a few minutes.

### After adding or updating mods
Run the builder again with the same settings, so the new mods get compiled too. Mods that are not compiled still work, only slower.

### Command line (instead of the window)
`builder\Build-Core.ps1 -Mode build -GamePath "<game folder>" -Target E:\ -Mods "<mods folder>"`

### Building on macOS / Linux (experimental)
The GUI builder is Windows-only, but `builder/build.sh` performs the same copy and turbo steps using Docker/Colima/Podman (or directly on Linux with `--no-container`):

```bash
builder/build.sh --game "/path/to/Stardew Valley" --target "/path/to/sd" --mods "/path/to/Mods"
```

- **macOS game layout:** supported automatically (`Stardew Valley/Contents/MacOS` for the DLLs and `Stardew Valley.deps.json`, `Stardew Valley/Contents/Resources/Content` for `Content`).
- **glibc requirement:** the bundled `mono-aot-cross` needs **glibc 2.43** or newer, so the stock `devkitpro/devkita64` image is too old on its own. `builder/Dockerfile.turbo` layers `devkitpro/devkita64:latest` onto `ubuntu:26.04` and is built automatically on first run (using `--platform linux/amd64`, e.g. Colima with Rosetta on Apple Silicon; allocate ~9 GB RAM when `TURBO_LLVM=1`).
- **`savecode` helper (optional):** `tools/savecode` can be published for macOS or Linux with:
  - `dotnet publish tools/savecode -c Release -r osx-x64` (use `osx-x64` under Rosetta on Apple Silicon — `osx-arm64` fails to load the x64 game DLLs)
  - `dotnet publish tools/savecode -c Release -r linux-x64`
  Pass `--savecode <path>` if it is not placed at `savecode/savecode` (or `savecode/osx-x64/savecode` / `savecode/linux-x64/savecode`).

### Switches (empty files you can create on the SD card)
| File | Effect |
|---|---|
| `/switch/smapi-nx/no-loadscreen` | no SMAPI-NX loading screen |
| `/switch/smapi-nx/game/no-modfixes` | turn off built-in mod fixes (Buff Framework reload fix) |
| `/switch/smapi-nx/game/no-xmlcache` | don't keep the generated save code |
| `/switch/smapi-nx/game/no-preload` | don't preload assets while a save loads |
| `/switch/smapi-nx/game/no-locspread` | update every location every tick (default: locations without a player every 3rd tick) |
| `/switch/smapi-nx/game/locspread` | contains a number N (1–8): update locations without a player every N ticks |
| `/switch/smapi-nx/game/unpatch` | lines `<harmony id> <Full.Type>.<Method>`: remove these mod patches at load (for performance) |
| `/switch/smapi-nx/game/xmlcodegen` | old save serializer path (diagnostics) |
| `/switch/smapi-nx/game/sectiontimer` | per-method timing in `smapi-nx-boot.txt` (diagnostics, costs FPS) |

### Troubleshooting
| Problem | What to do |
|---|---|
| Black screen for ~1 minute after choosing smapi_nx | Normal: the loader reads the large NRO. |
| "Not enough memory" / crash right at start | Start with **title takeover** (hold R while starting a game), not from the album. |
| Save does not load / endless loading screen | Send `/switch/smapi-nx/game/smapi-nx-boot.txt` and `/switch/smapi-nx/home/.config/StardewValley/ErrorLogs/SMAPI-latest.txt` with your issue. Back up `/switch/smapi-nx/home/.config/StardewValley/Saves` before updates. |
| Builder says *Turbo build failed* | Restart the PC and build again. The log in the builder window shows the cause. No `smapi_nx.nro` is written then. |
| The game crashes | Please report it with `/switch/smapi-nx/game/smapi-nx-boot.txt` and `SMAPI-latest.txt`. |
| A mod is missing in game | Check that it is **extracted** (no `.zip`) and that its `manifest.json` is directly inside its own folder in `Mods`. |
| A mod does not work | See [docs/MOD_COMPATIBILITY.md](docs/MOD_COMPATIBILITY.md). |

## How it works

- `native/launcher`: the NRO. It contains the mono-nx runtime (AOT + ARM64 JIT when `/switch/smapi-nx/jit` exists, else AOT + interpreter; JIT support from [zxkzxx/mono-nx](https://github.com/zxkzxx/SVPC-NX)) and SDL2/OpenGL (Mesa nouveau)/OpenAL ports. It also has a Harmony "interpreter detour", which makes Harmony patches work in interpreter mode; in JIT mode patched methods are compiled natively.
- `runtime/SmapiNx.Boot`: boots the PC game on the Switch. It handles the window and docked mode, controller mapping, XmlSerializer start-up speed and frame-hitch diagnostics, and then starts SMAPI.
- `smapi/`: a SMAPI 4.5.2 fork. The changes are marked `SMAPI-NX` and built with `-p:SmapiForSwitch=true`. They include start-up timing, content and event performance, the loading screen, and AOT-friendly assembly rewriting.
- `turbo/`: the turbo build. It compiles assemblies with `mono-aot-cross` (optionally LLVM) and links them with the pre-built launcher (`base.o`).
- `wsl/`: scripts that build the runtime, the AOT cross compiler and the turbo kit from source. `wsl/patch_runtime.py` holds the runtime patches.
- `builder/`: the Windows GUI builder. `tools/savecode` is its helper that generates the save code and SMAPI's adapted mods on the PC.
- Built-in performance work: hybrid XmlSerializer (fast reading, code-generated writing; mods that add save fields such as SpaceCore are detected), SMAPI log on its own thread, unchanged JSON files are not rewritten, location updates spread over ticks, mod fixes (`runtime/SmapiNx.Boot/ModFixes.cs`).
- `tools/nxpack`, `native/modloader`: a separate track for content packs on the *installed Switch game* (LayeredFS).

Taking over development (people or AI agents): start with [AI_HANDOFF.md](AI_HANDOFF.md).

Building everything from source is described in [docs/BUILDING.md](docs/BUILDING.md). It needs devkitPro, the .NET SDK and WSL Ubuntu, and building the runtime takes several hours.

## Credits

- **[SMAPI](https://github.com/Pathoschild/SMAPI)** by Pathoschild and contributors (LGPL-3.0). This project ships a fork of it.
- **[mono-nx](https://github.com/exelix11/mono-nx)** by exelix11 (MIT): the .NET/Mono runtime for Switch homebrew, which the launcher is based on.
- **[.NET runtime / Mono](https://github.com/dotnet/runtime)** by the .NET Foundation and contributors (MIT).
- **[Harmony](https://github.com/pardeike/Harmony)** by Andreas Pardeike (MIT), and **[MonoMod](https://github.com/MonoMod/MonoMod)** (MIT). The Harmony/MonoMod build comes from **[SMAPI Android Launcher](https://github.com/NRTnarathip/SMAPI-Android-Launcher)** by NRTnarathip (GPL-3.0); see THIRD-PARTY-NOTICES.
- **[Cinderbox](https://github.com/Ekyso/Cinderbox)** by Ekyso and the SMAPI for Cinderbox port: inspiration for running PC SMAPI on a non-PC platform.
- **[devkitPro](https://devkitpro.org)** (devkitA64, libnx, switch-tools) and the Switch ports of SDL2, Mesa, OpenAL Soft, zlib, libpng, libjpeg-turbo, libwebp and lz4.
- **[Mono.Cecil](https://github.com/jbevain/cecil)** by Jb Evain (MIT), **[Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json)** (MIT) and SMAPI's other dependencies.
- **[cimgui](https://github.com/cimgui/cimgui)** / Dear ImGui (MIT).
- **[OunceDew-Valley](https://github.com/DylanStrine/OunceDew-Valley)** by DylanStrine (MIT): ideas for the SMAPI log thread and skipping unchanged JSON writes.
- **[Stardew Valley](https://www.stardewvalley.net)** by ConcernedApe. Everyone who made the mods this was tested with.

## Legal

SMAPI-NX is an unofficial fan project. It is not affiliated with or endorsed by ConcernedApe, Nintendo or the SMAPI team. "Stardew Valley" is a trademark of ConcernedApe; "Nintendo Switch" is a trademark of Nintendo. No game code, assets or keys are included. You need your own legal copy of the game. Use at your own risk.

SMAPI-NX's own code is licensed under the MIT license (see [LICENSE](LICENSE)). The SMAPI fork in `smapi/` stays under LGPL-3.0 (see [smapi/LICENSE.txt](smapi/LICENSE.txt)). For the third-party components, see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
