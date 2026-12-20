# Third-party notices

| Component | Where | License | Source |
|---|---|---|---|
| SMAPI 4.5.2 (fork) | `smapi/`, `StardewModdingAPI.dll`, `smapi-internal/`, bundled mods ConsoleCommands/SaveBackup | LGPL-3.0 | https://github.com/Pathoschild/SMAPI (fork source in this repository) |
| mono-nx | `native/launcher`, `native/shared` (based on it), runtime in releases | MIT (`native/shared/LICENSE.mono-nx`) | https://github.com/exelix11/mono-nx |
| .NET runtime / Mono, .NET libraries | `mono/` folder in releases, `base.o`, AOT-compiled framework | MIT | https://github.com/dotnet/runtime (patches: `wsl/patch_runtime.py`) |
| Harmony 2.x | `0Harmony.dll` in releases | MIT | https://github.com/pardeike/Harmony |
| MonoMod | `MonoMod.*.dll` in releases | MIT | https://github.com/MonoMod/MonoMod |
| Harmony/MonoMod Android build | the Harmony/MonoMod binaries were taken from this build and adjusted with `tools/nxharmony` | GPL-3.0 | https://github.com/NRTnarathip/SMAPI-Android-Launcher |
| Mono.Cecil | `Mono.Cecil*.dll` in releases | MIT | https://github.com/jbevain/cecil |
| Newtonsoft.Json, Markdig, HtmlAgilityPack, Pintail, TMXTile, Pathoschild.Http.Client, VdfConverter | `smapi-internal/` (SMAPI dependencies) | MIT / BSD-2 (see each project) | see SMAPI's dependency list |
| devkitA64 / libnx / switch-tools | linked into the launcher | ISC / GPL (tools, not shipped) | https://github.com/switchbrew/libnx |
| SDL2 (Switch port) | linked into the launcher | zlib | https://github.com/devkitPro/SDL |
| Mesa (nouveau), libdrm_nouveau, glad | linked into the launcher | MIT | https://gitlab.freedesktop.org/mesa/mesa |
| OpenAL Soft | linked into the launcher | LGPL-2.0+ | https://github.com/kcat/openal-soft |
| zlib, libpng, libjpeg-turbo, libwebp, lz4 | linked into the launcher | zlib / libpng / BSD-style | upstream projects |
| ICU data | `mono/etc/icudt*.dat` in releases | Unicode License | https://github.com/unicode-org/icu |
| LLVM (opt, llc, libc++) | `turbo-kit/bin` in releases | Apache-2.0 with LLVM exception | https://github.com/llvm/llvm-project |
| cimgui / Dear ImGui | `native/shared/third_party/cimgui` | MIT | https://github.com/cimgui/cimgui |

## Not included

- Stardew Valley code, assets and data (© ConcernedApe). The builder copies them from the user's own PC installation onto the user's SD card. The game icon is extracted from the user's `Stardew Valley.exe` at build time.
- Nintendo firmware, keys or game dumps.
- Artwork derived from the game. Upstream SMAPI's icons (`SMAPI/icon.ico`, `SMAPI/Icon.bmp`, the NuGet icon) and the smapi.io website project (`SMAPI.Web`, except `SMAPI.metadata.json`, which the build needs) were removed from this fork.
| OunceDew-Valley (ideas, adapted code) | `smapi/src/SMAPI/Framework/Logging/LogFileManager.cs`, `smapi/src/SMAPI.Toolkit/Serialization/JsonHelper.cs` | MIT | https://github.com/DylanStrine/OunceDew-Valley |
| SVPC-NX / zxkzxx mono-nx (`patch_jit.py`, CPU boost idea) | `wsl/patch_jit.py`, `native/launcher/source/main.c`, `runtime/SmapiNx.Boot/Program.cs` | MIT | https://github.com/zxkzxx/SVPC-NX, https://github.com/zxkzxx/mono-nx |
