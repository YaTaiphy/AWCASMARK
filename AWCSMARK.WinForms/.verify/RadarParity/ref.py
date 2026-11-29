# -*- coding: utf-8 -*-
"""用 stubbed Qt 导入真实的 Python radar.renderer，导出布局/投影/高度换算结果，
供 C# 移植版做数值对比。属于 .verify 临时验证脚本，不进入产品代码。
"""

import json
import math
import sys
import types

ROOT = r"F:\AWCSMARK"
sys.path.insert(0, ROOT)


# ---------------------------------------------------------------------------
# 1. 打桩 PySide6（只替换 import 期实际用到的符号）
# ---------------------------------------------------------------------------
class Dummy:
    def __init__(self, *args, **kwargs):
        pass

    def __getattr__(self, name):
        return Dummy()

    def __call__(self, *args, **kwargs):
        return Dummy()


pyside = types.ModuleType("PySide6")
qtcore = types.ModuleType("PySide6.QtCore")
qtgui = types.ModuleType("PySide6.QtGui")
qtwidgets = types.ModuleType("PySide6.QtWidgets")

for name in ("Qt", "QPoint", "QPointF", "QRect", "QSize", "QTimer", "Signal"):
    setattr(qtcore, name, Dummy)
for name in ("QPainter", "QPen", "QColor", "QPolygonF", "QFont", "QBrush", "QPalette"):
    setattr(qtgui, name, Dummy)
qtgui.QColor = type("QColor", (Dummy,), {"__init__": lambda self, *a, **k: None})

pyside.QtCore = qtcore
pyside.QtGui = qtgui
pyside.QtWidgets = qtwidgets
sys.modules["PySide6"] = pyside
sys.modules["PySide6.QtCore"] = qtcore
sys.modules["PySide6.QtGui"] = qtgui
sys.modules["PySide6.QtWidgets"] = qtwidgets

# log 模块打桩，避免读写真实日志
logmod = types.ModuleType("log")


class DummyLogger:
    def __getattr__(self, name):
        return lambda *a, **k: None


logmod.get_logger = lambda *a, **k: DummyLogger()
sys.modules["log"] = logmod

# ---------------------------------------------------------------------------
# 2. 导入真实 Python 渲染器
# ---------------------------------------------------------------------------
from radar.renderer import RadarRenderer  # noqa: E402
from dcs.parser import convert_altitude  # noqa: E402

renderer = RadarRenderer()

out = {"layouts": [], "projects": [], "altitudes": []}

sizes = [(600, 600), (900, 700), (1280, 720), (401, 301), (300, 900)]
modes = [0, 1, 2, 99]
metrics = ["km", "nm"]

layout_cases = []
for width, height in sizes:
    for mode in modes:
        for metric in metrics:
            for scale_index in (0, 1, 2, 3):
                layout = renderer.make_layout(width, height, mode, metric,
                                              scale_index, heading=37.5)
                layout_cases.append({
                    "w": width, "h": height, "mode": mode, "metric": metric,
                    "scale_index": scale_index, "heading": 37.5,
                    "center_x": layout.center_x,
                    "center_y": layout.center_y,
                    "radius_interval": layout.radius_interval,
                    "max_radius": layout.max_radius,
                    "scale": layout.scale,
                    "heading_offset": layout.heading_offset,
                })
out["layouts"] = layout_cases

# 投影：每条 (x, z) 相对本机 1234.5 / -987.6
plane_data = {"x": 1234.5, "z": -987.6, "heading": 37.5}
offsets = [(0.0, 0.0), (30000.0, 0.0), (0.0, -45000.0),
           (-60000.0, 20000.0), (250000.0, 250000.0)]
case_id = 0
for mode in (0, 1, 2):
    for metric in ("km", "nm"):
        for scale_index in (0, 2):
            layout = renderer.make_layout(900, 700, mode, metric, scale_index, 37.5)
            for dx, dz in offsets:
                msg = {"x": plane_data["x"] + dx, "z": plane_data["z"] + dz}
                pos = renderer.project(msg, plane_data, layout, metric)
                out["projects"].append({
                    "id": case_id, "mode": mode, "metric": metric,
                    "scale_index": scale_index,
                    "point": None if pos is None else [pos[0], pos[1]],
                })
                case_id += 1

for value in (0.0, 1000.0, 2500.5, 8000.0, 11000.0):
    for data_metric in ("km", "nm"):
        for display_metric in ("km", "nm"):
            out["altitudes"].append({
                "value": value, "data_metric": data_metric,
                "display_metric": display_metric,
                "result": convert_altitude(value, data_metric, display_metric),
            })

data = json.dumps(out, ensure_ascii=False, indent=1)
if len(sys.argv) > 1:
    with open(sys.argv[1], "w", encoding="utf-8") as handle:
        handle.write(data)
else:
    print(data)
