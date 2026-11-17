-- AWACSMARK ↔ Jester 联动：配置
-- 只需要改 SAVED_GAMES 这一行（和 AAPlus/AGplus 一样）。
local Config = {}

-- 你的“保存的游戏”目录，不要以反斜杠结尾。
-- 例如 [[C:\Users\Pat\Saved Games]] 或 [[F:\C盘转移\Saved Games]]
Config.SAVED_GAMES = [[C:\Users\YOURNAME\Saved Games]]

-- 轮询命令文件的间隔（秒，任务时间）
Config.POLL_INTERVAL = 0.25

-- 是否把调试信息输出到 Jester 控制台（RCTRL+L）
Config.LOG = true

return Config
