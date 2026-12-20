#!/bin/bash
# JIT-mode turbo: LLVM objects for framework assemblies (from /root/turbo-jit), mini objects for game/MonoGame/mods
SD="${TURBO_SD:?set TURBO_SD to the console mirror folder}"
KIT="${TURBO_KIT:?set TURBO_KIT to the turbo kit folder}"
W=/root/turbo-jit-mix3; rm -rf $W; mkdir -p $W; cp -r /root/turbo-jit-nollvm/obj $W/obj
n=0
for o in /root/turbo-jit/obj/*-llvm.o; do b=$(basename "$o" -llvm.o); case "$b" in System*|MonoGame.Framework|xTile|Netcode|StardewValley.GameData|StardewModdingAPI|Microsoft.Win32*|Microsoft.CSharp|Microsoft.VisualBasic*) cp /root/turbo-jit/obj/$b.o /root/turbo-jit/obj/$b-llvm.o $W/obj/; n=$((n+1));; esac; done
echo "framework modules with LLVM: $n"
export TURBO_LLVM=0 TURBO_AOTMODE=hybrid TURBO_WORK=$W TURBO_OUT="$SD/smapi_nx.jitx3.nro" TURBO_JOBS=3 TURBO_RESUME=1
bash "$KIT/build_turbo.sh" "$SD" 2>&1 | grep -v "^  ok " | tail -3
echo TURBO-JITX-DONE
