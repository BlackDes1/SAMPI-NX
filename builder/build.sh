#!/usr/bin/env bash
# SMAPI-NX command-line builder for macOS and Linux (bash counterpart to Build-Core.ps1).
# Builds a SMAPI-NX installation for the Switch from your OWN copy of Stardew Valley.
# Contains no game files: DLLs and Content are read from your installation.
#
# Usage:
#   builder/build.sh --game "<Stardew Valley folder or .app>" --target "<SD root or folder>" [--mods "<Mods folder>"]
#                    [--savecode "<path to savecode binary>"] [--no-container] [--docker <docker|podman>]
#                    [--image <tag>] [--llvm 0|1] [--jobs N] [--icon <icon.jpg>]
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
ROOT=$(cd "$HERE/.." && pwd)
PAYLOAD="$ROOT/payload/SD/switch/smapi-nx"
KIT="$ROOT/turbo-kit"
[ -d "$KIT" ] || KIT="$ROOT/turbo"

GAME=""
TARGET=""
MODS=""
SAVECODE=""
USE_CONTAINER=1
DOCKER_CMD="docker"
IMAGE="smapi-nx-turbo:local"
LLVM=""
JOBS=""
ICON=""

usage() {
  sed -n '2,10p' "$0" | sed 's/^# \{0,1\}//'
  exit "${1:-0}"
}

while [ $# -gt 0 ]; do
  case "$1" in
    --game) GAME="$2"; shift 2 ;;
    --target) TARGET="$2"; shift 2 ;;
    --mods) MODS="$2"; shift 2 ;;
    --savecode) SAVECODE="$2"; shift 2 ;;
    --no-container) USE_CONTAINER=0; shift ;;
    --docker) DOCKER_CMD="$2"; shift 2 ;;
    --image) IMAGE="$2"; shift 2 ;;
    --llvm) LLVM="$2"; shift 2 ;;
    --jobs) JOBS="$2"; shift 2 ;;
    --icon) ICON="$2"; shift 2 ;;
    -h|--help) usage 0 ;;
    *) echo "Unknown option: $1" >&2; usage 1 ;;
  esac
done

fail() { echo "##ERROR $*" >&2; exit 1; }
step() { echo "##STEP $*"; }

[ -n "$GAME" ] || fail "Missing --game <Stardew Valley folder or .app>"
[ -n "$TARGET" ] || fail "Missing --target <SD root or output folder>"
[ -d "$TARGET" ] || fail "Target folder not found: $TARGET"
[ -f "$PAYLOAD/smapi_nx.nro" ] || fail "Builder payload incomplete (missing $PAYLOAD/smapi_nx.nro)."

GAME=$(cd "$GAME" && pwd)
TARGET=$(cd "$TARGET" && pwd)

# Resolve game DLL directory and Content directory (supports Windows/Linux flat layout and macOS app bundle layout)
if [ -f "$GAME/Stardew Valley.dll" ]; then
  GAME_DLLS="$GAME"
  GAME_CONTENT="$GAME/Content"
elif [ -f "$GAME/Contents/MacOS/Stardew Valley.dll" ]; then
  GAME_DLLS="$GAME/Contents/MacOS"
  GAME_CONTENT="$GAME/Contents/Resources/Content"
else
  fail "Could not find 'Stardew Valley.dll' in '$GAME' (or '$GAME/Contents/MacOS')."
fi
[ -d "$GAME_CONTENT" ] || fail "Game Content folder not found: $GAME_CONTENT"

if [ -n "$MODS" ]; then
  [ -d "$MODS" ] || fail "Mods folder not found: $MODS"
  MODS=$(cd "$MODS" && pwd)
fi

if [ -n "$ICON" ]; then
  [ -f "$ICON" ] || fail "Icon file not found: $ICON"
  ICON=$(cd "$(dirname "$ICON")" && pwd)/$(basename "$ICON")
fi

# Locate savecode binary if not explicitly given
if [ -z "$SAVECODE" ]; then
  UNAME_S=$(uname -s)
  for cand in \
    "$ROOT/savecode/savecode" \
    $( [ "$UNAME_S" = "Darwin" ] && echo "$ROOT/savecode/osx-x64/savecode" || echo "$ROOT/savecode/linux-x64/savecode" ); do
    if [ -x "$cand" ]; then SAVECODE="$cand"; break; fi
  done
fi

echo "Game DLLs: $GAME_DLLS"
echo "Content:   $GAME_CONTENT"
echo "Target:    $TARGET/switch/smapi-nx"

A="$TARGET/switch/smapi-nx"
G="$A/game"

step "1/4 SMAPI-NX"
mkdir -p "$A" "$A/home/.config" "$A/home/.local/share" "$TARGET/tmp"
cp -R "$PAYLOAD"/. "$A/"
rm -f "$A/smapi_nx.standard.nro"

step "2/4 Game files"
mkdir -p "$G" "$G/Content" "$G/Mods"
python3 - "$GAME_DLLS" "$PAYLOAD/game" "$A/mono/framework_net9.0" "$A/mono/lib_net9.0" "$G" <<'PY'
import os, shutil, struct, sys
src, payload_game, fw, lib, dst = sys.argv[1:6]
skip = set()
for d in (payload_game, fw, lib):
    if os.path.isdir(d):
        skip.update(f.lower() for f in os.listdir(d) if f.lower().endswith(".dll"))

def is_managed_dll(path):
    try:
        with open(path, "rb") as f:
            data = f.read(4096)
        if len(data) < 0x40 or data[:2] != b"MZ":
            return False
        pe_off = struct.unpack_from("<I", data, 0x3C)[0]
        if pe_off + 24 > len(data) or data[pe_off:pe_off+4] != b"PE\0\0":
            return False
        opt_off = pe_off + 24
        magic = struct.unpack_from("<H", data, opt_off)[0]
        # DataDirectory[14] is CLR Runtime Header
        clr_off = opt_off + (112 if magic == 0x20B else 96) + 14 * 8
        if clr_off + 8 > len(data):
            return False
        rva, size = struct.unpack_from("<II", data, clr_off)
        return rva != 0 and size != 0
    except OSError:
        return False

count = 0
for name in sorted(os.listdir(src)):
    if not name.lower().endswith(".dll") or name.lower() in skip:
        continue
    full = os.path.join(src, name)
    if os.path.isfile(full) and is_managed_dll(full):
        shutil.copy2(full, os.path.join(dst, name))
        count += 1
print(f"  {count} DLLs")
PY
cp -f "$GAME_DLLS/Stardew Valley.deps.json" "$G/"
cp -f "$GAME_DLLS/Stardew Valley.deps.json" "$G/StardewModdingAPI.deps.json"
echo "  Content (~600 MB) ..."
cp -R "$GAME_CONTENT"/. "$G/Content/"

step "3/4 Mods"
if [ -n "$MODS" ]; then
  python3 - "$MODS" "$G/Mods" <<'PY'
import os, shutil, sys
src, dst = sys.argv[1:3]
skip_dirs = {"ConsoleCommands", "SaveBackup"}
for root, dirs, files in os.walk(src):
    if root == src:
        dirs[:] = [d for d in dirs if d not in skip_dirs]
    rel = os.path.relpath(root, src)
    target_dir = dst if rel == "." else os.path.join(dst, rel)
    os.makedirs(target_dir, exist_ok=True)
    for name in files:
        if name.lower().endswith(".zip"):
            continue
        shutil.copy2(os.path.join(root, name), os.path.join(target_dir, name))
count = sum(1 for e in os.scandir(dst) if e.is_dir())
print(f"  {count} mod folders")
PY
else
  echo "  (none)"
fi

if [ -n "$SAVECODE" ] && [ -x "$SAVECODE" ]; then
  echo "  Save code ..."
  "$SAVECODE" "$G" "$G/Mods" "$A/home/smapi-nx-aot" || echo "  Save code: not complete, the console makes the rest (loading and saving are slower)"
else
  echo "  Save code: skipped (no savecode binary found; publish tools/savecode with -r osx-x64 or -r linux-x64, or let the console generate it)"
fi

step "4/4 Turbo"
if [ "$USE_CONTAINER" = 1 ]; then
  command -v "$DOCKER_CMD" >/dev/null || fail "$DOCKER_CMD not found (install Docker/Colima/Podman or pass --no-container on Linux with glibc >= 2.43 and devkitPro)."
  if ! "$DOCKER_CMD" image inspect "$IMAGE" >/dev/null 2>&1; then
    echo "  Building turbo container image '$IMAGE' (from builder/Dockerfile.turbo) ..."
    "$DOCKER_CMD" build --platform linux/amd64 -t "$IMAGE" -f "$HERE/Dockerfile.turbo" "$HERE"
  fi
  ENV_ARGS=(-e TURBO_JIT=1)
  [ -n "$LLVM" ] && ENV_ARGS+=(-e "TURBO_LLVM=$LLVM")
  [ -n "$JOBS" ] && ENV_ARGS+=(-e "TURBO_JOBS=$JOBS")
  MOUNT_ARGS=(-v "$A:/sd" -v "$KIT:/kit:ro")
  if [ -n "$ICON" ]; then
    MOUNT_ARGS+=(-v "$ICON:/icon.jpg:ro")
    ENV_ARGS+=(-e TURBO_ICON=/icon.jpg)
  fi
  if ! "$DOCKER_CMD" run --rm --platform linux/amd64 "${MOUNT_ARGS[@]}" "${ENV_ARGS[@]}" "$IMAGE" bash /kit/build_turbo.sh /sd; then
    rm -f "$A/smapi_nx.nro" "$A/jit"
    fail "Turbo build failed (see the log above)."
  fi
else
  export TURBO_JIT=1
  [ -n "$LLVM" ] && export TURBO_LLVM="$LLVM"
  [ -n "$JOBS" ] && export TURBO_JOBS="$JOBS"
  [ -n "$ICON" ] && export TURBO_ICON="$ICON"
  if ! bash "$KIT/build_turbo.sh" "$A"; then
    rm -f "$A/smapi_nx.nro" "$A/jit"
    fail "Turbo build failed (see the log above)."
  fi
fi

echo ""
echo "Done: $A"
echo 'On the Switch: hold R while starting any game, then pick "smapi_nx" in the Homebrew Menu.'
