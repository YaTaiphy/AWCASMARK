# -*- coding: utf-8 -*-
"""坐标换算与命令协议。

本机坐标：x 北、z 东、高度米；目标在 message_dic 里同样是绝对坐标，
高度按每条消息的 data_metric（nm=英尺，km=米）解释。
Jester 雷达：游标方位相对机头（±60°），天线俯仰由距离/高度差算出。
"""

import math
from dataclasses import dataclass

M_TO_FT = 3.28084
NM_TO_M = 1852.0

MAX_AZ_DEG = 60.0      # 雷达游标方位极限
MAX_EL_DEG = 60.0      # 天线俯仰极限
DEFAULT_ALT_M = 0.0


@dataclass(frozen=True)
class Cue:
    """一条可以发给 Jester 的指向指令。"""

    az_deg: float        # 相对机头，右为正
    range_nm: float
    dalt_ft: float       # 相对本机的高度差
    target_key: object = None
    label: str = ""

    @property
    def reachable(self) -> bool:
        return abs(self.az_deg) <= MAX_AZ_DEG and self.range_nm > 0.1

    def unreachable_reason(self) -> str:
        if self.range_nm <= 0.1:
            return "目标距离无效"
        if abs(self.az_deg) > MAX_AZ_DEG:
            return f"方位 {self.az_deg:+.0f}° 超出雷达 ±60°"
        return ""

    def describe(self) -> str:
        return (f"{self.label or '目标'}  {abs(self.az_deg):.0f}°"
                f"{'右' if self.az_deg >= 0 else '左'}  "
                f"{self.range_nm:.1f} NM  高度差 {self.dalt_ft:+.0f} ft")


def wrap180(degrees: float) -> float:
    """把角度折到 (-180, 180]。"""
    value = (degrees + 180.0) % 360.0 - 180.0
    return 180.0 if value == -180.0 else value


def contact_alt_m(msg: dict) -> float:
    """把 message_dic 里的高度换算成米。"""
    metric = msg.get("data_metric") or "km"
    alt = float(msg.get("enemy_altitude", 0) or 0)
    if metric == "nm":          # 英尺
        return alt * 0.3048
    return alt                  # 米


def own_alt_m(plane_data: dict) -> float:
    """本机高度：优先用 UDP 的 height（LatLongAlt.Alt），其次 y。"""
    for key in ("height", "y"):
        value = plane_data.get(key)
        if value:
            return float(value)
    return DEFAULT_ALT_M


def build_cue(plane_data: dict, msg: dict, label: str = "") -> Cue:
    """由本机状态与一条敌情记录算出指向参数。"""
    own_x = float(plane_data.get("x", 0.0))
    own_z = float(plane_data.get("z", 0.0))
    heading = float(plane_data.get("heading", 0.0))

    dx = float(msg["x"]) - own_x
    dz = float(msg["z"]) - own_z
    range_m = math.hypot(dx, dz)
    bearing = (math.degrees(math.atan2(dz, dx)) + 360.0) % 360.0
    az = wrap180(bearing - heading)

    dalt_ft = (contact_alt_m(msg) - own_alt_m(plane_data)) * M_TO_FT

    return Cue(az_deg=az, range_nm=range_m / NM_TO_M, dalt_ft=dalt_ft,
               target_key=msg.get("_key"), label=label)


# ---------------------------------------------------------------------------
# 命令协议：<seq>|<epoch_ms>|<CMD>[|k=v;k=v]
# ---------------------------------------------------------------------------

def format_command(seq: int, now_ms: int, cmd: str, params: dict = None) -> str:
    line = f"{int(seq)}|{int(now_ms)}|{cmd}"
    if params:
        body = ";".join(f"{k}={v}" for k, v in params.items())
        line += "|" + body
    return line


def parse_command(line: str):
    """解析一行；返回 (seq, epoch_ms, cmd, params) 或 None。"""
    line = (line or "").strip()
    if not line or line.startswith("#"):
        return None
    parts = line.split("|")
    if len(parts) < 3:
        return None
    try:
        seq = int(parts[0])
        now_ms = int(parts[1])
    except ValueError:
        return None
    cmd = parts[2].strip().upper()
    params = {}
    if len(parts) >= 4:
        for item in parts[3].split(";"):
            if "=" in item:
                key, _, value = item.partition("=")
                params[key.strip()] = value.strip()
    return seq, now_ms, cmd, params


def cue_command_params(cue: Cue) -> dict:
    return {
        "az": f"{cue.az_deg:.1f}",
        "range": f"{cue.range_nm:.1f}",
        "dalt": f"{cue.dalt_ft:.0f}",
    }
