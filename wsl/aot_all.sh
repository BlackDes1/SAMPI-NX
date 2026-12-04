#!/bin/bash
# SMAPI-NX: (re)compile every AOT module: CoreLib (with enough trampolines for the whole process), then aot_game.sh.
HERE=$(cd "$(dirname "$0")" && pwd); cd "$HERE"
AOT_NOEXPORT=1 AOT_OPTS=ntrampolines=65536,nrgctx-trampolines=65536,nimt-trampolines=8192,ngsharedvt-trampolines=16384,nftnptr-arg-trampolines=65536,nunbox-arbitrary-trampolines=8192 bash aot_compile.sh System.Private.CoreLib
bash aot_game.sh all
