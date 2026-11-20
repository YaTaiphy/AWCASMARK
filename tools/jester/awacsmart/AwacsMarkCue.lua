-- ============================================================================
-- awacsmart/AwacsMarkCue.lua — 读取 AWACSMARK 写的命令文件，驱动 Jester
--
-- 命令文件（由 AWACSMARK 原子写入，只取最后一行）：
--   <seq>|<epoch_ms>|<CMD>|<k=v;k=v>
--   CUE   az=12.5;range=28.4;dalt=8500   游标方位 + 天线俯仰（必要时自动调量程）
--   LOCK                                  锁定游标下目标
--   CLEAR                                 归中/取消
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
    _G.awacsmart_manual_until = nil

    -- 调试日志：Saved Games\DCS_F4E\jester\mods\awacsmart\awacsmart.log
    self.log_path = nil
    self.last_debug_at = 0
    if Config.DEBUG_SCAN and Config.SAVED_GAMES and Config.SAVED_GAMES ~= '' then
        self.log_path = Config.SAVED_GAMES
            .. '\\DCS_F4E\\jester\\mods\\awacsmart\\awacsmart.log'
        pcall(function()
            local f = io.open(self.log_path, 'w')
            if f then f:close() end
        end)
        self:Debug('loaded')
    end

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

-- ---- 调试日志 ------------------------------------------------------------

function Cue:Debug(fmt, ...)
    if not self.log_path then
        return
    end
    local text
    if select('#', ...) > 0 then
        local ok, formatted = pcall(string.format, fmt, ...)
        text = ok and formatted or tostring(fmt)
    else
        text = tostring(fmt)
    end
    pcall(function()
        local f = io.open(self.log_path, 'a')
        if f then
            f:write(text .. '\n')
            f:close()
        end
    end)
end

function Cue:DebugState(tag)
    if not self.log_path then
        return
    end
    local parts = { string.format('%s t=%.1f', tag, now_seconds()) }
    local ok, State = pcall(require, 'radar.State')
    if ok and type(State) == 'table' then
        parts[#parts + 1] = 'phase=' .. tostring(State.current_phase)
        parts[#parts + 1] = 'zone=' .. tostring(
            State.current_scan_zone and State.current_scan_zone.name)
        parts[#parts + 1] = 'req=' .. tostring(State.pilot_requested_scan_zone ~= nil)
        parts[#parts + 1] = 'focus=' .. tostring(State.is_auto_focus_allowed)
    end
    local cursor, antenna = self:GetBehaviors()
    if cursor then
        local okx, current_x = pcall(function() return cursor.current_cursor_x end)
        local okd, desired_x = pcall(function() return cursor.desired_cursor_x end)
        parts[#parts + 1] = string.format('cx=%.2f/%.2f',
            okx and current_x or -9, okd and desired_x or -9)
    end
    if antenna then
        local okd, desired = pcall(function()
            return antenna.desired_antenna_degrees:ConvertTo(deg).value
        end)
        local okc, current = pcall(function()
            return antenna.current_antenna_degrees:ConvertTo(deg).value
        end)
        parts[#parts + 1] = string.format('desired=%.1f current=%.1f',
            okd and desired or -999, okc and current or -999)
    end
    local okt, tracking = pcall(function()
        return require('radar.Api').IsInTrackState()
    end)
    parts[#parts + 1] = 'track=' .. tostring(okt and tracking)
    self:Debug(table.concat(parts, ' '))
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
    -- 冷却：避免雷达迟迟不就绪时反复压任务把 Jester 的任务队列塞满
    local now = now_seconds()
    if now - (self.last_switch_at or 0) < 3 then
        return
    end
    self.last_switch_at = now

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
                     wait_at = now_seconds(), attempts = 0, retries = 0 }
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
        self:RequestDirectedScan(req.az, req.range, req.dalt)
        self.request = nil
        return
    end

    local desired = self:DesiredDisplayIndex(req.range)
    if self:CurrentDisplayIndex() >= desired then
        self:RequestDirectedScan(req.az, req.range, req.dalt)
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
    cursor:MoveCursorTo(deg(az), NM(range))
    antenna:MoveAntennaTo(NM(range), ft(dalt), true)
    log(string.format('cue az=%.1f rng=%.1f dalt=%.0f', az, range, dalt))
end

-- 让 Jester 自己去扫这个方位/高度：用 stock 的「飞行员请求扫描区」接口
-- （轮盘 Radar > Scan Zone 走的是同一条路：State.pilot_requested_scan_zone）。
-- 这样他保持自主扫描、IFF、目标识别，只是把扫描高度固定在我们点的值，
-- 不会像直接 MoveAntennaTo 那样下一帧就被 UpdateTargetHighlight 拉回去。
function Cue:RequestDirectedScan(az, range, dalt)
    local ok, State = pcall(require, 'radar.State')
    if not ok or type(State) ~= 'table' then
        self:ApplyCue(az, range, dalt)
        return
    end

    self:DebugState('cue-before')
    pcall(function() State.Reset() end)

    self.manual_zone = {
        name = 'CUSTOM',
        az = deg(az),
        range = NM(range),
        altitude = ft(dalt),
        is_relative = true,
    }
    State.pilot_requested_scan_zone = self.manual_zone
    self.manual_until = now_seconds() + (Config.DIRECTED_SCAN_SECONDS or 90)
    _G.awacsmart_manual_until = self.manual_until

    local cursor, antenna = self:GetBehaviors()

    -- 手动期间屏蔽 stock 的“无高亮就把 TDC 拉回中心”，否则 MoveCursorTo 一秒内被清掉。
    -- 只影响 ClearTarget；Jester 自己发现目标时仍会 FollowTarget 把游标带过去。
    if cursor and not self.cursor_clear_original then
        self.cursor_behavior = cursor
        self.cursor_clear_original = cursor.ClearTarget
        cursor.ClearTarget = function(instance, ...)
            local until_t = rawget(_G, 'awacsmart_manual_until')
            if until_t and now_seconds() < until_t then
                return
            end
            return self.cursor_clear_original(instance, ...)
        end
    end

    if cursor then pcall(function() cursor:MoveCursorTo(deg(az), NM(range)) end) end
    if antenna then pcall(function() antenna:MoveAntennaTo(NM(range), ft(dalt), true) end) end

    self:DebugState('cue-after')
    log(string.format('directed scan az=%.1f rng=%.1f dalt=%.0f', az, range, dalt))
end

function Cue:EndDirectedScan()
    _G.awacsmart_manual_until = nil
    -- 先恢复被临时改写的 ClearTarget，再让 Reset 正常清场
    if self.cursor_behavior and self.cursor_clear_original then
        pcall(function()
            self.cursor_behavior.ClearTarget = self.cursor_clear_original
        end)
    end
    self.cursor_behavior = nil
    self.cursor_clear_original = nil

    local ok, State = pcall(require, 'radar.State')
    if ok and type(State) == 'table' then
        pcall(function() State.Reset() end)
    end
    self:DebugState('end')
    self.manual_zone = nil
    self.manual_until = nil
    log('directed scan ended, back to normal scan')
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
    self:EndDirectedScan()
    local cursor, antenna = self:GetBehaviors()
    if cursor then pcall(function() cursor:ClearTarget() end) end
    if antenna then pcall(function() antenna:ClearTarget() end) end
    self.request = nil
    log('cleared')
end


-- ---- 分发 ----------------------------------------------------------------

function Cue:Handle(line)
    local parts = split_pipe(line)
    if #parts < 3 then
        return
    end

    -- 不用 seq 做单调判断：AWACSMARK 每次启动 seq 从 1 重新开始，
    -- 旧文件的 seq 可能更大。重复由 last_text 比较负责。
    self.last_seq = tonumber(parts[1]) or 0

    local cmd = string.upper(parts[3] or '')
    local p = parse_params(parts[4])

    if cmd == 'CUE' and p.az and p.range and p.dalt then
        self:BeginCue(p.az, p.range, p.dalt)
    elseif cmd == 'LOCK' then
        self:DoLock()
    elseif cmd == 'CLEAR' then
        self:DoClear()

    else
        log('unknown command: ' .. tostring(cmd))
    end
end

-- ---- Tick ----------------------------------------------------------------

-- 任何异常都不能抛回 Jester：它的 TickBehaviors 没有 pcall，
-- 我们抛一次就会让当帧所有 behavior（含 Jester 的轮盘/键盘输入）全部停摆。
function Cue:Tick()
    local ok, err = pcall(self.TickBody, self)
    if not ok then
        local now = now_seconds()
        if not self.last_error_at or now - self.last_error_at > 5 then
            self.last_error_at = now
            log('tick error: ' .. tostring(err))
        end
    end
end

function Cue:TickBody()
    local now = now_seconds()

    -- CUE 状态机：等待雷达上电 / 量程切换
    if self.request and now >= self.request.wait_at then
        if self:RadarReady() then
            local desired = self:DesiredDisplayIndex(self.request.range)
            if self:CurrentDisplayIndex() >= desired then
                self:RequestDirectedScan(self.request.az, self.request.range, self.request.dalt)
                self.request = nil
            elseif self.request.attempts < 2 then
                self.request.attempts = self.request.attempts + 1
                self:StepCue()
            else
                log('量程切换失败，按当前量程直接指向')
                self:RequestDirectedScan(self.request.az, self.request.range, self.request.dalt)
                self.request = nil
            end
        elseif now > self.request.wait_at + 2.5 then
            -- 雷达一直没就绪：最多重试 3 次，避免无限压任务
            self.request.retries = (self.request.retries or 0) + 1
            if self.request.retries > 3 then
                log('雷达长时间未就绪，放弃本次指向')
                self.request = nil
            else
                self:SwitchRadarOn()
                self.request.wait_at = now + 2.0
            end
        end
    end

    -- 手动指向到期 → 恢复默认扫描；期间 Jester 自己清掉了请求就再补上
    if self.manual_until then
        if now >= self.manual_until then
            self:EndDirectedScan()
        else
            local ok, State = pcall(require, 'radar.State')
            if ok and type(State) == 'table' and self.manual_zone then
                -- 每帧重申扫描区，避免 Jester 一轮结束后切回默认区
                State.pilot_requested_scan_zone = self.manual_zone

                -- 没有高亮目标时，把 TDC 重新压回点击方位（Jester 自己发现目标时让路）
                local cursor = self:GetBehaviors()
                if cursor and State.target_to_highlight == nil then
                    pcall(function()
                        cursor:MoveCursorTo(self.manual_zone.az,
                                            self.manual_zone.range)
                    end)
                end
            end
            if now - (self.last_debug_at or 0) >= 1 then
                self.last_debug_at = now
                self:DebugState('tick')
            end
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
