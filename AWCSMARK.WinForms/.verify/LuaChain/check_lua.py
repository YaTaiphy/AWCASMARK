# -*- coding: utf-8 -*-
"""检查要放进 DCS 的 Lua 文件：不能带 UTF-8 BOM，且语法要能通过。

DCS 的 Lua 加载器不认 BOM：Export.lua 以 BOM 开头会直接
"unexpected symbol near '�'"，整份脚本不执行（Tacview / 预警 / 投弹全断）。

用法：
    set PYTHONPATH=F:\AWCSMARK\temp\lupa
    F:\AWCSMARK\installpack\Scripts\python.exe check_lua.py
"""
import io
import os
import sys

from lupa import LuaRuntime

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
SG = r"F:\C盘转移\Saved Games\DCS\Scripts"

TARGETS = [
    os.path.join(REPO, "tools", "dcs_hook", "AWCSMARK.lua"),
    os.path.join(REPO, "tools", "dcs_hook", "MilSightExport.lua"),
    os.path.join(REPO, "tools", "dcs_hook", "awacs_hook.lua"),
    os.path.join(SG, "Export.lua"),
    os.path.join(SG, "AWCSMARK.lua"),
    os.path.join(SG, "MilSightExport.lua"),
]


def main():
    lua = LuaRuntime()
    load = lua.eval('function(s) local f, err = load(s) return f ~= nil, err or "" end')
    bad = 0
    for path in TARGETS:
        if not os.path.exists(path):
            print("%-60s MISSING" % path)
            bad += 1
            continue
        data = io.open(path, "rb").read()
        bom = data[:3] == b"\xef\xbb\xbf"
        text = data.decode("utf-8", errors="replace")
        ok, err = load(text)
        status = "OK" if ok else ("SYNTAX: " + str(err)[:80])
        if bom or not ok:
            bad += 1
        print("%-60s bom=%-5s %s" % (os.path.basename(path), bom, status))
    print("RESULT:", "PASS" if bad == 0 else "FAIL (%d)" % bad)
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
