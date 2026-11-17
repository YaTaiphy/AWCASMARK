-- 启动器：把 AwacsMarkCue 注册进 Jester。
-- 删除 mods\init\awacsmart 即可关闭本 mod。
if not mod_init then mod_init = {} end

mod_init[#mod_init + 1] = function(jester)
    local ok, Cue = pcall(require, 'awacsmart.AwacsMarkCue')
    if not ok then
        pcall(Log, '[awacsmart] 加载失败: ' .. tostring(Cue))
        return
    end
    jester.behaviors[Cue] = Cue:new()
    pcall(Log, '[awacsmart] 已加载，等待 AWACSMARK 指令')
end
