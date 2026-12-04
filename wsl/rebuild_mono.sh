#!/bin/bash
# Rebuild only the mono native runtime (Release) and re-gather. CoreLib is not rebuilt, so AOT images stay valid.
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
SUBSET=mono.runtime bash "$HERE/build_runtime.sh" 2>&1 | grep -E "patched|error|BUILD-DONE|Build succeeded|FAILED" | head -40; test ${PIPESTATUS[0]} -eq 0
bash "$HERE/gather_release.sh" ${SMAPINX_WINCACHE:?set SMAPINX_WINCACHE to %LOCALAPPDATA%/smapinx as a WSL path}/sdk-release "$HERE/../build/runtime-release/mono"
echo REBUILD-DONE
