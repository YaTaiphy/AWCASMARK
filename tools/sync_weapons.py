#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把 BabyFoxSight 的弹道规则同步进 AWCSMARK 的 weapons.json。

规则（对应 receiver/ballistics_dcs.py 的 DcsAmmo.from_bomb_params + simulate_dcs）：
  参考面积 = π/4·caliber²   （源库条目有 caliber 时，BabyFoxSight 优先用它）
           = area            （源库没有 caliber 时）
  另外同步 fixed_dispenser / dispenser_eject_velocity / init_impulse。
  机炮从 internal_gun_groups.default.json 逐机型导入（含炮口偏移与炮口方向）。

用法：
  python tools/sync_weapons.py [--db <ballistics_db.json>] [--guns <internal_gun_groups.json>] [--dry]
"""
from __future__ import annotations

import argparse
import json
import math
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
WEAPONS = ROOT / "AWCSMARK.WinForms" / "Ccip" / "weapons.json"
DEFAULT_DB = Path(r"F:\BabyFoxSight-v0.14.60-win64\BabyFoxSight-v0.14.60\config\ballistics_db.default.json")
DEFAULT_GUNS = Path(r"F:\BabyFoxSight-v0.14.60-win64\BabyFoxSight-v0.14.60\config\internal_gun_installations.default.json")
DEFAULT_SHELLS = Path(r"F:\BabyFoxSight-v0.14.60-win64\BabyFoxSight-v0.14.60\config\cannon_shells.default.json")

GENERIC_GUNS = ("M39A2 20mm", "M61A1 20mm", "DEFA 552 30mm")


def norm(text) -> str:
    return re.sub(r"[^a-z0-9]", "", str(text or "").lower())


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--db", default=str(DEFAULT_DB))
    ap.add_argument("--guns", default=str(DEFAULT_GUNS))
    ap.add_argument("--shells", default=str(DEFAULT_SHELLS))
    ap.add_argument("--dry", action="store_true")
    args = ap.parse_args()

    weapons = json.loads(WEAPONS.read_text(encoding="utf-8"))["weapons"]
    db = json.loads(Path(args.db).read_text(encoding="utf-8"))
    bombs = db["bombs"]

    index = {}
    for w in bombs:
        for name in [w.get("name"), w.get("datamine"), w.get("display_name")] + list(w.get("keywords") or []):
            if name:
                index.setdefault(norm(name), w)

    area_fixed = 0
    dispenser = 0
    cluster_fixed = 0
    unmatched = []
    for key, entry in weapons.items():
        if entry.get("kind") == "gun":
            continue
        src = index.get(norm(key))
        if src is None:
            # 再试 display / short
            src = index.get(norm(entry.get("display"))) or index.get(norm(entry.get("short")))
        if src is None:
            unmatched.append(key)
            continue

        caliber = float(src.get("caliber") or 0.0)
        area = float(src.get("area") or 0.0)
        if caliber > 0.0:
            new_area = math.pi / 4.0 * caliber * caliber
            entry["area"] = round(new_area, 8)
            area_fixed += 1
        elif area > 0.0:
            entry["area"] = round(area, 8)

        if src.get("fixed_dispenser"):
            entry["fixed_dispenser"] = True
            entry["dispenser_eject_velocity"] = [float(v) for v in (src.get("dispenser_eject_velocity") or [])]
            dispenser += 1
        if src.get("init_impulse"):
            entry["init_impulse"] = [float(v) for v in src["init_impulse"]]
        # 火箭姿态/弹道参数（wfmnurs 路径要）
        if src.get("cx0"):
            entry["cx0"] = [float(v) for v in src["cx0"]]
        for src_key, dst_key in (("Ma", "ma"), ("Mw", "mw"), ("char_len", "char_len"),
                                 ("inertia", "inertia"), ("tube_s", "tube_s")):
            if src.get(src_key) is not None:
                entry[dst_key] = float(src[src_key])
        if "rail_open" in src:
            entry["rail_open"] = bool(src["rail_open"])

        # ---- 集束弹：子弹药 + 伞 + 抛撒参数（P0：此前 chute_* 全空，BLG-66 差 3 km）----
        if src.get("bomblet_count"):
            cluster = dict(entry.get("cluster") or {})
            cluster["count"] = int(src.get("bomblet_count") or 0)
            cluster["mass"] = float(src.get("bomblet_mass") or 0.0)
            cluster["caliber"] = float(src.get("bomblet_caliber") or 0.0)
            if src.get("bomblet_cx"):
                cluster["cx"] = [float(v) for v in src["bomblet_cx"]]
            # 开舱→子弹药释放延迟：BabyFoxSight 用 bomblet_open_delay，缺省退回 open_delay
            cluster["open_delay"] = float(src.get("bomblet_open_delay") or src.get("open_delay") or 0.0)
            cluster["chute_open_delay"] = float(src.get("bomblet_chute_open_time") or 0.0)
            cut = src.get("bomblet_chute_cut_time")
            cluster["chute_cut_time"] = float(cut) if cut is not None and float(cut) > 0.0 else -1.0
            cluster["chute_diam"] = float(src.get("bomblet_chute_diam") or 0.0)
            cluster["chute_cx"] = float(src.get("bomblet_chute_cx") or 0.0)
            cluster["impulse_sigma"] = float(src.get("bomblet_impulse_sigma") or 0.0)
            cluster["moment_sigma"] = float(src.get("bomblet_moment_sigma") or 0.0)
            if src.get("bomblet_rel_dir_num"):
                cluster["rel_dir_num"] = int(src["bomblet_rel_dir_num"])
                cluster["radial_offset"] = float(src.get("bomblet_radial_offset") or 0.0)
                cluster["init_imp_scalar"] = float(src.get("bomblet_init_imp_scalar") or 0.0)
            if src.get("cluster_first_batch_count"):
                cluster["first_count"] = int(src["cluster_first_batch_count"])
            # staged 布撒（目前只有 BLG-66 AC/EG）；先原样存下来，供后续按批近似
            stages = src.get("cluster_stages")
            if stages:
                cluster["stages"] = stages
                counts = stages.get("counts") or []
                if counts:
                    cluster["batches"] = len(counts)
                    cluster["interval"] = float(stages.get("spawn_interval") or 0.0)
                    cluster["first_count"] = int(counts[0])
            entry["cluster"] = cluster
            cluster_fixed += 1

    # ---- 机炮：从 internal_gun_installations（炮口位置/方向）+ cannon_shells（弹道）导入 ----
    # 先清掉旧的机炮条目，避免重复
    for stale in [k for k, e in list(weapons.items()) if e.get("kind") == "gun"]:
        weapons.pop(stale, None)

    installs = json.loads(Path(args.guns).read_text(encoding="utf-8"))
    shells = json.loads(Path(args.shells).read_text(encoding="utf-8"))["aircraft"]

    def pick_shell(aircraft: str, gun_name: str):
        groups = shells.get(aircraft) or {}
        if not groups:
            return None, None
        target = norm(gun_name)
        for gk, table in groups.items():
            token = norm(gk.replace("gun:", ""))
            if token and (token == target or token in target or target in token):
                for sk, sv in table.items():
                    if "he" in sk.lower():
                        return gk, sv
                return gk, next(iter(table.values()))
        gk = next(iter(groups))
        table = groups[gk]
        for sk, sv in table.items():
            if "he" in sk.lower():
                return gk, sv
        return gk, next(iter(table.values()))

    gun_count = 0
    skipped = []
    for aircraft, installation in installs["installations"].items():
        default = installation.get("default") or {}
        emitters = default.get("emitters") or []
        if not emitters:
            skipped.append(aircraft)
            continue
        emitter = emitters[0]
        position = emitter.get("position") or [0.0, 0.0, 0.0]
        direction = emitter.get("direction") or [1.0, 0.0, 0.0]
        gun_name = emitter.get("gun_name") or ""
        gk, shell = pick_shell(aircraft, gun_name)
        if shell is None:
            skipped.append(aircraft)
            continue
        label = (shell.get("label") or gk or "").split("(")[0].strip()
        display = f"{label}（{aircraft}）" if label else f"{gk}（{aircraft}）"
        key = f"gun:{aircraft}"
        weapons[key] = {
            "kind": "gun",
            "display": display,
            "short": display,
            "category": "gun",
            "aircraft": aircraft,
            "mass": float(shell.get("mass") or 0.0),
            "caliber": float(shell.get("caliber") or 0.0),
            "muzzle_velocity": float(shell.get("muzzle_vel") or 0.0),
            "cx": [float(v) for v in (shell.get("cx") or [])],
            "area": round(math.pi / 4.0 * float(shell.get("drag_caliber") or shell.get("caliber") or 0.0) ** 2, 8),
            "bore_offset_x": float(position[0]),
            "bore_offset_y": float(position[1]),
            "bore_offset_z": float(position[2]),
            "bore_direction_body": [float(v) for v in direction],
            "status": "estimated",
            "notes": f"DCS {gk}",
        }
        gun_count += 1
    if skipped:
        print("guns skipped (no installation/shell):", ", ".join(skipped[:20]))

    # ---- DCS 游戏原始数据（warhead dump, 2026-12-05）----------------------
    # 游戏的 BatchDeclareRockets 对每个型号重新计算：
    #   fm.mass = engine.total_mass + warhead.mass
    #   fm.L    = engine.length     + warhead.length
    #   fm.I    = 1/12 * mass * L^2
    #   caliber = warhead.caliber
    # 基础表 predefined_fm(...).mass 只是兜底值，不能直接拿来当型号质量。
    S5_FM = dict(caliber=0.057,
                 cx=[1, 1.2668931, 0.67, 0.4521834, 2.08],
                 cx0=[0.55, 0.55, 0.55, 0.55, 0.584, 0.95, 1.06, 1.0, 0.93,
                      0.86, 0.81, 0.77, 0.74, 0.71, 0.68, 0.65],
                 ma=0.131698, mw=1.4351299)
    SNEB_FM = dict(caliber=0.068,
                   cx=[0.4, 0.89, 0.78, 0.22, 1.83],
                   cx0=None,
                   ma=0.23322, mw=2.177036)
    GAME_VARIANTS = {
        # key -> (fm, mass, L, fuel_mass, impulse, work_time)
        "S-5":                        ("S5",   3.925, 0.882, 1.13, 185, 0.78),
        "S-5KO":                      ("S5",   4.46,  0.987, 1.13, 185, 0.78),
        "S-5M - unguided rocket 57mm": ("S5",  3.925, 0.882, 1.13, 185, 0.78),
        "SNEB-68":                    ("SNEB", 7.88,  1.055, 1.485, 230, 0.8),
        "SNEB Type 251 F1B HE":       ("SNEB", 4.31,  0.834, 1.485, 230, 0.8),
        "SNEB Type 253 F1B HEAT":     ("SNEB", 5.05,  0.911, 1.485, 230, 0.8),
        "SNEB Type 256 F1B HE/Frag":  ("SNEB", 6.26,  0.936, 1.485, 230, 0.8),
    }
    game_fm_filled = 0
    for key, (fm_name, mass, length, fuel, impulse, work) in GAME_VARIANTS.items():
        entry = weapons.get(key)
        if not entry:
            continue
        fm = S5_FM if fm_name == "S5" else SNEB_FM
        entry["mass"] = mass
        entry["caliber"] = fm["caliber"]
        entry["area"] = round(math.pi / 4.0 * fm["caliber"] ** 2, 8)
        entry["cx"] = list(fm["cx"])
        if fm.get("cx0"):
            entry["cx0"] = list(fm["cx0"])
        else:
            entry.pop("cx0", None)
        entry["ma"] = fm["ma"]
        entry["mw"] = fm["mw"]
        entry["char_len"] = length
        entry["inertia"] = round(mass * length * length / 12.0, 8)
        entry["rocket_fuel_mass"] = fuel
        entry["rocket_impulse"] = impulse
        entry["rocket_work_time"] = work
        entry["source"] = "dcs_warhead_fm"
        game_fm_filled += 1

    # ---- DCS 炸弹质量修正（游戏 Lua declare_weapon 全表导出 2026-12-05）----
    # 只修确认过的 4 条；其余炸弹（MK-82/83/84、Mk-xx AIR、SAMP、BR、Durandal 等）
    # 已逐字段核对一致。集束弹 cluster.open_delay 与游戏 open_delay 语义不同，不动。
    GAME_BOMB_FIX = {
        "FAB-250":        dict(mass=227.0, caliber=0.30),   # FAB-250M-62 GP
        "RBK-250":        dict(mass=273.0),                 # RBK-250-275
        "RBK-500":        dict(mass=427.0),                 # RBK-500U
        "BLG-66 Belouga": dict(mass=300.0),                 # AC / EG 均 300
    }
    bomb_fixed = 0
    for _key, _fix in GAME_BOMB_FIX.items():
        _e = weapons.get(_key)
        if not _e:
            continue
        _e["mass"] = _fix["mass"]
        if "caliber" in _fix:
            _e["caliber"] = _fix["caliber"]
            _e["area"] = round(math.pi / 4.0 * _fix["caliber"] ** 2, 8)
        _e["source"] = "dcs_lua_declare_weapon"
        bomb_fixed += 1

    print("weapons=%d  game_fm=%d  bomb_fix=%d  unmatched=%d"
          % (len(weapons), game_fm_filled, bomb_fixed, len(unmatched)))
    if unmatched:
        print("unmatched (kept as-is):", ", ".join(unmatched[:40]))

    if args.dry:
        return 0
    WEAPONS.write_text(json.dumps({"weapons": weapons}, ensure_ascii=False, indent=1) + "\n",
                       encoding="utf-8")
    print("wrote", WEAPONS)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
