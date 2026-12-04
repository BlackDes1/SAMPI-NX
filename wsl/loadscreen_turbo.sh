#!/bin/bash
# Recompile StardewModdingAPI and everything referencing it (mods), then relink the LLVM turbo launcher.
SD="${SMAPINX_REPO:-$(cd "$(dirname "$0")/.." && pwd)}/test/switch-mirror/smapi-nx"
O=/root/turbo-llvm/obj
rm -f $O/StardewModdingAPI.o
n=0
while IFS= read -r -d '' f; do b=$(basename "$f" .dll); b=${b// /_}; [ -f "$O/$b.o" ] && rm -f "$O/$b.o" && n=$((n+1)); done < <(find "$SD/game/Mods" "$SD/home/smapi-nx-aot" -name '*.dll' -print0 2>/dev/null)
echo "removed $n mod objects"
TURBO_RESUME=1 bash turbo_llvm.sh
