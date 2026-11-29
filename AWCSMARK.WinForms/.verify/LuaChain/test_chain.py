# -*- coding: utf-8 -*-
r"""用 Lua 运行时验证 DCS Export 回调链：Tacview -> AWCSMARK -> MilSight 三者都还能收到数据。

不依赖 DCS：用 stub 替换 lfs / socket / LoGet* API，按 Export.lua 的真实顺序 dofile，
然后手动调用 LuaExportStart / LuaExportAfterNextFrame / LuaExportStop 看调用计数。

用法：
    set PYTHONPATH=F:\AWCSMARK\temp\lupa
    F:\AWCSMARK\installpack\Scripts\python.exe test_chain.py
"""
import io
import os
import sys

from lupa import LuaRuntime

ROOT = r"F:\AWCSMARK\tools\dcs_hook"

PRELUDE = r"""
-- ===== 计数 =====
calls = { tv_start = 0, tv_frame = 0, tv_stop = 0 }
sends = { awc = 0, ms = 0, ms_other = 0 }
local clock_t = 0.0

-- ===== lfs =====
package.preload['lfs'] = function()
    return { writedir = function() return "C:/SG/" end }
end

-- ===== socket =====
local udp_proto = {}
udp_proto.__index = udp_proto
function udp_proto:settimeout(v) end
function udp_proto:setsockname(h, p) return 1 end
function udp_proto:setpeername(h, p) self.peer = tostring(p) return 1 end
function udp_proto:send(data)
    if self.peer == "12345" then
        sends.awc = sends.awc + 1
    elseif self.peer == "42700" then
        if string.sub(data, 1, 3) == "MS," then sends.ms = sends.ms + 1
        else sends.ms_other = sends.ms_other + 1 end
    end
    return #data
end
function udp_proto:sendto(data, h, p) return #data end
function udp_proto:close() end

local socket_mod = {}
function socket_mod.gettime()
    clock_t = clock_t + 0.05
    return clock_t
end
function socket_mod.udp() return setmetatable({}, udp_proto) end
package.preload['socket'] = function() return socket_mod end
package.loaded['socket'] = socket_mod

-- ===== log =====
log = { INFO = 1, WARNING = 2, ERROR = 3, write = function() end }

-- ===== DCS API stubs =====
tick = 0
function LoGetSelfData()
    tick = tick + 1
    return {
        Name = "F-5E-3",
        Position = { x = 0, y = 1500, z = 0 },
        Velocity = { x = 200, y = 0, z = 0 },
        Heading = 0, Pitch = 0, Bank = 0,
        LatLongAlt = { Lat = 0, Long = 0, Alt = 1500 },
        PositionAsMatrix = {
            x = { x = 1, y = 0, z = 0 },
            y = { x = 0, y = 1, z = 0 },
            z = { x = 0, y = 0, z = 1 },
        },
    }
end
function LoGetVectorVelocity() return { x = 200, y = 0, z = 0 } end
function LoGetADIPitchBankYaw() return 0, 0, 0 end
function LoGetAltitudeAboveSeaLevel() return 1500 end
function LoGetAltitudeAboveGroundLevel() return 1500 end
function LoGetAltitude(x, z) return 0 end
function LoGetModelTime() return tick * 0.016 end
function LoGetTrueAirSpeed() return 200 end
function LoGetIndicatedAirSpeed() return 200 end
function LoGetCameraPosition()
    return {
        p = { x = 0, y = 1500, z = 0 },
        x = { x = 1, y = 0, z = 0 },
        y = { x = 0, y = 1, z = 0 },
        z = { x = 0, y = 0, z = 1 },
    }
end
function LoGetCameraFOV() return 60 end
function LoGetVersionInfo() return { ProductVersion = { 2, 9, 0, 0 } } end

-- ===== 模拟已有的 Tacview 回调链（真实 TacviewGameExport.lua 也是这么链的）=====
LuaExportStart = function()
    calls.tv_start = calls.tv_start + 1
end
LuaExportAfterNextFrame = function()
    calls.tv_frame = calls.tv_frame + 1
end
LuaExportStop = function()
    calls.tv_stop = calls.tv_stop + 1
end
"""


def load_lua():
    lua = LuaRuntime(unpack_returned_tuples=True)
    lua.execute(PRELUDE)
    return lua


def do_file(lua, name):
    path = os.path.join(ROOT, name)
    with io.open(path, "r", encoding="utf-8") as f:
        lua.execute(f.read())


def run(order_awc_first=True, double_load=True):
    lua = load_lua()
    if order_awc_first:
        do_file(lua, "AWCSMARK.lua")
        do_file(lua, "MilSightExport.lua")
        if double_load:
            do_file(lua, "MilSightExport.lua")
    else:
        do_file(lua, "MilSightExport.lua")
        do_file(lua, "AWCSMARK.lua")
        if double_load:
            do_file(lua, "AWCSMARK.lua")

    g = lua.globals()
    g.LuaExportStart()
    for _ in range(6):
        g.LuaExportAfterNextFrame()
    g.LuaExportStop()

    calls = g.calls
    sends = g.sends
    return {
        "tv_start": calls.tv_start,
        "tv_frame": calls.tv_frame,
        "tv_stop": calls.tv_stop,
        "awc_frames": sends.awc,
        "ms_frames": sends.ms,
        "ms_other": sends.ms_other,
    }


def main():
    results = {}
    for label, awc_first in (("AWC->MilSight", True), ("MilSight->AWC", False)):
        r = run(order_awc_first=awc_first, double_load=True)
        results[label] = r
        print(label, r)

    ok = True
    for label, r in results.items():
        if r["tv_start"] != 1:
            print("FAIL", label, "tacview start", r["tv_start"]); ok = False
        if r["tv_frame"] < 1:
            print("FAIL", label, "tacview frame not called"); ok = False
        if r["tv_stop"] != 1:
            print("FAIL", label, "tacview stop", r["tv_stop"]); ok = False
        if r["awc_frames"] < 1:
            print("FAIL", label, "AWCSMARK sent no frames"); ok = False
        if r["ms_frames"] < 1:
            print("FAIL", label, "MilSight sent no frames"); ok = False
        if r["ms_frames"] > 7:
            print("FAIL", label, "MilSight frames doubled by double dofile:", r["ms_frames"]); ok = False

    print("RESULT:", "PASS" if ok else "FAIL")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())


