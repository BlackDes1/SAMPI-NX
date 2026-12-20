#!/bin/bash
# JIT-mode turbo without LLVM (mini codegen for AOT and JIT: same calling convention)
SD="${TURBO_SD:?set TURBO_SD to the console mirror folder}"
KIT="${TURBO_KIT:?set TURBO_KIT to the turbo kit folder}"
export TURBO_LLVM=0 TURBO_AOTMODE=hybrid TURBO_WORK=/root/turbo-jit-nollvm TURBO_OUT="$SD/smapi_nx.jitm.nro" TURBO_JOBS=${TURBO_JOBS:-3} TURBO_RESUME=${TURBO_RESUME:-0}
time bash "$KIT/build_turbo.sh" "$SD" 2>&1 | grep --line-buffered -v "^  ok "
echo TURBO-JITM-DONE
