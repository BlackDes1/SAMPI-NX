# Mod compatibility

Legend: ✅ works (tested) · 🟡 implemented, emulator test pending · 🔶 planned · ❌ not possible with current architecture

## A. Content mods (Content Patcher packs, nxpack)
| Feature | Status | Note |
|---|---|---|
| `Load` PNG → texture | 🟡 | `{{Target}}`, `{{TargetPathOnly}}`, `{{TargetWithoutPath}}` |
| `EditImage` Replace/Overlay | 🟡 | FromArea/ToArea, grows texture like CP |
| `EditImage` Mask | 🔶 | reported |
| `Include`, `Enabled`, `ConfigSchema` + `config.json` tokens | 🟡 | |
| `When`: config tokens, `HasMod` | 🟡 | |
| `When`: game-state tokens (Season, Day, Weather, …) | 🔶 tier 2 | reported, patch not applied |
| `EditData` / `Load` JSON | 🔶 | reported |
| `EditMap` / `.tmx/.tbin` | 🔶 | reported |
| Dialogue, events, strings | 🔶 | via EditData |
| Music/sound | 🔶 | XACT bank replacement only |
| Raw PC `.xnb` replacement | 🔶 | needs LZX decoder |

## B. C# SMAPI mods – 🟡 via PC runtime route (Ryujinx: 25 of the user's mods load, title screen reached)
Not possible on the BRUTE Switch build (nxpack still reports them). With the PC runtime route (user's PC game on
mono-nx) they run unchanged; assembly loading, reflection and Cecil are verified in Ryujinx. Full SMAPI not yet ported.

## C. Harmony mods – 🟡 via PC runtime route
Harmony 2.4.2 prefix, postfix, transpiler and unpatch verified in Ryujinx with the SMAPI-NX interpreter detour.
Limit: a tiny method already inlined into a compiled caller keeps its old body in that caller.

## D. Framework mods
| Mod | Status |
|---|---|
| Content Patcher | 🟡 emulated offline (subset) |
| Generic Mod Config Menu, SpaceCore, Expanded Preconditions Utility, Json Assets, Alternative Textures | 🔶 PC runtime route (untested) |
Json Assets/AT packs: possible future offline converters to CP-equivalent output.

## E. Platform issues
Windows APIs, System.Drawing, native DLLs, Steam/Galaxy: irrelevant for content packs; fatal for C# mods (already ❌).
Data differences: Switch `Content/Data` keeps legacy files (`ObjectInformation`, `weapons`, …) next to 1.6 models; EditData must target the asset the Switch build actually reads (to verify per asset).

## Tested set (Ryujinx, session 3b; user's `D:\Downloads\Mods`)
| Result | Mods |
|---|---|
| Loaded (25 C# + bundled) | Content Patcher 2.8.1, Generic Mod Config Menu, Json Assets*, Mail Framework Mod, Lookup Anything, Automate, Chests Anywhere, CJB Cheats Menu, CJB Show Item Sell Price, StardewHack (Harmony 2.4.2), Better Junimos, Community Center Helper, EasyFishing, NPC Map Locations, Ladder Locator, Expanded Preconditions Utility, Deep Woods, Passable Crops, No Fence Decay Redux, NoCrows Revisited, Automatic Gates, Friends Forever, SaveBackup, ConsoleCommands, … |
| Content packs (7) | [CP] packs incl. Portrait/Animal/Piano packs, Upgrade Sprinklers |
| Partly | *Json Assets: HoeDirt patch not applied (detour -4) |
| Entry fails | SpaceCore (MemoryMappedFiles unsupported) |
| Skipped by SMAPI compatibility list (also on PC) | SAAT.API, SAAT.Mod, Farmer Helper, Winter Grass |
