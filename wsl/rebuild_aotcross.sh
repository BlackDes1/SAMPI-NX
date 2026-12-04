#!/bin/bash
# Rebuild only the AOT cross compiler after patch_runtime.py changed aot-compiler.c.
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
export CMAKE_POLICY_VERSION_MINIMUM=3.5 DEVKITPRO=/opt/devkitpro DEVKITA64=/opt/devkitpro/devkitA64
cd /opt/smapinx-build/mono-nx && source ./env.sh && cd dotnet_runtime
python3 "$HERE/patch_runtime.py"
./build.sh -s mono -c Release /p:AotHostArchitecture=x64 /p:AotHostOS=linux /p:MonoCrossAOTTargetOS=libnx /p:SkipMonoCrossJitConfigure=true /p:BuildMonoAOTCrossCompilerOnly=true /p:BuildMonoAOTCrossCompiler=true 2>&1 | grep -E "error|Build succeeded|Build FAILED" | head -20
ls -la artifacts/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64/mono-aot-cross
echo AOTCROSS-REBUILD-DONE
