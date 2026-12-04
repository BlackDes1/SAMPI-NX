#!/bin/bash
# Shareable standard launcher: kit base.o + .NET framework AOT (LLVM) only, no game code -> build/standard/smapi_nx.nro
N="${SMAPINX_REPO:-$(cd "$(dirname "$0")/.." && pwd)}"
SD="$N/test/switch-mirror/smapi-nx"; KIT="$N/build/turbo-kit"
W=/root/std-fw; rm -rf $W; mkdir -p $W/obj "$N/build/standard"
# reuse the framework objects of the last full LLVM build (same runtime and compiler)
for f in /root/turbo-llvm/obj/System.*.o; do case "$(basename $f)" in System.Data.HashFunction*|System.Net.Http.Formatting*) ;; *) cp "$f" $W/obj/;; esac; done
ls $W/obj | wc -l
TURBO_SET=framework TURBO_RESUME=1 TURBO_WORK=$W TURBO_OUT="$N/build/standard/smapi_nx.nro" TURBO_JOBS=3 bash "$KIT/build_turbo.sh" "$SD" 2>&1 | grep -v "^  ok "
ls $W/obj | tr '\n' ' '
