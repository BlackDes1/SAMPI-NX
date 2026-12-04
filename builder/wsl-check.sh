#!/bin/bash
# prints what the turbo build needs and what is missing
ok=1
for t in /opt/devkitpro/devkitA64/bin/aarch64-none-elf-gcc /opt/devkitpro/tools/bin/elf2nro /opt/devkitpro/libnx/switch.specs; do
  [ -e "$t" ] || { echo "missing: $t"; ok=0; }
done
command -v python3 >/dev/null || { echo "missing: python3"; ok=0; }
echo "mem_mb=$(free -m | awk '/^Mem:/{print $2}') cpus=$(nproc)"
[ $ok = 1 ] && echo "##TOOLS-OK"
