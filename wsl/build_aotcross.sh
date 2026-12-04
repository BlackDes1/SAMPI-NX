#!/bin/bash
# SMAPI-NX: build mono's AOT cross compiler (linux-x64 host -> libnx arm64 target) in Release, from the same
# dotnet_runtime tree as build_runtime.sh. Steps follow mono-nx build_mono.sh.
set -ex
export CMAKE_POLICY_VERSION_MINIMUM=3.5
export DEVKITPRO=/opt/devkitpro DEVKITA64=/opt/devkitpro/devkitA64
cd /opt/smapinx-build/mono-nx
source ./env.sh
cd dotnet_runtime
export ROOTFS_DIR=$DEVKITPRO
./build.sh -s mono.aotcross /p:MonoGenerateOffsetsOSGroups=libnx -c Release
export ROOTFS_DIR=
./build.sh -s mono -c Release /p:AotHostArchitecture=x64 /p:AotHostOS=linux /p:MonoCrossAOTTargetOS=libnx /p:SkipMonoCrossJitConfigure=true /p:BuildMonoAOTCrossCompilerOnly=true /p:BuildMonoAOTCrossCompiler=true
ls -la artifacts/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64/ || find artifacts -name "mono-aot-cross" | head
echo AOTCROSS-DONE
