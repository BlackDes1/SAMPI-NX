#!/bin/bash
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
S=${SMAPINX_LOCAL:?set SMAPINX_LOCAL to %LOCALAPPDATA%/smapinx as a WSL path}
[ -d $S/sdk-release.pre-jit ] || cp -r $S/sdk-release $S/sdk-release.pre-jit
cd /opt/smapinx-build/mono-nx/dotnet_runtime
python3 "$HERE/patch_jit.py" .
bash "$HERE/rebuild_mono.sh"
echo JIT-BUILD-DONE
