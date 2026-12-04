# SMAPI-NX

**Stardew Valley (PC) + SMAPI + C# mods on a Nintendo Switch with custom firmware.**

SMAPI-NX runs the **PC version** of Stardew Valley 1.6.15 with [SMAPI](https://github.com/Pathoschild/SMAPI) 4.5.2 and normal PC mods (C# SMAPI mods and Content Patcher packs) on the Switch. It uses [mono-nx](https://github.com/exelix11/mono-nx), a port of the .NET/Mono runtime to Switch homebrew. A *turbo* build compiles the game, SMAPI and your mods to native ARM64 code on your PC.

> **No game files are included in this repository or in any release.** You need your own legal PC copy of Stardew Valley (Steam or GOG). The builder reads the game files from your installation and writes them to your SD card. Do not share what the builder produces (`smapi_nx.nro`, the `game` folder): it contains game code and assets.

## Status (experimental)

Tested on real hardware (Switch, handheld, stock clocks) with 38 C# mods and 14 content packs:

| | |
|---|---|
| In game (farm), turbo build with LLVM | ~59 FPS |
| Start → title screen | ~2 min (about 50 s of that is the Homebrew loader reading the large NRO) |
| Loading a save | ~50 s |

What works:
- SMAPI's mod loading, events, content API and Harmony patches.
- Saving and loading.
- Sound and controller input.
- Docked and handheld mode.
- A loading screen that shows which mod or asset is loading.

Known issues: occasional short hitches with some mods, slow first opening of big menus, and long load times. See [docs/PROGRESS.md](docs/PROGRESS.md).

## Requirements

- A Switch with **Atmosphère** custom firmware and the Homebrew Menu. Start it with **title takeover** (hold **R** while starting any game); applet mode does not have enough memory.
- **Stardew Valley for PC, version 1.6.15** (Steam or GOG), installed on a Windows PC.
- Windows 10/11. For the turbo build: WSL (the builder installs it), and 8 GB RAM or more for the fastest (LLVM) mode.
- About 1.5 GB free on the SD card, plus your mods.

## Install with the builder

1. Download `SMAPI-NX-Builder.zip` from [Releases](../../releases/latest) and unzip it.
2. Run **`SMAPI-NX Builder.cmd`**.
3. Choose:
   - your Stardew Valley PC folder (the one with `Stardew Valley.dll`);
   - your Mods folder (optional);
   - the target: your SD card, or any folder that you copy to the SD card later.
4. Choose a **Turbo** mode:

   | Mode | Speed in game | Build time | Notes |
   |---|---|---|---|
   | Automatic (recommended) | | | Picks LLVM if WSL has enough RAM |
   | LLVM | ~60 FPS | 20–40 min | |
   | Quick | ~48 FPS | 5–10 min | |
   | Off | much slower | none | Needs no tools; uses only the standard launcher |

5. If the builder shows missing tools, click **Install tools**. The builder then downloads and installs:
   - WSL with Ubuntu, from Microsoft (needs administrator rights and maybe a restart);
   - the devkitPro Switch toolchain (devkitA64, libnx), from devkitPro's package server.
6. Click **Build**. The builder:
   - copies SMAPI-NX and your game files to `\switch\smapi-nx` on the target (existing saves are kept);
   - takes the game icon from your game for the Homebrew Menu;
   - compiles the turbo launcher.
7. On the Switch: hold **R**, start any game, then choose **smapi_nx** in the Homebrew Menu.

**After adding or updating mods:**
1. Start the game once so SMAPI can rewrite the new mods.
2. Run the builder again (with the SD card in the PC) so the new mods are compiled too.

Mods that are not compiled still work, but they run slower.

Command line instead of the GUI: `builder\Build-Core.ps1 -Mode build -GamePath "<game>" -Target E:\ -Mods "<mods>" -Turbo auto`.

## How it works

- `native/launcher`: the NRO. It contains the mono-nx runtime (mixed AOT + interpreter) and SDL2/OpenGL (Mesa nouveau)/OpenAL ports. It also has a Harmony "interpreter detour", which makes Harmony patches work without a JIT.
- `runtime/SmapiNx.Boot`: boots the PC game on the Switch. It handles the window and docked mode, controller mapping, XmlSerializer start-up speed and frame-hitch diagnostics, and then starts SMAPI.
- `smapi/`: a SMAPI 4.5.2 fork. The changes are marked `SMAPI-NX` and built with `-p:SmapiForSwitch=true`. They include start-up timing, content and event performance, the loading screen, and AOT-friendly assembly rewriting.
- `turbo/`: the turbo build. It compiles assemblies with `mono-aot-cross` (optionally LLVM) and links them with the pre-built launcher (`base.o`).
- `wsl/`: scripts that build the runtime, the AOT cross compiler and the turbo kit from source. `wsl/patch_runtime.py` holds the runtime patches.
- `builder/`: the Windows GUI builder.
- `tools/nxpack`, `native/modloader`: a separate track for content packs on the *installed Switch game* (LayeredFS).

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
- **[Stardew Valley](https://www.stardewvalley.net)** by ConcernedApe. Everyone who made the mods this was tested with.

## Legal

SMAPI-NX is an unofficial fan project. It is not affiliated with or endorsed by ConcernedApe, Nintendo or the SMAPI team. "Stardew Valley" is a trademark of ConcernedApe; "Nintendo Switch" is a trademark of Nintendo. No game code, assets or keys are included. You need your own legal copy of the game. Use at your own risk.

SMAPI-NX's own code is licensed under the MIT license (see [LICENSE](LICENSE)). The SMAPI fork in `smapi/` stays under LGPL-3.0 (see [smapi/LICENSE.txt](smapi/LICENSE.txt)). For the third-party components, see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
