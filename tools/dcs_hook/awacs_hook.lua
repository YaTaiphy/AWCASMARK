-- ============================================================================
-- awacs_hook.lua — DCS 用户钩子：把游戏内文字通报原样落盘
--
-- 安装
--   复制到 <Saved Games>\<DCS 变体>\Scripts\Hooks\awacs_hook.lua
--   （与 TacviewGameGUI.lua / DCS-SRS-hook.lua 同目录；DCS 启动时按文件名排序加载，
--     运行中新增或修改不生效，必须重启游戏）
--
-- 输出
--   %LOCALAPPDATA%\AWACSMARK\messages.log
--   与 Saved Games 的位置无关 —— 用户把存档目录搬到哪个盘都不影响读取。
--
-- 格式（TAB 分隔，一行一条）
--   M <epoch> <trigger|radio|chat> <转义后的文本>
--   H <epoch> <modelTime>          心跳，每 5 s 一行
--   R                              日志因超限被截断
--
-- 体积控制（不会无限增长）
--   * 每次任务开始 onSimulationStart 时截断重写；
--   * 累计写入超过 1 MB 时截断并写一行 R；
--   * 心跳每 5 s 一行（约 10 字节）。
--
-- 依据：API\Sim_ControlAPI.md —— 用户钩子加载进 GUI Lua 状态，
--       回调通过 Sim.setUserCallbacks / DCS.setUserCallbacks 注册。
-- ============================================================================

local lfs = lfs or require('lfs')
local API = Sim or DCS

-- ---- 路径 ------------------------------------------------------------------

local baseDir = os.getenv('LOCALAPPDATA')
if not baseDir or baseDir == '' then
    baseDir = lfs.writedir()          -- 兜底：极少见，LOCALAPPDATA 一定存在
end
local OUT_DIR = baseDir .. '\\AWACSMARK'
local OUT_PATH = OUT_DIR .. '\\messages.log'

pcall(lfs.mkdir, OUT_DIR)             -- 已存在会返回 nil, "File exists"，忽略

-- ---- 文件与计数 ------------------------------------------------------------

local file = nil
local bytesWritten = 0
local MAX_BYTES = 1024 * 1024         -- 1 MB
local lastBeat = 0
local BEAT_INTERVAL = 5               -- 秒

local function closeFile()
    if file then
        pcall(function() file:close() end)
        file = nil
    end
end

local function openFile(mode)
    closeFile()
    bytesWritten = 0
    local ok, f = pcall(io.open, OUT_PATH, mode or 'w')
    if ok and f then
        file = f
        if mode == 'a' then
            -- 追加模式下先量一下已有体积，保证 1 MB 上限仍然有效。
            -- 注意：DCS 的 hook 环境里 io 是被裁剪过的，file:seek 不一定存在，
            -- 这里必须 pcall 包住（否则整个钩子在这一行就断了，预警数据全无）。
            local okSeek, pos = pcall(function() return file:seek('end') end)
            bytesWritten = (okSeek and pos) or 0
        end
    else
        file = nil
    end
end

local function ensureFile()
    if not file then
        openFile('a')
    end
    return file ~= nil
end

-- ---- 写入 ------------------------------------------------------------------

local function escape(text)
    local s = tostring(text)
    s = s:gsub('\\', '\\\\')
    s = s:gsub('\n', '\\n')
    s = s:gsub('\t', '\\t')
    return s
end

local function writeLine(line)
    if not ensureFile() then
        return
    end

    if bytesWritten > MAX_BYTES then
        openFile('w')
        if file then
            file:write('R\n')
            file:flush()
        end
        bytesWritten = 2
    end

    if file then
        local ok = pcall(function()
            file:write(line, '\n')
            file:flush()              -- 立即落盘，Python 侧才能低延迟读到
        end)
        if not ok then
            closeFile()
        else
            bytesWritten = bytesWritten + #line + 1
        end
    end
end

local function push(kind, text)
    if text == nil or text == '' then
        return
    end
    writeLine(string.format('M\t%d\t%s\t%s', os.time(), kind, escape(text)))
end

-- ============================================================================
-- FOV 探针（默认关闭，开发/标定用）
--
-- 启用：新建空文件 %LOCALAPPDATA%\AWACSMARK\fov_probe.on
--       不必重启 DCS —— 探针每秒检查一次开关文件：出现就开始，删除就停止。
--       （但探针代码本身在 Hooks 里，第一次装上仍需重启 DCS 才会加载。）
-- 输出：%LOCALAPPDATA%\AWACSMARK\fov_probe.log（独立文件，与 messages.log 完全分离）
--
-- 要回答的问题
--   1. Hook 环境里 DCS.getCurrentFOV / Sim.getCurrentFOV 是不是 function
--   2. 返回值量纲：度（20~140）还是弧度（0.3~2.5）
--   3. 单次调用耗时（微秒）—— 决定能不能每帧 60~70 Hz 调用
--   4. onSimulationFrame 的真实频率（帧/秒），验证"脚本现有 hz"
--   5. 缩放时值怎么变（CHG 行）；切外部视角/地图/暂停时是否变 nil（NIL 行）
--   6. DCS.setCurrentFOV 是否存在 —— 存在则"锁定 FOV"比"读取 FOV"更省事
--   7. Hook 里有没有 LoGetCameraPosition（水平/垂直标定要用相机俯仰）
--
-- 日志行（TAB 分隔，键值对）
--   CAP   能力报告（开始探针时一行）
--   S     采样（约 5 Hz）：raw / deg / unit / 累计帧 / 累计调用
--   CHG   值变化（缩放时）：from / to / unit
--   CNT   统计（约 1 Hz）：帧数 / 调用数，二者之比即实际回调频率
--   NIL   取值失败（只记一次，避免刷屏）
--   UNAVAIL  找不到 getter（只记一次）
--   STOP  开关文件被删
-- ============================================================================
local PROBE_GATE_PATH = OUT_DIR .. '\\fov_probe.on'
local PROBE_LOG_PATH = OUT_DIR .. '\\fov_probe.log'
local PROBE_MAX_BYTES = 1024 * 1024  -- 超限就停写（约 37 分钟采样），避免无限增长
local PROBE_GATE_EVERY = 60          -- 每 60 帧查一次开关（约 1 s）
local PROBE_SAMPLE_EVERY = 12        -- 每 12 帧采一次（约 5 Hz）
local PROBE_STATS_EVERY = 60         -- 每 60 帧一条统计（约 1 Hz）

local probe = {
    active = false,
    file = nil,
    bytes = 0,
    gateCountdown = 0,
    sampleCountdown = 0,
    statsCountdown = 0,
    total = 0,            -- 累计帧（自探针开始）
    totalCalls = 0,       -- 累计调用次数
    deltaFrames = 0,      -- 本统计周期帧数
    deltaCalls = 0,       -- 本统计周期调用数
    lastRaw = nil,
    getter = nil,
    getterName = '',
    nilLogged = false,
    unavailableLogged = false,
    needCap = false,      -- 重开文件后是否要补写 CAP
}

local function probeClose()
    if probe.file then
        pcall(function() probe.file:close() end)
    end
    probe.file = nil
end

-- CAP 行的延迟绑定：探针重开文件后要补写一份能力报告
local probeEmitCapabilityRef = nil

-- 截断重写：探针启动 / 新任务时用，文件只留本次
local function probeOpenTruncate()
    probeClose()
    local ok, f = pcall(io.open, PROBE_LOG_PATH, 'w')
    if not ok or not f then return false end
    probe.file = f
    probe.bytes = 0
    return true
end

-- 追加打开：中途被 onSimulationStop 关过文件后重开时用。
-- 绝对不能用 'w' —— 那会把已经写下的 CAP 和采样全部冲掉
-- （打开 Esc 设置菜单就会触发 onSimulationStop）。
local function probeEnsureOpen()
    if probe.file then return true end
    local ok, f = pcall(io.open, PROBE_LOG_PATH, 'a')
    if not ok or not f then return false end
    probe.file = f
    probe.bytes = 0
    probe.needCap = true          -- 重开后补一份能力报告
    return true
end

local function probeWrite(fields)
    if not probe.active then return false end
    if probe.bytes > PROBE_MAX_BYTES then
        probeClose()
        probe.active = false
        probe.getter = nil
        return false
    end
    if not probeEnsureOpen() then
        probe.active = false
        return false
    end
    local line = table.concat(fields, '\t')
    local ok = pcall(function()
        probe.file:write(line, '\n')
        probe.file:flush()      -- 边飞边读：不 flush 读端看不到增量
    end)
    if not ok then
        probeClose()
        probe.active = false
        return false
    end
    probe.bytes = probe.bytes + #line + 1
    if probe.needCap and probeEmitCapabilityRef then
        probe.needCap = false
        probeEmitCapabilityRef()
    end
    return true
end

local function probeGateExists()
    local ok, attr = pcall(function() return lfs.attributes(PROBE_GATE_PATH) end)
    if ok and attr then return true end
    local iok, f = pcall(io.open, PROBE_GATE_PATH, 'r')
    if iok and f then
        pcall(function() f:close() end)
        return true
    end
    return false
end

local function probeEntryType(tbl, name)
    if type(tbl) ~= 'table' then return 'n/a' end
    local ok, value = pcall(function() return tbl[name] end)
    if not ok then return 'error' end
    return type(value)
end

-- 模拟时间（与飞行帧对齐用；拿不到就写 n/a，不影响探针）
local function probeModelTime()
    local ok, value = pcall(function()
        if type(API) ~= 'table' or type(API.getModelTime) ~= 'function' then return nil end
        return API.getModelTime()
    end)
    if ok and type(value) == 'number' then
        return string.format('%.2f', value)
    end
    return 'n/a'
end

-- 依次找 DCS.getCurrentFOV / Sim.getCurrentFOV，返回第一个能用的
local function probeFindGetter()
    if type(DCS) == 'table' and type(DCS.getCurrentFOV) == 'function' then
        return DCS.getCurrentFOV, 'DCS.getCurrentFOV'
    end
    if type(Sim) == 'table' and type(Sim.getCurrentFOV) == 'function' then
        return Sim.getCurrentFOV, 'Sim.getCurrentFOV'
    end
    return nil, ''
end

-- 单次调用耗时（微秒）。os.clock 在 Windows 上分辨率约 15 ms，所以：
--   有 socket.gettime（微秒精度）→ 200 次就够；
--   只有 os.clock → 每次至少累计 20000 次才能脱离时钟分辨率，最多 50000 次
--   （≤ 数十毫秒，一次性开销）。
local function probePickClock()
    if type(socket) == 'table' and type(socket.gettime) == 'function' then
        return socket.gettime, true, 'socket'
    end
    return os.clock, false, 'clock'
end

local function probeBench(fn, clock, precise)
    if type(fn) ~= 'function' or type(clock) ~= 'function' then return nil end
    local rounds = precise and { 200, 2000 } or { 20000, 50000 }
    for _, n in ipairs(rounds) do
        local ok, dt = pcall(function()
            local t0 = clock()
            for _ = 1, n do fn() end
            return clock() - t0
        end)
        if ok and dt > 0 then
            return dt / n * 1000000
        end
    end
    return nil
end

local function probeEmitCapability()
    local getter, getterName = probeFindGetter()
    probe.getter = getter
    probe.getterName = getterName

    local rawOk, raw, rawErr = false, nil, ''
    if getter then
        local ok, value = pcall(getter)
        rawOk = ok
        if ok then raw = value else rawErr = tostring(value) end
    end

    local benchClock, benchPrecise, benchClockName = probePickClock()
    local bench = getter and probeBench(getter, benchClock, benchPrecise) or nil
    probeWrite({
        'CAP',
        't=' .. tostring(os.time()),
        'dcs=' .. type(DCS),
        'sim=' .. type(Sim),
        'dcsGet=' .. probeEntryType(DCS, 'getCurrentFOV'),
        'simGet=' .. probeEntryType(Sim, 'getCurrentFOV'),
        'dcsSet=' .. probeEntryType(DCS, 'setCurrentFOV'),
        'simSet=' .. probeEntryType(Sim, 'setCurrentFOV'),
        'ctrlPlayerUnit=' .. probeEntryType(DCS, 'getPlayerUnit'),
        'ctrlModelTime=' .. probeEntryType(DCS, 'getModelTime'),
        'getter=' .. (getterName ~= '' and getterName or 'none'),
        'rawOk=' .. tostring(rawOk),
        'rawType=' .. type(raw),
        'raw=' .. tostring(raw),
        'rawErr=' .. rawErr,
        'benchUs=' .. (bench and string.format('%.3f', bench) or 'n/a'),
        'benchClock=' .. benchClockName,
        'socket=' .. type(socket),
        'ioType=' .. type(io),
        'loGetCamera=' .. type(LoGetCameraPosition),
        'lfsDir=' .. tostring(lfs.writedir and lfs.writedir() or '?'),
    })
end

-- 让 probeWrite 在"重开文件"后能补写 CAP（前向引用）
probeEmitCapabilityRef = probeEmitCapability

local function probeSample()
    local getter = probe.getter
    if not getter then
        if not probe.unavailableLogged then
            probe.unavailableLogged = true
            probeWrite({ 'UNAVAIL', 't=' .. tostring(os.time()), 'reason=getter_not_found' })
        end
        return
    end

    local ok, raw = pcall(getter)
    probe.totalCalls = probe.totalCalls + 1
    probe.deltaCalls = probe.deltaCalls + 1

    if not ok or type(raw) ~= 'number' or raw ~= raw then
        -- 未进座舱 / 切地图 / 暂停时可能取不到：只记一次，避免每 200 ms 刷屏
        if not probe.nilLogged then
            probe.nilLogged = true
            probeWrite({ 'NIL', 't=' .. tostring(os.time()),
                'ok=' .. tostring(ok), 'raw=' .. tostring(raw) })
        end
        return
    end
    probe.nilLogged = false

    -- 量纲猜测：>10 按度；0.3~2.5 按弧度（与 BabyFoxSight 的启发式一致）
    local unit = 'deg'
    local deg = raw
    if raw > 0 and raw <= math.pi * 1.05 then
        unit = 'rad'
        deg = math.deg(raw)
    end

    if probe.lastRaw == nil or math.abs(raw - probe.lastRaw) > 1e-6 then
        probeWrite({ 'CHG', 't=' .. tostring(os.time()), 'mt=' .. probeModelTime(),
            'from=' .. tostring(probe.lastRaw), 'to=' .. tostring(raw), 'unit=' .. unit })
        probe.lastRaw = raw
    end

    probeWrite({ 'S', 't=' .. tostring(os.time()), 'mt=' .. probeModelTime(),
        'raw=' .. string.format('%.6f', raw),
        'deg=' .. string.format('%.4f', deg),
        'unit=' .. unit,
        'f=' .. tostring(probe.total),
        'c=' .. tostring(probe.totalCalls) })
end

local function probeStats()
    probeWrite({ 'CNT', 't=' .. tostring(os.time()),
        'frames=' .. tostring(probe.deltaFrames),
        'calls=' .. tostring(probe.deltaCalls) })
    probe.deltaFrames = 0
    probe.deltaCalls = 0
end

local function probeFrame()
    probe.total = probe.total + 1
    probe.deltaFrames = probe.deltaFrames + 1

    -- 开关文件检查（探针关闭时唯一开销：每秒一次文件存在性判断）
    if probe.gateCountdown <= 0 then
        probe.gateCountdown = PROBE_GATE_EVERY
        local want = probeGateExists()
        if want and not probe.active then
            probe.active = true
            probe.lastRaw = nil
            probe.nilLogged = false
            probe.unavailableLogged = false
            probe.total = 0
            probe.totalCalls = 0
            probe.deltaFrames = 0
            probe.deltaCalls = 0
            probe.sampleCountdown = 0
            probe.statsCountdown = PROBE_STATS_EVERY   -- 第一份统计等满一个周期
            probe.needCap = false
            probeOpenTruncate()
            probeEmitCapability()
        elseif not want and probe.active then
            probeWrite({ 'STOP', 't=' .. tostring(os.time()) })
            probeClose()
            probe.active = false
            probe.getter = nil
            probe.getterName = ''
        end
    else
        probe.gateCountdown = probe.gateCountdown - 1
    end

    if not probe.active then return end

    if probe.sampleCountdown <= 0 then
        probe.sampleCountdown = PROBE_SAMPLE_EVERY
        probeSample()
    else
        probe.sampleCountdown = probe.sampleCountdown - 1
    end

    if probe.statsCountdown <= 0 then
        probe.statsCountdown = PROBE_STATS_EVERY
        probeStats()
    else
        probe.statsCountdown = probe.statsCountdown - 1
    end
end

-- 新任务：清计数；探针开着就在文件末尾补一行 SESSION + 一份 CAP（不截断，
-- 保留同一 DCS 会话里前面几次任务的数据，便于对比）
local function probeSessionStart()
    probe.total = 0
    probe.totalCalls = 0
    probe.deltaFrames = 0
    probe.deltaCalls = 0
    probe.lastRaw = nil
    probe.nilLogged = false
    probe.sampleCountdown = 0
    probe.statsCountdown = 0
    probe.gateCountdown = 0
    if probe.active then
        probeEnsureOpen()
        probe.needCap = false          -- 下面显式写一份，别让 probeWrite 再补
        probeWrite({ 'SESSION', 't=' .. tostring(os.time()), 'mt=' .. probeModelTime() })
        probeEmitCapability()
    end
end

-- ============================================================================
-- 实时 FOV（供 CCIP 投影用）
--
-- Hook 环境里 DCS.getCurrentFOV() 可用（实测 61 Hz 回调、返回水平视场、单位度）。
-- 传输复用 messages.log：值变化 >0.05° 或满 5 s 时写一行
--     F <epoch> <fov>
-- 消费端：HookLogReader 把 F 行单独收进 LastFov，不进消息队列、不参与去重。
-- 采样按帧计数（每 12 帧 ≈ 5 Hz），不额外引入时钟；拿不到就什么都不写，
-- 程序端自然退回手填 FOV。
-- ============================================================================
local FOV_SAMPLE_EVERY = 12          -- 每 12 帧取一次（61 Hz 回调 ≈ 5 Hz）
local FOV_RESEND_SECONDS = 5         -- 值没变也每 5 s 重发一次，便于程序中途启动
local fovFrameCount = 0
local fovLastValue = nil
local fovLastSentAt = -1e9
local fovGetFn = nil
local fovGetChecked = false

local function fovGetter()
    if fovGetChecked then return fovGetFn end
    fovGetChecked = true
    if type(DCS) == 'table' and type(DCS.getCurrentFOV) == 'function' then
        fovGetFn = DCS.getCurrentFOV
    elseif type(Sim) == 'table' and type(Sim.getCurrentFOV) == 'function' then
        fovGetFn = Sim.getCurrentFOV
    end
    return fovGetFn
end

local function fovReset()
    fovFrameCount = 0
    fovLastValue = nil
    fovLastSentAt = -1e9
end

local function publishFov()
    fovFrameCount = fovFrameCount + 1
    if fovFrameCount < FOV_SAMPLE_EVERY then return end
    fovFrameCount = 0

    local getter = fovGetter()
    if not getter then return end

    local ok, value = pcall(getter)
    if not ok or type(value) ~= 'number' or value ~= value then return end
    -- 部分版本内部用弧度
    if value > 0 and value <= math.pi * 1.05 then value = math.deg(value) end
    if value < 10.0 or value > 170.0 then return end

    local now = os.time()
    if fovLastValue and math.abs(value - fovLastValue) < 0.05
            and now - fovLastSentAt < FOV_RESEND_SECONDS then
        return
    end
    fovLastValue = value
    fovLastSentAt = now
    writeLine(string.format('F\t%d\t%.2f', now, value))
end

local function beat()
    local now = os.time()
    if now - lastBeat < BEAT_INTERVAL then
        return
    end
    lastBeat = now
    local modelTime = 0
    if API and API.getModelTime then
        modelTime = API.getModelTime() or 0
    end
    writeLine(string.format('H\t%d\t%.1f', now, modelTime))
end

-- ---- 回调 ------------------------------------------------------------------

local cb = {}

function cb.onSimulationStart()
    probeSessionStart()               -- FOV 探针：只在新任务时重置/重写
    fovReset()                        -- 实时 FOV：新任务清掉上一局的缓存
    openFile('w')                     -- 每局一个全新的日志
    lastBeat = 0
    beat()
end

function cb.onSimulationStop()
    probeClose()                      -- FOV 探针：先落盘再关
    closeFile()
end

function cb.onTriggerMessage(message)
    push('trigger', message)
end

function cb.onRadioMessage(message)
    push('radio', message)
end

function cb.onChatMessage(message, from)
    push('chat', tostring(from) .. ':' .. tostring(message))
end

-- onShowMessage 与 onTriggerMessage 可能对同一条文本各触发一次；
-- Python 侧有 2 s 去重窗口，这里照收不误即可保证不漏。
function cb.onShowMessage(text)
    push('trigger', text)
end

function cb.onSimulationFrame()
    probeFrame()                      -- FOV 探针（关闭时只做一次/秒的开关检查）
    publishFov()                      -- 实时 FOV：约 5 Hz，值变了才写
    beat()
end

if API and API.setUserCallbacks then
    API.setUserCallbacks(cb)
else
    print('[AWACSMARK] 钩子注册失败：Sim/DCS.setUserCallbacks 不可用')
end
