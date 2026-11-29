# -*- coding: utf-8 -*-
"""Temporary reference harness: dumps Python dcs.* behavior for comparison with the C# port."""
import sys
import types

sys.path.insert(0, r"F:\AWCSMARK")

# constants.py imports PySide6.QtGui only for QColor; stub it so the logic modules import.
ps = types.ModuleType("PySide6")
qtgui = types.ModuleType("PySide6.QtGui")


class QColor:
    def __init__(self, *a, **k):
        pass


qtgui.QColor = QColor
ps.QtGui = qtgui
sys.modules["PySide6"] = ps
sys.modules["PySide6.QtGui"] = qtgui

from dcs import parser, protocol, pipeline, router  # noqa: E402

OUT = []


def p(*args):
    OUT.append(" ".join(str(a) for a in args))


def f9(v):
    return f"{v:.9f}"


def esc(t):
    return t.replace("\\", "\\\\").replace("\n", "\\n").replace("\t", "\\t")


def keys(d):
    return ",".join(str(k) for k in sorted(d))


# ---------------------------------------------------------------- protocol
p("== protocol ==")
proto_lines = [
    "M\t1700000000\tradio\tA\\nB\\\\C",
    "M\t1700000001.9\t\thello\\t tab",
    "H\t1700000000\t1.5",
    "R",
    "Z\t1",
    "M\tbad\tx\ty",
    "",
]
for line in proto_lines:
    r = protocol.parse_line(line)
    if r is None:
        p("parse none")
    else:
        p("parse", type(r).__name__, getattr(r, "ts", 0),
          getattr(r, "kind", "-"), esc(getattr(r, "text", "-")))
p("escape", esc(protocol.escape("a\\b\nc\td")))
p("unescape", esc(protocol.unescape("a\\\\b\\nc\\td\\q")))

# ---------------------------------------------------------------- parser
cs = {"text": "uzi", "num": "11"}
cs_en = {"text": "Dodge", "num": "4"}

p("== convert ==")
p("dist", f9(parser.convert_distance(1.5, "nm")), f9(parser.convert_distance(1.5, "km")),
  f9(parser.convert_distance(1.5, "auto")))
p("alt", f9(parser.convert_altitude(25000, "nm", "km")),
  f9(parser.convert_altitude(8000, "km", "nm")),
  f9(parser.convert_altitude(25000, "nm", "nm")),
  f9(parser.convert_altitude(8000, "km", "km")))

p("== bra zh ==")
zh_lines = [
    "预警机 (Overlord1-1): Uzi 1-1, 128, 敌情 (BRA), 351 方位, 距离 210, 高度 11000, 迎头",
    "预警机 (Overlord1-1): Uzi 1-1, 128, 敌情 (BRA), 351 方位, 距离 210, 高度 11000, 追击",
    "预警机 (Overlord1-1): Nobody, 128, 敌情 (BRA), 100 方位, 距离 50, 高度 5000, 侧对",
    "短行, 没有方位",
]
for i in parser.parse_awacs_bra(zh_lines, cs, "nm", 1000.0, 2000.0):
    p("bra", i["enemy_altitude"], i["enemy_heading"], f9(i["x"]), f9(i["z"]),
      i["condition"], i["bearing"], f9(i["distance"]))

p("== bullseye zh ==")
be_lines = ["敌方机队 351 方位, 40, 高度 25000", "whatever, 10, 20"]
for i in parser.parse_bullseye(be_lines, "km", 500.0, 600.0):
    p("bull", i["bulls_enemy_altitude"], f9(i["x"]), f9(i["z"]), i["enemy_heading"], i["condition"])

p("== sps ==")
sps_lines = [
    "Mirage F1 350 53.6NM 25000ft 450Knts 170 hot right",
    "Su-27 090 100km 8000m 950km/h 270 cold",
    "TYPE BRG RNG ALT SPD HDG ASPECT",
    "F-16 080 20nm 15000ft 400kts 260 beam",
]
for metric in ("auto", "nm", "km"):
    for i in parser.parse_sps_panel(sps_lines, metric):
        p("sps", metric, i["callsign"], i["bearing"], f9(i["distance"]), f9(i["height"]),
          f9(i["speed"]), i["heading"], i["distance_unit"], i["height_unit"])

p("== bsc ==")
bsc_lines = ["MiG29 350° 20nm 25000ft hot", "Su-33 100° 30km 9000m cold", "nothing here"]
for metric in ("nm", "km"):
    for i in parser.parse_bsc_panel(bsc_lines, metric):
        p("bsc", metric, i["callsign"], i["bearing"], f9(i["distance"]), f9(i["height"]),
          i["heading"], i["condition"])

p("== bra en ==")
en_lines = [
    "Dodge 4, Overlord1-1, pop-up group, 060 for 130, at altitude 500, hot",
    "Dodge 4, Overlord1-1, pop-up group, 120 for 40.5, at altitude 5,000, flanking",
    "Nobody 9, Overlord1-1, pop-up group, 200 for 30, at altitude 400, cold",
]
for i in parser.parse_awacs_bra_en(en_lines, cs_en, "nm", 100.0, 200.0):
    p("braen", i["enemy_altitude"], i["enemy_heading"], f9(i["x"]), f9(i["z"]),
      i["condition"], i["bearing"], f9(i["distance"]))


# ---------------------------------------------------------------- bullseye en
def parse_bullseye_en_fixed(ocr_lines, metric_unit, bullseye_x, bullseye_z):
    """parser.parse_bullseye_en 的「修 bug 版」：高度取本行 _RE_ALTITUDE，取不到为 0。

    原版 parser.py:539 引用了未定义变量 corrected，直接调用会 NameError。
    """
    from utils import offset_coordinate

    results = []
    for line in ocr_lines:
        if not line or not line.strip():
            continue
        lower = line.lower().strip()
        if "bull" not in lower:
            continue
        bd = parser._RE_BRG_FOR.search(lower)
        if not bd:
            continue
        bearing = int(bd.group(1))
        distance_raw = float(bd.group(2))
        if not 0 <= bearing < 360:
            continue
        alt = parser._RE_ALTITUDE.search(lower)
        altitude = parser._first_int(alt.group(1)) if alt else 0
        distance = parser.convert_distance(distance_raw, metric_unit)
        new_x, new_z = offset_coordinate(bullseye_x, bullseye_z, distance, bearing)
        results.append({"bulls_enemy_altitude": altitude, "x": new_x, "z": new_z,
                        "enemy_heading": -1, "condition": 0})
    return results


p("== bullseye en ==")
enbe = ["First group at bullseye 060 for 40, at altitude 4500",
        "Additional group at bulls 104 for 16"]
try:
    parser.parse_bullseye_en(enbe, "nm", 10.0, 20.0)
    print("python-bug: no NameError")
except NameError as exc:
    print("python-bug confirmed:", exc)
for i in parse_bullseye_en_fixed(enbe, "nm", 10.0, 20.0):
    p("bullen", i["bulls_enemy_altitude"], f9(i["x"]), f9(i["z"]),
      i["enemy_heading"], i["condition"])

# ---------------------------------------------------------------- router
p("== router ==")
ctx = router.RouteContext(call_sign=cs, metric_unit="auto", plane_x=1000.0, plane_z=2000.0,
                          bullseye_x=100.0, bullseye_z=200.0, source="hook", now=1700000000)
sps_msg_text = "\n".join([
    "Contention EWR | Picture Report",
    "TYPE BRG RNG ALT SPD HDG ASPECT",
    "Mirage F1 350 53.6NM 25000ft 450Knts 170 hot right",
])
route_cases = [
    ("bra zh", protocol.DcsMessage(1700000000, "radio", zh_lines[0])),
    ("player echo", protocol.DcsMessage(1700000000, "radio", "  Player: Uzi 1-1, request")),
    ("chat", protocol.DcsMessage(1700000000, "chat", "hello there")),
    ("sps trigger", protocol.DcsMessage(1700000000, "trigger", sps_msg_text)),
    ("empty", protocol.DcsMessage(1700000000, "radio", "   \n  \n")),
]
for label, msg in route_cases:
    ctx.message_dic = {}
    ctx.bullseye_dic = {}
    mode = router.route(msg, ctx)
    p("route", label, mode, len(ctx.message_dic), len(ctx.bullseye_dic), keys(ctx.message_dic))

for fmt in ("sps", "bsc", "awacs", "awacs_en"):
    ctx.message_dic = {}
    ctx.bullseye_dic = {}
    ctx.format = fmt
    mode = router.route(protocol.DcsMessage(1700000000, "chat", "hello"), ctx)
    p("forced", fmt, mode, len(ctx.message_dic))
ctx.format = "auto"

# ---------------------------------------------------------------- pipeline
p("== pipeline ==")
dic = {}
bdic = {}
n = pipeline.apply_awacs(zh_lines, cs, "nm", 1000.0, 2000.0, 100.0, 200.0, dic, bdic,
                         source="hook", now=1700000000)
p("apply_awacs", n, len(dic), len(bdic))
for k in sorted(dic):
    e = dic[k]
    p("entry", k, f9(e["enemy_altitude"]), e["enemy_heading"], f9(e["x"]), f9(e["z"]),
      e["condition"], e["data_metric"], e["source"], e["source_mode"], e["timeStamp"], e["times"])
for k in sorted(bdic):
    e = bdic[k]
    p("entry", k, f9(e["bulls_enemy_altitude"]), e["enemy_heading"], f9(e["x"]), f9(e["z"]),
      e["condition"], e["data_metric"], e["source"], e["source_mode"], e["timeStamp"], e["times"])

n = pipeline.apply_awacs(zh_lines, cs, "nm", 1000.0, 2000.0, 100.0, 200.0, dic, bdic,
                         source="hook", now=1700000010)
p("again", n, ";".join(f"{k}:{v['times']}:{v['timeStamp']}" for k, v in sorted(dic.items())))
pipeline.purge_expired(dic, 5, 1700000020)
p("purge", len(dic))

sd = {}
n = pipeline.apply_sps(sps_lines, "auto", 10.0, 20.0, sd, "hook", 1700000000)
p("apply_sps", n, len(sd))
for k in sorted(sd):
    e = sd[k]
    p("entry", k, f9(e["enemy_altitude"]), e["enemy_heading"], f9(e["x"]), f9(e["z"]),
      e["condition"], f9(e["speed"]), e["callsign"], e["data_metric"], e["source"],
      e["source_mode"], e["timeStamp"], e["times"])

ed = {}
n = pipeline.apply_awacs_en(en_lines, cs_en, "nm", 100.0, 200.0, 10.0, 20.0, {}, ed,
                            source="ocr", now=1700000000)
p("apply_awacs_en", n, len(ed))

with open(r"F:\AWCSMARK\AWCSMARK.WinForms\.verify\DcsBehavior\out_py.txt", "w",
          encoding="utf-8", newline="\n") as fp:
    fp.write("\n".join(OUT) + "\n")
print("wrote", len(OUT), "lines")
