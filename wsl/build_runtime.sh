#!/bin/bash
# SMAPI-NX: build the mono-nx runtime (mono interpreter + BCL + native libs) for libnx in RELEASE configuration.
# Based on mono-nx build_mono.sh (MIT, exelix11). Run as root in WSL Ubuntu after setup.sh.
set -ex
export CMAKE_POLICY_VERSION_MINIMUM=3.5
CONFIG=${CONFIG:-Release}
HERE=$(cd "$(dirname "$0")" && pwd)
export DEVKITPRO=/opt/devkitpro DEVKITA64=/opt/devkitpro/devkitA64
B=/opt/smapinx-build; mkdir -p $B; cd $B
[ -d mono-nx/.git ] || git clone --depth=1 https://github.com/exelix11/mono-nx.git
cd mono-nx
source ./env.sh
if [ ! -f "$ICU_NX_INSTALL_DIR/lib/libicudata.a" ]; then (cd icu && ./build_icu.sh); fi
[ -d dotnet_runtime/.git ] || git clone --depth=1 -b libnx https://github.com/exelix11/dotnet_runtime.git dotnet_runtime
(cd dotnet_runtime && git log -1 --format='runtime commit %H %cd')
cd dotnet_runtime
python3 "$HERE/patch_runtime.py"
export ROOTFS_DIR=$DEVKITPRO
./build.sh --subset ${SUBSET:-mono.runtime+mono.corelib+libs.native+libs.sfx} --cross -a arm64 --os libnx -c $CONFIG
ls artifacts/bin/mono/libnx.arm64.$CONFIG | head
ls artifacts/obj/mono/libnx.arm64.$CONFIG/out/lib
echo BUILD-DONE
