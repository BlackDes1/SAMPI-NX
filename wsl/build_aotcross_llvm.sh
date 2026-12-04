#!/bin/bash
# SMAPI-NX: build the AOT cross compiler with LLVM (MonoAOTEnableLLVM: LLVM from the
# runtime.linux-x64.Microsoft.NETCore.Runtime.Mono.LLVM.Sdk/Tools packages; opt/llc are bundled next to it).
# The non-LLVM compiler is kept as mono-aot-cross.nollvm.
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
export CMAKE_POLICY_VERSION_MINIMUM=3.5 DEVKITPRO=/opt/devkitpro DEVKITA64=/opt/devkitpro/devkitA64
cd /opt/smapinx-build/mono-nx && source ./env.sh && cd dotnet_runtime
X=artifacts/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64
[ -f $X/mono-aot-cross ] && [ ! -f $X/mono-aot-cross.nollvm ] && cp $X/mono-aot-cross $X/mono-aot-cross.nollvm
python3 "$HERE/patch_runtime.py" | grep -v "already patched" || true
./build.sh -s mono -c Release /p:AotHostArchitecture=x64 /p:AotHostOS=linux /p:MonoCrossAOTTargetOS=libnx /p:SkipMonoCrossJitConfigure=true /p:BuildMonoAOTCrossCompilerOnly=true /p:BuildMonoAOTCrossCompiler=true /p:MonoAOTEnableLLVM=true 2>&1 | tail -40
ls -la $X
$X/mono-aot-cross --version 2>&1 | head -5
echo LLVMCROSS-DONE
