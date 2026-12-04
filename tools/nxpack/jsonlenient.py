"""Parse SMAPI/Content Patcher JSON (Newtonsoft-lenient: comments, trailing commas)."""
import json
import re


def _strip(text: str) -> str:
    out, i, n = [], 0, len(text)
    while i < n:
        c = text[i]
        if c == '"':
            j = i + 1
            while j < n and text[j] != '"':
                j += 2 if text[j] == "\\" else 1
            out.append(text[i:j + 1]); i = j + 1
        elif text.startswith("//", i):
            j = text.find("\n", i); i = n if j < 0 else j
        elif text.startswith("/*", i):
            j = text.find("*/", i + 2); i = n if j < 0 else j + 2
        else:
            out.append(c); i += 1
    return re.sub(r",(\s*[}\]])", r"\1", "".join(out))


def loads(text: str):
    return json.loads(_strip(text.lstrip("﻿")))


def load(path):
    with open(path, encoding="utf-8-sig") as f:
        return loads(f.read())


def ci_get(d: dict, key: str, default=None):
    """Case-insensitive dict lookup (SMAPI/CP keys are case-insensitive)."""
    if not isinstance(d, dict):
        return default
    for k, v in d.items():
        if k.lower() == key.lower():
            return v
    return default
