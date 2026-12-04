"""PNG <-> premultiplied RGBA conversion and Content Patcher-style image edits."""
from __future__ import annotations

import numpy as np
from PIL import Image

from .xnb import Texture


def png_to_texture(path) -> Texture:
    im = Image.open(path).convert("RGBA")
    a = np.asarray(im, dtype=np.uint16)
    al = a[..., 3:4]
    rgb = (a[..., :3] * al + 127) // 255  # premultiply like the content pipeline
    out = np.concatenate([rgb, al], axis=2).astype(np.uint8)
    return Texture(im.width, im.height, out.tobytes())


def texture_to_png(tex: Texture, path) -> None:
    a = tex_array(tex).astype(np.uint16)
    al = a[..., 3:4]
    rgb = np.where(al > 0, (a[..., :3] * 255 + al // 2) // np.maximum(al, 1), 0)
    Image.fromarray(np.concatenate([rgb, al], axis=2).clip(0, 255).astype(np.uint8), "RGBA").save(path)


def tex_array(tex: Texture) -> np.ndarray:
    return np.frombuffer(tex.rgba, dtype=np.uint8).reshape(tex.height, tex.width, 4)


def from_array(a: np.ndarray) -> Texture:
    a = np.ascontiguousarray(a, dtype=np.uint8)
    return Texture(a.shape[1], a.shape[0], a.tobytes())


def edit_image(target: Texture, source: Texture, from_area, to_area, mode: str) -> Texture:
    """Apply a CP EditImage. Areas are (x, y, w, h) or None. Extends target if ToArea is outside it."""
    src = tex_array(source)
    fx, fy, fw, fh = from_area or (0, 0, source.width, source.height)
    tx, ty, tw, th = to_area or (0, 0, fw, fh)
    if (fw, fh) != (tw, th):
        raise ValueError(f"FromArea size {fw}x{fh} != ToArea size {tw}x{th}")
    if fx < 0 or fy < 0 or fx + fw > source.width or fy + fh > source.height:
        raise ValueError("FromArea is outside the source image")
    dst = tex_array(target)
    nh, nw = max(dst.shape[0], ty + th), max(dst.shape[1], tx + tw)
    if (nh, nw) != dst.shape[:2]:
        grown = np.zeros((nh, nw, 4), dtype=np.uint8)
        grown[:dst.shape[0], :dst.shape[1]] = dst
        dst = grown
    else:
        dst = dst.copy()
    patch = src[fy:fy + fh, fx:fx + fw].astype(np.uint16)
    region = dst[ty:ty + th, tx:tx + tw].astype(np.uint16)
    if mode == "replace":
        region = patch
    elif mode == "overlay":  # premultiplied src-over
        region = patch + (region * (255 - patch[..., 3:4]) + 127) // 255
    else:
        raise ValueError(f"unsupported PatchMode '{mode}'")
    dst[ty:ty + th, tx:tx + tw] = region.clip(0, 255).astype(np.uint8)
    return from_array(dst)
