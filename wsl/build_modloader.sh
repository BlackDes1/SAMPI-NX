#!/bin/bash
# SMAPI-NX: build the Switch mod loader homebrew (native/modloader) in WSL. Fetches single-header deps once.
set -e
export DEVKITPRO=/opt/devkitpro DEVKITA64=/opt/devkitpro/devkitA64 PATH=/opt/devkitpro/tools/bin:$PATH
HERE=$(cd "$(dirname "$0")" && pwd)
SRC="$HERE/../native/modloader"
B=/opt/smapinx-build/modloader
mkdir -p $B/deps
[ -f $B/deps/json.hpp ] || curl -fsSL -o $B/deps/json.hpp https://raw.githubusercontent.com/nlohmann/json/v3.11.3/single_include/nlohmann/json.hpp
[ -f $B/deps/stb_image.h ] || curl -fsSL -o $B/deps/stb_image.h https://raw.githubusercontent.com/nothings/stb/master/stb_image.h
rm -rf $B/src; mkdir -p $B/src; cp -r "$SRC"/Makefile "$SRC"/source $B/src/
cp $B/deps/json.hpp $B/deps/stb_image.h $B/src/source/
cd $B/src && make -j8 2>&1 | grep -E "error|warning|built" | head -40
ls -la $B/src/stardew-mod-loader.nro
mkdir -p "$SRC/../../build/modloader" && cp $B/src/stardew-mod-loader.nro "$SRC/../../build/modloader/"
cp $B/deps/json.hpp $B/deps/stb_image.h "$SRC/../../build/modloader/" 2>/dev/null || true
echo BUILD-OK
