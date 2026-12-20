#!/bin/bash
# Shareable standard launcher: current kit (base.o + compiler), .NET framework AOT with LLVM, no game code,
# interpreter mode -> build/standard/smapi_nx.nro
N="${SMAPINX_REPO:-$(cd "$(dirname "$0")/.." && pwd)}"
SD="$N/test/switch-mirror/smapi-nx"; KIT="$N/build/turbo-kit"
mkdir -p "$N/build/standard"
TURBO_SET=framework TURBO_LLVM=1 TURBO_JIT=0 TURBO_RESUME=0 TURBO_WORK=/root/std-fw TURBO_OUT="$N/build/standard/smapi_nx.nro" TURBO_JOBS=3 bash "$KIT/build_turbo.sh" "$SD" 2>&1 | grep -v "^  ok "
ls -la "$N/build/standard/"
