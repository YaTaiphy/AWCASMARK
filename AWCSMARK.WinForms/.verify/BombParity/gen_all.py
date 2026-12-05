# -*- coding: utf-8 -*-
"""全量对照基线：对 weapons.json 里每个炸弹/火箭，用 BabyFoxSight 的 DCS 积分器算落点。

规则与 C# 侧保持一致：
  * 参考面积由 weapons.json 的 area 决定（已由 sync_weapons.py 按源库规则填好）
  * getCy 关闭（我们的点质量模型没有它；生产路线 wfmnurs 也不用）
  * 固定布撒器：把 dispenser_eject_velocity 直接加到初速（机体=世界，水平投放）
"""
import json
import math
import sys
from pathlib import Path

RECV = r"F:\BabyFoxSight-v0.14.60-win64\BabyFoxSight-v0.14.60\receiver"
sys.path.insert(0, RECV)

import ballistics_dcs as bd
from ballistics import BombParams

WEAPONS = Path(r"F:\AWCSMARK\AWCSMARK.WinForms\Ccip\weapons.json")
OUT = Path(r"F:\AWCSMARK\AWCSMARK.WinForms\.verify\BombParity\ref_all.json")

POS = (0.0, 1500.0, 0.0)
VEL = (250.0, 0.0, 0.0)
AGL = 1500.0

weapons = json.loads(WEAPONS.read_text(encoding="utf-8"))["weapons"]

out = []
for key, w in weapons.items():
    kind = w.get("kind", "bomb")
    if kind == "gun":
        continue
    # 集束弹在我们这边是「开舱→子弹药质心」的独立模型，参考端的 simulate_dcs_dropin
    # 不会开舱，两者不可比，单独用 simulate_cluster 校验。
    if w.get("cluster"):
        continue
    kwargs = dict(
        cx=list(w.get("cx") or []),
        cx0=list(w.get("cx0") or []),
        cx_factor=float(w.get("chute_cx_factor", 0.0) or 0.0),
        open_delay=float(w.get("chute_open_delay", 0.0) or 0.0),
        chute_cut_time=float(w.get("chute_cut_time", -1.0) or -1.0),
        is_rocket=(kind == "rocket"),
    )
    if w.get("rocket_fuel_mass"):
        kwargs.update(fuel_mass=float(w["rocket_fuel_mass"]),
                      impulse=float(w.get("rocket_impulse", 0.0)),
                      work_time=float(w["rocket_work_time"]))
    bp = BombParams(key, float(w["mass"]), float(w.get("cd", 0.0)),
                    float(w.get("area", 0.0)), [key], **kwargs)
    if bp.area <= 0.0:
        bp.caliber = float(w.get("caliber", 0.0))

    vel = list(VEL)
    if w.get("fixed_dispenser") and w.get("dispenser_eject_velocity"):
        dv = [float(v) for v in w["dispenser_eject_velocity"]]
        vel = [vel[i] + dv[i] for i in range(3)]

    try:
        res = bd.simulate_dcs_dropin(POS, tuple(vel), (0.0, 0.0, 0.0), bp, AGL,
                                     dt=0.01, max_time=120.0, use_getcy=False)
    except Exception as exc:  # noqa: BLE001
        print("skip", key, exc)
        continue
    out.append({
        "weapon": key, "pos": list(POS), "vel": list(vel), "agl": AGL,
        "x": float(res.x), "z": float(res.z), "t": float(res.t),
        "speed": float(res.impact_speed), "hit": bool(res.hit_ground),
    })

OUT.parent.mkdir(parents=True, exist_ok=True)
OUT.write_text(json.dumps(out, indent=1), encoding="utf-8")
print("wrote", OUT, len(out), "cases")
