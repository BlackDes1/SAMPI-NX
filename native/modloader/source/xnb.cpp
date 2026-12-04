#include "xnb.h"
#include <cstring>
#include <lz4.h>

namespace xnb {

static const char *TEXTURE2D_READER = "Microsoft.Xna.Framework.Content.Texture2DReader";

static bool read7(const std::vector<u8> &b, size_t &i, u32 &v)
{
    v = 0;
    for (int sh = 0; sh < 35; sh += 7)
    {
        if (i >= b.size()) return false;
        u8 c = b[i++];
        v |= (u32)(c & 0x7F) << sh;
        if (c < 0x80) return true;
    }
    return false;
}

static void write7(std::vector<u8> &o, u32 v)
{
    while (v >= 0x80) { o.push_back((v & 0x7F) | 0x80); v >>= 7; }
    o.push_back((u8)v);
}

template <typename T> static void put(std::vector<u8> &o, T v)
{
    u8 b[sizeof(T)];
    memcpy(b, &v, sizeof(T));
    o.insert(o.end(), b, b + sizeof(T));
}

bool readTexture(const std::vector<u8> &f, Texture &out, std::string &err)
{
    if (f.size() < 10 || memcmp(f.data(), "XNB", 3) != 0) { err = "not an XNB file"; return false; }
    u8 flags = f[5];
    u32 size;
    memcpy(&size, &f[6], 4);
    if (size != f.size()) { err = "XNB size mismatch"; return false; }
    if (flags & 0x80) { err = "LZX-compressed XNB (PC format) not supported"; return false; }
    std::vector<u8> body;
    if (flags & 0x40)
    {
        u32 usize;
        memcpy(&usize, &f[10], 4);
        body.resize(usize);
        int n = LZ4_decompress_safe((const char *)&f[14], (char *)body.data(), (int)(f.size() - 14), (int)usize);
        if (n != (int)usize) { err = "LZ4 decompression failed"; return false; }
    }
    else
        body.assign(f.begin() + 10, f.end());

    size_t i = 0;
    u32 nReaders, len, tid, shared;
    if (!read7(body, i, nReaders) || nReaders < 1 || !read7(body, i, len) || i + len > body.size()) { err = "bad reader table"; return false; }
    std::string name((const char *)&body[i], len);
    i += len + 4;
    for (u32 r = 1; r < nReaders; r++)
    {
        if (!read7(body, i, len)) { err = "bad reader table"; return false; }
        i += len + 4;
    }
    if (name.rfind(TEXTURE2D_READER, 0) != 0) { err = "not a texture (" + name.substr(0, 60) + ")"; return false; }
    if (!read7(body, i, shared) || !read7(body, i, tid) || tid != 1) { err = "unexpected object header"; return false; }
    if (i + 20 > body.size()) { err = "truncated texture"; return false; }
    s32 fmt, levels;
    u32 w, h, dsize;
    memcpy(&fmt, &body[i], 4); memcpy(&w, &body[i + 4], 4); memcpy(&h, &body[i + 8], 4);
    memcpy(&levels, &body[i + 12], 4); memcpy(&dsize, &body[i + 16], 4);
    i += 20;
    if (fmt != 0) { err = "unsupported SurfaceFormat " + std::to_string(fmt); return false; }
    if (dsize != w * h * 4 || i + dsize > body.size()) { err = "texture size mismatch"; return false; }
    out.width = (int)w;
    out.height = (int)h;
    out.rgba.assign(body.begin() + i, body.begin() + i + dsize);
    return true;
}

std::vector<u8> writeTexture(const Texture &t)
{
    std::vector<u8> body;
    write7(body, 1);
    write7(body, (u32)strlen(TEXTURE2D_READER));
    body.insert(body.end(), TEXTURE2D_READER, TEXTURE2D_READER + strlen(TEXTURE2D_READER));
    put<s32>(body, 0);           // reader version
    write7(body, 0);             // shared resources
    write7(body, 1);             // root object: reader #1
    put<s32>(body, 0);           // SurfaceFormat.Color
    put<u32>(body, (u32)t.width);
    put<u32>(body, (u32)t.height);
    put<s32>(body, 1);           // mip levels
    put<u32>(body, (u32)t.rgba.size());
    body.insert(body.end(), t.rgba.begin(), t.rgba.end());

    std::vector<u8> comp(LZ4_compressBound((int)body.size()));
    int clen = LZ4_compress_default((const char *)body.data(), (char *)comp.data(), (int)body.size(), (int)comp.size());
    std::vector<u8> f = {'X', 'N', 'B', 'S', 5, 0x40};
    put<u32>(f, (u32)(14 + clen));
    put<u32>(f, (u32)body.size());
    f.insert(f.end(), comp.begin(), comp.begin() + clen);
    return f;
}

}  // namespace xnb
