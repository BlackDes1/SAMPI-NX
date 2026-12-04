// XNB container + Texture2D codec for the Switch build of Stardew Valley 1.6.15 (port of tools/nxpack/xnb.py).
// Switch XNBs: magic "XNB", platform 'S', version 5, flag 0x40 = LZ4 block (u32 decompressed size + block).
#pragma once
#include <switch.h>
#include <string>
#include <vector>

namespace xnb {

struct Texture
{
    int width = 0, height = 0;
    std::vector<u8> rgba;  // premultiplied RGBA8, row-major
};

bool readTexture(const std::vector<u8> &file, Texture &out, std::string &err);
std::vector<u8> writeTexture(const Texture &t);

}  // namespace xnb
