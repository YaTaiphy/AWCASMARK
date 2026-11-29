# -*- coding: utf-8 -*-
"""对比 Python 原版与 C# 移植版的布局 / 投影 / 高度换算数值。"""

import json
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ref = json.loads((HERE / "ref.json").read_text(encoding="utf-8"))
cs = json.loads((HERE / "cs.json").read_text(encoding="utf-8"))

failures = []
max_error = {"layout": 0.0, "project": 0.0, "altitude": 0.0}


def close(a, b, tol):
    return abs(a - b) <= tol * max(1.0, abs(a), abs(b))


# ---- layouts ----
if len(ref["layouts"]) != len(cs["layouts"]):
    failures.append(f"layout count {len(ref['layouts'])} vs {len(cs['layouts'])}")

layout_keys = ("center_x", "center_y", "radius_interval", "max_radius", "scale", "heading_offset")
for r, c in zip(ref["layouts"], cs["layouts"]):
    ident = (r["w"], r["h"], r["mode"], r["metric"], r["scale_index"])
    for key in layout_keys:
        err = abs(r[key] - c[key])
        max_error["layout"] = max(max_error["layout"], err)
        if not close(r[key], c[key], 1e-6):
            failures.append(f"layout {ident} {key}: py={r[key]!r} cs={c[key]!r}")

# ---- projects ----
if len(ref["projects"]) != len(cs["projects"]):
    failures.append(f"project count {len(ref['projects'])} vs {len(cs['projects'])}")

for r, c in zip(ref["projects"], cs["projects"]):
    ident = (r["id"], r["mode"], r["metric"], r["scale_index"])
    if (r["point"] is None) != (c["point"] is None):
        failures.append(f"project {ident}: null mismatch py={r['point']} cs={c['point']}")
        continue
    if r["point"] is None:
        continue
    for i in (0, 1):
        err = abs(r["point"][i] - c["point"][i])
        max_error["project"] = max(max_error["project"], err)
        if not close(r["point"][i], c["point"][i], 1e-5):
            failures.append(f"project {ident}[{i}]: py={r['point'][i]!r} cs={c['point'][i]!r}")

# ---- altitudes ----
if len(ref["altitudes"]) != len(cs["altitudes"]):
    failures.append(f"altitude count {len(ref['altitudes'])} vs {len(cs['altitudes'])}")

for r, c in zip(ref["altitudes"], cs["altitudes"]):
    ident = (r["value"], r["data_metric"], r["display_metric"])
    err = abs(r["result"] - c["result"])
    max_error["altitude"] = max(max_error["altitude"], err)
    if not close(r["result"], c["result"], 1e-12):
        failures.append(f"altitude {ident}: py={r['result']!r} cs={c['result']!r}")

print(f"layouts={len(ref['layouts'])} projects={len(ref['projects'])} altitudes={len(ref['altitudes'])}")
print("max abs error:", {k: f"{v:.3e}" for k, v in max_error.items()})

if failures:
    print(f"PARITY FAIL ({len(failures)} mismatches)")
    for line in failures[:20]:
        print("  " + line)
    sys.exit(1)

print("PARITY PASS")
