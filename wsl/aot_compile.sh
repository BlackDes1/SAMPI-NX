#!/bin/bash
# SMAPI-NX: AOT-compile framework/library assemblies to static objects for mixed mode (interpreter + AOT).
# Usage: aot_compile.sh <dll>...   (names are looked up in the runtime build). Output: /opt/smapinx-build/aot/*.o
set -e
export DEVKITPRO=/opt/devkitpro
R=/opt/smapinx-build/mono-nx/dotnet_runtime
AOT=$R/artifacts/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64/mono-aot-cross
LIB=$R/artifacts/bin/mono/libnx.arm64.Release
FW=$R/artifacts/bin/runtime/net9.0-libnx-Release-arm64
EXTRA=${EXTRA_DIR:-/opt/smapinx-build/aot/extra}
O=/opt/smapinx-build/aot; mkdir -p $O $EXTRA
export PATH=$DEVKITPRO/devkitA64/bin:$PATH
export MONO_PATH=$LIB:$FW:$EXTRA${AOT_PATH_ADD:+:$AOT_PATH_ADD}
for name in "$@"; do
  f=$(ls "$LIB/$name.dll" "$FW/$name.dll" "$EXTRA/$name.dll" ${AOT_PATH_ADD:+"$AOT_PATH_ADD/$name.dll"} 2>/dev/null | head -1)
  [ -n "$f" ] || { echo "MISSING $name"; continue; }
  echo "== $name ($f)"
  start=$(date +%s)
  n2=${name// /_}
  mkdir -p "$O/tmp-$n2"
  $AOT $AOT_FLAGS --aot=full,interp,static,${AOT_OPTS:+$AOT_OPTS,}tool-prefix=aarch64-none-elf-,outfile=$O/$n2.o,temp-path=$O/tmp-$n2 "$f" > $O/$n2.log 2>&1 || { echo "FAILED $name"; tail -20 $O/$n2.log; continue; }
  echo "ok $name: $(du -h $O/$n2.o | cut -f1) in $(( $(date +%s) - start )) s"
  grep -i "Linking symbol" $O/$n2.log | head -3
done
echo AOT-DONE

[ -n "$AOT_NOEXPORT" ] && exit 0
# Export to the Windows launcher build: objects + registration header (all modules compiled so far).
WIN=${AOT_WIN:-${SMAPINX_WINCACHE:?set SMAPINX_WINCACHE to %LOCALAPPDATA%/smapinx as a WSL path}/aot}
mkdir -p $WIN
rm -f $WIN/*.o
: > $WIN/aot_modules.h
for o in $O/*.o; do
  case " ${AOT_EXCLUDE:-} " in *" $(basename $o .o) "*) continue;; esac
  n=$(basename $o .o)
  sym=$(grep -o "mono_aot_module_[A-Za-z0-9_]*_info" $O/$n.log | head -1)
  [ -n "$sym" ] || continue
  /opt/devkitpro/devkitA64/bin/aarch64-none-elf-strip --strip-debug -o $WIN/$n.o $o
  echo "AOT_MODULE($sym)" >> $WIN/aot_modules.h
done
# registration code (main.c calls smapinx_aot_register)
bash "$(dirname "$0")/gen_aot_register.sh" /tmp/aot_register.c $WIN/*.o
/opt/devkitpro/devkitA64/bin/aarch64-none-elf-gcc -O2 -march=armv8-a+crc+crypto -fPIE -c /tmp/aot_register.c -o $WIN/aot_register.o
cat $WIN/aot_modules.h | wc -l; du -sh $WIN
