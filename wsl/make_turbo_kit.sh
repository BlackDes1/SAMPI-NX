#!/bin/bash
# SMAPI-NX: build the turbo kit (build/turbo-kit): a pre-linked launcher (base.o: launcher + mono runtime + ICU +
# SDL2/GL/OpenAL), the AOT cross compiler and the turbo build script. With it, a user's PC can compile the game, SMAPI
# and any installed mods to native code and link a turbo launcher. Contains no game files.
set -e
HERE=$(cd "$(dirname "$0")" && pwd); REPO=$(cd "$HERE/.." && pwd)
export DEVKITPRO=/opt/devkitpro DEVKITA64=/opt/devkitpro/devkitA64 PATH=/opt/devkitpro/devkitA64/bin:/opt/devkitpro/tools/bin:/opt/devkitpro/portlibs/switch/bin:$PATH
SDK=${SMAPINX_WINCACHE:?set SMAPINX_WINCACHE to %LOCALAPPDATA%/smapinx as a WSL path}/sdk-release
R=/opt/smapinx-build/mono-nx/dotnet_runtime/artifacts
K="$REPO/build/turbo-kit"; rm -rf "$K"; mkdir -p "$K/bin"
# launcher objects and portlibs from the Windows devkitPro build (run a launcher build first, e.g. win/tasks/t_mk.ps1)
LB=${SMAPINX_WINCACHE:?set SMAPINX_WINCACHE to %LOCALAPPDATA%/smapinx as a WSL path}/native/launcher
PORT=/mnt/c/devkitPro/portlibs/switch/lib
D=$SDK/dotnet_runtime/artifacts; C=Release
MONOLIBS="$D/bin/native/net9.0-libnx-$C-arm64/libSystem.IO.Compression.Native.a $D/bin/native/net9.0-libnx-$C-arm64/libSystem.Globalization.Native.a $D/bin/native/net9.0-libnx-$C-arm64/libSystem.Native.a $SDK/icu-libnx/lib/libicui18n.a $SDK/icu-libnx/lib/libicuuc.a $SDK/icu-libnx/lib/libicudata.a $D/obj/mono/libnx.arm64.$C/out/lib/libmonosgen-2.0.a $D/obj/mono/libnx.arm64.$C/out/lib/libmono-component-debugger-static.a $D/obj/mono/libnx.arm64.$C/out/lib/libmono-component-diagnostics_tracing-stub-static.a $D/obj/mono/libnx.arm64.$C/out/lib/libmono-component-hot_reload-stub-static.a $D/obj/mono/libnx.arm64.$C/out/lib/libmono-component-marshal-ilgen-static.a $D/obj/mono/libnx.arm64.$C/_deps/fetchzlibng-build/libz.a"
PORTLIBS="-lSDL2_image -lSDL2 -lEGL -lglapi -ldrm_nouveau -lpng16 -lz -ljpeg -lwebp -lopenal -lglad -llz4"
# relocatable pre-link; the interpreter-transform wrap must be applied here (definition and callers are inside)
aarch64-none-elf-gcc -r -nostdlib -Wl,--wrap=mono_interp_transform_method -o "$K/base.o" $LB/build/*.o -Wl,--start-group $MONOLIBS \
  -L$PORT $PORTLIBS -Wl,--end-group
aarch64-none-elf-strip --strip-debug "$K/base.o"
cp $LB/smapi_nx.nacp "$K"/ 2>/dev/null || nacptool --create "smapi_nx" "SMAPI-NX" "1.0" "$K"/smapi_nx.nacp
cp /opt/devkitpro/libnx/default_icon.jpg "$K"/icon.jpg
cp $R/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64/mono-aot-cross "$K"/bin/
# LLVM tools of the LLVM-enabled cross compiler (build_aotcross_llvm.sh)
for t in opt llc; do [ -f $R/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64/$t ] && cp $R/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64/$t "$K"/bin/; done
cp "$HERE/gen_aot_register.sh" "$REPO/turbo/xna_alias.py" "$REPO/turbo/build_turbo.sh" "$REPO/turbo/Build-Turbo.cmd" "$REPO/turbo/Build-Turbo.ps1" "$REPO/turbo/README.md" "$K"/ 2>/dev/null || true
cp "$REPO/wsl/patch_runtime.py" "$K"/runtime-patches-smapi-nx.py
du -sh $K "$K"/*; echo KIT-DONE
