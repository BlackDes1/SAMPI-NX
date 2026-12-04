#!/bin/bash
# SMAPI-NX: copy the Release runtime build into a Windows-side SDK folder (same layout as the mono-nx SDK zip) and the
# SD card runtime folder. Usage: gather_release.sh <windows sdk dir as /mnt/c/...> <sd mono dir>
set -e
C=Release
R=/opt/smapinx-build/mono-nx/dotnet_runtime
I=/opt/smapinx-build/mono-nx/icu/libnx
OUT=$1; SDOUT=$2
rm -rf "$OUT"; mkdir -p "$OUT"
cp -a $I "$OUT/icu-libnx"
D=$OUT/dotnet_runtime/artifacts
mkdir -p $D/bin/mono/libnx.arm64.$C/include $D/bin/native/net9.0-libnx-$C-arm64 $D/obj/mono/libnx.arm64.$C/out/lib $D/obj/mono/libnx.arm64.$C/_deps/fetchzlibng-build
cp -a $R/artifacts/bin/mono/libnx.arm64.$C/include/mono-2.0 $D/bin/mono/libnx.arm64.$C/include/
cp $R/artifacts/bin/native/net9.0-libnx-$C-arm64/*.a $D/bin/native/net9.0-libnx-$C-arm64/
cp $R/artifacts/obj/mono/libnx.arm64.$C/out/lib/*.a $D/obj/mono/libnx.arm64.$C/out/lib/
cp $R/artifacts/obj/mono/libnx.arm64.$C/_deps/fetchzlibng-build/*.a $D/obj/mono/libnx.arm64.$C/_deps/fetchzlibng-build/
# SD card runtime files
rm -rf "$SDOUT"; mkdir -p "$SDOUT/etc" "$SDOUT/lib_net9.0" "$SDOUT/framework_net9.0"
cp $I/share/icu/77.1/icudt77l.dat "$SDOUT/etc/"
cp $R/artifacts/bin/mono/libnx.arm64.$C/*.dll "$SDOUT/lib_net9.0/"
cp $R/artifacts/bin/runtime/net9.0-libnx-$C-arm64/*.dll "$SDOUT/framework_net9.0/"
(cd $R && git log -1 --format='runtime commit %H' ) > "$OUT/VERSION.txt"
du -sh "$OUT" "$SDOUT"; ls "$SDOUT/lib_net9.0" | wc -l; ls "$SDOUT/framework_net9.0" | wc -l
