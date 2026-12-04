#!/usr/bin/env python3
"""Write a copy of MonoGame.Framework.dll whose assembly identity is Microsoft.Xna.Framework 4.0.0.0 (same MVID, tokens
and code). Netcode.dll references XNA; the copy only serves as a compile-time reference for the AOT compiler, so the
precompiled Netcode matches the real MonoGame at runtime. Usage: xna_alias.py MonoGame.Framework.dll out.dll"""
import struct, sys

def main(src, dst):
    d = bytearray(open(src, 'rb').read())
    pe = struct.unpack_from('<I', d, 0x3c)[0]
    nsec = struct.unpack_from('<H', d, pe + 6)[0]
    opt = pe + 24
    magic = struct.unpack_from('<H', d, opt)[0]
    dd = opt + (96 if magic == 0x10b else 112)
    sec = opt + struct.unpack_from('<H', d, pe + 20)[0]
    secs = [struct.unpack_from('<8sIIII', d, sec + i * 40) for i in range(nsec)]
    def off(rva):
        for _, vsize, va, rsize, raw in secs:
            if va <= rva < va + max(vsize, rsize):
                return rva - va + raw
        raise ValueError(hex(rva))
    cli = off(struct.unpack_from('<I', d, dd + 14 * 8)[0])
    md = off(struct.unpack_from('<I', d, cli + 8)[0])
    vlen = struct.unpack_from('<I', d, md + 12)[0]
    p = md + 16 + vlen + 2
    nstreams = struct.unpack_from('<H', d, p)[0]; p += 2
    streams = {}
    for _ in range(nstreams):
        o, size = struct.unpack_from('<II', d, p); p += 8
        e = d.index(b'\0', p); name = d[p:e].decode(); p = (e + 4) & ~3
        streams[name] = (md + o, size)
    tbl = streams.get('#~', streams.get('#-'))[0]
    heap = d[tbl + 6]
    valid = struct.unpack_from('<Q', d, tbl + 8)[0]
    rows = {}; p = tbl + 24
    for i in range(64):
        if valid >> i & 1:
            rows[i] = struct.unpack_from('<I', d, p)[0]; p += 4
    if heap & 0x20: p += 4  # extra data
    S = 4 if heap & 1 else 2; G = 4 if heap & 2 else 2; B = 4 if heap & 4 else 2
    def idx(t): return 4 if rows.get(t, 0) > 0xffff else 2
    def coded(bits, tables):
        return 4 if max(rows.get(t, 0) for t in tables if t is not None) >= (1 << (16 - bits)) else 2
    TDOR = coded(2, [2, 1, 0x1b]); HasConst = coded(2, [4, 8, 0x17]); HasCA = coded(5, list(range(0x2d)))
    HasFM = coded(1, [4, 8]); HasDS = coded(2, [2, 6, 0x20]); MRP = coded(3, [2, 1, 0x1a, 6, 0x1b])
    HasSem = coded(1, [0x14, 0x17]); MDOR = coded(1, [6, 0x0a]); MF = coded(1, [4, 6]); RS = coded(2, [0, 0x1a, 0x23, 1])
    CAT = coded(3, [6, 0x0a])
    size = {0: 2 + S + G * 3, 1: RS + S * 2, 2: 4 + S * 2 + TDOR + idx(4) + idx(6), 3: idx(4), 4: 2 + S + B, 5: idx(6),
            6: 4 + 2 + 2 + S + B + idx(8), 7: idx(8), 8: 2 + 2 + S, 9: idx(2) + TDOR, 0x0a: MRP + S + B, 0x0b: 2 + HasConst + B,
            0x0c: HasCA + CAT + B, 0x0d: HasFM + B, 0x0e: 2 + HasDS + B, 0x0f: 2 + 4 + idx(2), 0x10: 4 + idx(4), 0x11: B,
            0x12: idx(2) + idx(0x14), 0x13: idx(0x14), 0x14: 2 + S + TDOR, 0x15: idx(2) + idx(0x17), 0x16: idx(0x17),
            0x17: 2 + S + B, 0x18: 2 + idx(6) + HasSem, 0x19: idx(2) + MDOR * 2, 0x1a: S, 0x1b: B, 0x1c: 2 + MF + S + idx(0x1a),
            0x1d: 4 + idx(4), 0x1e: 8, 0x1f: 4}
    for t in range(0x20):
        p += rows.get(t, 0) * size[t]
    assert rows.get(0x20) == 1, 'no assembly row'
    # Assembly row: HashAlgId u32, Major u16, Minor u16, Build u16, Rev u16, Flags u32, PublicKey blob, Name str, Culture str
    strs, ssize = streams['#Strings']
    target = b'\0Microsoft.Xna.Framework\0'
    k = d.index(target, strs, strs + ssize)
    name_off = k + 1 - strs
    struct.pack_into('<HHHH', d, p + 4, 4, 0, 0, 0)
    namepos = p + 12 + B
    if S == 2: struct.pack_into('<H', d, namepos, name_off)
    else: struct.pack_into('<I', d, namepos, name_off)
    open(dst, 'wb').write(d)
    print('alias written:', dst)

main(sys.argv[1], sys.argv[2])
