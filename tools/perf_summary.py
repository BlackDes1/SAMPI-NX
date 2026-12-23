#!/usr/bin/env python3
"""Summarize a smapi-nx-boot.txt: fps samples and HITCH lines after 'game mode: playing'.
usage: perf_summary.py boot.txt"""
import re, sys, collections
lines = open(sys.argv[1], encoding="utf-8", errors="replace").read().splitlines()
start = next((i for i, l in enumerate(lines) if "game mode: playing" in l), None)
if start is None:
    sys.exit("no 'game mode: playing' in log")
body = lines[start:]
fps = [float(m.group(1)) for l in body if (m := re.search(r"fps: ([\d.]+) frames/s", l))]
upd = [float(m.group(1)) for l in body if (m := re.search(r"perf: update ([\d.]+) ms/tick, draw ([\d.]+)", l))]
drw = [float(m.group(2)) for l in body if (m := re.search(r"perf: update ([\d.]+) ms/tick, draw ([\d.]+)", l))]
def stat(v): 
    v = sorted(v); n = len(v)
    return f"n={n} min={v[0]:.1f} median={v[n//2]:.1f} mean={sum(v)/n:.1f} max={v[-1]:.1f}" if n else "n=0"
print("fps (10 s samples):", stat(fps))
print("update ms/tick    :", stat(upd))
print("draw ms/frame     :", stat(drw))
h = [(m.group(1), float(m.group(2)), l) for l in body if (m := re.search(r"HITCH (update|draw) (\d+) ms", l))]
print(f"HITCHes: {len(h)} (>=30 ms)  >=50 ms: {sum(1 for _,ms,_ in h if ms>=50)}  >=100 ms: {sum(1 for _,ms,_ in h if ms>=100)}")
cause = collections.Counter(); cost = collections.Counter()
for kind, ms, l in h:
    gc = re.search(r"GC (\d+)/(\d+)", l); gcs = gc and (int(gc.group(1)) + int(gc.group(2))) > 0
    interp = re.search(r"(?:interp|jit) (\d+) methods (\d+) ms", l); mods = re.findall(r"by ([A-Za-z0-9' _.-]+?),", l)
    assets = re.search(r"(\d+) asset loads (\d+) ms", l)
    c = []
    if gcs: c.append("GC")
    if interp and int(interp.group(2)) >= 5: c.append("compile (jit/interp)")
    if assets and int(assets.group(2)) >= 5: c.append("assets")
    for m in set(mods): c.append("mod:" + m.strip())
    if not c: c.append("other")
    for x in c: cause[x] += 1; cost[x] += ms
print("causes (hitch count / total ms):")
for k, n in cause.most_common(12): print(f"  {k:40s} {n:4d} / {cost[k]:.0f}")
print("worst:")
for kind, ms, l in sorted(h, key=lambda x: -x[1])[:6]: print("  ", l[:230])
