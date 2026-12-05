-- MilSight export script  (see README for installation)
-- Place in  Saved Games\<DCS>\Scripts\MilSightExport.lua  and add to Export.lua:
--
--   pcall(function()
--       dofile(lfs.writedir() .. [[Scripts\MilSightExport.lua]])
--   end)
--
-- Sends newline separated CSV to 127.0.0.1:42700
--   MSH,<script>,<dcs>,<flags>                     once at start
--   MSA,<type name>                                when the aircraft changes / every 5 s
--   MS,<seq>,<t>,<x>,<y>,<z>,<vx>,<vy>,<vz>,
--      <pitch>,<bank>,<heading>,<msl>,<agl>,<ground>,
--      <fx>,<fy>,<fz>,<ux>,<uy>,<uz>,<rx>,<ry>,<rz> 60 Hz
--   MST,<seq>,<x1>,<z1>,<h1>,...                   4 Hz terrain strip
--
-- Empty field = the value could not be read this frame. Never filled in with a guess.
--
-- Diagnostics: search dcs.log for "MilSight". On start it logs the socket state and
-- the result of the first send; if sending stalls it logs the error every 10 s.
--
-- IMPORTANT: this script is loaded from Export.lua and MUST chain the callbacks it
-- finds instead of replacing them, otherwise Tacview and AWCSMARK.lua stop receiving
-- data (they register LuaExport* in the same global environment).

-- 同一个进程只装一次：重复 dofile 会让每帧发多份、回调链叠多层
if _G.__MILSIGHT_EXPORT_LOADED then return end
_G.__MILSIGHT_EXPORT_LOADED = true

-- 保存已有回调，后面按顺序串起来（Tacview / AWCSMARK / 其它导出脚本）
local prevLuaExportStart = LuaExportStart
local prevLuaExportAfterNextFrame = LuaExportAfterNextFrame
local prevLuaExportStop = LuaExportStop

local SCRIPT_VERSION = "0.1.1"
local UDP_HOST = "127.0.0.1"
local UDP_PORT = 42700
local STATE_HZ = 60
local STRIP_HZ = 4
local STRIP_POINTS = 8
local STRIP_STEP = 250
local RATE_LOG_INTERVAL = 10.0

package.path = package.path .. ";.\\LuaSocket\\?.lua"
package.cpath = package.cpath .. ";.\\LuaSocket\\?.dll"

local ok_socket, socket = pcall(require, "socket")

local udp = nil
local udp_state = "not initialised"
local sent_count = 0
local send_errors = 0
local last_send_error = ""
local last_rate_log = 0
local last_rate_count = -1

local seq = 0
local strip_seq = 0
local last_state = 0
local last_strip = 0
local last_aircraft = nil
local last_aircraft_time = 0
local first_frame_logged = false
local vel_missing_logged = false
local api_flags = ""
local clock = os.clock


local function dcs_log(level, msg)
    if type(log) == "table" and type(log.write) == "function" then
        pcall(function() log.write("MilSight", level, msg) end)
    end
end

local function now()
    if socket and socket.gettime then
        return socket.gettime()
    end
    return clock()
end

-- ---------------------------------------------------------------------------
-- socket
-- ---------------------------------------------------------------------------

local function start_socket()
    if not ok_socket then
        udp_state = "require('socket') failed: " .. tostring(socket)
        return
    end
    if type(socket) ~= "table" then
        udp_state = "socket module is " .. type(socket)
        return
    end
    if type(socket.udp) ~= "function" then
        udp_state = "socket.udp missing"
        return
    end
    local ok, sock = pcall(socket.udp)
    if not ok or not sock then
        udp_state = "socket.udp() failed: " .. tostring(sock)
        return
    end
    udp = sock
    pcall(function() udp:settimeout(0) end)
    local ok_bind = pcall(function() return udp:setsockname("*", 0) end)
    local ok_peer = pcall(function() return udp:setpeername(UDP_HOST, UDP_PORT) end)
    udp_state = string.format("bind_ok=%s peer_ok=%s", tostring(ok_bind), tostring(ok_peer))
end

local function send(line)
    if not udp then
        return false, "no socket"
    end
    local payload = line .. "\n"
    local ok, n = pcall(function() return udp:send(payload) end)
    if ok and type(n) == "number" and n == #payload then
        sent_count = sent_count + 1
        return true
    end
    local ok2, n2, err2 = pcall(function() return udp:sendto(payload, UDP_HOST, UDP_PORT) end)
    if ok2 and type(n2) == "number" then
        sent_count = sent_count + 1
        return true
    end
    send_errors = send_errors + 1
    last_send_error = tostring(err2 or n or "unknown")
    return false, last_send_error
end

-- ---------------------------------------------------------------------------
-- data collection
-- ---------------------------------------------------------------------------

local function fmt(v)
    if v == nil or v ~= v then return "" end
    return string.format("%.3f", v)
end

local function detect_apis()
    local names = {
        "LoGetSelfData", "LoGetVectorVelocity", "LoGetAltitude",
        "LoGetAltitudeAboveSeaLevel", "LoGetAltitudeAboveGroundLevel",
        "LoGetADIPitchBankYaw", "LoGetModelTime",
        "LoGetCameraPosition", "LoGetCameraFOV", "LoGetFOV", "LoGetViewAngle",
        -- DCS 的 Export.lua 示例里提到过这几个（"SFL test build"）：
        -- LoCreateCameraRequest() 会返回当前相机的 request 表，里面带 fov。
        -- 公开版不一定有，所以只探测、不依赖。
        "LoCreateCameraRequest", "LoForceCamera", "LoGetUserBookmarks",
    }
    local have = {}
    for _, name in ipairs(names) do
        if type(_G[name]) == "function" then
            have[#have + 1] = name
        end
    end
    api_flags = table.concat(have, " ")
end

local function read_self()
    local ok, sd = pcall(LoGetSelfData)
    if not ok or type(sd) ~= "table" then return false end
    local pos = sd.Position
    if type(pos) ~= "table" or type(pos.x) ~= "number" then return false end
    return true, sd, pos
end

-- Always emit exactly nine fields: the camera block that follows is positional,
-- so a missing matrix must not shift it. Empty field = "not available".
local EMPTY_BASIS = ",,,,,,,,,"

local function read_basis(sd)
    local m = sd and sd.PositionAsMatrix
    if type(m) ~= "table" then return EMPTY_BASIS end
    local x, y, z = m.x, m.y, m.z
    if type(x) ~= "table" or type(y) ~= "table" or type(z) ~= "table" then return EMPTY_BASIS end
    if type(x.x) ~= "number" or type(y.y) ~= "number" or type(z.z) ~= "number" then return EMPTY_BASIS end
    return string.format(",%f,%f,%f,%f,%f,%f,%f,%f,%f",
        x.x, x.y, x.z, y.x, y.y, y.z, z.x, z.y, z.z)
end

local function read_aircraft(sd)
    local name = sd and sd.Name
    if type(name) ~= "string" or name == "" then
        return nil
    end
    return name
end

-- ---------------------------------------------------------------------------
-- camera (only needed by the overlay)
-- ---------------------------------------------------------------------------

local CAMERA_FOV_FIELDS = {"fov", "FOV", "viewAngle", "view_angle"}
local CAMERA_FOV_APIS = {"LoGetCameraFOV", "LoGetFOV", "LoGetViewAngle"}
local _fov_api = nil
local _fov_api_checked = false
local _fov_source = ""
local _camera_logged = false
local EMPTY_CAMERA = ",,,,,,,,,,,,,,"

-- DCS builds disagree: some return degrees, some radians, some nothing at all.
local function normalize_fov(value)
    if type(value) ~= "number" or value ~= value then return nil end
    if value > 1.0 and value < 179.0 then return value end
    if value > 0.017 and value <= 3.15 then return math.deg(value) end
    return nil
end

local function find_fov_api()
    if _fov_api_checked then return _fov_api end
    _fov_api_checked = true
    for _, name in ipairs(CAMERA_FOV_APIS) do
        local fn = _G[name]
        if type(fn) == "function" then
            _fov_api = fn
            _fov_source = name
            return fn
        end
    end
    return nil
end

local function camera_diag(reason)
    if _camera_logged then return end
    _camera_logged = true
    dcs_log(log and log.WARNING or 2, "camera unavailable: " .. reason)
end

-- 一次性把 LoCreateCameraRequest() 的返回结构打进 dcs.log：
-- 官方函数表里有这个函数，但公开版是否带 fov、fov 在哪一层要看实际返回。
local _request_probe_logged = false

local function dump_table(t, depth)
    if type(t) ~= "table" or depth > 2 then return "..." end
    local parts = {}
    local count = 0
    for k, v in pairs(t) do
        count = count + 1
        if count > 24 then
            parts[#parts + 1] = "..."
            break
        end
        local tv = type(v)
        if tv == "number" then
            parts[#parts + 1] = tostring(k) .. "=" .. string.format("%.4f", v)
        elseif tv == "table" then
            parts[#parts + 1] = tostring(k) .. "={" .. dump_table(v, depth + 1) .. "}"
        else
            parts[#parts + 1] = tostring(k) .. "=" .. tostring(v)
        end
    end
    return table.concat(parts, ",")
end

local function describe_call(label, fn)
    local ok, res = pcall(fn)
    local fov = "nil"
    if ok and res ~= nil then
        local fok, fval = pcall(function() return res.fov end)
        if fok and fval ~= nil then fov = tostring(fval) end
    end
    local body
    if ok and type(res) == "table" then
        body = dump_table(res, 0)
    else
        body = tostring(res)
    end
    dcs_log(log and log.INFO or 1, string.format(
        "camera probe %s: ok=%s type=%s fov=%s dump={%s}",
        label, tostring(ok), type(res), fov, body))
end

-- 一次任务只打一次：把几个相机相关 API 的返回结构、参数形态、错误信息都写进 dcs.log。
-- 目的：确认公开版到底有没有「读当前 FOV」的入口（LoCreateCameraRequest 等）。
local _probe_count = 0
local function probe_camera_api()
    -- 任务开始时相机还没建好，允许在第一帧再打一次
    if _probe_count >= 2 then return end
    _probe_count = _probe_count + 1

    if type(LoCreateCameraRequest) == "function" then
        describe_call("LoCreateCameraRequest()", function() return LoCreateCameraRequest() end)
        describe_call("LoCreateCameraRequest(\"CameraCockpit\")",
            function() return LoCreateCameraRequest("CameraCockpit") end)
    end
    if type(LoGetUserBookmarks) == "function" then
        describe_call("LoGetUserBookmarks()", function() return LoGetUserBookmarks() end)
    end
    if type(LoGetCameraPosition) == "function" then
        describe_call("LoGetCameraPosition(\"CameraCockpit\")",
            function() return LoGetCameraPosition("CameraCockpit") end)
    end
end

local function read_camera()
    probe_camera_api()
    if type(LoGetCameraPosition) ~= "function" then
        camera_diag("LoGetCameraPosition is " .. type(LoGetCameraPosition))
        return EMPTY_CAMERA
    end
    local ok, c = pcall(LoGetCameraPosition)
    if not ok then
        camera_diag("call failed: " .. tostring(c))
        return EMPTY_CAMERA
    end
    if type(c) ~= "table" then
        camera_diag("returned " .. type(c))
        return EMPTY_CAMERA
    end
    local p, x, y, z = c.p, c.x, c.y, c.z
    if type(p) ~= "table" then
        local keys = {}
        for k in pairs(c) do keys[#keys + 1] = tostring(k) end
        camera_diag("no p field, keys={" .. table.concat(keys, ",") .. "}")
        return EMPTY_CAMERA
    end
    if type(p.x) ~= "number" or type(x) ~= "table" or type(y) ~= "table"
            or type(z) ~= "table" or type(x.x) ~= "number" or type(y.y) ~= "number"
            or type(z.z) ~= "number" then
        camera_diag("p/x/y/z are not numeric vectors")
        return EMPTY_CAMERA
    end

    local fov = nil
    for _, key in ipairs(CAMERA_FOV_FIELDS) do
        fov = normalize_fov(c[key])
        if fov then _fov_source = "camera." .. key break end
    end
    if not fov then
        local fn = find_fov_api()
        if fn then
            local vok, value = pcall(fn)
            if vok then fov = normalize_fov(value) end
        end
    end

    -- 最后的候选：DCS 自带的 LoCreateCameraRequest()（示例里用于“从当前相机建请求”），
    -- 返回表里有 fov（度）。公开版可能没有这个函数，pcall 兜住。
    if not fov and type(LoCreateCameraRequest) == "function" then
        local rok, req = pcall(LoCreateCameraRequest)
        if rok then
            local fok, fval = pcall(function() return req.fov end)
            if fok then fov = normalize_fov(fval) end
            if fov then _fov_source = "LoCreateCameraRequest" end
        end
    end

    if not _camera_logged then
        _camera_logged = true
        local keys = {}
        for k in pairs(c) do keys[#keys + 1] = tostring(k) end
        dcs_log(log and log.INFO or 1, string.format(
            "camera: pos=(%.0f,%.0f,%.0f) fwd=(%.2f,%.2f,%.2f) fov=%s source=%s keys={%s}",
            p.x, p.y, p.z, x.x, x.y, x.z, tostring(fov), tostring(_fov_source),
            table.concat(keys, ",")))
    end

    -- 第 14 字段：相机位置处的地形高（F10 取点用：地图里 p 就是地图焦点，
    -- LoGetAltitude(p.x,p.z) 就是该点地形高；驾驶舱视角时是机下地形，无害）
    local terrain = nil
    if type(LoGetAltitude) == "function" then
        local tok, th = pcall(LoGetAltitude, p.x, p.z)
        if tok and type(th) == "number" and th == th then terrain = th end
    end

    return string.format(",%f,%f,%f,%f,%f,%f,%f,%f,%f,%f,%f,%f,%s,%s",
        p.x, p.y, p.z,
        x.x, x.y, x.z,
        y.x, y.y, y.z,
        z.x, z.y, z.z,
        fov and string.format("%.3f", fov) or "",
        terrain and string.format("%.1f", terrain) or "")
end

local function send_state()
    local ok, sd, pos = read_self()
    if not ok then return end

    local vx, vy, vz = nil, nil, nil
    local vok, vel = pcall(LoGetVectorVelocity)
    if vok and type(vel) == "table" and type(vel.x) == "number" then
        vx, vy, vz = vel.x, vel.y, vel.z
    end
    if vx == nil then
        -- no velocity vector: a solution would be a guess, so send nothing
        if not vel_missing_logged then
            vel_missing_logged = true
            dcs_log(log and log.ERROR or 3,
                "LoGetVectorVelocity returned no vector - MilSight sends no frames")
        end
        return
    end

    local pok, pitch, bank, hdg = pcall(LoGetADIPitchBankYaw)
    if not pok or type(pitch) ~= "number" then
        pitch, bank, hdg = nil, nil, nil
    else
        pitch, bank, hdg = math.deg(pitch), math.deg(bank), math.deg(hdg)
    end

    local mok, msl = pcall(LoGetAltitudeAboveSeaLevel)
    if not mok or type(msl) ~= "number" then msl = nil end
    local aok, agl = pcall(LoGetAltitudeAboveGroundLevel)
    if not aok or type(agl) ~= "number" then agl = nil end
    local gok, gnd = pcall(LoGetAltitude, pos.x, pos.z)
    if not gok or type(gnd) ~= "number" then gnd = nil end

    local tok, t = pcall(LoGetModelTime)
    if not tok or type(t) ~= "number" then t = 0 end

    seq = seq + 1
    send(string.format("MS,%d,%.3f,%.3f,%.3f,%.3f,%s,%s,%s,%s,%s,%s,%s,%s,%s%s%s",
        seq, t, pos.x, pos.y, pos.z,
        fmt(vx), fmt(vy), fmt(vz),
        fmt(pitch), fmt(bank), fmt(hdg),
        fmt(msl), fmt(agl), fmt(gnd),
        read_basis(sd), read_camera()))

    local name = read_aircraft(sd)
    if name and (name ~= last_aircraft or now() - last_aircraft_time > 5.0) then
        last_aircraft = name
        last_aircraft_time = now()
        send("MSA," .. name)
    end

    if not first_frame_logged then
        first_frame_logged = true
        dcs_log(log and log.INFO or 1, "first state frame sent")
    end
end

local ATM_HZ = 1
local atm_seq = 0
local last_atm = -1e9

-- 任务大气：QNH（海平面气压）+ 温度（Weather 模块，或 Mach/TAS 反推）+ 当前气压。
-- 拿不到就少发/不发，接收端自动退回 ISA。
local function send_atmosphere()
    local qnh_pa = nil
    local pok, mmhg = pcall(LoGetBasicAtmospherePressure)
    if pok and type(mmhg) == "number" and mmhg > 100 and mmhg < 900 then
        qnh_pa = mmhg * 133.322387415
    end

    local height_m = nil
    local sok, sd = pcall(LoGetSelfData)
    if sok and type(sd) == "table" and type(sd.Position) == "table" then
        height_m = sd.Position.y
    end

    local temperature_k, pressure_pa, source = nil, nil, ""
    local okw, weather = pcall(require, "Weather")
    if okw and type(weather) == "table" and
            type(weather.getTemperatureAndPressureAtPoint) == "function" and height_m then
        local wok, t_c, p_pa = pcall(weather.getTemperatureAndPressureAtPoint,
            {position = {x = sd.Position.x, y = sd.Position.y, z = sd.Position.z}})
        if wok and type(t_c) == "number" and t_c > -80 and t_c < 60 then
            temperature_k = t_c + 273.15
            if type(p_pa) == "number" and p_pa > 1000 then pressure_pa = p_pa end
            source = "weather"
        end
    end

    if not temperature_k then
        local mok, mach = pcall(LoGetMachNumber)
        local tok, tas = pcall(LoGetTrueAirSpeed)
        if mok and tok and type(mach) == "number" and type(tas) == "number"
                and mach > 1e-4 and tas > 20 then
            local a = tas / mach
            if a > 100 and a < 500 then
                temperature_k = a * a / (1.4 * 287.058)
                source = "mach_tas"
            end
        end
    end

    if not qnh_pa and not temperature_k then return end

    atm_seq = atm_seq + 1
    send(string.format("ATM,%d,%s,%s,%s,%s,%s", atm_seq,
        qnh_pa and string.format("%.1f", qnh_pa) or "",
        temperature_k and string.format("%.2f", temperature_k) or "",
        pressure_pa and string.format("%.1f", pressure_pa) or "",
        height_m and string.format("%.1f", height_m) or "",
        source))
end

-- 当前挂载：LoGetPayloadInfo() 给每站的 CLSID + 数量；1 Hz，内容变化才发。
-- 接收端用它把「当前挂载的武器」排到下拉框最前面；拿不到就退回手动选。
local PAYLOAD_HZ = 1
local payload_seq = 0
local last_payload = -1e9
local last_payload_key = ""
local payload_probe_done = false
local payload_empty_logged = false

-- 一次性诊断：把 LoGetPayloadInfo 的存在性/结构写进 dcs.log，方便定位「收不到挂载」。
local function payload_probe()
    if payload_probe_done then return end
    payload_probe_done = true
    local fn = nil
    if type(LoGetPayloadInfo) == "function" then
        fn = LoGetPayloadInfo
    elseif type(Export) == "table" and type(Export.LoGetPayloadInfo) == "function" then
        fn = Export.LoGetPayloadInfo
    end
    local msg = "payload probe: LoGetPayloadInfo=" .. type(LoGetPayloadInfo)
    if fn == nil then
        dcs_log(log and log.INFO or 1, msg .. " (no api)")
        return
    end
    local ok, info = pcall(fn)
    msg = msg .. " ok=" .. tostring(ok) .. " type=" .. type(info)
    if ok and type(info) == "table" then
        local keys = {}
        for k, v in pairs(info) do keys[#keys + 1] = tostring(k) .. ":" .. type(v) end
        msg = msg .. " keys={" .. table.concat(keys, ",") .. "}"
        if type(info.Stations) == "table" then
            msg = msg .. " stations=" .. tostring(#info.Stations)
            local first = info.Stations[1]
            if type(first) == "table" then
                local sk = {}
                for k, v in pairs(first) do sk[#sk + 1] = tostring(k) .. "=" .. tostring(v) end
                msg = msg .. " first={" .. table.concat(sk, ",") .. "}"
            end
        end
    end
    dcs_log(log and log.INFO or 1, msg)
end

local last_payload_diag = -1e9
local function payload_diag(msg)
    local t = 0
    local ok, mt = pcall(LoGetModelTime)
    if ok and type(mt) == "number" then t = mt end
    if t - last_payload_diag < 10 and t >= last_payload_diag then return end
    last_payload_diag = t
    dcs_log(log and log.INFO or 1, msg)
end

-- 备用通道：LoGetPayloadInfo 返回 nil 时，去任务脚本环境问 Unit.getPayload。
local function mission_payload()
    if type(net) ~= "table" or type(net.dostring_in) ~= "function" then
        return nil, "no net"
    end
    local name = nil
    local sok, sd = pcall(LoGetSelfData)
    if sok and type(sd) == "table" and type(sd.Name) == "string" and sd.Name ~= "" then
        name = sd.Name
    else
        local pok, id = pcall(LoGetPlayerPlaneId)
        if pok and type(id) == "number" then
            local ook, obj = pcall(LoGetObjectById, id)
            if ook and type(obj) == "table" and type(obj.Name) == "string" then name = obj.Name end
        end
    end
    if not name then return nil, "no unit name" end
    local script = string.format([[
local u = Unit.getByName(%q)
if not u then return "" end
local ok, p = pcall(Unit.getPayload, u)
if not ok or type(p) ~= "table" then return "" end
local out = {}
for _, st in ipairs(p.pylons or {}) do
  local c = tonumber(st.count) or 0
  if st.CLSID and c > 0 then out[#out+1] = tostring(st.CLSID) .. "|" .. tostring(c) end
end
return table.concat(out, ",")
]], name)
    local ok, res = pcall(net.dostring_in, "mission", script)
    if not ok or type(res) ~= "string" or res == "" then
        return nil, "mission empty"
    end
    return res, nil
end

local function send_payload()
    payload_probe()
    payload_tick = (payload_tick or 0) + 1
    if payload_tick <= 3 or payload_tick % 10 == 0 then
        local sok2, sd2 = pcall(LoGetSelfData)
        dcs_log(log and log.INFO or 1, string.format(
            "payload tick %d sd=%s pos=%s lpi=%s",
            payload_tick, type(sd2), type(sd2 and sd2.Position), type(LoGetPayloadInfo)))
    end
    if type(LoGetPayloadInfo) ~= "function" then return end
    local ok0, info0 = pcall(LoGetPayloadInfo)
    if not ok0 or type(info0) ~= "table" then
        payload_diag("payload: LoGetPayloadInfo -> " .. type(info0))
        return
    end
    local ok, info = pcall(LoGetPayloadInfo)
    if not ok or type(info) ~= "table" or type(info.Stations) ~= "table" then return end

    local aircraft = ""
    local sok, sd = pcall(LoGetSelfData)
    if sok and type(sd) == "table" and type(sd.TypeName) == "string" then
        aircraft = string.gsub(sd.TypeName, ",", " ")
    end

    local parts, key_parts = {}, {}
    -- DCS 的 Stations 是按站位名（"1","2",…）索引的表，不是数组，必须用 pairs
    for _, st in pairs(info.Stations) do
        local clsid = type(st) == "table" and st.CLSID or nil
        local count = type(st) == "table" and st.count or 0
        if type(clsid) == "string" and clsid ~= ""
                and type(count) == "number" and count > 0 then
            parts[#parts + 1] = string.gsub(clsid, ",", " ") .. "|" .. tostring(count)
            key_parts[#key_parts + 1] = clsid
        end
    end
    if #parts == 0 then
        local res, why = mission_payload()
        if res then
            for token in string.gmatch(res, "[^,]+") do parts[#parts + 1] = token end
            if #parts > 0 then payload_diag("payload: 任务脚本通道 N=" .. #parts) end
        else
            payload_diag("payload: 任务脚本通道不可用（" .. tostring(why) .. "）")
        end
    end
    if #parts == 0 then return end

    local key = aircraft .. "#" .. table.concat(key_parts, ",")
    -- 挂载没变也每 10 秒重发一次：程序可能是在任务加载之后才启动的
    local mt = 0
    local mok, m = pcall(LoGetModelTime)
    if mok and type(m) == "number" then mt = m end
    if key == last_payload_key and (mt - last_payload_time) < 10 then return end
    last_payload_key = key
    last_payload_time = mt

    payload_seq = payload_seq + 1
    send("MSP," .. tostring(payload_seq) .. "," .. aircraft .. "," .. table.concat(parts, ","))
end

local function send_strip()    local ok, sd, pos = read_self()
    if not ok then return end
    local vx, vz = 0, 0
    local vok, vel = pcall(LoGetVectorVelocity)
    if vok and type(vel) == "table" and type(vel.x) == "number" then
        vx, vz = vel.x, vel.z
    end
    local spd = math.sqrt(vx * vx + vz * vz)
    local ux, uz = 1.0, 0.0
    if spd > 5.0 then
        ux, uz = vx / spd, vz / spd
    end
    local parts = { "MST", tostring(strip_seq) }
    local used = 0
    for i = 1, STRIP_POINTS do
        local d = i * STRIP_STEP
        local x = pos.x + ux * d
        local z = pos.z + uz * d
        local hok, h = pcall(LoGetAltitude, x, z)
        if hok and type(h) == "number" then
            parts[#parts + 1] = string.format("%.1f", x)
            parts[#parts + 1] = string.format("%.1f", z)
            parts[#parts + 1] = string.format("%.1f", h)
            used = used + 1
        end
    end
    if used == 0 then return end
    strip_seq = strip_seq + 1
    send(table.concat(parts, ","))
end

-- ---------------------------------------------------------------------------
-- export callbacks
-- ---------------------------------------------------------------------------

function LuaExportStart()
    start_socket()
    detect_apis()
    probe_camera_api()
    local dcs = "unknown"
    pcall(function()
        local v = LoGetVersionInfo()
        if type(v) == "table" and v.ProductVersion then
            dcs = string.format("%d.%d.%d.%d", v.ProductVersion[1], v.ProductVersion[2],
                v.ProductVersion[3], v.ProductVersion[4])
        end
    end)
    local ok, err = send(string.format("MSH,%s,%s,%s", SCRIPT_VERSION, dcs, api_flags))
    dcs_log(log and log.INFO or 1, string.format(
        "export started: socket=%s | first send ok=%s err=%s | apis=[%s]",
        udp_state, tostring(ok), tostring(err), api_flags))

    -- 继续调用之前注册的回调（Tacview / AWCSMARK）
    if prevLuaExportStart then
        pcall(prevLuaExportStart)
    end
end

function LuaExportAfterNextFrame()
    local t = now()
    if t - last_state >= 1.0 / STATE_HZ then
        last_state = t
        pcall(send_state)
    end
    if t - last_strip >= 1.0 / STRIP_HZ then
        last_strip = t
        pcall(send_strip)
    end
    if t - last_atm >= 1.0 / ATM_HZ then
        last_atm = t
        pcall(send_atmosphere)
    end
    if t - last_payload >= 1.0 / PAYLOAD_HZ then
        last_payload = t
        pcall(send_payload)
    end
    if t - last_rate_log >= RATE_LOG_INTERVAL then
        last_rate_log = t
        if sent_count == last_rate_count then
            dcs_log(log and log.WARNING or 2, string.format(
                "send stalled: sent=%d errors=%d last_err=%s", sent_count, send_errors,
                tostring(last_send_error)))
        else
            last_rate_count = sent_count
        end
    end

    -- 继续调用之前注册的回调（Tacview / AWCSMARK）
    if prevLuaExportAfterNextFrame then
        pcall(prevLuaExportAfterNextFrame)
    end
end

function LuaExportStop()
    if udp then
        pcall(function() udp:close() end)
        udp = nil
    end

    -- 继续调用之前注册的回调（Tacview / AWCSMARK）
    if prevLuaExportStop then
        pcall(prevLuaExportStop)
    end
end
