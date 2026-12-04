#!/bin/bash
# SMAPI-NX: copy WSL-only build state to the Windows disk (local backup, never distribute: contains AOT code of game files).
set -u
N="${SMAPINX_REPO:-$(cd "$(dirname "$0")/.." && pwd)}"
X=/opt/smapinx-build/mono-nx/dotnet_runtime/artifacts/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64
K="$N/build/turbo-kit/bin"
B="$N/build/wsl-backup"; mkdir -p "$B"
echo "== LLVM cross compiler -> turbo kit"
[ -f "$K/mono-aot-cross" ] && [ ! -f "$K/mono-aot-cross.kit-old" ] && mv "$K/mono-aot-cross" "$K/mono-aot-cross.kit-old"
for f in mono-aot-cross mono-aot-cross.nollvm opt llc libc++.so.1 libc++abi.so.1; do cp -f "$X/$f" "$K/"; done
ls -la "$K"
echo "== turbo-llvm work dir (compiled objects, resume cache)"
mkdir -p "$B/turbo-llvm"
cp -rf /root/turbo-llvm/obj /root/turbo-llvm/log "$B/turbo-llvm/"
du -sh "$B/turbo-llvm"
echo "== /opt/smapinx-build (patched mono-nx source + builds) as tar"
tar -C /opt -cf "$B/opt-smapinx-build.tar" smapinx-build
ls -la "$B/opt-smapinx-build.tar"
echo "== devkitPro packages in WSL"
(dpkg -l 2>/dev/null | grep -i devkit; ls /opt/devkitpro; cat /opt/devkitpro/libnx/include/switch.h 2>/dev/null | head -0; dkp-pacman -Q 2>/dev/null) > "$B/wsl-toolchain.txt"
uname -a >> "$B/wsl-toolchain.txt"; cat /etc/os-release | head -2 >> "$B/wsl-toolchain.txt"
echo BACKUP-DONE
