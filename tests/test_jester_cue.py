# -*- coding: utf-8 -*-
"""Jester 联动单测：坐标换算、命令协议、文件写入。

不依赖 pytest：python tests/test_jester_cue.py
"""

import math
import os
import sys
import tempfile

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from jester.cue import (                                  # noqa: E402
    Cue, build_cue, contact_alt_m, cue_command_params,
    format_command, parse_command, wrap180,
)
from jester.link import CommandLink                       # noqa: E402

PLANE = {"x": 0.0, "z": 0.0, "heading": 0.0, "height": 1000.0, "y": 1000.0}


def test_wrap180():
    assert wrap180(0) == 0
    assert wrap180(190) == -170
    assert wrap180(-190) == 170
    assert wrap180(360) == 0


def test_contact_alt_units():
    assert abs(contact_alt_m({"enemy_altitude": 21000, "data_metric": "nm"}) - 6400.8) < 0.2
    assert contact_alt_m({"enemy_altitude": 6400, "data_metric": "km"}) == 6400


def test_build_cue_due_east():
    msg = {"x": 0.0, "z": 10000.0, "enemy_altitude": 21000, "data_metric": "nm"}
    cue = build_cue(PLANE, msg)
    assert abs(cue.az_deg - 90.0) < 0.01
    assert abs(cue.range_nm - 10000 / 1852) < 0.01
    assert abs(cue.dalt_ft - (6400.8 - 1000) * 3.28084) < 2.0
    assert not cue.reachable, "正东 90° 超出雷达 ±60°"


def test_build_cue_uses_heading():
    plane = dict(PLANE, heading=350.0)
    msg = {"x": 1000.0, "z": 0.0, "enemy_altitude": 1000, "data_metric": "km"}
    cue = build_cue(plane, msg)
    assert abs(cue.az_deg - 10.0) < 0.01          # 正北 - 350° = 10°

    plane = dict(PLANE, heading=10.0)
    msg = {"x": -1000.0, "z": 0.0, "enemy_altitude": 1000, "data_metric": "km"}
    cue = build_cue(plane, msg)
    assert abs(cue.az_deg - 170.0) < 0.01         # 正南 - 10° = 170°


def test_cue_reachability():
    msg = {"x": 0.0, "z": -10000.0, "enemy_altitude": 1000, "data_metric": "km"}
    cue = build_cue(PLANE, msg)                   # 正西：-90°
    assert not cue.reachable
    assert "±60" in cue.unreachable_reason()


def test_protocol_roundtrip():
    line = format_command(7, 1700000000123, "CUE",
                          {"az": "-12.5", "range": "28.4", "dalt": "-850"})
    assert line == "7|1700000000123|CUE|az=-12.5;range=28.4;dalt=-850"

    seq, ts, cmd, params = parse_command(line)
    assert (seq, ts, cmd) == (7, 1700000000123, "CUE")
    assert params == {"az": "-12.5", "range": "28.4", "dalt": "-850"}

    assert parse_command("") is None
    assert parse_command("garbage") is None
    assert parse_command("3|1|LOCK")[2] == "LOCK"


def test_cue_params():
    cue = Cue(az_deg=12.34, range_nm=28.44, dalt_ft=8500.6)
    params = cue_command_params(cue)
    assert params == {"az": "12.3", "range": "28.4", "dalt": "8501"}


def test_link_writes_atomically():
    with tempfile.TemporaryDirectory() as tmp:
        path = os.path.join(tmp, "awacsmart", "cmd.txt")
        link = CommandLink(path)
        ok, line = link.send("CUE", **{"az": "12.5", "range": "28.4", "dalt": "8500"})
        assert ok
        assert os.path.exists(path)
        with open(path, "r", encoding="utf-8") as fp:
            content = fp.read().strip()
        assert content == line
        assert parse_command(content)[2] == "CUE"

        ok, second = link.send("LOCK")
        assert ok and link.seq == 2
        with open(path, "r", encoding="utf-8") as fp:
            assert fp.read().strip() == second
        assert not os.path.exists(path + ".tmp")


def main():
    tests = [(name, fn) for name, fn in sorted(globals().items())
             if name.startswith("test_") and callable(fn)]
    failed = 0
    for name, fn in tests:
        try:
            fn()
            print(f"  PASS  {name}")
        except AssertionError as exc:
            failed += 1
            print(f"  FAIL  {name}: {exc}")
        except Exception as exc:                       # noqa: BLE001
            failed += 1
            print(f"  ERROR {name}: {type(exc).__name__}: {exc}")
    print(f"\n{len(tests) - failed}/{len(tests)} passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
