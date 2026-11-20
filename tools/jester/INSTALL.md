# AWACSMARK ↔ Jester 联动 mod — 安装说明

本 mod 让 AWACSMARK 能把"点击的雷达标点"变成 Jester 的雷达指向指令。

本文件位于发布包的 `tools\jester\` 下；下面的 `awacsmart\`、`init\awacsmart\` 都相对这个目录。

## 安装（3 步）

关闭 DCS。下面的 `Saved Games` 指你的“保存的游戏”目录（可能是 `C:\Users\你\Saved Games`，
也可能被重定向，例如 `F:\C盘转移\Saved Games`）。

### 1. 复制 mod

把发布包 `tools\jester\` 下的：

- `awacsmart\`（整个文件夹）→ `Saved Games\DCS_F4E\jester\mods\awacsmart\`
- `init\awacsmart\`（整个文件夹）→ `Saved Games\DCS_F4E\jester\mods\init\awacsmart\`

（`DCS_F4E` 是 F-4E 专用的 Jester 目录；没有就自己建。）

### 2. 填路径

打开 `Saved Games\DCS_F4E\jester\mods\awacsmart\Config.lua`，把：

```lua
Config.SAVED_GAMES = [[C:\Users\YOURNAME\Saved Games]]
```

改成你自己的保存的游戏目录（不带结尾反斜杠），例如：

```lua
Config.SAVED_GAMES = [[F:\C盘转移\Saved Games]]
```

### 3. 允许 Jester 读文件

打开 `<DCS 安装目录>\Scripts\MissionScripting.lua`（**不是** Saved Games 里那个），
把这一行注释掉：

```lua
--  sanitizeModule('io')
```

> 这是 AAPlus 同样要求的一步。只注释 `io` 即可，`os` / `lfs` 不用动。
> DCS 更新会还原这一行，更新后需要重新注释。**公开多人服可能因此被完整性校验拦截，先实测。**

然后**完全重启 DCS**（不是只重开任务）。

## 检查

1. 进 F-4E 座舱，按 `RCTRL+L` 打开 Jester 控制台，应看到 `[awacsmart] 已加载`。
2. AWACSMARK 里勾选「杰哥」，点一个雷达标记，再点「指向」。
3. 命令文件应出现在：
   `Saved Games\DCS_F4E\jester\mods\awacsmart\cmd.txt`
   内容形如：`17|1763382000123|CUE|az=12.5;range=28.4;dalt=8500`

## 命令格式

| 命令 | 参数 | 作用 |
|---|---|---|
| `CUE` | `az`（相对机头，±60）、`range`（NM）、`dalt`（相对高度 ft） | 设置扫描区（方位/高度），让 Jester 自主扫描 |
| `LOCK` | — | 锁定游标下的目标 |
| `CLEAR` | — | 结束定向扫描，游标/天线回中 |

## 自动行为（P4）

- **定向扫描**：点「指向」后，mod 把方位/高度写进 Jester 自己的
  `State.pilot_requested_scan_zone`（轮盘 `Radar > Scan Zone` 用的同一机制），
  他会**自主扫描**这个方位/高度，IFF、目标识别、报点照常，默认持续 90 秒。
  手动期间每帧重申扫描区（防止一轮扫完后切回默认区），并临时屏蔽
  `MoveRadarCursor:ClearTarget`（防止 TDC 每帧被拉回中心）；自动对焦保持允许，
  发现目标时他仍会自己追过去。点「归中」或到时恢复默认扫描。
  `Config.DIRECTED_SCAN_SECONDS` 可调。
- **量程自动调档**：目标距离超过当前雷达量程时，mod 会把 `Radar Range` 旋钮调到
  刚好覆盖目标的一档（5/10/25/50/100/200 NM），等 0.35 s 确认后再压方位；
  `Config.AUTO_RANGE = false` 可关闭。
- **A/A+ 互斥**：检测到 A/A+ 时，收到第一条 `CUE` 会自动把它切到 **PILOT**，
  避免两边抢雷达游标；`Config.AA_PLUS_PILOT = false` 可关闭。

## 调试日志

`Saved Games\DCS_F4E\jester\mods\awacsmart\awacsmart.log`（每次进座舱清空）：

| 字段 | 含义 |
|---|---|
| `phase` | Jester 雷达当前相位 |
| `zone` | 当前扫描区，`CUSTOM` 表示我们请求的区 |
| `req` | 扫描请求是否仍有效 |
| `cx=当前/期望` | TDC 游标 X |
| `desired/current` | 天线期望/实际俯仰（度） |
| `track` | 是否在跟踪（锁定）状态 |

`Config.DEBUG_SCAN = false` 可关闭；排查“指向不生效/回原位”时先看它。

## 注意

- 雷达方位只有 ±60°，目标在侧后方时 AWACSMARK 会提示"超出范围"。
- 指向时若雷达不在 RDR/OPER，mod 会自动点 `Screen Mode` / `Radar Power` / `Radar Mode`，等 2 秒后再压。
- 本 mod 只做"雷达指向/锁定"，不涉及任何武器投放。
- 与 A/A+ 同时使用时，请把 A/A+ 切到 **PILOT**，避免它和本 mod 抢雷达游标。

## 更新

1. 关闭 DCS；
2. 用新版覆盖 `mods\awacsmart` 与 `mods\init\awacsmart`
   （保留你自己 `Config.lua` 里的 `SAVED_GAMES`）；
3. 完全重启 DCS。

## 卸载

删除 `mods\init\awacsmart`（关闭）或 `mods\awacsmart`（彻底删除）。
