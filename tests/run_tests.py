"""SMAPI-NX nxpack tests. Reads the Switch dump read-only; writes only to a temp dir.

  python tests/run_tests.py <path to stardewswitch/romfs>
"""
import json
import os
import shutil
import tempfile
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, os.path.join(ROOT, "tools"))

import numpy as np  # noqa: E402
from PIL import Image  # noqa: E402

from nxpack import __main__ as cli, image, lz4block, xnb  # noqa: E402

FAILS = []


def check(name, cond):
    print(("PASS " if cond else "FAIL ") + name)
    if not cond:
        FAILS.append(name)


def main(romfs):
    content = os.path.join(romfs, "Content")
    work = tempfile.mkdtemp(prefix="smapi-nx-test-")  # outside the project; nothing in the dump is written

    # 1. LZ4 round trip on real game data
    for rel in ("Portraits/Abigail.xnb", "Data/Objects.xnb", "Maps/Town.xnb"):
        raw = open(os.path.join(content, rel), "rb").read()
        x = xnb.parse(raw)
        again = xnb.parse(xnb.build(x.body, hidef=bool(x.flags & 1)))
        check(f"lz4 roundtrip {rel}", again.body == x.body and lz4block.decompress(lz4block.compress(b"")) == b"")
    # header of rebuilt file matches game convention
    t = xnb.read_texture_file(os.path.join(content, "Portraits/Abigail.xnb"))
    out = xnb.build(t.to_xnb_body())
    check("rebuilt header XNB S v5 flags 0x40", out[:6] == b"XNBS\x05\x40")
    orig = xnb.parse(open(os.path.join(content, "Portraits/Abigail.xnb"), "rb").read())
    check("texture body re-encode identical to game", t.to_xnb_body() == orig.body)

    # 2. PNG premultiply round trip
    png = os.path.join(work, "abigail.png")
    image.texture_to_png(t, png)
    check("png->texture->png pixels stable", image.png_to_texture(png).rgba == t.rgba)

    # 3. Fixture mods (original pixels, generated here)
    mods = os.path.join(work, "Mods")
    def mod(folder, manifest, content_json=None, files=()):
        d = os.path.join(mods, folder); os.makedirs(d, exist_ok=True)
        json.dump(manifest, open(os.path.join(d, "manifest.json"), "w"))
        if content_json is not None:
            open(os.path.join(d, "content.json"), "w").write(content_json)
        for name, img in files:
            os.makedirs(os.path.dirname(os.path.join(d, name)), exist_ok=True); img.save(os.path.join(d, name))
    cp = {"UniqueID": "Pathoschild.ContentPatcher"}
    red = Image.new("RGBA", (16, 16), (255, 0, 0, 128))
    port = Image.new("RGBA", (128, 320), (10, 200, 30, 255))
    mod("[CP] Test", {"Name": "Test", "Version": "1.0.0", "UniqueID": "nx.test", "ContentPackFor": cp},
        """{ // lenient json
          "Format": "2.0.0",
          "ConfigSchema": {"Red": {"AllowValues": "true, false", "Default": "true"}},
          "Changes": [
            {"Action": "Load", "Target": "Portraits/Abigail", "FromFile": "assets/{{TargetWithoutPath}}.png"},
            {"Action": "EditImage", "Target": "LooseSprites/Cursors", "FromFile": "assets/red.png",
             "ToArea": {"X": 0, "Y": 0, "Width": 16, "Height": 16}, "PatchMode": "Overlay", "When": {"Red": "true"}},
            {"Action": "EditImage", "Target": "LooseSprites/Cursors", "FromFile": "assets/red.png",
             "ToArea": {"X": 32, "Y": 0, "Width": 16, "Height": 16}, "When": {"Red": "false"}},
            {"Action": "EditImage", "Target": "LooseSprites/Cursors", "FromFile": "assets/red.png", "When": {"Season": "spring"}},
            {"Action": "EditData", "Target": "Data/Objects", "Entries": {}},
          ],
        }""", [("assets/Abigail.png", port), ("assets/red.png", red)])
    mod("CSharpMod", {"Name": "Code", "Version": "1.0.0", "UniqueID": "nx.code", "EntryDll": "Code.dll"})
    mod("NeedsDep", {"Name": "Dep", "Version": "1.0.0", "UniqueID": "nx.dep", "ContentPackFor": cp,
                     "Dependencies": [{"UniqueID": "nx.missing"}]}, '{"Changes": []}')
    os.makedirs(os.path.join(mods, "Broken")); open(os.path.join(mods, "Broken", "manifest.json"), "w").write("{nope")

    outdir = os.path.join(work, "out")
    rc = cli.main(["build", "--game", romfs, "--mods", mods, "--out", outdir])
    check("build exit code 0", rc == 0)
    log = open(os.path.join(outdir, "nxpack-log.txt"), encoding="utf-8").read()
    for frag, name in [("C# mod NOT supported", "C# mod reported"), ("missing required dependencies", "missing dep reported"),
                       ("invalid manifest.json", "invalid manifest reported"), ("depends on game state", "dynamic When reported"),
                       ("Action 'editdata' is not supported", "EditData reported"), ("2 patch(es) applied, 2 not applied", "patch counts")]:
        check(name, frag in log)
    ryu = os.path.join(outdir, "ryujinx", "mods", "contents", "0100e65002bb8000", "SMAPI-NX", "romfs", "Content")
    atm = os.path.join(outdir, "sd", "atmosphere", "contents", "0100E65002BB8000", "romfs", "Content")
    check("both layouts written", os.path.isfile(os.path.join(ryu, "Portraits", "Abigail.xnb")) and os.path.isfile(os.path.join(atm, "LooseSprites", "Cursors.xnb")))
    a = image.tex_array(xnb.read_texture_file(os.path.join(atm, "Portraits", "Abigail.xnb")))
    check("Load result pixels", a.shape == (320, 128, 4) and tuple(a[0, 0]) == (10, 200, 30, 255))
    base = image.tex_array(xnb.read_texture_file(os.path.join(content, "LooseSprites", "Cursors.xnb")))
    c = image.tex_array(xnb.read_texture_file(os.path.join(atm, "LooseSprites", "Cursors.xnb")))
    exp = (np.array([128, 0, 0, 128]) + (base[0, 0].astype(int) * 127 + 127) // 255)
    check("Overlay blend premultiplied", tuple(c[0, 0]) == tuple(exp.clip(0, 255)))
    check("config-false patch not applied", np.array_equal(c[0:16, 32:48], base[0:16, 32:48]))
    check("rest of Cursors untouched", np.array_equal(c[100:], base[100:]))
    shutil.rmtree(work, ignore_errors=True)
    print(f"\n{len(FAILS)} failure(s)")
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
