"""nxpack CLI.

  python -m nxpack build --game <romfs dir> --mods <Mods dir> --out <dir> [--no-compress]
  python -m nxpack inspect <file.xnb>
  python -m nxpack topng <file.xnb> <out.png>
"""
from __future__ import annotations

import argparse
import os
import shutil
import sys
import time

from . import __version__, contentpatcher, image, xnb
from .jsonlenient import ci_get, load

TITLE_ID = "0100E65002BB8000"  # from stardewswitch/meta/Application_0100e65002bb8000.cnmt


class Log:
    def __init__(self, path: str | None, verbose: bool):
        self.f = open(path, "w", encoding="utf-8") if path else None
        self.verbose = verbose
        self.warnings = 0

    def _w(self, lvl, msg):
        line = f"[{time.strftime('%H:%M:%S')} {lvl:5} nxpack] {msg}"
        if self.f:
            self.f.write(line + "\n")
        if lvl != "TRACE" or self.verbose:
            print(line)

    def close(self):
        if self.f:
            self.f.close(); self.f = None

    def trace(self, m): self._w("TRACE", m)
    def info(self, m): self._w("INFO", m)
    def warn(self, m): self.warnings += 1; self._w("WARN", m)
    def error(self, m): self.warnings += 1; self._w("ERROR", m)


def discover(mods_dir: str, log: Log) -> list[tuple[str, dict]]:
    """SMAPI rules: a folder with manifest.json is a mod; otherwise search subfolders; skip '.'-prefixed."""
    found = []
    for root, dirs, files in os.walk(mods_dir):
        dirs[:] = sorted(d for d in dirs if not d.startswith("."))
        if "manifest.json" in files:
            try:
                found.append((root, load(os.path.join(root, "manifest.json"))))
            except Exception as e:  # invalid manifest must not stop the run
                log.error(f"{os.path.relpath(root, mods_dir)}: invalid manifest.json: {e}")
            dirs[:] = []
    return found


def order(mods: list[tuple[str, dict]], log: Log) -> list[tuple[str, dict]]:
    ids = {str(ci_get(m, "UniqueID", "")).lower(): (d, m) for d, m in mods}
    done, out, visiting = set(), [], set()

    def deps(m):
        r = [str(ci_get(x, "UniqueID", "")).lower() for x in ci_get(m, "Dependencies") or []
             if ci_get(x, "IsRequired", True) is not False]
        cpf = ci_get(m, "ContentPackFor")
        if cpf:
            r.append(str(ci_get(cpf, "UniqueID", "")).lower())
        return r

    def visit(uid):
        if uid in done or uid not in ids:
            return
        if uid in visiting:
            log.warn(f"dependency cycle at {uid}")
            return
        visiting.add(uid)
        for dep in deps(ids[uid][1]):
            visit(dep)
        visiting.discard(uid); done.add(uid); out.append(ids[uid])

    for uid in sorted(ids):
        visit(uid)
    return out


def cmd_build(a) -> int:
    content_dir = os.path.join(a.game, "Content")
    if not os.path.isdir(content_dir):
        print(f"ERROR: {content_dir} not found (pass the dump's romfs folder)"); return 2
    stage = os.path.join(a.out, "romfs")
    if os.path.isdir(stage):
        shutil.rmtree(stage)
    os.makedirs(a.out, exist_ok=True)
    log = Log(os.path.join(a.out, "nxpack-log.txt"), a.verbose)
    log.info(f"SMAPI-NX nxpack {__version__}; game content {content_dir}")

    mods = discover(a.mods, log)
    installed = {str(ci_get(m, "UniqueID", "")).lower() for _, m in mods}
    # Content Patcher itself is emulated offline by this tool.
    installed.add(contentpatcher.CP_ID)
    ctx = contentpatcher.Context(content_dir, log, installed)
    applied = 0
    for d, m in order(mods, log):
        name = f"{ci_get(m, 'Name', '?')} {ci_get(m, 'Version', '?')} ({ci_get(m, 'UniqueID', '?')})"
        missing = [ci_get(x, "UniqueID") for x in ci_get(m, "Dependencies") or []
                   if ci_get(x, "IsRequired", True) is not False
                   and str(ci_get(x, "UniqueID", "")).lower() not in installed]
        if missing:
            log.error(f"{name}: skipped, missing required dependencies: {', '.join(map(str, missing))}"); continue
        cpf = str(ci_get(ci_get(m, "ContentPackFor") or {}, "UniqueID", "")).lower()
        if ci_get(m, "EntryDll"):
            if str(ci_get(m, "UniqueID", "")).lower() == contentpatcher.CP_ID:
                log.info(f"{name}: provided offline by nxpack (DLL not used)")
            else:
                log.error(f"{name}: C# mod NOT supported: the Switch build has no IL runtime "
                          f"(see docs/MOD_COMPATIBILITY.md, category B)")
            continue
        if cpf != contentpatcher.CP_ID:
            log.error(f"{name}: content pack for '{cpf}' NOT supported (only Content Patcher packs)"); continue
        ok, bad = contentpatcher.apply_pack(d, m, ctx)
        applied += ok
        log.info(f"{name}: {ok} patch(es) applied, {bad} not applied")

    for asset, tex in sorted(ctx.textures.items()):
        path = os.path.join(stage, "Content", *asset.split("/")) + ".xnb"
        os.makedirs(os.path.dirname(path), exist_ok=True)
        xnb.write_texture_file(path, tex, compress=not a.no_compress)
    log.info(f"wrote {len(ctx.textures)} asset(s) to {stage}")

    targets = {"atmosphere": os.path.join(a.out, "sd", "atmosphere", "contents", TITLE_ID, "romfs"),
               "ryujinx": os.path.join(a.out, "ryujinx", "mods", "contents", TITLE_ID.lower(), "SMAPI-NX", "romfs")}
    for key, dst in targets.items():
        if a.target in (key, "both"):
            if os.path.isdir(dst):
                shutil.rmtree(dst)
            shutil.copytree(stage, dst)
            log.info(f"{key} layout: {dst}")
    log.info(f"done: {applied} patch(es), {log.warnings} warning(s)/error(s)")
    log.close()
    return 0


def cmd_inspect(a) -> int:
    with open(a.file, "rb") as f:
        x = xnb.parse(f.read())
    rd, _ = xnb.readers(x.body)
    print(f"platform={x.platform} version={x.version} flags=0x{x.flags:02x} body={len(x.body)}")
    for n, v in rd:
        print(f"  reader v{v}: {n[:160]}")
    if rd and rd[0][0] == xnb.TEXTURE2D_READER:
        t = xnb.parse_texture(x); print(f"  texture {t.width}x{t.height}")
    return 0


def cmd_topng(a) -> int:
    image.texture_to_png(xnb.read_texture_file(a.file), a.png)
    return 0


def main(argv=None) -> int:
    p = argparse.ArgumentParser(prog="nxpack")
    s = p.add_subparsers(dest="cmd", required=True)
    b = s.add_parser("build"); b.add_argument("--game", required=True); b.add_argument("--mods", required=True)
    b.add_argument("--out", required=True); b.add_argument("--target", choices=["atmosphere", "ryujinx", "both"], default="both")
    b.add_argument("--no-compress", action="store_true"); b.add_argument("-v", "--verbose", action="store_true")
    i = s.add_parser("inspect"); i.add_argument("file")
    t = s.add_parser("topng"); t.add_argument("file"); t.add_argument("png")
    a = p.parse_args(argv)
    return {"build": cmd_build, "inspect": cmd_inspect, "topng": cmd_topng}[a.cmd](a)


if __name__ == "__main__":
    sys.exit(main())
