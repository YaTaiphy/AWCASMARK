-- FOV 探针离线自测：用假的 DCS/lfs 环境跑 awacs_hook.lua 的探针分支。
-- 重点复现真实事故：打开 Esc 设置菜单会触发 onSimulationStop → 文件被关；
-- 之后重开必须是「追加」，不能把已写下的 CAP/采样冲掉。
-- 用法（LOCALAPPDATA 指向临时目录，避免污染真实配置）：
--   $env:LOCALAPPDATA='...\tmp'; luae.exe -e "dofile('.../test_probe.lua')"

local appdata = assert(os.getenv('LOCALAPPDATA'), 'LOCALAPPDATA missing')
local dir = appdata .. '\\AWACSMARK'
pcall(function() lfs.mkdir(dir) end)

local function removeIfExists(p)
    local f = io.open(p, 'r')
    if f then
        f:close()
        os.remove(p)
    end
end
removeIfExists(dir .. '\\fov_probe.on')
removeIfExists(dir .. '\\fov_probe.log')
removeIfExists(dir .. '\\messages.log')

-- 最小 lfs 替身（luae 里没有 DCS 的 lfs）
lfs = {}
function lfs.attributes(p)
    local f = io.open(p, 'r')
    if f then
        f:close()
        return { mode = 'file' }
    end
    return nil
end
function lfs.writedir() return appdata .. '\\' end
function lfs.mkdir() return true end

-- 假 DCS 表：getCurrentFOV 返回可变量，用来触发 CHG 行
local value = 98
DCS = {
    getCurrentFOV = function() return value end,
    getPlayerUnit = function() return 1 end,
    getModelTime = function() return 12.5 end,
    setUserCallbacks = function(t) _G.__cb = t end,
}
Sim = nil
socket = nil -- 走 os.clock 计时分支

dofile('F:/AWCSMARK/tools/dcs_hook/awacs_hook.lua')
assert(_G.__cb, 'callbacks not registered')
local cb = _G.__cb

cb.onSimulationStart()

-- 阶段 1：没有开关文件，什么都不该写
for i = 1, 70 do cb.onSimulationFrame() end

-- 阶段 2：打开开关（探针应在约 1 s 内自动启动并写 CAP）
local g = assert(io.open(dir .. '\\fov_probe.on', 'w'))
g:close()
for i = 1, 260 do
    if i == 130 then value = 60 end -- 中途"缩放"
    cb.onSimulationFrame()
end

-- 阶段 3：模拟"打开 Esc 设置"→ onSimulationStop，然后继续飞
-- 期望：文件以追加方式重开，前面的数据不丢，并补写一份 CAP
cb.onSimulationStop()
for i = 1, 70 do cb.onSimulationFrame() end

-- 阶段 4：新任务 → SESSION + CAP，追加在文件末尾
cb.onSimulationStart()
for i = 1, 70 do cb.onSimulationFrame() end

-- 阶段 5：删掉开关，探针应写 STOP 并停止
os.remove(dir .. '\\fov_probe.on')
for i = 1, 70 do cb.onSimulationFrame() end

cb.onSimulationStop()

local log = assert(io.open(dir .. '\\fov_probe.log', 'r'))
local text = log:read('*a')
log:close()

local function count(pattern)
    return select(2, text:gsub(pattern, ''))
end

print('===== checks =====')
print('CAP lines (expect 3): ' .. count('CAP\t'))
print('SESSION lines (expect 1): ' .. count('SESSION\t'))
print('S lines: ' .. count('S\tt='))
print('CNT lines: ' .. count('CNT\t'))
print('CHG lines (expect 2): ' .. count('CHG\t'))
print('STOP (expect true): ' .. tostring(text:find('STOP\t') ~= nil))
print('getter found: ' .. tostring(text:find('getter=DCS.getCurrentFOV') ~= nil))
print('chg 98->60: ' .. tostring(text:find('from=98') ~= nil and text:find('to=60') ~= nil))
print('early sample kept (f=13): ' .. tostring(text:find('f=13') ~= nil))
print('===== tail =====')
print(text:sub(-900))
