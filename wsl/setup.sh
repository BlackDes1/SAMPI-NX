#!/bin/bash
# SMAPI-NX: WSL Ubuntu build environment for the mono-nx runtime (Release) and FAudio. Run as root.
set -x
export DEBIAN_FRONTEND=noninteractive
if [ -f /tmp/apt-done ]; then SKIPAPT=1; fi
[ -n "$SKIPAPT" ] || apt-get update
for p in cpio build-essential python3 curl wget git zip unzip lldb llvm liblldb-dev libunwind-dev gettext libicu-dev \
         liblttng-ust-dev libssl-dev libkrb5-dev ninja-build tzdata clang libclang-dev cmake pkg-config; do
  [ -n "$SKIPAPT" ] || apt-get install -y --no-install-recommends $p || echo "APT FAILED: $p"
done
ln -sf "$(find /usr/lib -name 'libclang.so*' -print -quit)" /usr/local/lib/libclang.so
touch /tmp/apt-done
cmake --version | head -1; clang --version | head -1

# devkitPro (Switch)
export DEVKITPRO=/opt/devkitpro
PAC=$(command -v dkp-pacman || echo /opt/devkitpro/pacman/bin/pacman)
echo "pacman: $PAC"
$PAC -Syu --noconfirm
$PAC -S --needed --noconfirm switch-dev
for p in switch-sdl2 switch-mesa switch-libdrm_nouveau switch-glad switch-zlib switch-lz4 switch-openal-soft switch-pkg-config switch-cmake dkp-toolchain-vars; do
  $PAC -S --needed --noconfirm $p || echo "PACMAN FAILED: $p"
done
/opt/devkitpro/devkitA64/bin/aarch64-none-elf-gcc --version | head -1
ls /opt/devkitpro
echo SETUP-DONE
