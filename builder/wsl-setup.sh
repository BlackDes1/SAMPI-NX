#!/bin/bash
# SMAPI-NX builder: installs the Switch toolchain in WSL Ubuntu (run as root). Downloads from Ubuntu's and
# devkitPro's official package servers. Safe to run again.
set -e
export DEBIAN_FRONTEND=noninteractive
echo "##STEP Ubuntu packages"
apt-get update -q
apt-get install -y -q --no-install-recommends wget ca-certificates python3 xz-utils gnupg apt-transport-https zlib1g
echo "##STEP devkitPro pacman"
if ! command -v dkp-pacman >/dev/null && [ ! -x /opt/devkitpro/pacman/bin/pacman ]; then
  mkdir -p /usr/share/keyring
  [ -f /usr/share/keyring/devkitpro-pub.gpg ] || wget -q -O /usr/share/keyring/devkitpro-pub.gpg https://apt.devkitpro.org/devkitpro-pub.gpg
  echo "deb [signed-by=/usr/share/keyring/devkitpro-pub.gpg] https://apt.devkitpro.org stable main" > /etc/apt/sources.list.d/devkitpro.list
  apt-get update -q
  apt-get install -y -q devkitpro-pacman
fi
# pacman needs /etc/mtab (missing on some WSL images)
[ -e /etc/mtab ] || ln -sf /proc/self/mounts /etc/mtab
PAC=$(command -v dkp-pacman || echo /opt/devkitpro/pacman/bin/pacman)
echo "##STEP devkitA64 + libnx (switch-dev)"
$PAC -Sy --noconfirm
$PAC -S --needed --noconfirm switch-dev
/opt/devkitpro/devkitA64/bin/aarch64-none-elf-gcc --version | head -1
test -f /opt/devkitpro/libnx/switch.specs
test -x /opt/devkitpro/tools/bin/elf2nro
echo "##TOOLS-OK"
