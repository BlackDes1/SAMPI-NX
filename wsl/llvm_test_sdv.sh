#!/bin/bash
# SMAPI-NX: try the LLVM AOT cross compiler on one assembly. Usage: llvm_test.sh <assembly name without .dll>
set -x
X=/opt/smapinx-build/mono-nx/dotnet_runtime/artifacts/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64
SD="${SMAPINX_REPO:-$(cd "$(dirname "$0")/.." && pwd)}/test/switch-mirror/smapi-nx"
export DEVKITPRO=/opt/devkitpro PATH=/opt/devkitpro/devkitA64/bin:$PATH
W=/tmp/llvmtest; rm -rf $W; mkdir -p $W/ref $W/obj $W/tmp
cp "$SD/game/"*.dll "$SD/game/smapi-internal/"*.dll $W/ref/
python3 "$SD/../../../build/turbo-kit/xna_alias.py" "$SD/game/MonoGame.Framework.dll" "$W/ref/Microsoft.Xna.Framework.dll" >/dev/null
export MONO_PATH="$SD/mono/lib_net9.0:$SD/mono/framework_net9.0:$W/ref"
N="Stardew Valley"
F="$W/ref/$N.dll"; [ -f "$F" ] || F="$SD/mono/framework_net9.0/$N.dll"
/usr/bin/time -f "maxrss %M KB, %e s" $X/mono-aot-cross --aot=full,interp,static,llvm,llvm-path=$X,no-direct-calls,tool-prefix=aarch64-none-elf-,outfile=$W/obj/x.o,llvm-outfile=$W/obj/x-llvm.o,temp-path=$W/tmp "$F" 2>&1 | tail -25
ls -la $W/obj
aarch64-none-elf-nm $W/obj/*.o 2>/dev/null | grep -c " T " 
echo LLVMTEST-DONE
