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

    # ---- 游戏原始 fm/engine 覆盖 -------------------------------------------
    # 数据来源：DCS 自身 Lua 接口 predefined_fm()/predefined_engine() 的运行时导出
    # （Hooks\weapdump_hook.lua -> %LOCALAPPDATA%\AWACSMARK\weapdump.txt，2026-12-05）。
    # 这些是游戏内部数值，不是拟合结果；BF 的 ballistics_db 里部分火箭质量/口径抄错了
    # （S-5M 2.87 vs 游戏 4.43、SNEB 4.31 vs 5.05 等），是 CCRP 包线虚高的根因。
    GAME_FM = {
        "S5": dict(
            mass=4.4303515, caliber=0.057,
            cx0=[0.55, 0.55, 0.55, 0.55, 0.584, 0.95, 1.06, 1.0, 0.93,
                 0.86, 0.81, 0.77, 0.74, 0.71, 0.68, 0.65],
            cx=[1, 1.2668931, 0.67, 0.4521834, 2.08],
            ma=0.131698, mw=1.4351299, char_len=1.081, inertia=0.4313938,
            fuel_mass=1.13, impulse=185, work_time=0.78,
        ),
        "SNEB68": dict(
            mass=5.05, caliber=0.068,
            cx0=None,
            cx=[0.4, 0.89, 0.78, 0.22, 1.83],
            ma=0.23322, mw=2.177036, char_len=0.911, inertia=0.34925842083333,
            fuel_mass=1.485, impulse=230, work_time=0.8,
        ),
        "Hydra70": dict(
            mass=9.11, caliber=0.07,
            cx0=None,
            cx=[1, 1.5, 0.68, 0.7, 1.75],
            ma=0.23322, mw=2.177036, char_len=1.339, inertia=1.724,
            fuel_mass=3.175, impulse=210, work_time=1.1,
        ),
        "FFAR_Mk4": dict(
            mass=4.0, caliber=0.07,
            cx0=None,
            cx=[0.4, 0.89, 0.78, 0.22, 1.83],
            ma=0.23322, mw=2.177036, char_len=1.3, inertia=1.724,
            fuel_mass=2.7, impulse=200, work_time=1.62,
        ),
        "Zuni_WAFAR": dict(
            mass=57.8, caliber=0.13,
            cx0=None,
            cx=[1, 1.5, 0.68, 0.7, 1.75],
            ma=0.50851, mw=3.28844, char_len=2.4, inertia=27.744,
            fuel_mass=24.5, impulse=210, work_time=1.4,
        ),
        "S13": dict(
            mass=69.0, caliber=0.122,
            cx0=None,
            cx=[1, 0.889005, 0.67, 0.3173064, 2.08],
            ma=0.50851, mw=3.28844, char_len=2.643, inertia=39.00209,
            fuel_mass=19.4897, impulse=180, work_time=2.1,
            impulse_factor=7.5,
        ),
        "S25": dict(
            mass=409.99637, caliber=0.34,
            cx0=None,
            cx=[1, 0.8459661, 0.67, 0.3019448, 2.08],
            ma=0.192352, mw=2.521688, char_len=3.56, inertia=433.01467,
            fuel_mass=90.0, impulse=205, work_time=2.35,
        ),
        "ARF8M3": dict(
            mass=3.8, caliber=0.05,
            cx0=None,
            cx=[1, 0.889005, 0.67, 0.3173064, 2.08],
            ma=0.131698, mw=1.4351299, char_len=0.927, inertia=0.3913938,
            fuel_mass=1.1, impulse=180, work_time=1.15,
        ),
    }

    KEY_FM = {
        "S-5": "S5", "S-5KO": "S5", "S-5M - unguided rocket 57mm": "S5",
        "SNEB-68": "SNEB68", "SNEB Type 251 F1B HE": "SNEB68", "SNEB Type 253 F1B HEAT": "SNEB68",
        "SNEB Type 256 F1B HE/Frag": "SNEB68", "SNEB Type 259E F1B IL": "SNEB68",
        "SNEB Type 259E H1 IL": "SNEB68",
        "M151": "Hydra70", "Hydra 70 M151": "Hydra70", "M156": "Hydra70", "M229": "Hydra70",
        "M257": "Hydra70", "M259": "Hydra70", "M274": "Hydra70", "Mk 1": "Hydra70",
        "Mk 5": "Hydra70", "Mk 61": "Hydra70", "WTU-1/B": "Hydra70",
        "Mk 4 FFAR": "FFAR_Mk4", "Zuni Mk24": "Zuni_WAFAR", "S-13OF": "S13",
        "S-25": "S25", "S-25-OFM": "S25", "ARF-8": "ARF8M3",
    }

    game_fm_filled = 0
    for key, fm_name in KEY_FM.items():
        entry = weapons.get(key)
        src = GAME_FM.get(fm_name)
        if not entry or src is None:
            continue
        entry["mass"] = src["mass"]
        entry["caliber"] = src["caliber"]
        entry["area"] = round(math.pi / 4.0 * src["caliber"] ** 2, 8)
        entry["cx"] = list(src["cx"])
        if src.get("cx0"):
            entry["cx0"] = list(src["cx0"])
        else:
            entry.pop("cx0", None)
        entry["ma"] = src["ma"]
        entry["mw"] = src["mw"]
        entry["char_len"] = src["char_len"]
        entry["inertia"] = src["inertia"]
        entry["rocket_fuel_mass"] = src["fuel_mass"]
        entry["rocket_impulse"] = src["impulse"]
        entry["rocket_work_time"] = src["work_time"]
        if src.get("impulse_factor"):
            entry["rocket_impulse_factor"] = src["impulse_factor"]
        else:
            entry.pop("rocket_impulse_factor", None)
        entry["source"] = "dcs_predefined_fm"
        game_fm_filled += 1

    print("weapons=%d  area←口径=%d  fixed_dispenser=%d  cluster=%d  guns=%d  unmatched=%d  game_fm=%d"
          % (len(weapons), area_fixed, dispenser, cluster_fixed, gun_count, len(unmatched), game_fm_filled))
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
