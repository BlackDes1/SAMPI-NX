#!/bin/bash
# SMAPI-NX: turbo for JIT mode (--aot=hybrid images), separate work dir; output smapi_nx.jit.nro in the mirror
SD="${TURBO_SD:?set TURBO_SD to the console mirror folder}"
export TURBO_AOTMODE=hybrid TURBO_WORK=/root/turbo-jit TURBO_OUT="$SD/smapi_nx.jit.nro"
sed -i 's#TURBO_WORK=/root/turbo-llvm#TURBO_WORK=${TURBO_WORK:-/root/turbo-llvm}#' turbo_llvm.sh
bash turbo_llvm.sh
