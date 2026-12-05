# -*- coding: utf-8 -*-
"""用 BabyFoxSight 的 DCS 弹道积分器生成参考落点，供 C# Physics 对拍。"""
import io
import json
import sys
from pathlib import Path

RECV = r"F:\BabyFoxSight-v0.14.60-win64\BabyFoxSight-v0.14.60\receiver"
sys.path.insert(0, RECV)

import ballistics_dcs as bd              # noqa: E402
from ballistics import BombParams        # noqa: E402

WEAPONS = Path(r"F:\AWCSMARK\AWCSMARK.WinForms\Ccip\weapons.json")
OUT = Path(r"F:\AWCSMARK\AWCSMARK.WinForms\.verify\Physics\ref_physics.json")

weapons = json.loads(WEAPONS.read_text(encoding="utf-8"))["weapons"]

CASES = [
    ("Mk-82", (0.0, 1500.0, 0.0), (200.0, 0.0, 0.0), 1500.0),
    ("Mk-82", (0.0, 800.0, 0.0), (250.0, 0.0, 0.0), 800.0),
    ("Mk-83", (0.0, 1200.0, 0.0), (220.0, 0.0, 0.0), 1200.0),
    ("Mk-84", (0.0, 1200.0, 0.0), (220.0, 0.0, 0.0), 1200.0),
    ("M117", (0.0, 1200.0, 0.0), (220.0, 0.0, 0.0), 1200.0),
    ("Mk-82 Snakeye", (0.0, 900.0, 0.0), (200.0, 0.0, 0.0), 900.0),
    ("Mk-82 AIR", (0.0, 900.0, 0.0), (200.0, 0.0, 0.0), 900.0),
    ("SAMP-400 LD", (0.0, 1000.0, 0.0), (200.0, 0.0, 0.0), 1000.0),
    ("SAMP-250 HD", (0.0, 900.0, 0.0), (200.0, 0.0, 0.0), 900.0),
    ("Hydra 70 M151", (0.0, 900.0, 0.0), (250.0, 0.0, 0.0), 900.0),
    ("SNEB-68", (0.0, 900.0, 0.0), (250.0, 0.0, 0.0), 900.0),
    ("S-5KO", (0.0, 900.0, 0.0), (250.0, 0.0, 0.0), 900.0),
]


def find_weapon(key):
    """weapons.json 的键是大写（MK-82），CASES 里写的是 Mk-82，按大小写不敏感匹配。"""
    if key in weapons:
        return weapons[key]
    lower = key.lower()
    for k, v in weapons.items():
        if k.lower() == lower:
            return v
    norm = lambda s: "".join(ch for ch in s.lower() if ch.isalnum())
    target = norm(key)
    for k, v in weapons.items():
        if norm(k) == target:
            return v
    raise KeyError(key)


def make_bomb(key):
    w = find_weapon(key)
    kwargs = dict(
        cx=list(w["cx"]),
        cx0=list(w.get("cx0") or []),
        cx_factor=float(w.get("chute_cx_factor", 0.0) or 0.0),
        open_delay=float(w.get("chute_open_delay", 0.0) or 0.0),
        chute_cut_time=float(w.get("chute_cut_time", -1.0) or -1.0),
        is_rocket=(w.get("kind") == "rocket"),
    )
    if w.get("rocket_fuel_mass"):
        kwargs.update(fuel_mass=float(w["rocket_fuel_mass"]),
                      impulse=float(w.get("rocket_impulse", 0.0)),
                      work_time=float(w["rocket_work_time"]))
    bomb = BombParams(key, float(w["mass"]), float(w.get("cd", 0.0)),
                      float(w.get("area", 0.0)), [key], **kwargs)
    # 火箭/机炮的 area 是 0，参考面积得用口径（BabyFoxSight 两条路线都这么算）
    if bomb.area <= 0.0 and float(w.get("caliber", 0.0)) > 0.0:
        bomb.caliber = float(w["caliber"])
    return bomb


out = []
for key, pos, vel, agl in CASES:
    bomb = make_bomb(key)
    # 我们的点质量模型没有 getCy 升/侧力（生产路线 wfmnurs 用 6DOF 姿态代替），
    # 对照时统一关掉，只比积分器与数据。
    res = bd.simulate_dcs_dropin(pos, vel, (0.0, 0.0, 0.0), bomb, agl,
                                 dt=0.01, max_time=60.0, use_getcy=False)
    out.append({
        "weapon": key, "pos": list(pos), "vel": list(vel), "agl": agl,
        "x": float(res.x), "y": float(res.y), "z": float(res.z),
        "t": float(res.t), "speed": float(res.impact_speed),
        "hit": bool(res.hit_ground),
    })
    print("%-16s x=%8.2f y=%6.1f t=%6.2f v=%6.1f" % (key, res.x, res.y, res.t, res.impact_speed))

OUT.write_text(json.dumps(out, indent=2), encoding="utf-8")
print("wrote", OUT, len(out), "cases")
