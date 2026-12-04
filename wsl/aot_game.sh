#!/bin/bash
# SMAPI-NX: AOT-compile managed libraries for mixed mode (from the local test deployment).
#  - shareable set "aot-fw": CoreLib + .NET framework libraries + SMAPI-NX's own libraries (Harmony, Cecil, MonoMod,
#    Newtonsoft.Json, SMAPI toolkit) -> %LOCALAPPDATA%/smapinx/aot-fw (goes into the package)
#  - local set "aot": all of the above + the game's DLLs + SMAPI (references the game) -> %LOCALAPPDATA%/smapinx/aot
#    (derived from game files: never distributed)
# Calls go through the GOT (no-direct-calls) so methods patched at runtime (Harmony) can be redirected.
# Usage: aot_game.sh [all|fw|game|mods]   (default all)
HERE=$(cd "$(dirname "$0")" && pwd)
G="$HERE/../test/ryujinx-data/sdcard/switch/smapi-nx/game"
X=/opt/smapinx-build/aot/extra; mkdir -p $X
cp "$G"/*.dll "$G"/smapi-internal/*.dll $X/
# identity alias of MonoGame for assemblies built against XNA (Netcode); compile-time reference only
[ -f "$HERE/../build/aot-alias/Microsoft.Xna.Framework.dll" ] && cp "$HERE/../build/aot-alias/Microsoft.Xna.Framework.dll" $X/
cd "$HERE"
FW_LIBS="System.Text.Json System.Text.Encodings.Web System.Threading.Tasks.Parallel System.Threading System.Linq System.Private.Xml System.Private.Xml.Linq System.Collections System.Collections.Concurrent System.Text.RegularExpressions System.Linq.Expressions System.ObjectModel System.ComponentModel.TypeConverter System.ComponentModel.Primitives System.Memory System.Reflection.Metadata System.Collections.Immutable System.Private.Uri System.Runtime.Serialization.Primitives System.Console"
OWN_LIBS="0Harmony Mono.Cecil Mono.Cecil.Rocks MonoMod.Utils MonoMod.Core MonoMod.Backports MonoMod.ILHelpers Newtonsoft.Json Pintail SMAPI.Toolkit SMAPI.Toolkit.CoreInterfaces"
GAME_LIBS="Stardew Valley|StardewValley.GameData|xTile|Netcode|MonoGame.Framework|StardewModdingAPI|TMXTile"
what=${1:-all}
if [ "$what" = all ] || [ "$what" = fw ]; then
  AOT_NOEXPORT=1 AOT_OPTS=no-direct-calls bash aot_compile.sh $FW_LIBS $OWN_LIBS
fi
if [ "$what" = all ] || [ "$what" = game ]; then
  IFS='|' read -ra GL <<< "$GAME_LIBS"
  AOT_NOEXPORT=1 AOT_OPTS=no-direct-calls bash aot_compile.sh "${GL[@]}"
fi
# mods (local only): the mod DLLs of the test deployment; for assemblies SMAPI rewrote, the rewritten copy it saved
# (SD:/switch/smapi-nx/home/smapi-nx-aot, with its own MVID). Names already compiled above are skipped.
M=/opt/smapinx-build/aot/mods; LIST=/opt/smapinx-build/aot/mods.list
if [ "$what" = all ] || [ "$what" = mods ]; then
  rm -rf $M; mkdir -p $M; : > $LIST
  find "$G/Mods" -name '*.dll' -print0 | while IFS= read -r -d '' f; do cp -n "$f" $M/; done
  [ -d "$G/../home/smapi-nx-aot" ] && cp -f "$G/../home/smapi-nx-aot/"*.dll $M/ 2>/dev/null
  names=()
  for f in $M/*.dll; do
    n=$(basename "$f" .dll)
    case " $FW_LIBS $OWN_LIBS StardewModdingAPI TMXTile 0Harmony " in *" $n "*) continue;; esac
    names+=("$n"); echo "${n// /_}" >> $LIST
  done
  AOT_PATH_ADD=$M AOT_NOEXPORT=1 AOT_OPTS=no-direct-calls bash aot_compile.sh "${names[@]}" | grep -v "^Linking\|^==" 
fi
GAME_OBJS="Stardew_Valley StardewValley.GameData xTile Netcode MonoGame.Framework StardewModdingAPI TMXTile $(cat $LIST 2>/dev/null | tr '\n' ' ')"
AOT_WIN=${SMAPINX_WINCACHE:?set SMAPINX_WINCACHE to %LOCALAPPDATA%/smapinx as a WSL path}/aot-fw AOT_EXCLUDE="$GAME_OBJS" bash aot_compile.sh | tail -40
bash aot_compile.sh | tail -3
echo GAME-AOT-DONE
