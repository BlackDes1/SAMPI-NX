"""Static subset of Content Patcher, baked offline into Switch XNB files.

Supported: Action Load (PNG -> Texture2D), EditImage (Replace/Overlay), Include,
Enabled, config tokens from ConfigSchema/config.json, {{Target}}, {{TargetPathOnly}},
{{TargetWithoutPath}}, When on config tokens and HasMod.
Anything else is reported as unsupported; nothing is skipped silently.
"""
from __future__ import annotations

import os
import re
from dataclasses import dataclass, field

from . import image, xnb
from .jsonlenient import ci_get, load

CP_ID = "pathoschild.contentpatcher"
TOKEN = re.compile(r"\{\{\s*([^}]+?)\s*\}\}")


class Unsupported(Exception):
    pass


@dataclass
class Context:
    game_content: str            # .../romfs/Content (read-only reference)
    log: object
    installed_mods: set[str] = field(default_factory=set)
    loaded: dict[str, str] = field(default_factory=dict)   # asset -> mod id that Loaded it
    textures: dict[str, xnb.Texture] = field(default_factory=dict)  # asset -> current state


def norm_asset(name: str) -> str:
    name = name.strip().replace("\\", "/")
    if name.lower().endswith(".xnb"):
        name = name[:-4]
    return name


def _config(mod_dir: str, content: dict) -> dict[str, str]:
    cfg = {}
    for k, v in (ci_get(content, "ConfigSchema") or {}).items():
        cfg[k.lower()] = str(ci_get(v, "Default", "")).strip()
    path = os.path.join(mod_dir, "config.json")
    if os.path.isfile(path):
        for k, v in load(path).items():
            cfg[k.lower()] = str(v).strip()
    return cfg


def _subst(text: str, tokens: dict[str, str]) -> str:
    def rep(m):
        key = m.group(1).lower()
        if key not in tokens:
            raise Unsupported(f"token '{{{{{m.group(1)}}}}}' is dynamic or unknown")
        return tokens[key]
    return TOKEN.sub(rep, text)


def _when(cond: dict, tokens: dict[str, str], ctx: Context) -> bool:
    for key, want in (cond or {}).items():
        k = key.strip().lower()
        if "|" in k or "{{" in k:
            raise Unsupported(f"When condition '{key}' is not supported")
        allowed = {v.strip().lower() for v in _subst(str(want), tokens).split(",")}
        if k == "hasmod":
            if not allowed & ctx.installed_mods:
                return False
        elif k in tokens:
            if tokens[k].lower() not in allowed:
                return False
        else:
            raise Unsupported(f"When condition '{key}' depends on game state")
    return True


def _area(a):
    if a is None:
        return None
    return tuple(int(ci_get(a, k, 0)) for k in ("X", "Y", "Width", "Height"))


def _base_texture(ctx: Context, asset: str) -> xnb.Texture:
    if asset in ctx.textures:
        return ctx.textures[asset]
    path = os.path.join(ctx.game_content, *asset.split("/")) + ".xnb"
    if not os.path.isfile(path):
        raise Unsupported(f"asset '{asset}' does not exist in the Switch game content")
    return xnb.read_texture_file(path)


def apply_pack(mod_dir: str, manifest: dict, ctx: Context) -> tuple[int, int]:
    mod_id = str(ci_get(manifest, "UniqueID", os.path.basename(mod_dir)))
    content = load(os.path.join(mod_dir, "content.json"))
    tokens = _config(mod_dir, content)
    ok = bad = 0

    def run(changes, label_prefix=""):
        nonlocal ok, bad
        for idx, patch in enumerate(changes or []):
            label = label_prefix + str(ci_get(patch, "LogName") or f"#{idx}")
            action = str(ci_get(patch, "Action", "")).lower()
            try:
                enabled = ci_get(patch, "Enabled", True)
                if isinstance(enabled, str):
                    enabled = _subst(enabled, tokens).lower() == "true"
                if not enabled or not _when(ci_get(patch, "When"), tokens, ctx):
                    ctx.log.trace(f"{mod_id}: patch {label} skipped (conditions not met)")
                    continue
                if action == "include":
                    for f in _subst(str(ci_get(patch, "FromFile")), tokens).split(","):
                        inc = load(os.path.join(mod_dir, f.strip()))
                        run(ci_get(inc, "Changes"), f"{label}>")
                    continue
                if action not in ("load", "editimage"):
                    raise Unsupported(f"Action '{action}' is not supported yet")
                targets = [norm_asset(t) for t in str(ci_get(patch, "Target", "")).split(",") if t.strip()]
                for raw_target in targets:
                    tgt_tokens = dict(tokens)
                    tgt = norm_asset(_subst(raw_target, tokens))
                    tgt_tokens.update({"target": tgt, "targetpathonly": tgt.rsplit("/", 1)[0] if "/" in tgt else "",
                                       "targetwithoutpath": tgt.rsplit("/", 1)[-1]})
                    from_file = os.path.join(mod_dir, _subst(str(ci_get(patch, "FromFile", "")), tgt_tokens))
                    if not from_file.lower().endswith(".png"):
                        raise Unsupported(f"FromFile '{os.path.basename(from_file)}' (only .png images supported yet)")
                    if not os.path.isfile(from_file):
                        raise Unsupported(f"FromFile not found: {from_file}")
                    src = image.png_to_texture(from_file)
                    if action == "load":
                        if tgt in ctx.loaded:
                            ctx.log.warn(f"{mod_id}: {label} conflicts: '{tgt}' already loaded by {ctx.loaded[tgt]}; ignored")
                            continue
                        _base_texture(ctx, tgt)  # validates target exists and is a texture
                        ctx.loaded[tgt] = mod_id
                        ctx.textures[tgt] = src
                    else:
                        mode = str(ci_get(patch, "PatchMode", "Replace")).lower()
                        ctx.textures[tgt] = image.edit_image(_base_texture(ctx, tgt), src,
                                                             _area(ci_get(patch, "FromArea")),
                                                             _area(ci_get(patch, "ToArea")), mode)
                    ctx.log.trace(f"{mod_id}: {label} {action} -> {tgt}")
                    ok += 1
            except (Unsupported, ValueError, xnb.XnbError, OSError) as e:
                bad += 1
                ctx.log.warn(f"{mod_id}: patch {label} NOT applied: {e}")

    run(ci_get(content, "Changes"))
    return ok, bad
