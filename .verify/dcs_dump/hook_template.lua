-- weapdump_hook.lua (v2)
-- Dump predefined_fm / predefined_engine / predefined_warhead from hook env (io+lfs+pcall).
-- Output: %LOCALAPPDATA%\AWACSMARK\weapdump.txt  (written at load and at onSimulationStart)

local lfs = lfs or require('lfs')
local baseDir = os.getenv('LOCALAPPDATA')
if not baseDir or baseDir == '' then baseDir = lfs.writedir() end
local OUT_DIR = baseDir .. '\\AWACSMARK'
local OUT = OUT_DIR .. '\\weapdump.txt'
pcall(lfs.mkdir, OUT_DIR)

local MAX_DEPTH = 6
local function esc(s)
    return '"' .. tostring(s):gsub('\\', '\\\\'):gsub('"', '\\"'):gsub('\n', '\\n') .. '"'
end
local function ser(v, depth)
    depth = depth or 0
    local t = type(v)
    if t == 'table' then
        if depth >= MAX_DEPTH then return '{...}' end
        local keys = {}
        for k in pairs(v) do keys[#keys + 1] = k end
        table.sort(keys, function(a, b)
            if type(a) == type(b) and (type(a) == 'number' or type(a) == 'string') then
                return a < b
            end
            return tostring(a) < tostring(b)
        end)
        local parts = {}
        for _, k in ipairs(keys) do
            local key = (type(k) == 'string') and ('["' .. k .. '"]') or ('[' .. tostring(k) .. ']')
            parts[#parts + 1] = key .. ' = ' .. ser(v[k], depth + 1)
        end
        return '{ ' .. table.concat(parts, ', ') .. ' }'
    elseif t == 'string' then
        return esc(v)
    elseif t == 'number' or t == 'boolean' or t == 'nil' then
        return tostring(v)
    end
    return '<' .. t .. '>'
end

local FM_NAMES = {
__FM__
}
local ENGINE_NAMES = {
__EN__
}
local WARHEAD_NAMES = {
__WH__
}

local function dump(tag)
    local lines = {}
    local ok, err = pcall(function()
        local stamp = ''
        if os and os.date then stamp = os.date('%Y-%m-%d %H:%M:%S') end
        lines[#lines + 1] = 'tag=' .. tag .. '  time=' .. stamp
        lines[#lines + 1] = 'fm=' .. type(predefined_fm) .. ' engine=' .. type(predefined_engine) .. ' warhead=' .. type(predefined_warhead)
        local function one(fn, name, label)
            local okc, v = pcall(fn, name)
            lines[#lines + 1] = '==== ' .. label .. '("' .. name .. '") ===='
            lines[#lines + 1] = okc and ser(v) or ('  <error: ' .. tostring(v) .. '>')
        end
        if type(predefined_fm) == 'function' then
            for _, n in ipairs(FM_NAMES) do one(predefined_fm, n, 'predefined_fm') end
        end
        if type(predefined_engine) == 'function' then
            for _, n in ipairs(ENGINE_NAMES) do one(predefined_engine, n, 'predefined_engine') end
        end
        if type(predefined_warhead) == 'function' then
            for _, n in ipairs(WARHEAD_NAMES) do one(predefined_warhead, n, 'predefined_warhead') end
        end
    end)
    lines[#lines + 1] = 'ok=' .. tostring(ok) .. '  err=' .. tostring(err)
    local text = table.concat(lines, '\n')
    local okw, f = pcall(io.open, OUT, 'w')
    if okw and f then pcall(function() f:write(text); f:close() end) end
end

dump('load')
local API = Sim or DCS
local cb = {}
function cb.onSimulationStart() dump('sim-start') end
if API and API.setUserCallbacks then API.setUserCallbacks(cb) end