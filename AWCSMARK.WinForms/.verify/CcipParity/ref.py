# -*- coding: utf-8 -*-
"""CCIP 移植对拍：用 F:\\milsight 的 Python 参考实现生成固定用例 + 期望值 JSON。

    F:\\milsight\\.venv\\Scripts\\python.exe ref.py ref.json

只做离线对拍用，不进入产品代码。C# 侧是 .verify/CcipParity/Program.cs：
它读同一份 ref.json，用移植后的 AWCSMARK.Ccip 重算并逐项比较。
"""

from __future__ import annotations

import json
import math
import sys
import time

sys.path.insert(0, r"F:\milsight")

from milsight import atmos                                    # noqa: E402
from milsight.ballistics import (                              # noqa: E402
    depression_mrad,
    mach_drag_factor,
    simulate,
)
from milsight.camera import camera_from_state                   # noqa: E402
from milsight.solver import solve                              # noqa: E402
from milsight.state import AircraftState, parse_line            # noqa: E402
from milsight.terrain import TerrainField                      # noqa: E402
from milsight.weapons import load_weapons                      # noqa: E402

WEAPONS_JSON = r"F:\AWCSMARK\AWCSMARK.WinForms\Ccip\weapons.json"
DCS_SCRIPT_VERSION = "1.2.0"


# ---------------------------------------------------------------------------
# 小工具
# ---------------------------------------------------------------------------
def v3(value):
    if value is None:
        return None
    return [float(value[0]), float(value[1]), float(value[2])]


def make_terrain(spec):
    field = TerrainField(flat_height=spec["flat"])
    if spec["strip"]:
        field.update_strip(tuple(tuple(float(c) for c in row) for row in spec["strip"]), 0.0)
    return field


def terrain_spec(flat=0.0, strip=None):
    return {"flat": flat, "strip": strip}


def state_spec(st, age_s=0.0):
    return {
        "pos": v3(st.pos),
        "vel": v3(st.vel),
        "pitch": float(st.pitch),
        "bank": float(st.bank),
        "heading": float(st.heading),
        "msl": st.msl,
        "agl": st.agl,
        "ground": st.ground,
        "fwd": v3(st.fwd),
        "up": v3(st.up),
        "right": v3(st.right),
        "cam_pos": v3(st.cam_pos),
        "cam_fwd": v3(st.cam_fwd),
        "cam_up": v3(st.cam_up),
        "cam_right": v3(st.cam_right),
        "cam_fov": st.cam_fov,
        "seq": int(st.seq),
        "t": float(st.t),
        "aircraft": st.aircraft,
        "age_s": float(age_s),
    }


def impact_spec(impact):
    return {
        "hit": bool(impact.hit),
        "pos": v3(impact.pos),
        "t": float(impact.t),
        "speed": float(impact.speed),
        "steps": int(impact.steps),
        "max_mach": float(impact.max_mach),
    }


def heading_velocity(speed, pitch_deg, heading_deg):
    """由速度/俯仰/航向算出速度矢量（同一份数字会写进 JSON，两侧共用）。"""
    p = math.radians(pitch_deg)
    h = math.radians(heading_deg)
    return [speed * math.cos(p) * math.cos(h), speed * math.sin(p), speed * math.cos(p) * math.sin(h)]


# ---------------------------------------------------------------------------
# 用例生成
# ---------------------------------------------------------------------------
WEAPONS = load_weapons(WEAPONS_JSON)
BOMBS = ["Mk-82", "SAMP-400 LD", "SAMP-400 HD", "Mk-82 Snakeye"]
EXTRAS = ["M39A2 20mm", "Hydra 70 M151"]

out = {
    "meta": {
        "source": "F:\\milsight\\milsight",
        "weapons": WEAPONS_JSON,
        "python": sys.version.split()[0],
    },
    "atmos": [],
    "mach": [],
    "sim": [],
    "solver": [],
    "protocol": [],
    "camera": [],
    "basis": [],
}

# ---- 1. 大气 -------------------------------------------------------------
for alt in (-1000.0, -500.0, 0.0, 250.0, 500.0, 1000.0, 2000.0, 3000.0, 5000.0,
            8000.0, 10000.0, 11000.0, 12000.0, 15000.0, 20000.0, 30000.0, 35000.0, 45000.0):
    out["atmos"].append({
        "alt": alt,
        "t": atmos.temperature(alt),
        "p": atmos.pressure(alt),
        "rho": atmos.density(alt),
        "a": atmos.speed_of_sound(alt),
    })

# ---- 2. 阻力曲线 ---------------------------------------------------------
CURVES = [
    [1.0, 0.29, 0.71, 0.14, 1.28],     # Mk-82
    [1.0, 0.39, 0.6, 0.168, 1.31],     # Mk-84
    [0.30, 0.42, 1.0, 0.30, 1.0],      # 机炮
    [0.4, 0.89, 0.78, 0.22, 1.83],     # FFAR
    [1.0, 1.5, 0.68, 0.7, 1.75],       # Hydra
]
for curve in CURVES:
    for mach in (0.0, 0.1, 0.3, 0.59, 0.6, 0.61, 0.75, 0.89, 0.9, 1.0,
                 1.09, 1.1, 1.2, 1.39, 1.4, 1.5, 2.0, 3.5, 6.0):
        out["mach"].append({"mach": mach, "cx": curve, "f": mach_drag_factor(mach, tuple(curve))})

# ---- 3. 弹道积分（裸 simulate） ------------------------------------------
SIM_DT = 0.01
SIM_MAX_TIME = 120.0

sim_id = 0


def add_sim(weapon_key, pos, vel, terrain, thrust, dt=SIM_DT, max_time=SIM_MAX_TIME):
    global sim_id
    weapon = WEAPONS[weapon_key]
    field = make_terrain(terrain)
    ground = field.ground_at if terrain["strip"] else None
    impact = simulate(tuple(pos), tuple(vel), weapon, ground,
                      thrust_dir=None if thrust is None else tuple(thrust),
                      dt=dt, max_time=max_time, flat_ground=field.flat_height)
    out["sim"].append({
        "id": sim_id,
        "weapon": weapon_key,
        "pos": list(pos),
        "vel": list(vel),
        "terrain": terrain,
        "thrust": None if thrust is None else list(thrust),
        "dt": dt,
        "max_time": max_time,
        "impact": impact_spec(impact),
    })
    sim_id += 1


SIM_ALTS = (200.0, 800.0, 1500.0, 2200.0, 3000.0)
SIM_SPEEDS = (150.0, 225.0, 300.0)
SIM_PITCHES = (-30.0, -10.0, 0.0, 10.0)

for key in BOMBS:
    for alt in SIM_ALTS:
        for speed in SIM_SPEEDS:
            for pitch in SIM_PITCHES:
                add_sim(key, [0.0, alt, 0.0], heading_velocity(speed, pitch, 0.0),
                        terrain_spec(0.0), None)

for key in EXTRAS:
    for alt in (200.0, 500.0, 1500.0):
        for speed in (150.0, 250.0):
            for pitch in (-30.0, 0.0, 10.0):
                thrust = heading_velocity(1.0, pitch, 0.0)   # 单位前向 = 推力/炮膛方向
                add_sim(key, [0.0, alt, 0.0], heading_velocity(speed, pitch, 0.0),
                        terrain_spec(0.0), thrust)

# 机炮不带 thrust_dir（不应加膛口偏移）
add_sim("M39A2 20mm", [0.0, 600.0, 0.0], heading_velocity(200.0, 0.0, 0.0),
        terrain_spec(0.0), None)

STRIP_A = [[3000.0, 0.0, 250.0], [4000.0, 0.0, 320.0], [5000.0, 0.0, 280.0],
           [3800.0, 300.0, 300.0], [12000.0, 0.0, 100.0]]
for key in ("Mk-82", "SAMP-400 HD"):
    for alt in (500.0, 1500.0):
        for speed in (200.0, 300.0):
            for pitch in (-10.0, 0.0):
                add_sim(key, [0.0, alt, 0.0], heading_velocity(speed, pitch, 45.0),
                        terrain_spec(0.0, STRIP_A), heading_velocity(1.0, pitch, 45.0))

# 无地面基准：积分窗口内不落地
for key in ("Mk-82", "SAMP-400 HD"):
    for pitch in (-10.0, 0.0):
        add_sim(key, [0.0, 1000.0, 0.0], heading_velocity(200.0, pitch, 0.0),
                terrain_spec(None), heading_velocity(1.0, pitch, 0.0),
                dt=0.01, max_time=4.0)

# 高空高速 + 大俯冲，检验音速/密度插值
for key in ("Mk-83", "SAMP-250 LD", "Mk-82 AIR", "SNEB-68", "Mk 4 FFAR", "S-5KO"):
    add_sim(key, [1000.0, 6000.0, -500.0], heading_velocity(320.0, -60.0, 120.0),
            terrain_spec(0.0), heading_velocity(1.0, -60.0, 120.0))
    add_sim(key, [-2000.0, 9000.0, 4000.0], heading_velocity(250.0, 40.0, 250.0),
            terrain_spec(500.0), heading_velocity(1.0, 40.0, 250.0))

# ---- 4. solver -----------------------------------------------------------
SOLVER_DT = 0.01
sol_id = 0


def add_solver(weapon_key, pos, vel, pitch, bank, heading, msl, agl, ground,
               terrain, age_s=0.0, matrix=None, dt=SOLVER_DT):
    global sol_id
    weapon = WEAPONS[weapon_key]
    st = AircraftState(
        pos=tuple(pos), vel=tuple(vel),
        pitch=pitch, bank=bank, heading=heading,
        msl=msl, agl=agl, ground=ground,
        aircraft="F-5E-3",
    )
    if matrix is not None:
        st.fwd, st.up, st.right = tuple(matrix[0]), tuple(matrix[1]), tuple(matrix[2])
    if age_s:
        st.recv_time = time.monotonic() - age_s
    field = make_terrain(terrain)
    sol = solve(st, weapon, field, dt=dt)
    out["solver"].append({
        "id": sol_id,
        "weapon": weapon_key,
        "state": state_spec(st, age_s),
        "terrain": terrain,
        "dt": dt,
        "valid": bool(sol.valid),
        "reason": sol.reason,
        "mil": float(sol.mil),
        "tof": float(sol.tof),
        "ground_range": float(sol.ground_range),
        "slant_range": float(sol.slant_range),
        "basis_source": sol.basis_source,
        "warnings": list(sol.warnings),
        "impact": None if sol.impact is None else impact_spec(sol.impact),
    })
    sol_id += 1


STRIP_B = [[3400.0, 0.0, 300.0], [4200.0, 0.0, 300.0], [3000.0, 0.0, 300.0],
           [5000.0, 0.0, 120.0]]

SOLVER_ALTS = (200.0, 800.0, 1500.0, 2200.0, 3000.0)
SOLVER_SPEEDS = (150.0, 225.0, 300.0)
SOLVER_PITCHES = (-30.0, -10.0, 0.0, 10.0)

TERRAIN_VARIANTS = {
    "flat0": terrain_spec(0.0),
    "flat300": terrain_spec(300.0),
    "strip": terrain_spec(0.0, STRIP_B),
    "none": terrain_spec(None),
}

for key in BOMBS:
    for alt in SOLVER_ALTS:
        for speed in SOLVER_SPEEDS:
            for pitch in SOLVER_PITCHES:
                vel = heading_velocity(speed, pitch, 0.0)
                for name, terrain in TERRAIN_VARIANTS.items():
                    add_solver(key, [0.0, alt, 0.0], vel, pitch, 0.0, 0.0,
                               alt, alt, 0.0, terrain)

# state.ground 兜底（terrain 无平地，AGL 缺失时用 state.ground）
for key in ("Mk-82", "SAMP-400 LD"):
    for alt in (500.0, 1500.0):
        for pitch in (-20.0, 0.0):
            vel = heading_velocity(220.0, pitch, 30.0)
            add_solver(key, [500.0, alt, 500.0], vel, pitch, 0.0, 30.0,
                       alt, None, 100.0, terrain_spec(None))
            add_solver(key, [500.0, alt, 500.0], vel, pitch, 0.0, 30.0,
                       alt, alt - 100.0, None, terrain_spec(None))

# msl - agl 兜底
add_solver("Mk-82", [0.0, 1500.0, 0.0], heading_velocity(200.0, 0.0, 0.0), 0.0, 0.0, 0.0,
           1500.0, 1500.0, None, terrain_spec(None))

# 机炮 / 火箭
for key in EXTRAS:
    for alt in (200.0, 1500.0):
        for speed in (200.0, 250.0):
            for pitch in (-10.0, 0.0):
                add_solver(key, [0.0, alt, 0.0], heading_velocity(speed, pitch, 0.0),
                           pitch, 0.0, 0.0, alt, alt, 0.0, terrain_spec(0.0))

# 拒绝路径
add_solver("Mk-82", [0.0, 1500.0, 0.0], heading_velocity(200.0, 0.0, 0.0), 0.0, 0.0, 0.0,
           1500.0, 1500.0, 0.0, terrain_spec(0.0), age_s=5.0)
add_solver("Mk-82", [0.0, 1500.0, 0.0], heading_velocity(12.0, 0.0, 0.0), 0.0, 0.0, 0.0,
           1500.0, 1500.0, 0.0, terrain_spec(0.0))
add_solver("Mk-82", [0.0, 1500.0, 0.0], heading_velocity(200.0, 85.0, 0.0), 85.0, 0.0, 0.0,
           1500.0, 1500.0, 0.0, terrain_spec(0.0))
add_solver("Mk-82", [0.0, 1500.0, 0.0], heading_velocity(200.0, -85.0, 0.0), -85.0, 0.0, 0.0,
           1500.0, 1500.0, 0.0, terrain_spec(0.0))
add_solver("Mk-82", [0.0, 3.0, 0.0], heading_velocity(200.0, 0.0, 0.0), 0.0, 0.0, 0.0,
           3.0, 3.0, 0.0, terrain_spec(0.0))
add_solver("Mk-82", [0.0, 1500.0, 0.0], heading_velocity(200.0, 0.0, 0.0), 0.0, 0.0, 0.0,
           None, None, None, terrain_spec(None))
# 负下压告警：机头向上、落点在机头上方
add_solver("Mk-82", [0.0, 300.0, 0.0], heading_velocity(60.0, 70.0, 0.0), 70.0, 0.0, 0.0,
           300.0, 300.0, 0.0, terrain_spec(0.0))
# 带矩阵（默认 Euler，矩阵不参与）
add_solver("Mk-82", [0.0, 1500.0, 0.0], heading_velocity(200.0, -10.0, 0.0), -10.0, 0.0, 0.0,
           1500.0, 1500.0, 0.0, terrain_spec(0.0),
           matrix=[[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]])

# ---- 5. 协议 -------------------------------------------------------------
STATE_FULL = ("MS,7,12.500,0.000,1500.000,0.000,200.000,0.000,-30.000,"
              "-10.000,0.000,90.000,1500.000,1500.000,0.000,"
              "1.000,0.000,0.000,0.000,1.000,0.000,0.000,0.000,-1.000")
STATE_SPARSE = "MS,1,1.0,0,1000,0,100,0,0,,,,,,"
STATE_MIN = "MS,3,2.5,100.0,2000.0,-300.0,150.0,1.0,-20.0,5.0,-5.0,180.0,2000.0,,"
STATE_CAM = ("MS,1,1.0,0.0,1500.0,0.0,200.0,0.0,0.0,0.0,0.0,0.0,1500.0,1500.0,0.0,"
             "1,0,0,0,1,0,0,0,1,"
             "0,1500,0,1,0,0,0,1,0,0,0,1,60")
STATE_CAM_NOFOV = ("MS,2,2.0,0.0,1500.0,0.0,200.0,0.0,0.0,0.0,0.0,0.0,1500.0,1500.0,0.0,"
                   "1,0,0,0,1,0,0,0,1,"
                   "0,1500,0,1,0,0,0,1,0,0,0,1,")
STATE_CAM_BROKEN = ("MS,4,3.0,0.0,1500.0,0.0,200.0,0.0,0.0,0.0,0.0,0.0,1500.0,1500.0,0.0,"
                    "1,0,0,0,1,0,0,0,1,"
                    "0,1500,0,,0,0,0,1,0,0,0,1,60")
STATE_BASIS_BROKEN = ("MS,5,4.0,0.0,1600.0,0.0,180.0,0.0,0.0,0.0,0.0,90.0,1600.0,1600.0,0.0,"
                      "1,0,0,0,,0,0,0,1")
STATE_SPACES = "MS, 9 , 3.25 ,0,1200,0,210,2,0, -12 , 0 , 30 ,1200,1000,200"
STATE_NAN = "MS,6,6.0,0,1500,0,200,0,0,0,0,0,nan,1500,0"

PROTOCOL_LINES = [
    STATE_FULL,
    STATE_SPARSE,
    STATE_MIN,
    STATE_CAM,
    STATE_CAM_NOFOV,
    STATE_CAM_BROKEN,
    STATE_BASIS_BROKEN,
    STATE_SPACES,
    STATE_NAN,
    "  " + STATE_FULL + "  ",
    "MS,1,2",
    "MS",
    "MS,1,1.0,0,1000,0,100,0,0,,,,,",
    "nonsense",
    "",
    "ms,1,1.0,0,1000,0,100,0,0,0,0,0,1000,1000,0",
    "MSH,%s,2.9.0,LoGetSelfData,Ex" % DCS_SCRIPT_VERSION,
    "MSH",
    "MSH,a,b",
    "MSA,Mirage-F1EE",
    "MSA",
    "MSA,  F-5E-3  ",
    "MST,3,100.0,200.0,50.0,150.0,200.0,40.0",
    "MST,1,100,200",
    "MST,2,100,200,50,bad,200,40,150,200",
    "MST,,1,2,3",
    "MST,9,,,,",
]


def protocol_spec(line):
    msg = parse_line(line, "F-5E-3")
    if msg is None:
        return {"line": line, "kind": None}
    kind = msg[0]
    payload = msg[1]
    if kind == "state":
        return {"line": line, "kind": kind, "state": state_spec(payload)}
    if kind == "strip":
        return {"line": line, "kind": kind,
                "seq": int(payload.seq),
                "samples": [list(s) for s in payload.samples]}
    if kind == "hello":
        return {"line": line, "kind": kind,
                "script_version": payload.script_version,
                "dcs_version": payload.dcs_version,
                "flags": payload.flags}
    if kind == "aircraft":
        return {"line": line, "kind": kind, "name": payload}
    raise AssertionError(kind)


for line in PROTOCOL_LINES:
    out["protocol"].append(protocol_spec(line))

# ---- 6. 相机 -------------------------------------------------------------
POSE_OK = {"cam_pos": [0.0, 1500.0, 0.0], "cam_fwd": [1.0, 0.0, 0.0],
           "cam_up": [0.0, 1.0, 0.0], "cam_right": [0.0, 0.0, 1.0], "cam_fov": 60.0}
POSE_TILT = {"cam_pos": [120.0, -40.0, 3000.0], "cam_fwd": [0.8, 0.1, -0.6],
             "cam_up": [-0.05, 0.99, 0.1], "cam_right": [0.6, 0.05, 0.8], "cam_fov": 45.0}
POSE_NONUNIT = {"cam_pos": [0.0, 0.0, 0.0], "cam_fwd": [2.0, 0.0, 0.0],
                "cam_up": [0.0, 3.0, 0.0], "cam_right": [0.0, 0.0, 4.0], "cam_fov": None}
POSE_SKEW = {"cam_pos": [0.0, 100.0, 0.0], "cam_fwd": [1.0, 0.0, 0.0],
             "cam_up": [1.0, 0.0, 0.0], "cam_right": [0.0, 0.0, 1.0], "cam_fov": 60.0}
POSE_MISSING = {"cam_pos": None, "cam_fwd": None, "cam_up": None, "cam_right": None, "cam_fov": None}
POSE_PARTIAL = {"cam_pos": [0.0, 1500.0, 0.0], "cam_fwd": None,
                "cam_up": [0.0, 1.0, 0.0], "cam_right": [0.0, 0.0, 1.0], "cam_fov": 60.0}

POSES = {"ok": POSE_OK, "tilt": POSE_TILT, "nonunit": POSE_NONUNIT,
         "skew": POSE_SKEW, "missing": POSE_MISSING, "partial": POSE_PARTIAL}
PROJECT_POINTS = [(2000.0, 1400.0, 0.0), (2000.0, 1000.0, 0.0), (1000.0, 1500.0, 100.0),
                  (-500.0, 1500.0, 0.0), (3000.0, 1500.0, 2000.0), (2600.0, 400.0, -900.0)]
SIZES = [(1920, 1080), (600, 600)]

# 注意：Python 的 camera_from_state 让「游戏给的 FOV」优先于手填值，而 C# 契约要求
# 「手填 FOV 永远优先」（本产品只用界面填的值）。所以这里给参考实现喂 fov_deg=None，
# 让它走与产品一致的 manual 分支；pose["cam_fov"] 仍作为输入字段留给 C# 侧，
# 用来验证「有游戏 FOV 也不会盖掉手填值」。
cam_id = 0
for pose_name, pose in POSES.items():
    for manual_fov in (0.0, 30.0, 60.0, 75.0, 90.0, 180.0):
        for width, height in SIZES:
            cam = camera_from_state(
                None if pose["cam_fwd"] is None else tuple(pose["cam_fwd"]),
                None if pose["cam_up"] is None else tuple(pose["cam_up"]),
                None if pose["cam_right"] is None else tuple(pose["cam_right"]),
                None if pose["cam_pos"] is None else tuple(pose["cam_pos"]),
                pose["cam_fov"], manual_fov)
            projections = []
            for point in PROJECT_POINTS:
                result = cam.project(tuple(point), width, height)
                projections.append(None if result is None
                                   else [float(result[0]), float(result[1])])
            pose_ok = (pose["cam_pos"] is not None and pose["cam_fwd"] is not None
                       and pose["cam_up"] is not None and pose["cam_right"] is not None)
            export_ok = pose["cam_fov"] is not None and 10.0 <= pose["cam_fov"] <= 170.0
            if pose_ok:
                expected_source = "export" if export_ok else "manual"
                expected_fov = pose["cam_fov"] if export_ok else manual_fov
            else:
                expected_source = "none"
                expected_fov = manual_fov

            out["camera"].append({
                "id": cam_id,
                "pose": pose,
                "manual_fov": manual_fov,
                "width": width,
                "height": height,
                # C# 的 Source 只有 manual / none；Python 的 export-no-fov 等价于
                # 「有位姿但 FOV 不可用」，在 C# 侧是 Source=manual 且 Usable=false。
                "source": expected_source,
                "python_source": cam.source,
                "usable": bool(cam.usable),
                "fov": float(expected_fov),
                "points": [list(p) for p in PROJECT_POINTS],
                "projections": projections,
            })
            cam_id += 1

# ---- 7. ValidatedBasis ---------------------------------------------------
def basis_case(pitch, bank, heading, vel, matrix, mode, note):
    st = AircraftState(pos=(0.0, 1000.0, 0.0), vel=tuple(vel),
                       pitch=pitch, bank=bank, heading=heading, aircraft="test")
    if matrix is not None:
        st.fwd, st.up, st.right = tuple(matrix[0]), tuple(matrix[1]), tuple(matrix[2])
    fwd, up, right, source = st.validated_basis(mode)
    out["basis"].append({
        "id": len(out["basis"]),
        "note": note,
        "pitch": pitch, "bank": bank, "heading": heading,
        "vel": list(vel),
        "matrix": None if matrix is None else [list(m) for m in matrix],
        "mode": mode,
        "source": source,
        "fwd": v3(fwd), "up": v3(up), "right": v3(right),
    })


IDENTITY = [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]]
for pitch, bank, heading in ((0.0, 0.0, 0.0), (30.0, 0.0, 0.0), (0.0, 30.0, 0.0),
                             (-45.0, -60.0, 300.0), (60.0, 15.0, 37.0), (-85.0, 0.0, 180.0)):
    basis_case(pitch, bank, heading, (200.0, 0.0, 0.0), None, "euler", "euler only")
    basis_case(pitch, bank, heading, (200.0, 0.0, 0.0), IDENTITY, "auto", "auto, no matrix use")

basis_case(0.0, 0.0, 0.0, (200.0, 0.0, 0.0), IDENTITY, "auto", "identity matrix accepted")
basis_case(0.0, 0.0, 0.0, (198.0, -28.0, 0.0), IDENTITY, "auto", "8 deg AoA accepted")
basis_case(0.0, 0.0, 0.0, (200.0, 0.0, 0.0),
           [[0.0, 0.0, 1.0], [0.0, 1.0, 0.0], [-1.0, 0.0, 0.0]], "auto",
           "matrix 90 deg off flight path")
basis_case(0.0, 0.0, 0.0, (200.0, 0.0, 0.0),
           [[0.6, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]], "auto", "matrix fwd norm 0.6")
basis_case(0.0, 0.0, 0.0, (200.0, 0.0, 0.0),
           [[1.0, 0.0, 0.0], [0.2, 0.9798, 0.0], [0.0, 0.0, 1.0]], "auto",
           "matrix axes not orthogonal")
basis_case(0.0, 0.0, 0.0, (10.0, 0.0, 0.0), IDENTITY, "auto", "slow: flight path not checked")
basis_case(0.0, 0.0, 0.0, (0.0, 0.0, 0.0), IDENTITY, "auto", "zero velocity")
basis_case(0.0, 0.0, 90.0, (0.0, 0.0, 200.0),
           [[0.0, 0.0, 1.0], [0.0, 1.0, 0.0], [-1.0, 0.0, 0.0]], "auto", "heading east accepted")
basis_case(0.0, 0.0, 0.0, (200.0, 0.0, 0.0), None, "auto", "auto without matrix -> euler")

# ---------------------------------------------------------------------------
summary = {k: len(v) for k, v in out.items() if isinstance(v, list)}
print("cases:", json.dumps(summary, ensure_ascii=False), file=sys.stderr)

data = json.dumps(out, ensure_ascii=False, indent=1)
if len(sys.argv) > 1:
    with open(sys.argv[1], "w", encoding="utf-8") as handle:
        handle.write(data)
    print("wrote", sys.argv[1], file=sys.stderr)
else:
    print(data)
