# SMAPI-NX – hardware test build 4 (2026-12-02)

SMAPI-NX runs the **PC version** of Stardew Valley 1.6.15 with **SMAPI 4.5.2** and PC C# mods on a Nintendo Switch.
It uses the mono-nx .NET runtime for homebrew.

> **Status:** experimental. On a real Switch, build 3 ran at about 5 FPS in game (all code interpreted). Build 4 adds
> native (AOT) code; see "Native code (AOT)" below. In Ryujinx: SMAPI plus 25 C# mods and 7 content packs load, saves
> load and save, sound plays.

## What you need

- A Switch that runs **custom firmware (Atmosphère)** with the Homebrew Menu (hbmenu).
- The **PC version** of Stardew Valley **1.6.15** (Steam or GOG) on your Windows PC. SMAPI-NX does not contain any
  game files. The installer copies them from your own PC install.
- About **1 GB** free on the SD card, plus your mods.
- Windows with PowerShell, to run the installer.

## Install

1. Unzip this package on your PC.
2. Put the Switch SD card into the PC, or use a folder and copy it to the SD later.
3. Double-click **`Install-SMAPI-NX.cmd`** and answer the three questions:
   - SD card drive, e.g. `E:\`
   - PC Stardew Valley folder. Press Enter to search the default Steam/GOG folders.
   - Mods folder to copy, e.g. `D:\Downloads\Mods`. Press Enter for none.

   You can also run it from PowerShell:
   ```powershell
   .\Install-SMAPI-NX.ps1 -Target E:\ -GamePath "C:\...\Stardew Valley" -Mods "D:\Downloads\Mods"
   ```
4. The installer creates this layout on the SD card:
   ```
   SD:/switch/smapi-nx/smapi_nx.nro      launcher
   SD:/switch/smapi-nx/config.ini        runtime config
   SD:/switch/smapi-nx/mono/             .NET runtime (mono-nx)
   SD:/switch/smapi-nx/game/             PC game DLLs + Content (from your PC), SMAPI, Mods/
   SD:/switch/smapi-nx/home/             saves and logs
   SD:/tmp/                              temp folder (needed by Harmony)
   ```

## Start

1. Boot into Atmosphère.
2. **Hold R while you start any installed game.** This is title takeover; the Homebrew Menu opens with full memory.
   Do **not** use the Album applet: it only has about 400 MB, and SMAPI-NX shows an error and exits.
3. Choose **smapi_nx** in the Homebrew Menu.
4. The first start takes 2–3 minutes in Ryujinx; hardware may differ. The screen stays black while .NET, SMAPI and
   the mods load.
5. Right after a save loads, the game can stutter for a few seconds while the runtime compiles code.

## Controls

- Gamepad, with A = confirm and B = cancel (the Nintendo label layout).
- The left stick moves the player. Menus use the D-pad and the stick.
- A virtual mouse cursor is used where mods need a mouse.

## Mods

- Copy SMAPI mods (PC versions, unzipped) to `SD:/switch/smapi-nx/game/Mods/`, the same as on PC.
- Content Patcher packs and most C# mods work. Known problems:
  - **SpaceCore** does not load (the Switch runtime has no memory-mapped files). Mods that need SpaceCore won't load
    either.
  - **Json Assets:** one patch (HoeDirt) may fail.
  - Mods with native DLLs or that start external programs don't work.

## Saves and logs (for bug reports)

| What | Where |
|---|---|
| Saves | `SD:/switch/smapi-nx/home/.config/StardewValley/Saves/` (same format as PC, so PC saves can be copied over) |
| SMAPI log | `SD:/switch/smapi-nx/home/.config/StardewValley/ErrorLogs/SMAPI-latest.txt` |
| Boot / console / error logs | `SD:/switch/smapi-nx/game/smapi-nx-boot.txt`, `smapi-nx-console.txt`, `smapi-nx-error.txt` |
| Native runtime log | `SD:/switch/smapi-nx/native-log.txt` |

If something fails, send these files.

The boot log also prints the FPS every 10 s (`fps: …`) and memory use every 30 s. Please include those lines too;
they are the first real hardware numbers.

## Resolution and performance

- Like the native Switch version, the game renders at **1920×1080 docked** and **1280×720 handheld**. It switches
  automatically when you dock or undock.
- Background threads (audio, .NET runtime, graphics driver, SMAPI) run on CPU cores 1 and 2; the game's main thread
  keeps core 0 for itself.
- Heavy mods (for example SDV-Radiance with its shaders and lighting) can still be too slow for the Switch.
  Test without them first.
- Switches (create an empty file with that name in `SD:/switch/smapi-nx/`):
  - `force-720p`: render at 1280×720 docked too (less GPU work).
  - `single-core`: old thread behaviour, everything on core 0 (only for comparison).
  - `no-aot`: run everything in the interpreter, as in build 3 (only for comparison or if the AOT code misbehaves).

### Native code (AOT)

Build 3 ran all C# code in the mono interpreter, which is why it was slow on hardware. Build 4 runs the .NET
libraries and SMAPI-NX's own libraries (Harmony, Mono.Cecil, MonoMod, Newtonsoft.Json, SMAPI toolkit) as precompiled
native code. Game, SMAPI and mod code still run in the interpreter.

The big speed-up comes from also compiling the **game's own DLLs** (Stardew Valley.dll, MonoGame, xTile, Netcode),
SMAPI and your mods to native code. That code is made from the game files and your mods, so it can't be part of this package: the `turbo` folder of this
package builds it on your own PC (about 1–3 minutes, WSL + devkitPro needed). See `turbo/README.md`. Rebuild after
adding or updating mods.

Mods still work with the turbo launcher: when a mod patches a game method (Harmony), SMAPI-NX moves that method back
into the interpreter, and all calls go through the patched version. If a game file, SMAPI or a mod on the SD card doesn't
match the version the turbo launcher was built from, only that file falls back to the interpreter.

## Troubleshooting

- **"SMAPI-NX needs full memory"**: you started it from the Album. Use title takeover (hold R while starting a game).
- **Black screen for more than 10 min**: check `smapi-nx-boot.txt` and `native-log.txt`.
- **Crash right after start**: make sure `SD:/switch/smapi-nx/mono/` exists and `config.ini` is next to
  `smapi_nx.nro`.
- **Game version warning**: SMAPI-NX was built against PC 1.6.15. Other versions may fail.
- **Closing the game** exits the whole process (mono can't restart in the same process). Start it again with title
  takeover.

## Licenses

- SMAPI (LGPL-3.0) and mono-nx (MIT) are redistributed here. See `LICENSES/`.
- Stardew Valley is © ConcernedApe. No game files are included. Do not share an SD folder that contains your copied
  game files.
