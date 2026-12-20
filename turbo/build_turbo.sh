#!/bin/bash
# SMAPI-NX turbo build: compiles the game, SMAPI, the .NET libraries and every installed mod to native ARM64 code
# and links a turbo launcher. Runs in WSL/Linux with devkitPro (devkitA64 + libnx). Everything stays on this PC.
# Usage: build_turbo.sh <SD card folder switch/smapi-nx>      e.g. build_turbo.sh /mnt/e/switch/smapi-nx
set -e
KIT=$(cd "$(dirname "$0")" && pwd)
SD=${1:?usage: build_turbo.sh <path to switch/smapi-nx>}
[ -f "$SD/game/Stardew Valley.dll" ] || { echo "Not a SMAPI-NX folder with the game installed: $SD"; exit 1; }
export DEVKITPRO=${DEVKITPRO:-/opt/devkitpro}
export PATH=$DEVKITPRO/devkitA64/bin:$DEVKITPRO/tools/bin:$PATH
command -v aarch64-none-elf-gcc >/dev/null || { echo "devkitA64 not found (install devkitPro: switch-dev)"; exit 1; }
# the kit's compilers bring their own libc++
export LD_LIBRARY_PATH="${TURBO_LLVM_DIR:-$KIT/bin}:$KIT/bin:${LD_LIBRARY_PATH:-}"
# TURBO_SET=framework: only the .NET libraries (shareable launcher, no game code); default: everything
TURBO_SET=${TURBO_SET:-all}
# TURBO_ICON: 256x256 JPEG for the Homebrew Menu (the builder makes one from the user's game); TURBO_OUT: output NRO
TURBO_ICON=${TURBO_ICON:-$KIT/icon.jpg}
W=${TURBO_WORK:-/tmp/smapinx-turbo-$(id -u)}
# TURBO_RESUME=1 keeps compiled objects from an interrupted run (same inputs assumed)
if [ "$TURBO_RESUME" = 1 ]; then rm -rf "$W/ref" "$W/mods"; else rm -rf "$W"; fi
mkdir -p "$W/ref" "$W/mods" "$W/obj" "$W/log"
LIB="$SD/mono/lib_net9.0"; FW="$SD/mono/framework_net9.0"; G="$SD/game"
start=$(date +%s)
# LLVM code generation (game logic ~1.7x faster on Switch) when the kit has the LLVM tools; TURBO_LLVM=0 turns it off.
# Needs ~6 GB free RAM in WSL for the biggest assemblies (they're compiled one at a time).
if [ -z "$TURBO_LLVM" ] && [ -x "${TURBO_LLVM_DIR:-$KIT/bin}/llc" ]; then TURBO_LLVM=1; fi
export SMAPINX_LLVM_PIC=1

echo "== collecting assemblies"
cp "$G"/*.dll "$G"/smapi-internal/*.dll "$W/ref/"
python3 "$KIT/xna_alias.py" "$G/MonoGame.Framework.dll" "$W/ref/Microsoft.Xna.Framework.dll" >/dev/null
find "$G/Mods" -name '*.dll' -print0 | while IFS= read -r -d '' f; do cp -n "$f" "$W/mods/" 2>/dev/null; done
# assemblies SMAPI rewrote at load time (saved on the console with their own MVID): compile those instead
[ -d "$SD/home/smapi-nx-aot" ] && cp -f "$SD/home/smapi-nx-aot/"*.dll "$W/mods/" 2>/dev/null || true
export MONO_PATH="$LIB:$FW:$W/ref:$W/mods"

# what to compile: <file>|<extra options>
{
  echo "$LIB/System.Private.CoreLib.dll|ntrampolines=65536,nrgctx-trampolines=65536,nimt-trampolines=8192,ngsharedvt-trampolines=16384,nftnptr-arg-trampolines=65536,nunbox-arbitrary-trampolines=8192"
  for n in System.Text.Json System.Text.Encodings.Web System.Threading.Tasks.Parallel System.Threading System.Linq System.Private.Xml System.Private.Xml.Linq System.Collections System.Collections.Concurrent System.Text.RegularExpressions System.Linq.Expressions System.ObjectModel System.ComponentModel.TypeConverter System.ComponentModel.Primitives System.Memory System.Reflection.Metadata System.Collections.Immutable System.Private.Uri System.Runtime.Serialization.Primitives System.Console; do
    [ -f "$FW/$n.dll" ] && echo "$FW/$n.dll|no-direct-calls"
  done
  [ "$TURBO_SET" = framework ] || for f in "$W/ref/"*.dll; do
    case "$(basename "$f")" in Microsoft.Xna.Framework.dll|SmapiNx.*|GalaxyCSharp.dll|SkiaSharp.dll|TextCopy.dll) continue;; esac
    case "$(basename "$f")" in xTile.dll|Netcode.dll|StardewValley.GameData.dll) echo "$f|nodebug"; continue;; esac  # direct calls: no mod patches these
    echo "$f|no-direct-calls"
  done
  [ "$TURBO_SET" = framework ] || for f in "$W/mods/"*.dll; do
    [ -f "$W/ref/$(basename "$f")" ] && continue   # same name as a game/SMAPI library: already compiled
    echo "$f|no-direct-calls"
  done
} > "$W/list"
echo "== compiling $(wc -l < "$W/list") assemblies to native code ($(nproc) at a time)"
# larger inline limit (IL bytes; Mono's LLVM AOT default is 30): small MonoGame/Netcode helpers get inlined into game code
export MONO_INLINELIMIT=${TURBO_INLINELIMIT:-48}
# mono's --aot option parser splits at spaces: give the LLVM tools a path without spaces (kit folders often have some)
LLVMBIN=${TURBO_LLVM_DIR:-$KIT/bin}; case "$LLVMBIN" in *" "*) ln -sfn "$LLVMBIN" /tmp/smapinx-llvm-bin; LLVMBIN=/tmp/smapinx-llvm-bin;; esac
AOTMODE=${TURBO_AOTMODE:-full,interp}; [ "$TURBO_JIT" = 1 ] && AOTMODE=${TURBO_AOTMODE:-hybrid}
compile() {
  f=${1%%|*}; opts=${1#*|}; n=$(basename "$f" .dll); n=${n// /_}
  if [ "$TURBO_RESUME" = 1 ] && [ -f "$W/obj/$n.o" ]; then echo "  ok   $n (kept)"; return; fi
  mkdir -p "$W/tmp-$n"
  llvm=""
  # TURBO_LLVM=1: LLVM code generation (needs the LLVM cross compiler with opt/llc in TURBO_LLVM_DIR or $KIT/bin)
  # TURBO_JIT=1: LLVM only where JIT code can call it safely (framework, MonoGame, xTile); LLVM and mono's JIT pass float
  # structs (Vector2) differently, so JIT-compiled Harmony replacements must not call LLVM code of the game or mods
  jitllvm=1; [ "$TURBO_JIT" = 1 ] && ! [[ "$n" =~ ^(System|Microsoft\.Win32|Microsoft\.CSharp|Microsoft\.VisualBasic|MonoGame|xTile) ]] && jitllvm=0
  if [ "$TURBO_LLVM" = 1 ] && [ $jitllvm = 1 ] && ! echo ",$TURBO_LLVM_EXCLUDE," | grep -q ",$n,"; then
    LD=$LLVMBIN
    llvm="llvm,llvm-path=$LD,llvm-outfile=$W/obj/$n-llvm.o,llvmllc=-mcpu=cortex-a57,"
  fi
  AOTC="${TURBO_LLVM_DIR:-$KIT/bin}/mono-aot-cross"
  # without LLVM use the plain cross compiler when the kit has it (the proven pair)
  [ -z "$llvm" ] && [ -x "$AOTC.nollvm" ] && AOTC="$AOTC.nollvm"
  if "$AOTC" --aot=$AOTMODE,static,$llvm$opts,tool-prefix=aarch64-none-elf-,outfile="$W/obj/$n.o",temp-path="$W/tmp-$n" "$f" > "$W/log/$n.log" 2>&1; then
    aarch64-none-elf-strip --strip-debug "$W/obj/$n.o"; [ -f "$W/obj/$n-llvm.o" ] && aarch64-none-elf-strip --strip-debug "$W/obj/$n-llvm.o"; echo "  ok   $n"
  else
    rm -f "$W/obj/$n.o" "$W/obj/$n-llvm.o"; echo "  skip $n (stays interpreted: $(grep -i -m1 -E "error|cannot|can not|failed|not found" "$W/log/$n.log" | cut -c1-160))"
  fi
  rm -rf "$W/tmp-$n"
}
export -f compile; export W KIT TURBO_LLVM TURBO_LLVM_DIR TURBO_LLVM_EXCLUDE TURBO_RESUME LD_LIBRARY_PATH TURBO_JIT AOTMODE LLVMBIN
if [ "$TURBO_LLVM" = 1 ]; then
  # LLVM needs up to ~5 GB for the biggest assemblies: those one at a time, the rest in parallel
  : > "$W/list.big"; : > "$W/list.small"
  while IFS= read -r l; do f=${l%%|*}; if [ "$(stat -c %s "$f")" -gt 1500000 ]; then echo "$l" >> "$W/list.big"; else echo "$l" >> "$W/list.small"; fi; done < "$W/list"
  tr '\n' '\0' < "$W/list.big" | xargs -0 -P 1 -I{} bash -c 'compile "$@"' _ {} 2>&1
  tr '\n' '\0' < "$W/list.small" | xargs -0 -P "${TURBO_JOBS:-4}" -I{} bash -c 'compile "$@"' _ {} 2>&1
else
  tr '\n' '\0' < "$W/list" | xargs -0 -P "${TURBO_JOBS:-$(nproc)}" -I{} bash -c 'compile "$@"' _ {} 2>&1
fi

echo "== linking"
bash "$KIT/gen_aot_register.sh" "$W/aot_register.c" "$W/obj/"*.o
# mesa's nv50 path (other GPU generation, never used on Switch) references a symbol the partial link can't drop
echo 'void *nir_shader_clone(void *a, const void *b) { (void)a; (void)b; return 0; }' >> "$W/aot_register.c"
aarch64-none-elf-gcc -O2 -march=armv8-a+crc+crypto -fPIE -c "$W/aot_register.c" -o "$W/aot_register.o"
aarch64-none-elf-gcc -specs="$DEVKITPRO/libnx/switch.specs" -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE \
  -Wl,--wrap=socket -Wl,--wrap=threadCreate -o "$W/smapi_nx.elf" "$KIT/base.o" "$W/obj/"*.o "$W/aot_register.o" \
  -L"$DEVKITPRO/libnx/lib" -lnx -lm -lstdc++ -pthread
elf2nro "$W/smapi_nx.elf" "$W/smapi_nx.nro" --icon="$TURBO_ICON" --nacp="$KIT/smapi_nx.nacp" >/dev/null
# launcher mode marker: /switch/smapi-nx/jit selects the ARM64 JIT runtime mode (hybrid images need it, full images must not have it)
if [ -z "$TURBO_OUT" ]; then if [ "$TURBO_JIT" = 1 ]; then : > "$SD/jit"; else rm -f "$SD/jit"; fi; fi
if [ -n "$TURBO_OUT" ]; then
  cp "$W/smapi_nx.nro" "$TURBO_OUT"
else
  TURBO_OUT="$SD/smapi_nx.nro"
  if [ -f "$SD/smapi_nx.nro" ] && [ ! -f "$SD/smapi_nx.standard.nro" ]; then cp "$SD/smapi_nx.nro" "$SD/smapi_nx.standard.nro"; fi
  cp "$W/smapi_nx.nro" "$SD/smapi_nx.nro"
fi
echo "== done in $(( $(date +%s) - start )) s: $(ls "$W/obj" | wc -l) native modules, $(du -m "$TURBO_OUT" | cut -f1) MB -> $TURBO_OUT"
echo "   (standard launcher kept as smapi_nx.standard.nro; rebuild after adding or updating mods)"
