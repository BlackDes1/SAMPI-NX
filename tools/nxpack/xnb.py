"""XNB container + Texture2D codec for the Switch build of Stardew Valley 1.6.15.

Verified against stardewswitch/romfs (see docs/TECHNICAL_ANALYSIS.md 3.3):
  magic 'XNB', platform 'S', version 5, flags 0x40 (LZ4, Reach), u32 file size,
  u32 decompressed size, LZ4 block. Textures: SurfaceFormat.Color (0), 1 mip,
  premultiplied alpha.
PC XNBs use platform 'w' and flag 0x80 (LZX) and are not decodable here yet.
"""
from __future__ import annotations

import struct
from dataclasses import dataclass

from . import lz4block

TEXTURE2D_READER = "Microsoft.Xna.Framework.Content.Texture2DReader"
FLAG_HIDEF = 0x01
FLAG_LZ4 = 0x40
FLAG_LZX = 0x80


class XnbError(Exception):
    pass


@dataclass
class Xnb:
    platform: str
    version: int
    flags: int
    body: bytes  # decompressed payload (type readers + shared count + objects)


def read_7bit(b: bytes, i: int) -> tuple[int, int]:
    v = sh = 0
    while True:
        c = b[i]; i += 1
        v |= (c & 0x7F) << sh; sh += 7
        if c < 0x80:
            return v, i


def write_7bit(v: int) -> bytes:
    out = bytearray()
    while v >= 0x80:
        out.append((v & 0x7F) | 0x80); v >>= 7
    out.append(v)
    return bytes(out)


def write_string(s: str) -> bytes:
    b = s.encode("utf-8")
    return write_7bit(len(b)) + b


def parse(data: bytes) -> Xnb:
    if len(data) < 10 or data[:3] != b"XNB":
        raise XnbError("not an XNB file")
    platform, version, flags = chr(data[3]), data[4], data[5]
    size = struct.unpack_from("<I", data, 6)[0]
    if size != len(data):
        raise XnbError(f"header size {size} != file size {len(data)}")
    if flags & FLAG_LZX:
        raise XnbError("LZX-compressed XNB (PC format) is not supported yet")
    if flags & FLAG_LZ4:
        usize = struct.unpack_from("<I", data, 10)[0]
        body = lz4block.decompress(data[14:], usize)
    else:
        body = data[10:]
    return Xnb(platform, version, flags, body)


def build(body: bytes, platform: str = "S", version: int = 5,
          hidef: bool = False, compress: bool = True) -> bytes:
    flags = FLAG_HIDEF if hidef else 0
    if compress:
        payload = struct.pack("<I", len(body)) + lz4block.compress(body)
        flags |= FLAG_LZ4
    else:
        payload = body
    total = 10 + len(payload)
    return b"XNB" + platform.encode() + bytes([version, flags]) + struct.pack("<I", total) + payload


def readers(body: bytes) -> tuple[list[tuple[str, int]], int]:
    """Return ([(reader name, version)], offset after readers + shared-resource count)."""
    n, i = read_7bit(body, 0)
    out = []
    for _ in range(n):
        ln, i = read_7bit(body, i)
        name = body[i:i + ln].decode("utf-8"); i += ln
        ver = struct.unpack_from("<i", body, i)[0]; i += 4
        out.append((name, ver))
    _, i = read_7bit(body, i)  # shared resource count
    return out, i


@dataclass
class Texture:
    width: int
    height: int
    rgba: bytes  # premultiplied RGBA8, row-major

    def to_xnb_body(self) -> bytes:
        return (write_7bit(1) + write_string(TEXTURE2D_READER) + struct.pack("<i", 0)
                + write_7bit(0)          # shared resources
                + write_7bit(1)          # object: reader #1
                + struct.pack("<iIIiI", 0, self.width, self.height, 1, len(self.rgba))
                + self.rgba)


def parse_texture(x: Xnb) -> Texture:
    rd, i = readers(x.body)
    if not rd or not rd[0][0].startswith(TEXTURE2D_READER):
        raise XnbError(f"not a Texture2D XNB (reader {rd[0][0] if rd else None})")
    tid, i = read_7bit(x.body, i)
    if tid != 1:
        raise XnbError(f"unexpected root type id {tid}")
    fmt, w, h, levels, size = struct.unpack_from("<iIIiI", x.body, i); i += 20
    if fmt != 0:
        raise XnbError(f"unsupported SurfaceFormat {fmt} (only Color=0)")
    if size != w * h * 4:
        raise XnbError("texture data size mismatch")
    return Texture(w, h, bytes(x.body[i:i + size]))


def read_texture_file(path) -> Texture:
    with open(path, "rb") as f:
        return parse_texture(parse(f.read()))


def write_texture_file(path, tex: Texture, compress: bool = True) -> None:
    with open(path, "wb") as f:
        f.write(build(tex.to_xnb_body(), compress=compress))
