-- ============================================================================
-- awacsmart/AwacsMarkCue.lua — 读取 AWACSMARK 写的命令文件，驱动 Jester
--
-- 命令文件（由 AWACSMARK 原子写入，只取最后一行）：
--   <seq>|<epoch_ms>|<CMD>|<k=v;k=v>
--   CUE   az=12.5;range=28.4;dalt=8500   游标方位 + 天线俯仰（必要时自动调量程）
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
local Interactions = require('base.Interactions')
local Api = require('radar.Api')
local MoveRadarCursor = require('radar.MoveRadarCursor')
local MoveRadarAntenna = require('radar.MoveRadarAntenna')
local PaveSpike = require('other.PaveSpike')
local Config = require('awacsmart.Config')

local Cue = Class(Behavior)

-- 雷达量程档位（与 MoveRadarCursor:GetCurrentDisplayRange 一致）
local DISPLAY_RANGES_NM = { 5, 10, 25, 50, 100, 200 }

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

    -- CUE 的状态机：{ az, range, dalt, wait_at, attempts }
    self.request = nil
    self.range_attempts = 0

    self.aaplus_checked = false
    self.has_agplus = (package.loaded['agplus.Suite'] ~= nil)
        or (pcall(require, 'agplus.Suite') and true or false)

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

    if self.has_agplus then
        log('检测到 A/G+，地面目标仍由它的轮盘管理')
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

-- ---- 雷达状态 ------------------------------------------------------------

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

function Cue:SwitchRadarOn()
    local task = Task:new()
    task:ClickFast('Screen Mode', 'radar')
        :ClickFast('Radar Power', 'OPER')
        :ClickFast('Radar Mode', 'RDR')
    GetJester():AddTask(task)
    log('雷达未就绪，已发送切屏/上电')
end

function Cue:CurrentDisplayIndex()
    local ok, index = pcall(function()
        return GetProperty('/Radar/Digital Scan Converter Group Screen', 'Display Range').value
    end)
    if ok and type(index) == 'number' then
        return index
    end
    return 2
end

function Cue:DesiredDisplayIndex(range_nm)
    local wanted = range_nm * 1.02
    for index, nm in ipairs(DISPLAY_RANGES_NM) do
        if nm >= wanted then
            return index - 1
        end
    end
    return #DISPLAY_RANGES_NM - 1
end

function Cue:ClickRange(index, reverse)
    local count = #DISPLAY_RANGES_NM
    local value = index / (count - 1)
    if reverse then
        value = 1.0 - value
    end
    pcall(function()
        ClickRaw(Interactions.devices.RADAR,
                 Interactions.device_commands.RADAR_Range_Knob_RIO, value)
    end)
    log(string.format('调量程 -> %d NM (value=%.2f%s)',
        DISPLAY_RANGES_NM[index + 1] or 0, value, reverse and ', reversed' or ''))
end

-- ---- 指令 ----------------------------------------------------------------

function Cue:BeginCue(az, range, dalt)
    self.request = { az = az, range = range, dalt = dalt,
                     wait_at = now_seconds(), attempts = 0 }
    self.aaplus_checked = self.aaplus_checked or self:HandOverAaPlus()
    self:StepCue()
end

function Cue:StepCue()
    local req = self.request
    if not req then
        return
    end

    if not self:RadarReady() then
        self:SwitchRadarOn()
        req.wait_at = now_seconds() + 2.0
        return
    end

    if Config.AUTO_RANGE == false then
        self:ApplyCue(req.az, req.range, req.dalt)
        self.request = nil
        return
    end

    local desired = self:DesiredDisplayIndex(req.range)
    if self:CurrentDisplayIndex() >= desired then
        self:ApplyCue(req.az, req.range, req.dalt)
        self.request = nil
        return
    end

    -- 量程不够：先调档，等 0.35 s 再检查
    self:ClickRange(desired, req.attempts % 2 == 1)
    req.wait_at = now_seconds() + 0.35
end

function Cue:ApplyCue(az, range, dalt)
    local cursor, antenna = self:GetBehaviors()
    if not cursor or not antenna then
        log('雷达 behavior 尚未注册')
        return
    end
    cursor:MoveCursorTo(deg(az), nm(range))
    antenna:MoveAntennaTo(nm(range), ft(dalt), true)
    log(string.format('cue az=%.1f rng=%.1f dalt=%.0f', az, range, dalt))
end

function Cue:HandOverAaPlus()
    if Config.AA_PLUS_PILOT == false then
        return true
    end
    local ok, Director = pcall(require, 'aaplus.Director')
    if not ok or type(Director) ~= 'table' or not Director.Get then
        return true
    end
    local director = Director.Get()
    if director and director.SetMode then
        pcall(function() director:SetMode('PILOT') end)
        log('A/A+ 已切到 PILOT，避免抢雷达')
    end
    return true
end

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
    self.request = nil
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
        self:BeginCue(p.az, p.range, p.dalt)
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

    -- CUE 状态机：等待雷达上电 / 量程切换
    if self.request and now >= self.request.wait_at then
        if self:RadarReady() then
            local desired = self:DesiredDisplayIndex(self.request.range)
            if self:CurrentDisplayIndex() >= desired then
                self:ApplyCue(self.request.az, self.request.range, self.request.dalt)
                self.request = nil
            elseif self.request.attempts < 2 then
                self.request.attempts = self.request.attempts + 1
                self:StepCue()
            else
                log('量程切换失败，按当前量程直接指向')
                self:ApplyCue(self.request.az, self.request.range, self.request.dalt)
                self.request = nil
            end
        elseif now > self.request.wait_at + 2.5 then
            -- 雷达一直没就绪：再切一次，避免永远卡住
            self:SwitchRadarOn()
            self.request.wait_at = now + 2.0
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
