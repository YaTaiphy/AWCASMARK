#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""给 weapons.json 补中文名（zh 字段）。只补常用项，没补到的保持英文。"""
import json
from pathlib import Path

WEAPONS = Path(__file__).resolve().parent.parent / "AWCSMARK.WinForms" / "Ccip" / "weapons.json"

ZH = {
    "MK-82": "Mk 82 通用炸弹（227 kg）",
    "MK-83": "Mk 83 通用炸弹（454 kg）",
    "MK-84": "Mk 84 通用炸弹（907 kg）",
    "MK-82 Snakeye": "Mk 82 蛇眼减速炸弹",
    "MK-82 AIR": "Mk 82 高阻炸弹（AIR）",
    "Mk-82": "Mk 82 通用炸弹（227 kg）",
    "Mk-83": "Mk 83 通用炸弹（454 kg）",
    "Mk-84": "Mk 84 通用炸弹（907 kg）",
    "Mk-82 Snakeye": "Mk 82 蛇眼减速炸弹",
    "Mk-82 AIR": "Mk 82 高阻炸弹（AIR）",
    "Mk-81": "Mk 81 通用炸弹（113 kg）",
    "M117": "M117 通用炸弹（340 kg）",
    "CBU-38/A": "CBU-38/A 集束炸弹（BLU-49/B 子弹药）",
    "CBU-52B": "CBU-52/B 集束炸弹",
    "CBU-87": "CBU-87 综合效应集束弹",
    "CBU-97": "CBU-97 传感引信武器（SFW）",
    "CBU-99": "CBU-99 集束炸弹",
    "CBU-103": "CBU-103 风修正集束弹（WCMD）",
    "BL-755": "BL-755 集束炸弹",
    "BLG-66": "BLG-66 贝卢加集束弹",
    "MK-20 Rockeye": "Mk 20 石眼集束炸弹",
    "GBU-10": "GBU-10 宝石路 II 激光制导炸弹",
    "GBU-12": "GBU-12 宝石路 II 激光制导炸弹",
    "GBU-16": "GBU-16 宝石路 II 激光制导炸弹",
    "GBU-24": "GBU-24 宝石路 III 激光制导炸弹",
    "BDU-33": "BDU-33 训练弹",
    "BDU-50LD": "BDU-50 低阻训练弹",
    "BDU-50HD": "BDU-50 高阻训练弹",
    "SNEB Type 251 F1B HE": "68 毫米 SNEB 251 F1B 型火箭弹（高爆）",
    "SNEB Type 253 F1B HEAT": "68 毫米 SNEB 253 F1B 型火箭弹（破甲）",
    "SNEB Type 256 F1B HE/Frag": "68 毫米 SNEB 256 F1B 型火箭弹（高爆/破片）",
    "SNEB-68": "68 毫米 SNEB 火箭弹",
    "S-5KOM": "S-5KOM 57 毫米火箭弹",
    "S-5KO": "S-5KO 57 毫米火箭弹",
    "S-5M": "S-5M 57 毫米火箭弹",
    "S-8KOM": "S-8KOM 80 毫米火箭弹",
    "S-8OFP2": "S-8OFP2 80 毫米火箭弹",
    "S-13": "S-13 122 毫米火箭弹",
    "M151": "M151 70 毫米高爆火箭弹",
    "Hydra 70 M151": "Hydra 70 M151 高爆火箭弹",
    "M156": "M156 70 毫米白磷火箭弹",
    "M257": "M257 70 毫米照明火箭弹",
    "M274": "M274 70 毫米训练火箭弹",
    "Zuni Mk24": "Zuni Mk 24 127 毫米火箭弹",
    "gun:Mirage-F1EE": "DEFA 552 30 毫米机炮（幻影 F1EE）",
    "gun:F-16C_50": "M61A1 20 毫米机炮（F-16C）",
    "gun:F-100D": "M39A2 20 毫米机炮（F-100D）",
    "gun:F-4E-45MC": "M61A1 20 毫米机炮（F-4E）",
    "gun:F-15E": "M61A1 20 毫米机炮（F-15E）",
    "gun:A-10C": "GAU-8/A 30 毫米机炮（A-10C）",
}


def main() -> int:
    data = json.loads(WEAPONS.read_text(encoding="utf-8"))
    weapons = data["weapons"]
    added = 0
    for key, entry in weapons.items():
        zh = ZH.get(key)
        if zh is None:
            # 机炮按 aircraft 再试一次
            if entry.get("kind") == "gun" and entry.get("aircraft"):
                zh = ZH.get("gun:" + entry["aircraft"])
        if zh:
            entry["zh"] = zh
            added += 1
    WEAPONS.write_text(json.dumps(data, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    print("zh added:", added, "of", len(weapons))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
