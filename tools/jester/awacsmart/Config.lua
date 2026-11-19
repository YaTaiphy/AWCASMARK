-- AWACSMARK ↔ Jester 联动：配置
-- 只需要改 SAVED_GAMES 这一行（和 AAPlus 一样）。
local Config = {}

-- 你的“保存的游戏”目录，不要以反斜杠结尾。
-- 例如 [[C:\Users\Pat\Saved Games]] 或 [[F:\C盘转移\Saved Games]]
Config.SAVED_GAMES = [[C:\Users\YOURNAME\Saved Games]]

-- 轮询命令文件的间隔（秒，任务时间）
Config.POLL_INTERVAL = 0.25

-- 目标超出当前雷达量程时，自动把量程调大一档（5/10/25/50/100/200 NM）
Config.AUTO_RANGE = true

-- 收到指向指令时，把 A/A+ 切到 PILOT（如果你装了 A/A+），避免它抢雷达
Config.AA_PLUS_PILOT = true

-- 点击「指向」后，让 Jester 在该方位/高度自主扫描多少秒（到时间或点「归中」恢复）
Config.DIRECTED_SCAN_SECONDS = 90

-- 调试：把扫描区/天线角度写进 mods\awacsmart\awacsmart.log（排查用，平时可关）
Config.DEBUG_SCAN = true

-- 是否把调试信息输出到 Jester 控制台（RCTRL+L）
Config.LOG = true

return Config
