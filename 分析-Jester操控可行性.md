> **2026-11-18 更新**：空对地（吊舱 / 小牛 / 电视制导）部分已取消，当前版本只保留雷达（AA）联动。
> 本文其余 AG 内容仅作历史设计记录。

# 可行性分析：用 AWACSMARK 点击驱动 F-4E 的 Jester（雷达 / 吊舱 / 小牛）

> 结论：**可以构建**。F-4E 的 Jester 是纯 Lua 实现，并且官方开放了用户 mod 机制；
> 雷达天线的**方位**与**俯仰**都有现成 API 可直接调用。
> 吊舱可以复用库存 Jester 的 Pave Spike 逻辑；小牛能"指、锁、跟"，但**投放仍需飞行员按投放键**。
> 地面目标识别不能靠 Jester 自己（它读不到 DCS 世界），要额外加一个 DCS 侧的数据喂给脚本。

---

## 一、能力矩阵

| 需求 | 可行性 | 依据 |
|---|---|---|
| ① 点击 AWACSMARK 标点 → Jester 把雷达转到该**方位** | ✅ 可以 | `MoveRadarCursor:MoveCursorTo(az, range)` |
| ① 同时把**俯仰**压到目标高度 | ✅ 可以 | `MoveRadarAntenna:MoveAntennaTo(range, alt, is_relative)` |
| ② 让 Jester 操作吊舱（Pave Spike）| ✅ 可以（库存就支持） | `other/PaveSpike.lua` 的 `SetOperatingMode` / `LockAndLaseFor` |
| ② 让 Jester 锁定目标并引导小牛 | ⚠️ 部分（AGplus 已实现"指向/搜索/跟踪"） | AGplus `Maverick.lua` / `Pave.lua` |
| ② 让 Jester **按下投放**发射小牛 | ❌ 默认不行 | 座舱里没有 WSO 常规投放命令，只有应急投放杆 |
| ② 识别敌军地面目标 | ⚠️ 需要额外喂数据 | Jester 读不到 DCS 世界；AGplus 用 Export 侧 feed 补 |

---

## 二、证据（都在本机文件里）

### 2.1 官方 mod 机制

`F:\jester-modding\src\f-4e\original\init\F-4E_WSO.lua` + 文档：
mod 放 `Saved Games\DCS_F4E\jester\mods`，`mods\init\*.lua` 在进入座舱时执行，
通过 `mod_init[#mod_init+1] = function(jester) ... end` 注册。

本机已存在该目录（只有官方 `ExampleMod`）：

```
F:\C盘转移\Saved Games\DCS_F4E\jester\mods\ExampleMod.lua
F:\C盘转移\Saved Games\DCS_F4E\jester\mods\init\LaunchExampleMod.lua
```

### 2.2 雷达指向 API

`original\radar\MoveRadarCursor.lua`：

```lua
-- :59  方位 [-60°, +60°] -> 游标 [-1, +1]
function MoveRadarCursor:GetCursorXForAzimuth(azimuth) ... end

-- :291 把游标移到指定方位/距离
function MoveRadarCursor:MoveCursorTo(azimuth, range) ... end
```

`original\radar\MoveRadarAntenna.lua`：

```lua
-- :31  由距离与高度算俯仰角
function MoveRadarAntenna:GetAntennaDegreesForPosition(range, altitude, is_altitude_relative) ... end

-- :179 把天线压到指定距离/高度（is_altitude_relative=true 时用相对高度）
function MoveRadarAntenna:MoveAntennaTo(range, altitude, is_altitude_relative) ... end
```

两者都是 Jester 的 behavior，官方自己也是这么用的（`original\radar\UserActions.lua:93`）：

```lua
GetJester().behaviors[MoveRadarCursor]:FollowTarget(target)
GetJester().behaviors[MoveRadarAntenna]:FollowTarget(target)
```

> 也就是说：**指向一个已知方位/距离/高度的目标，官方 API 已经具备**，不需要改游戏文件。

另外 WSO 座舱里可点击的旋钮/开关（`original\cockpit\F_4E_WSO_Cockpit.lua`）包含
`Radar Power`、`Radar Mode`、`Radar Range`、`Screen Mode`、`Antenna Trigger` 等，
所以 mod 还能先把雷达"叫醒、切到 RDR、把量程调到目标距离"，再压方位/俯仰。
`radar\Api.lua:10` 的 `Api.SelectRadarScreen(task)` 就是现成的切屏动作。

### 2.3 吊舱

`original\other\PaveSpike.lua`：

```lua
PaveSpike.SetOperatingMode(task, "ready")   -- 上电、选视频源、开罩
PaveSpike.LockAndLaseFor(task, s(2))        -- 锁定并照射 2 秒
PaveSpike.Unlock(task)
```

Pave Spike 的视线跟随雷达天线，所以**"雷达指向哪儿，吊舱就看哪儿"**——
需求 ① 和 ② 的吊舱部分共用同一个原语。

### 2.4 小牛与地面目标（社区 mod 已经做过一遍）

`F:\jester-modding\src\f-4e\mods\moarrightrudder\agplus\`（Jester A/G+）：

- `agplus\Maverick.lua`（152 KB）：把 A/B/D/G 导引头指向 Strike List、搜索、跟踪、发射后切下一个；
- `agplus\Pave.lua` / `PaveSearch.lua`：吊舱 look-there、区域搜索、目标列表；
- `agplus\Targets.lua`：目标源注册（`Targets.AddSource`）；
- `agplus\_EXTRA (DCS Scripts)\Scripts\AGPlus\PaveProbeFeed.lua`：**DCS 侧**把单位/视线写成文本文件；
- `agplus\INSTALL.md` 明确写了：Jester 的 Lua 读不到 DCS 的挂载、按钮、地形，所以要用 feed 脚本写文件。

同一仓库里的 `aaplus`（Jester A/A+）更是直接做了"AWACS 报文 → 雷达搜索"：
`aaplus\Awacs.lua` 读取 `Logs\aaplus_messages.txt`，解析 `BRA, 319 for 30, at 7000, hot` 这类文本，
换算磁差后投影成世界坐标，再交给搜索逻辑。

### 2.5 F-14 的参考价值

`E:\Eagle Dynamics\DCS World\Mods\aircraft\F14\Cockpit\Scripts\JesterAI\JesterLANTIRN\JesterLANTIRN_Page.lua`
是 F-14 的 LANTIRN 吊舱 Jester 页面，**架构与 F-4E 的类框架不同**，代码不能直接搬；
可借鉴的是"目标列表 / 搜索区域 / 锁定状态机"的产品形态。

---

## 三、推荐的实现架构

```
AWACSMARK (Python, 本机)
  │ ① 用户点击雷达上的敌机标记
  │ ② 由「本机位置/航向」+「目标绝对坐标」算出：
  │     方位（相对机头，-60..+60）
  │     距离（NM）
  │     高度差（ft，相对本机）
  ▼
命令文件  Saved Games\DCS_F4E\jester\mods\awacsmart\cmd.txt
  CUE az=12.5 range=28.4 dalt=8500
  POD lock
  │ ③ 每 0.2 s 读一次（io）
  ▼
Jester 用户 mod（Lua）
  ├─ MoveRadarCursor:MoveCursorTo(deg(az), nm(range))
  ├─ MoveRadarAntenna:MoveAntennaTo(nm(range), ft(dalt), true)
  └─ 需要吊舱时: PaveSpike.SetOperatingMode("ready") → LockAndLaseFor()
```

### 坐标换算（AWACSMARK 侧）

```python
dx = tgt_x - own_x          # 北
dz = tgt_z - own_z          # 东
rng_m = hypot(dx, dz)
brg_true = (degrees(atan2(dz, dx)) + 360) % 360
az_rel  = (brg_true - own_heading + 540) % 360 - 180   # 相对机头
rng_nm  = rng_m / 1852
dalt_ft = (tgt_alt_m - own_alt_m) * 3.28084
```

> 若 `|az_rel| > 60`，先提示"超出雷达方位范围"，或让 Jester 先转机头（做不到）——只能提示。
> 距离超出当前显示量程时，需要先让 Jester 改量程（`Api.GetCurrentDisplayRange` 可读，改量程要点击"Display Range"旋钮）。

### mod 骨架（约 60 行）

```lua
-- awacsmart/AwacsMarkCue.lua
local Class  = require('base.Class')
local Behavior = require('base.Behavior')
local MoveRadarCursor  = require('radar.MoveRadarCursor')
local MoveRadarAntenna = require('radar.MoveRadarAntenna')

local Cue = Class(Behavior)

function Cue:Constructor()
  Behavior.Constructor(self)
  self.path = (Config and Config.SAVED_GAMES or '') ..
              '\\DCS_F4E\\jester\\mods\\awacsmart\\cmd.txt'
  self.last_line = nil
end

function Cue:Tick()
  local f = io.open(self.path, 'r')
  if not f then return end
  local line = f:read('*l'); f:close()
  if not line or line == self.last_line then return end
  self.last_line = line

  local az, rng, dalt = line:match('CUE az=([%-%d%.]+) range=([%d%.]+) dalt=([%-%d%.]+)')
  if not az then return end

  GetJester().behaviors[MoveRadarCursor]:MoveCursorTo(deg(tonumber(az)), nm(tonumber(rng)))
  GetJester().behaviors[MoveRadarAntenna]:MoveAntennaTo(nm(tonumber(rng)), ft(tonumber(dalt)), true)
end

Cue:Seal()
return Cue
```

```lua
-- awacsmart/init/Launch.lua
local Cue = require 'awacsmart.AwacsMarkCue'
mod_init[#mod_init+1] = function(jester)
  jester.behaviors[Cue] = Cue:new()
end
```

### 备选方案 B：直接复用 AAPlus（零 Jester 代码）

`aaplus` 已经从 `Logs\aaplus_messages.txt` 读 AWACS 文本并自动 cue 雷达。理论上：
AWACSMARK 写一行**仿真 AWACS 报文**进那个文件（带 `self=<lat,lon,alt,hdg>` 和呼号），
AAPlus 就会把雷达指过去。优点是几乎不用写 Lua；缺点是受它的格式/呼号过滤/优先级逻辑约束，
只能"cue 到大概位置"，做不到精确的 az/el 指定，也不方便扩展到吊舱。

---

## 四、关键约束（必须先知道）

| # | 约束 | 影响 | 应对 |
|---|---|---|---|
| 1 | **Jester 的 Lua 里 `io` 被 DCS 关掉了** | mod 读不了命令文件 | 按 AAPlus/AGplus 的做法，在 `<DCS>\Scripts\MissionScripting.lua` 注释 `sanitizeModule('io')`；这是改游戏文件，DCS 更新会还原 |
| 2 | mod 目录是 `Saved Games\DCS_F4E`，不是 `DCS` | 放错就完全不生效 | 安装说明写死路径 |
| 3 | 雷达方位只有 **±60°** | 目标在侧后方时无法指向 | UI 提示；或先让飞行员转向 |
| 4 | 俯仰同样有范围限制 | 高差过大时压不到位 | 按可用范围裁剪并提示 |
| 5 | AWACS 报的方位是**磁方位**，雷达游标是**相对机头真方位** | 差几度（各图磁差不同） | 用 AAPlus 的 `MAGVAR` 表换算 |
| 6 | 小牛**投放**没有 WSO 命令（WSO 座舱可点击件里只有 WRCS/ARBCS 旋钮与 Master Arm，没有投放按钮） | 只能锁定/引导，不能代按投放 | 飞行员按投放键；若要全自动，只能外部模拟按键（风险高、易误触） || 7 | Jester 读不到 DCS 世界 | 看不见地面单位 | 需要 Export/任务侧 feed 写单位列表（AGplus 已有现成实现） |
| 8 | 多人服务器 IC | 改 `MissionScripting.lua` 可能被纯净客户端校验拦截 | 需在目标服务器实测；单人/自建服无碍 |

---

## 五、地面目标的两种来源

1. **复用 AGplus（推荐，工作量最小）**
   安装 A/G+ 后，其 `PaveProbeFeed` 已经把视线内的单位写进 `pavespike_probe_view.txt`，
   `PaveSearch`/`Targets` 维护 Strike List。我们的 mod 只需要"把某个目标设为当前目标"，
   或直接读它的目标列表文件，换算成我们命令里的 az/range/dalt。

2. **自研 feed（可控但费时）**
   写一个 `Scripts/AGPlus/` 风格的 Export 脚本，用 `world.getUnits` / `LoGetWorldObjects`
   枚举敌方地面单位 → 写 `units.txt`；Jester mod 读文件、按距离/视线挑目标。
   注意多人服务器常关闭 object export（`allow_object_export`），此时拿不到。

---

## 六、分阶段计划

| 阶段 | 内容 | 依赖 | 预估 |
|---|---|---|---|
| **P0 原型** | 手写 `cmd.txt`，验证 `MoveCursorTo` + `MoveAntennaTo` 能把雷达指到指定方位/俯仰 | 只需改 `MissionScripting.lua` | 0.5 天 |
| **P1 打通点击** | AWACSMARK 雷达控件加点击命中 → 算 az/range/dalt → 写命令文件 | P0 | 1 天 |
| **P2 吊舱联动** | 命中后自动 `PaveSpike.SetOperatingMode("ready")`；可选 `LockAndLaseFor` | P1 | 1 天 |
| **P3 地面目标** | 接 AGplus 目标列表（或自研 feed），支持"点地面目标 → 吊舱/小牛指向" | P2 + AGplus | 3–5 天 |
| **P4 投放** | 仅做"提示飞行员按投放"，或外部按键注入（不建议默认开启） | P3 | 0.5 天 |

---

## 七、需要你拍板的四件事

1. **是否接受修改 `<DCS>\Scripts\MissionScripting.lua`**（注释 `sanitizeModule('io')`）？
   不修改的话，mod 无法读取外部命令，只能走"复用 AAPlus 的 AWACS 文本文件"那条路（同样要 io）。
2. **是否以 AGplus 为依赖**？它已经把吊舱/小牛/目标列表做完了；不依赖就得自研同等体量（150 KB+）。
3. **"释放小牛"的边界**：接受"Jester 锁定 + 飞行员按投放"，还是必须全自动？
   全自动意味着模拟按键，存在误投/服务器判定风险。
4. **目标环境**：单人/自建服，还是公开多人服（要看 IC 是否放行 `MissionScripting.lua` 修改）。

---

## 八、直接回答"能不能做"

- **做得到**：点一下 AWACSMARK 上的敌机标记，Jester 把雷达方位/俯仰压过去——
  这是官方 API 的现成能力，mod 只要几十行。
- **做得到**：吊舱跟雷达视线走，顺手就能"指向 + 锁定"。
- **做得到一半**：小牛可以被 Jester 指向、搜索、跟踪，但**扣扳机还是飞行员**。
- **需要额外工程**：地面目标的识别与选择，得靠 DCS 侧 feed（AGplus 已经有现成的，建议直接用）。
- **必须接受一个前提**：为了读命令文件，Jester 的 Lua 要开 `io`，也就是要改一行 `MissionScripting.lua`。
