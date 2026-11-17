-- ============================================================================
-- awacsmart/AwacsMarkCue.lua — 读取 AWACSMARK 写的命令文件，驱动 Jester
--
-- 命令文件（由 AWACSMARK 原子写入，只取最后一行）：
--   <seq>|<epoch_ms>|<CMD>|<k=v;k=v>
--   CUE   az=12.5;range=28.4;dalt=8500   游标方位 + 天线俯仰
--   LOCK                                  锁定游标下目标
--   CLEAR                                 归中/取消
--   POD_READY                             吊舱上电开罩
--   POD_LOCK                              锁定并照射 2 s
--
-- 依赖：Jester 的 Lua 必须能读文件（Scripts\MissionScripting.lua 注释掉
--       sanitizeModule('io')），见 INSTALL.md。
-- ============================================================================

local Class = require('base.Class')
local Behavior = require('base.Behavior')
local Task = require('base.Task')
local Utilities = require('base.Utilities')
local Api = require('radar.Api')
local MoveRadarCursor = require('radar.MoveRadarCursor')
local MoveRadarAntenna = require('radar.MoveRadarAntenna')
local PaveSpike = require('other.PaveSpike')
local Config = require('awacsmart.Config')

local Cue = Class(Behavior)

-- ---------------------------------------------------------------------------
-- 小工具
-- ---------------------------------------------------------------------------

local function log(msg)
    if Config.LOG then
        pcall(Log, '[awacsmart] ' .. tostring(msg))
    end
end

local function now_seconds()
    local ok, value = pcall(function()
        local raw = Utilities.GetTime().mission_time
        if type(raw) == 'number' then
            return raw
        end
        return raw:ConvertTo(s).value
    end)
    if ok and type(value) == 'number' then
        return value
    end
    return 0
end

local function split_pipe(line)
    local parts = {}
    for part in string.gmatch(line or '', '([^|]+)') do
        parts[#parts + 1] = part
    end
    return parts
end

local function parse_params(text)
    local params = {}
    for key, value in string.gmatch(text or '', '([%w_]+)=([%-%d%.]+)') do
        params[key] = tonumber(value)
    end
    return params
end

-- ---------------------------------------------------------------------------
-- Behavior
-- ---------------------------------------------------------------------------

function Cue:Constructor()
    Behavior.Constructor(self)

    self.last_seq = 0
    self.last_text = nil
    self.last_poll = 0
    self.pending = nil

    -- 依次尝试：配置里的路径、%USERPROFILE%\Saved Games
    self.dirs = {}
    if Config.SAVED_GAMES and Config.SAVED_GAMES ~= '' then
        self.dirs[#self.dirs + 1] = Config.SAVED_GAMES
    end
    local profile = nil
    pcall(function() profile = os.getenv('USERPROFILE') end)
    if profile and profile ~= '' then
        self.dirs[#self.dirs + 1] = profile .. '\\Saved Games'
    end

    -- 把文件里已有的最后一行“吃掉”，避免重开任务时重放旧指令
    local line = self:ReadLine()
    if line then
        self.last_text = line
        local parts = split_pipe(line)
        self.last_seq = tonumber(parts[1]) or 0
    end
end

-- ---- 文件 ----------------------------------------------------------------

function Cue:PathFor(base)
    return base .. '\\DCS_F4E\\jester\\mods\\awacsmart\\cmd.txt'
end

function Cue:ReadLine()
    for _, base in ipairs(self.dirs) do
        local file = io.open(self:PathFor(base), 'r')
        if file then
            local line = nil
            for text in file:lines() do
                line = text
            end
            file:close()
            if line and #line > 0 then
                return line
            end
        end
    end
    return nil
end

-- ---- 雷达 ----------------------------------------------------------------

function Cue:GetBehaviors()
    local jester = GetJester()
    return jester.behaviors[MoveRadarCursor], jester.behaviors[MoveRadarAntenna]
end

function Cue:RadarReady()
    local ok, ready = pcall(function()
        local cockpit = GetJester():GetCockpit()
        local screen = cockpit:GetManipulator('Screen Mode'):GetState()
        local power = cockpit:GetManipulator('Radar Power'):GetState()
        return screen == 'radar' and (power == 'OPER' or power == 'EMER')
    end)
    return ok and ready
end

function Cue:ApplyCue(az, range, dalt)
    local cursor, antenna = self:GetBehaviors()
    if not cursor or not antenna then
        log('radar behaviors not registered yet')
        return
    end
    cursor:MoveCursorTo(deg(az), nm(range))
    antenna:MoveAntennaTo(nm(range), ft(dalt), true)
    log(string.format('cue az=%.1f rng=%.1f dalt=%.0f', az, range, dalt))
end

function Cue:EnsureRadarAndCue(az, range, dalt)
    if self:RadarReady() then
        self:ApplyCue(az, range, dalt)
        return
    end
    self.pending = { az = az, range = range, dalt = dalt,
                     at = now_seconds() + 2.0 }
    local task = Task:new()
    task:ClickFast('Screen Mode', 'radar')
        :ClickFast('Radar Power', 'OPER')
        :ClickFast('Radar Mode', 'RDR')
    GetJester():AddTask(task)
    log('radar not ready, switching to RDR')
end

-- ---- 其它指令 ------------------------------------------------------------

function Cue:DoLock()
    local task = Task:new()
    Api.LockTargetUnderCursor(task)
    GetJester():AddTask(task)
    log('lock requested')
end

function Cue:DoClear()
    local cursor, antenna = self:GetBehaviors()
    if cursor then pcall(function() cursor:ClearTarget() end) end
    if antenna then pcall(function() antenna:ClearTarget() end) end
    self.pending = nil
    log('cleared')
end

function Cue:DoPodReady()
    local task = Task:new()
    PaveSpike.SetOperatingMode(task, 'ready')
    GetJester():AddTask(task)
    log('pod ready requested')
end

function Cue:DoPodLock()
    local task = Task:new()
    PaveSpike.LockAndLaseFor(task, s(2))
    GetJester():AddTask(task)
    log('pod lock requested')
end

-- ---- 分发 ----------------------------------------------------------------

function Cue:Handle(line)
    local parts = split_pipe(line)
    if #parts < 3 then
        return
    end

    local seq = tonumber(parts[1])
    if not seq or seq <= self.last_seq then
        return
    end
    self.last_seq = seq

    local cmd = string.upper(parts[3] or '')
    local p = parse_params(parts[4])

    if cmd == 'CUE' and p.az and p.range and p.dalt then
        self:EnsureRadarAndCue(p.az, p.range, p.dalt)
    elseif cmd == 'LOCK' then
        self:DoLock()
    elseif cmd == 'CLEAR' then
        self:DoClear()
    elseif cmd == 'POD_READY' then
        self:DoPodReady()
    elseif cmd == 'POD_LOCK' then
        self:DoPodLock()
    else
        log('unknown command: ' .. tostring(cmd))
    end
end

-- ---- Tick ----------------------------------------------------------------

function Cue:Tick()
    local now = now_seconds()

    if self.pending and now >= self.pending.at then
        if self:RadarReady() then
            self:ApplyCue(self.pending.az, self.pending.range, self.pending.dalt)
            self.pending = nil
        elseif now > self.pending.at + 3.0 then
            self.pending = nil
        end
    end

    if now - self.last_poll < (Config.POLL_INTERVAL or 0.25) then
        return
    end
    self.last_poll = now

    local line = self:ReadLine()
    if not line or line == self.last_text then
        return
    end
    self.last_text = line
    self:Handle(line)
end

Cue:Seal()
return Cue
