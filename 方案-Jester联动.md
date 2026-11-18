> **2026-11-18 更新**：空对地（吊舱 / 小牛 / 电视制导）部分已取消，当前版本只保留雷达（AA）联动。
> 本文其余 AG 内容仅作历史设计记录。

# 方案：AWACSMARK ↔ F-4E Jester 操控联动

> 分支：`feat/jester-cue`（已建）
> 已确认前提：① 接受修改 `Scripts\MissionScripting.lua`；② 以 A/G+（AGplus）为 AG 依赖；
> ③ 小牛"Jester 锁定 + 飞行员按投放"；④ 目标环境包含多人服。
> 本文只讲设计，不写实现。

---

## 1. 目标与边界

| 做 | 不做（本方案内） |
|---|---|
| 点击雷达上的敌机标记 → Jester 把雷达游标/天线指到对应方位与俯仰 | 不让 Jester 代按投放键 |
| 一键"锁定"当前指向的目标 | 不自研整套 AG 武器逻辑（交给 A/G+） |
| 「杰哥」页面：显示选中目标、发送指令、显示回执 | 不做地面目标自动识别（依赖 A/G+ 的 feed） |
| 与 A/G+ 共存：AG 目标管理仍在它的轮盘里 | 不接管 A/G+ 的搜索/目标列表 |

---

## 2. 总体结构

```
┌──────────────────────── AWACSMARK (Python) ─────────────────────────┐
│  雷达页（默认）                         「杰哥」页（新增浮层）        │
│  ├─ 点击标记 → 命中测试                 ├─ 选中目标信息               │
│  ├─ 计算 az / range / dalt              ├─ AA：指向 / 锁定 / 归中      │
│  └─ 选中高亮                            ├─ AG：吊舱就绪 / 锁定照射     │
│                                          └─ 状态行（最近指令回执）    │
│                    │ 写命令（原子替换）                              │
└────────────────────┼────────────────────────────────────────────────┘
                     ▼
  Saved Games\DCS_F4E\jester\mods\awacsmart\cmd.txt
                     │ 每 250 ms 读一次（io）
┌────────────────────┴────────────────────────────────────────────────┐
│  Jester mod（Lua，官方 mods\init 机制）                              │
│   CUE      → MoveRadarCursor:MoveCursorTo + MoveRadarAntenna:MoveAntennaTo
│   LOCK     → Api.LockTargetUnderCursor                               │
│   CLEAR    → ClearTarget                                             │
│   POD_READY/POD_LOCK → other.PaveSpike.SetOperatingMode / LockAndLaseFor
└─────────────────────────────────────────────────────────────────────┘
```

为什么用文件而不是网络：Jester 的 Lua 只有 `io`/`os`/`lfs` 这类基础库（还要去 sanitize 才能用），
没有 socket。文件是 AAPlus/AGplus 已经验证过的通道。

---

## 3. 坐标与换算

本机（UDP 已提供）：`x` 北、`z` 东、`y`/`height` 高度（米）、`heading`（真航向，度）。

```python
dx, dz   = tgt_x - own_x, tgt_z - own_z
range_m  = hypot(dx, dz)
brg_true = degrees(atan2(dz, dx)) % 360
az_rel   = (brg_true - own_heading + 540) % 360 - 180   # 机头为 0，右正
dalt_ft  = (tgt_alt_m - own_alt_m) * 3.28084
```

目标高度按每条消息的 `data_metric` 归一化（`nm`→英尺、`km`→米），再转成米。
输出：`az`（-180..180，实际限 ±60）、`range_nm`、`dalt_ft`（相对高度，用 `is_altitude_relative=true` 传给 Jester，避免依赖它的气压高度观测）。

**边界处理**
- `|az_rel| > 60`：不发送，界面提示"超出雷达方位范围（±60°）"；
- 距离 > 当前量程：提示"目标超出量程"，并提供"先调量程"动作（mod 点 `Radar Range` 旋钮）；
- 高度角超出 ±60°：按限幅发送并提示。

---

## 4. 点击命中（AWACSMARK 侧）

### 4.1 统一投影

现在绘制逻辑在 `renderer._draw_enemies` 里算像素位置。抽出一个只读函数：

```python
# radar/renderer.py
def layout(self, width, height, mode, display_metric, scale_index):
    """返回 center_x, center_y, radius_interval, max_radius, scale, heading_offset"""

def project(self, msg, plane_data, layout) -> (x, y) | None:
    """把一条 message_dic 记录投影成屏幕坐标；超出量程返回 None"""
```

`render` 内部改用它，`RadarWidget` 的点击命中测试也用它——保证"看到的点"和"点得到的点"是同一套数学。

### 4.2 命中

`RadarWidget.mousePressEvent`：
- 遍历 `message_dic`，`project()` 后取距离点击点最近、且 < 14 px 的条目；
- 命中 → `contact_selected.emit(key)`；未命中 → `contact_selected.emit(None)`；
- 选中条目在渲染时画一圈高亮（新增 `selected_key`）。

---

## 5. 命令协议

文件：`Saved Games\DCS_F4E\jester\mods\awacsmart\cmd.txt`（UTF-8，每行一条，**只认最后一行**）

```
17|1763382000123|CUE|az=12.5;range=28.4;dalt=8500
18|1763382004567|LOCK
19|1763382009100|POD_READY
```

字段：`序号|epoch_ms|命令|参数`。

| 命令 | 参数 | 动作 |
|---|---|---|
| `CUE` | `az`, `range`, `dalt` | 游标方位 + 天线俯仰 |
| `LOCK` | — | 对游标下目标锁定 |
| `CLEAR` | — | 游标/天线归中、取消跟踪 |
| `POD_READY` | — | Pave Spike 上电、开罩、选视频源 |
| `POD_LOCK` | — | 锁定并照射 2 s |

**写入**：Python 先写 `cmd.tmp` 再 `os.replace()` 原子替换，避免 mod 读到半行。
**读取**：mod 记录已处理的 `序号` 与文件 mtime；`epoch_ms` 超过 5 s 的旧指令直接丢弃（防止重开任务时重放旧指令）。

---

## 6. Jester mod（Lua）

### 6.1 结构

```
tools/jester/awacsmart/
  AwacsMarkCue.lua          -- Behavior：轮询文件、解析、执行
  init/Launch.lua           -- mod_init 注册
tools/jester/INSTALL.md     -- 安装说明（含 MissionScripting.lua 的 io 修改）
```

### 6.2 关键调用（已有 API，全部来自库存 Jester）

```lua
local MoveRadarCursor  = require('radar.MoveRadarCursor')
local MoveRadarAntenna = require('radar.MoveRadarAntenna')

local cursor  = GetJester().behaviors[MoveRadarCursor]
local antenna = GetJester().behaviors[MoveRadarAntenna]

cursor:MoveCursorTo(deg(az), nm(range))
antenna:MoveAntennaTo(nm(range), ft(dalt), true)
```

```lua
-- 锁定：与官方 UserActions 同一路径
local task = Task:new()
Api.LockTargetUnderCursor(task)
GetJester():AddTask(task)

-- 吊舱
local t = Task:new()
PaveSpike.SetOperatingMode(t, 'ready')      -- 或 LockAndLaseFor(t, s(2))
GetJester():AddTask(t)
```

### 6.3 轮询节奏与冲突

- 250 ms 轮询（`Utilities.GetTime().mission_time` 比较，不用 Urge，避免随机抖动）；
- 只在 `mtime` 变化时打开文件；
- **与 A/A+ 的冲突**：A/A+ 自己也在驱动雷达。使用本功能时把 A/A+ 轮盘切到 **PILOT**；
  mod 在收到 `CUE` 时也可 `DispatchEvent` 一个事件给其它 mod（可选，需要 A/A+ 配合）。
- 与 A/G+ 的冲突：AG 目标/搜索仍由 A/G+ 管；本 mod 只做 `POD_READY/POD_LOCK` 与雷达指向，
  不调用 A/G+ 的 Targets/Maverick，避免两套逻辑抢游标。

---

## 7. 「杰哥」页面（UI）

与「数据」页并列，新增一个复选框 **杰哥**（放在 `置顶`/`数据` 下面）。

```
┌─ 杰哥 ──────────────────────────────┐
│ 选中：F-14  170°  41.2 NM  21,000ft │
│                                      │
│ AA   [ 雷达指向 ]  [ 锁定 ]  [ 归中 ]│
│ AG   [ 吊舱就绪 ]  [ 锁定照射 ]      │
│                                      │
│ 状态：已发送 CUE #17                │
│ 提示：A/G+ 的目标管理请用它的轮盘    │
└──────────────────────────────────────┘
```

- 面板是**浮层**（右侧、半透明、约 270×220），雷达仍在背后可见，方便边点边看；
- 点击标记 = 只选中；点「雷达指向」才发送（避免误触）——也可配置成双击直接发送；
- 没有选中目标时，AA 按钮置灰；
- 未连接 DCS / 钩子离线时，状态行显示原因（复用窗口标题机制）。

---

## 8. 配置与路径

新增（`config.py`）：

| 键 | 默认 | 说明 |
|---|---|---|
| `jester_enabled` | `True` | 关闭后不建面板、不写文件 |
| `jester_cmd_path` | `""` | 空 = 自动探测 |
| `jester_cmd_ttl_ms` | `5000` | 旧指令丢弃阈值 |

自动探测（应对"保存的游戏"被重定向，本机就是 `F:\C盘转移\Saved Games`）：
1. 注册表已知文件夹 `{4C5C32FF-BB9D-43b0-B5B4-2D72E54EAAA4}`（Saved Games）；
2. 回退 `%USERPROFILE%\Saved Games`；
3. 取 `\DCS_F4E\jester\mods\awacsmart\cmd.txt`；
4. 找不到时只在日志提示，不弹窗。

---

## 9. 多人服与 IC

- 钩子、Jester mod 都在客户端，**不需要服务器权限**；
- 唯一改动是 `MissionScripting.lua` 的 `sanitizeModule('io')`——已知风险，按你的决定接受；
- 地面目标识别依赖 A/G+ 的 feed，而多人服常关闭 object export → **AG 自动目标列表在公开服可能为空**，
  此时以雷达/吊舱手动目标为准；
- 建议在目标服务器各测一次：进服、开雷达、发一次 CUE、看是否被踢/IC 报错。

---

## 10. 文件清单

**新增**
```
jester/__init__.py
jester/paths.py        # Saved Games 探测
jester/cue.py          # 数据类 + 换算 + 协议格式化/解析
jester/link.py         # 原子写、序号、TTL
ui/jester_panel.py     # 「杰哥」浮层
tools/jester/awacsmart/AwacsMarkCue.lua
tools/jester/awacsmart/init/Launch.lua
tools/jester/INSTALL.md
tests/test_jester_cue.py
```

**修改**
```
ui/radar_widget.py     # 点击、选中高亮、project 复用
radar/renderer.py      # layout/project 抽出、选中圈
ui/main_window.py      # 复选框、面板、指令发送、状态回显
config.py              # 3 个键
readme.md / 操作说明-v4.0.html  # 使用说明
```

---

## 11. 分阶段与验收

| 阶段 | 内容 | 验收 |
|---|---|---|
| **P1** | 换算 + 协议 + 点击命中 + mod 的 `CUE` | 点标记 → 发文件 → 游戏内雷达游标/天线在 1 s 内到位 |
| **P2** | 「杰哥」浮层 + `LOCK` / `CLEAR` | 面板显示选中信息；锁定成功；无选中时按钮置灰 |
| **P3** | 吊舱 `POD_READY` / `POD_LOCK` | 吊舱上电开罩、锁定照射 |
| **P4** | 量程不足的自动调档、A/A+ 冲突处理 | 远距目标也能指；切到 PILOT 后不抢控制 |
| **P5** | 文档、安装脚本、多人服实测 | 按 INSTALL 三步装好即可用 |

单测覆盖：换算（含边界/单位）、协议格式化与解析、TTL/序号、Saved Games 探测（mock 注册表）。
游戏内验收：F-4E 冷启/空中各一次，点 3 个不同方位的目标。

---

## 12. 风险与对策

| 风险 | 对策 |
|---|---|
| Jester 的 `io` 被 DCS 更新还原 | INSTALL 里写明；程序检测不到命令文件时提示"检查 io 设置" |
| 多人服 IC 拦截改过的 `MissionScripting.lua` | 上线前实测；必要时提供"仅单人模式"开关 |
| A/A+ 与本 mod 抢雷达 | 提示切 PILOT；或 P4 加事件互斥 |
| 量程/角度限制导致"指不到" | 明确提示原因，给出下一步动作（调量程/转向） |
| AG 目标依赖 A/G+ feed | 面板注明；无 feed 时只做手动目标 |
| 命令文件被多个进程写 | 原子替换 + 单实例写；文件损坏时忽略整行 |

---

## 13. 需要你确认的三个小问题

1. 点击标记：**单击只选中、再按"雷达指向"发送**（推荐，防误触），还是单击直接指向？
2. 「杰哥」浮层放右侧可以吗？（也可做成整页，但整页会挡住雷达，没法边点边看）
3. P1 先不做 A/A+ 互斥，先用"A/A+ 切 PILOT"的手动方式，可以接受吗？
