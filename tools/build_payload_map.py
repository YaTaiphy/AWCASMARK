#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""从 DCS 安装目录挖 CLSID → 武器 的映射。

DCS 的挂载表（CoreMods/aircraft/*/*.lua）里长这样：
    { CLSID = "{BCE4E030-38E9-423E-98ED-24BE3DA87C32}", Cx_gain = 1.563 },  -- Mk-82
所以「同一行的 CLSID + 行尾注释」就是一对映射；另外 declare_weapon 里
同时出现 CLSID 和 name/displayName 的块也收。

输出 Ccip/payload_map.json：{"clsidToWeapon": { "<CLSID>": "<weapons.json 的 key>" }}

用法：python tools/build_payload_map.py [--dcs <DCS 根目录>] [--dry]
"""
from __future__ import annotations

import argparse
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
WEAPONS = ROOT / "AWCSMARK.WinForms" / "Ccip" / "weapons.json"
OUT = ROOT / "AWCSMARK.WinForms" / "Ccip" / "payload_map.json"
DEFAULT_DCS = Path(r"E:\Eagle Dynamics\DCS World")

CLSID_RE = re.compile(r'CLSID\s*=\s*"(\{[^"]+\})"')
CLSID_ANY_RE = re.compile(r'""\s*([^"]+)"')
COMMENT_RE = re.compile(r"--\s*(.+?)\s*$")
NAME_RE = re.compile(r'(?:displayName|display_name|user_name|name)\s*=\s*(?:_\()?"([^"]+)"')
DECLARE_RE = re.compile(r"declare_weapon\s*\(")
# UnitPayloads 里的写法：{ "CBU-38/A", "{GD_F100_CBU-38/A}" }
PAIR_RE = re.compile(r'"([^"]{2,60})"\s*,\s*"(\{[^"]+\})"')


def norm(text: str) -> str:
    return re.sub(r"[^a-z0-9]", "", str(text or "").lower())


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dcs", default=str(DEFAULT_DCS))
    ap.add_argument("--dry", action="store_true")
    args = ap.parse_args()

    dcs = Path(args.dcs)
    if not (dcs / "CoreMods").exists():
        print("DCS 目录不对:", dcs)
        return 2

    weapons = json.loads(WEAPONS.read_text(encoding="utf-8"))["weapons"]
    # 候选名字 → key
    candidates = {}
    for key, w in weapons.items():
        if w.get("kind") == "gun":
            continue  # 机炮靠机型匹配，不靠 CLSID
        for name in (key, w.get("short"), w.get("display")):
            n = norm(name)
            if len(n) >= 3:
                candidates.setdefault(n, key)

    def match(name: str) -> str | None:
        n = norm(name)
        if not n:
            return None
        if n in candidates:
            return candidates[n]
        # 注释里带后缀（"Mk-82 SNAKEYE" / "TER-9A + 3*MK-82"）：取最长命中
        best = None
        for cand, key in candidates.items():
            if len(cand) < 4:
                continue
            if cand in n or n in cand:
                if best is None or len(cand) > len(best[0]):
                    best = (cand, key)
        return best[1] if best else None

    mapping: dict[str, str] = {}
    seen_files = 0
    seen_clsids = 0
    for path in dcs.rglob("*.lua"):
        low = str(path).lower()
        if any(skip in low for skip in ("\\l10n\\", "\\dictionaries\\", "\\fonts\\")):
            continue
        try:
            text = path.read_text(encoding="utf-8", errors="ignore")
        except OSError:
            continue
        if "CLSID" not in text:
            continue
        seen_files += 1
        for line in text.splitlines():
            m = CLSID_RE.search(line)
            if not m:
                continue
            seen_clsids += 1
            clsid = m.group(1)
            if clsid in mapping:
                continue
            cm = COMMENT_RE.search(line)
            if not cm:
                continue
            key = match(cm.group(1))
            if key:
                mapping[clsid] = key

        # UnitPayloads 的 { "名字", "{CLSID}" } 写法
        for pair in PAIR_RE.finditer(text):
            key = match(pair.group(1))
            if key:
                mapping.setdefault(pair.group(2), key)

        # declare_weapon 块：CLSID 与 name 同块
        for decl in DECLARE_RE.finditer(text):
            block = text[decl.start():decl.start() + 1600]
            cm = CLSID_RE.search(block)
            nm = NAME_RE.search(block)
            if cm and nm:
                key = match(nm.group(1))
                if key:
                    mapping.setdefault(cm.group(1), key)

    print("扫描含 CLSID 的文件 %d 个，CLSID 行 %d 条，映射出 %d 条(去重) -> %d 个武器"
          % (seen_files, seen_clsids, len(mapping), len(set(mapping.values()))))

    if args.dry:
        return 0
    OUT.write_text(json.dumps({"clsidToWeapon": mapping}, ensure_ascii=False, indent=1) + "\n",
                   encoding="utf-8")
    print("wrote", OUT)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
