# Stardew Mod Loader for Switch (SMAPI-NX) – test build (2026-12-02)

A homebrew app that loads **Content Patcher** mods into the **Stardew Valley you installed on your Switch**. You keep
playing the normal Switch game. The loader prepares the mods once, and the game loads them through Atmosphère's
LayeredFS every time it starts.

> **Status:** tested in Ryujinx with the real Switch game (1.6.15.13). The modded title logo showed up in game.
> The loader has not been run on a real Switch yet.

## What works, and what doesn't

The Switch version of Stardew Valley is native code; it has no .NET runtime. So:

| Mod type | Works? |
|---|---|
| Content Patcher packs that replace or edit **images** (portraits, sprites, animals, buildings, UI) | ✅ yes: `Load` and `EditImage` (Replace/Overlay), `Include`, config options from `config.json` |
| Content Patcher **data** edits (`EditData`: new items, recipes, dialogue, events, shops) | ❌ not yet (planned) |
| Content Patcher **maps** (`EditMap`, `.tmx`/`.tbin`) | ❌ not yet |
| Patches whose conditions depend on the running game (season, weather, day, friendship) | ❌ skipped; they need the game running |
| **C# / SMAPI mods** (`.dll`) | ❌ impossible on the Switch version; they need the PC game's .NET code |

The loader lists exactly what it applied and what it skipped (see the log below). Nothing is skipped silently.

## What you need

- A Switch with **Atmosphère** custom firmware and the Homebrew Menu.
- Stardew Valley installed on the Switch (title ID `0100E65002BB8000`, tested with version 1.6.15).

## Install

1. Copy the `switch` folder from this zip to the root of your SD card. You get:
   ```
   SD:/switch/stardew-mod-loader/stardew-mod-loader.nro
   SD:/switch/stardew-mod-loader/Mods/          <- put your mods here
   ```
2. Copy your mods (unzipped, the same folders as on PC) into `SD:/switch/stardew-mod-loader/Mods/`. Example:
   ```
   Mods/[CP] Portrait Anime Mods OhoDavi/manifest.json
   Mods/[CP] Portrait Anime Mods OhoDavi/content.json
   ```
   You don't need the Content Patcher mod itself; the loader replaces it. C# mods in the folder are shown and
   ignored.
3. To check that it works, you can copy `Examples/[CP] SMAPI-NX Test Pack` into `Mods`. It tints the title-screen
   logo red.

## Use

1. Start **Stardew Mod Loader** from the Homebrew Menu.
2. The list shows every mod: green = content pack, red = C# mod (not possible).
3. Press **A** to install. The loader reads the original game files from your installed game, applies the mods,
   and writes the result to `SD:/atmosphere/contents/0100E65002BB8000/romfs/`. It takes from a few seconds up to a
   minute.
4. Press **+** to exit, then start Stardew Valley normally. The mods are active.

Other actions:
- **Changed or removed mods?** Start the loader again and press **A**. It removes its old files first.
- **Back to the unmodded game:** press **X** in the loader. It deletes only the files it created.

## If something goes wrong

- **"cannot read the installed Stardew Valley"**:
  - start the loader with title takeover (hold **R** while starting any game, then choose the loader); or
  - dump the game's romfs with nxdumptool and put it at `SD:/switch/stardew-mod-loader/romfs/` (it must contain the
    `Content` folder). The loader then uses the dump.
- **A mod doesn't show up in game:** open `SD:/switch/stardew-mod-loader/log.txt`. Every patch is listed as
  applied, skipped (conditions) or "NOT applied" with the reason.
- **Other LayeredFS mods for Stardew:** the loader edits on top of them and never deletes files it didn't create.

## License

SMAPI-NX project code. Uses stb_image (public domain/MIT), nlohmann/json (MIT) and lz4 (BSD). It contains no game
files.
