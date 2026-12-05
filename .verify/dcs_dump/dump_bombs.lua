-- dump_bombs.lua — read-only extraction of DCS bomb declarations from the game's own Lua.
-- Run with:  luae.exe dump_bombs.lua
-- Sandboxes the weapon-pack Lua files, captures every declare_weapon(t) table,
-- writes F:\AWCSMARK\.verify\dcs_dump\dcs_bombs.csv
-- No game run, no changes to the game or to AWCSMARK.

local OUT = [[F:\AWCSMARK\.verify\dcs_dump\dcs_bombs.csv]]
local ROOT = [[E:\Eagle Dynamics\DCS World\CoreMods\aircraft\AircraftWeaponPack\]]

-- magic value: callable / indexable / arithmetic-safe
local M = {}
M.__index = function() return M end
M.__call = function() return M end
M.__add = function() return M end
M.__sub = function() return M end
M.__mul = function() return M end
M.__div = function() return M end
M.__mod = function() return M end
M.__pow = function() return M end
M.__unm = function() return M end
M.__concat = function(a, b) return tostring(a) .. tostring(b) end
M.__eq = function() return false end
M.__lt = function() return false end
M.__le = function() return false end
M.__tostring = function() return "<stub>" end
setmetatable(M, M)

local CAPTURE = {}
local function num(v)
    if type(v) == "number" then return v end
    if type(v) == "string" then return tonumber(v) or "" end
    return ""
end
local function arr(v)
    if type(v) ~= "table" then return "" end
    local out = {}
    for i = 1, 8 do
        local x = v[i]
        if type(x) ~= "number" then break end
        out[#out + 1] = tostring(x)
    end
    return table.concat(out, ",")
end
local function q(v) return "\"" .. tostring(v or ""):gsub("\"", "\"\"") .. "\"" end
local function str(v)
    if v == nil then return "" end
    if type(v) == "string" then return v end
    if type(v) == "number" then return tostring(v) end
    return ""
end

local function ser(v, depth)
    depth = depth or 0
    if depth > 8 then return "{...}" end
    local t = type(v)
    if t == "table" then
        local keys = {}
        for k in pairs(v) do
            if type(k) == "string" or type(k) == "number" then keys[#keys + 1] = k end
        end
        table.sort(keys, function(a, b) return tostring(a) < tostring(b) end)
        local out = {}
        for _, k in ipairs(keys) do
            local kk = type(k) == "string" and ("[" .. string.format("%q", k) .. "]") or ("[" .. tostring(k) .. "]")
            out[#out + 1] = kk .. "=" .. ser(v[k], depth + 1)
        end
        return "{" .. table.concat(out, ",") .. "}"
    elseif t == "string" then
        local e = tostring(v):gsub("\\", "\\\\"):gsub("\"", "\\\""):gsub("\n", "\\n"):gsub("\r", "\\r"):gsub("\t", "\\t")
        return "\"" .. e .. "\""
    elseif t == "number" or t == "boolean" then
        return tostring(v)
    end
    return "nil"
end
local function capture(t)
    if type(t) ~= "table" then return end
    local fm = type(t.fm) == "table" and t.fm or {}
    local rec = {
        name = str(t.name),
        user = str(t.user_name or t.displayName),
        cls = str(t.class_name),
        scheme = str(t.scheme),
        mass = num(t.mass),
        fm_mass = num(fm.mass),
        caliber = num(fm.caliber),
        cx_coeff = arr(fm.cx_coeff),
        cx0n = (type(fm.Cx0) == "table") and #fm.Cx0 or 0,
        cx_factor = num(t.cx_factor),
        open_delay = num(t.open_delay),
        chute_open = num(t.chute_open_time),
        chute_cut = num(t.chute_cut_time),
        chute_diam = num(t.chute_diam),
        chute_cx = num(t.chute_cx),
        L = num(fm.L),
        Ma = num(fm.Ma),
        Mw = num(fm.Mw),
        I = num(fm.I),
        full = ser(t),
        wh = (type(t.warhead) == "table" and type(t.warhead.__whname) == "string") and t.warhead.__whname or "",
        eng_total = (type(t.engine) == "table" and tonumber(t.engine.total_mass)) or "",
        eng_fuel = (type(t.engine) == "table" and tonumber(t.engine.fuel_mass)) or "",
        eng_imp = (type(t.engine) == "table" and tonumber(t.engine.impulse)) or "",
        eng_work = (type(t.engine) == "table" and tonumber(t.engine.work_time)) or "",
        base_fm = (type(t.fm) == "table" and tonumber(t.fm.mass)) or "",
        engname = (type(t.engine) == "table" and type(t.engine.__engname) == "string") and t.engine.__engname or "",
    }
    CAPTURE[#CAPTURE + 1] = rec
end

local env = setmetatable({}, {
    __index = function(_, k)
        local real = _G[k]
        if real ~= nil then return real end
        return M
    end,
})

env._G = env
env.print = function() end
env.declare_weapon = capture
env.declare_loadout = function() end
env.declare_plugin = function() end
env.declare_gun = function() end
env.mount_vfs_model_path = function() end
env.mount_vfs_texture_path = function() end
env.mount_vfs_sound_path = function() end
env.mount_vfs_extra_path = function() end
env.plugin_done = function() end
env.current_mod_path = ROOT
env.env = { info = function() end, warn = function() end, error = function() end }
local function deepcopy(dst, src)
    for k, v in pairs(src) do
        if type(v) == "table" then
            dst[k] = {}
            deepcopy(dst[k], v)
        else
            dst[k] = v
        end
    end
    return dst
end
env.copy_recursive = deepcopy
env.deepcopy = function(t) return deepcopy({}, t) end
env.table_copy = function(t) return deepcopy({}, t) end
env.clone = function(t) return deepcopy({}, t) end
env.merge_tables = function(dst, src) return deepcopy(dst, src) end
env.predefined_warhead = function(n) return { mass = 0, length = 0, caliber = 0, __whname = n } end
env.predefined_fm = function() return {} end
env.predefined_engine = function(n) return setmetatable({ total_mass = 0, length = 0, work_time = 0, induced_RPS = 7, __engname = n }, { __add = function() return 0 end, __sub = function() return 0 end, __mul = function() return 0 end, __div = function() return 0 end, __mod = function() return 0 end, __pow = function() return 0 end, __unm = function() return 0 end, __index = function() return 0 end }) end
env.require = function() return M end
env._ = function(s) if type(s) == "string" then return s end return tostring(s) end
env.gettext = env._
env.N_ = function(s) return s end
env.loc = function(s) return s end


local function run(path)
    local chunk, err = loadfile(path)
    if not chunk then
        io.stderr:write("load error ", path, ": ", tostring(err), "\n")
        return
    end
    setfenv(chunk, env)
    local ok, e = pcall(chunk)
    if not ok then
        io.stderr:write("run error ", path, ": ", tostring(e), "\n")
    end
end

-- Warm the predefined_* caches: the real functions may only accept cached names.












-- 直接跑 entry.lua：它会 dofile 所有武器文件并调用各级声明函数
env.dofile = run
run(ROOT .. "entry.lua")

local f = assert(io.open(OUT, "w"))
f:write("name,user,class,scheme,mass,fm_mass,caliber,cx_coeff,cx0n,cx_factor,open_delay,chute_open,chute_cut,chute_diam,chute_cx,L,Ma,Mw,I,full,wh,eng_total,eng_fuel,eng_imp,eng_work,base_fm,engname\n")
for _, r in ipairs(CAPTURE) do
    f:write(table.concat({
        q(r.name), q(r.user), q(r.cls), q(r.scheme), r.mass, r.fm_mass, r.caliber,
        '"' .. r.cx_coeff .. '"', r.cx0n, r.cx_factor, r.open_delay,
        r.chute_open, r.chute_cut, r.chute_diam, r.chute_cx, r.L, r.Ma, r.Mw, r.I, q(r.full), q(r.wh), r.eng_total, r.eng_fuel, r.eng_imp, r.eng_work, r.base_fm, q(r.engname),
    }, ","), "\n")
end
f:close()
io.stderr:write("captured ", tostring(#CAPTURE), " weapons -> ", OUT, "\n")
