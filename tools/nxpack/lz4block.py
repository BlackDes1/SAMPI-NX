"""LZ4 block format (no frame). Used by Switch XNB files (flag 0x40) and NSO segments."""


def decompress(src: bytes, usize: int | None = None) -> bytes:
    dst = bytearray()
    i, n = 0, len(src)
    while i < n:
        t = src[i]; i += 1
        lit = t >> 4
        if lit == 15:
            while True:
                b = src[i]; i += 1; lit += b
                if b != 255:
                    break
        dst += src[i:i + lit]; i += lit
        if i >= n:
            break
        off = src[i] | (src[i + 1] << 8); i += 2
        if off == 0:
            raise ValueError("lz4: zero offset")
        m = t & 15
        if m == 15:
            while True:
                b = src[i]; i += 1; m += b
                if b != 255:
                    break
        m += 4
        s = len(dst) - off
        if s < 0:
            raise ValueError("lz4: offset before start")
        if off >= m:
            dst += dst[s:s + m]
        else:
            for k in range(m):
                dst.append(dst[s + k])
    if usize is not None and len(dst) != usize:
        raise ValueError(f"lz4: size mismatch {len(dst)} != {usize}")
    return bytes(dst)


def _len_ext(out: bytearray, rem: int) -> None:
    while rem >= 255:
        out.append(255); rem -= 255
    out.append(rem)


def compress(src: bytes) -> bytes:
    """Greedy single-probe LZ4 compressor. Obeys block end rules
    (last 5 bytes literal, last match starts >= 12 bytes before end)."""
    n = len(src)
    out = bytearray()
    table: dict[bytes, int] = {}
    anchor = i = 0
    limit = n - 12
    while i < limit:
        key = src[i:i + 4]
        cand = table.get(key)
        table[key] = i
        if cand is None or i - cand > 0xFFFF:
            i += 1
            continue
        m, maxm = 4, n - 5 - i
        while m < maxm and src[cand + m] == src[i + m]:
            m += 1
        lit = i - anchor
        ml = m - 4
        out.append((min(lit, 15) << 4) | min(ml, 15))
        if lit >= 15:
            _len_ext(out, lit - 15)
        out += src[anchor:i]
        off = i - cand
        out.append(off & 0xFF); out.append(off >> 8)
        if ml >= 15:
            _len_ext(out, ml - 15)
        i += m
        anchor = i
    lit = n - anchor
    out.append(min(lit, 15) << 4)
    if lit >= 15:
        _len_ext(out, lit - 15)
    out += src[anchor:]
    return bytes(out)
