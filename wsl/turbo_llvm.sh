#!/bin/bash
# SMAPI-NX: turbo build of the console mirror with LLVM code generation (experiment).
SD="${SMAPINX_REPO:-$(cd "$(dirname "$0")/.." && pwd)}/test/switch-mirror/smapi-nx"
KIT="${SMAPINX_REPO:-$(cd "$(dirname "$0")/.." && pwd)}/build/turbo-kit"
[ -f "$SD/smapi_nx.nro" ] && [ ! -f "$SD/smapi_nx.nollvm.nro" ] && cp "$SD/smapi_nx.nro" "$SD/smapi_nx.nollvm.nro"
X=/opt/smapinx-build/mono-nx/dotnet_runtime/artifacts/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64
[ -x "$X/llc" ] || X="$KIT/bin"   # WSL rebuilt without /opt/smapinx-build: LLVM tools are in the kit (backup_wsl_state.sh)
# resume cache lost (new WSL): restore compiled objects from the Windows-side backup
B="$(dirname "$SD")/../../build/wsl-backup/turbo-llvm"
[ ! -d /root/turbo-llvm/obj ] && [ -d "$B/obj" ] && mkdir -p /root/turbo-llvm && cp -r "$B/obj" /root/turbo-llvm/
export SMAPINX_LLVM_PIC=1 TURBO_LLVM=1 TURBO_LLVM_DIR="$X"
export TURBO_JOBS=${TURBO_JOBS:-3} TURBO_WORK=/root/turbo-llvm TURBO_RESUME=${TURBO_RESUME:-0}
free -g | head -2
time bash "$KIT/build_turbo.sh" "$SD" 2>&1 | grep --line-buffered -v "^  ok "
grep -l "error\|Assertion\|Abort" /root/turbo-llvm/log/*.log 2>/dev/null | head
echo TURBO-LLVM-DONE
