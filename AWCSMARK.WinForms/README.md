# AWCSMARK.WinForms

AWCSMARK 的 **C# / .NET 9 WinForms** 实现（当前版本 **4.10.2**，取代根目录的 Python / PySide6 版本）。

两块功能：

- **雷达**：读 DCS 钩子日志里的预警机通报 → 解析敌机标记 → 绘制雷达 → 点击目标让 F-4E 的 Jester 把雷达指过去；
- **投弹**：读 UDP 42700 的姿态/挂载/大气 → 用游戏本体的弹道数据解算 → CCIP 准星 / CCRP 上抛提示。

选择 WinForms 的原因（实测，见 `../分析-C++与dotnet重写可行性.md`）：

| 版本 | 工作集 | 专用内存 |
|---|---:|---:|
| Python + PySide6（源码运行） | 72 MB | 32.7 MB |
| Python 打包 exe（带 UPX 壳） | 242 MB | 190 MB |
| **本工程（WinForms）** | **54 MB** | **12.5 MB** |

## 构建 / 运行

```powershell
cd F:\AWCSMARK\AWCSMARK.WinForms

# 调试运行
dotnet run -c Release

# 单文件发布（需要目标机装 .NET 9 Desktop Runtime）
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish

# 自包含发布（目标机不用装运行时，体积约 150 MB）
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish-self
```

环境：.NET 9 SDK（9.0.305）+ Windows 10/11。无 NuGet 依赖，只用 WinForms / GDI+ / `System.Text.Json`。

## 目录

```
AWCSMARK.WinForms\
  Core\        配置（与 Python 版共用 AWACASConfig.json）、常量、日志、几何、数据模型
  Dcs\         钩子行协议、四种通报解析、pipeline、router、日志增量读取
  Radar\       雷达渲染（网格 / 敌我标记 / 数据面板 / 点击命中）
  Ccip\        CCIP/CCRP 求解、武器库、UDP 42700、准星叠加层、靶点取样
  Jester\      指向参数换算、命令文本协议、cmd.txt 原子写入、Saved Games 路径
  Net\         UDP 本机数据、/team 队友同步、退避线程
  Ui\          主窗口、雷达控件、杰哥面板、投弹页、设置对话框、深色主题
  .verify\     验证工程（不参与产品编译）
```

## 与 Python 版的关系

**共用**（可以同时装，切着用）：

- 配置：`%LOCALAPPDATA%\AWACASConfig.json`
- 钩子日志：`%LOCALAPPDATA%\AWACSMARK\messages.log`
- Jester 命令：`<保存的游戏>\DCS_F4E\jester\mods\awacsmart\cmd.txt`
- UDP 本机数据：`127.0.0.1:12345`，同一套 17 字段 CSV
- 队伍同步：同一个 `/team` 接口

**不同**：

| 项 | Python 版 | 本工程 |
|---|---|---|
| 日志位置 | 脚本目录 `logs\app.log` | exe 目录 `logs\app.log` |
| 旧 `AWACASConfig.txt` | 自动迁移 | 不迁移（用设置窗口确认一次即生成 JSON） |
| 状态栏 | 只有窗口标题提示 | 底部状态栏 + 标题 |
| 菜单栏 | 有一条空菜单栏 | 无 |
| DPI | Qt 逻辑坐标 | 手写 `DeviceDpi/96` 换算（PerMonitorV2） |

## 验证

```powershell
# 弹道对照
dotnet build .verify\BombParity\BombParity.csproj -c Release    # 159 例炸弹落点
dotnet build .verify\Physics\Physics.csproj -c Release          # 12 例（炸弹/高阻/火箭）
dotnet build .verify\RocketCheck\RocketCheck.csproj -c Release  # 火箭 wfmnurs 对照

# 性能/真值
dotnet build .verify\Perf\PerfCheck.csproj -c Release
.\.verify\Perf\bin\Release\net9.0-windows\PerfCheck.exe tacview   # Tacview 实测对照
.\.verify\Perf\bin\Release\net9.0-windows\PerfCheck.exe cluster   # 集束弹
.\.verify\Perf\bin\Release\net9.0-windows\PerfCheck.exe ccrp      # CCRP 残差

# 端到端冒烟（真实 MainForm + 真实 UDP + 截图）
dotnet build .verify\CcipSmoke\CcipSmoke.csproj -c Release
.\.verify\CcipSmoke\bin\Release\net9.0-windows\CcipSmoke.exe runtime 4
.\.verify\CcipSmoke\bin\Release\net9.0-windows\CcipSmoke.exe weaponsearch
.\.verify\CcipSmoke\bin\Release\net9.0-windows\CcipSmoke.exe tosspage

# UI 冒烟
dotnet build .verify\UiSmoke\UiSmoke.csproj -c Release
```

结果写到各工程输出目录的 `ccip_diag.txt` / `diag_*.txt`，失败行以 `FAIL` 开头。

## 武器库（4.10）

`Ccip\weapons.json` 共 **240 种**武器，每项含：

```json
{
  "kind": "rocket",
  "display": "S-8OFP2",
  "short": "S-8OFP2",
  "zh": "S-8OFP2 80毫米破片火箭弹（MPP）",
  "warhead_kind": "frag",
  "mass": 16.7,
  "caliber": 0.08,
  "cx": [1, 0.9309214, 0.67, 0.3322673, 2.08],
  "cx0": [0.49, 0.49, ... 16 点 ...],
  "ma": 0.131698, "mw": 1.4351299,
  "char_len": 1.428, "inertia": 2.833,
  "rocket_fuel_mass": 3.6, "rocket_impulse": 235, "rocket_work_time": 1.55,
  "source": "dcs_warhead_fm"
}
```

数据全部来自 DCS 本体：

```text
predefined_fm(...)         阻力（16 点 Cx0 / 5 参数 cx_coeff）、口径、Ma/Mw/L/I
predefined_engine(...)     燃料、冲量、工作时间、总质量
predefined_warhead(...)    战斗部质量/长度/口径
declare_weapon(t)          炸弹/集束弹的 fm 表与减速伞参数
```

质量按游戏 `BatchDeclareRockets` 的公式逐型号计算：

```text
fm.mass = engine.total_mass + warhead.mass
fm.L    = engine.length     + warhead.length
fm.I    = 1/12 · mass · L²
```

同步脚本：`..\tools\sync_weapons.py`（内置 `GAME_VARIANTS` / `GAME_BOMB_FIX` 两张游戏数据表，
重跑不会把游戏值覆盖回旧值）。游戏数据 dump 与解析脚本在 `.verify\dcs_dump\`。

## 界面细节

- **图标**：`app.ico` 由仓库根目录的 `C.gif` 第一帧生成（多尺寸），已设为 exe 图标。
- **雷达字号**：设置 → 基本 → 雷达字号，四档 `小 0.9x / 标准 1.0x / 大 1.2x / 特大 1.4x`，默认 1.2x；
  配置键 `radar_font_scale`，改完立刻生效。
- **武器下拉**（4.10.1）：
  - 任意位置子串搜索（型号 / 中文名 / 战斗部类别 / 机型），空格分隔多关键词；
  - 排序：★ 当前挂载 → 火箭 → 炸弹 → 集束 → 机炮，同类按口径降序；
  - 输入文本与光标位置不会被重建菜单冲掉（`_suppressFilter` + 还原 Text）。

## 打包成安装程序

```powershell
# 产出 dist\AWCSMARK_Setup_v4.10.2.exe + 安装说明\
powershell -ExecutionPolicy Bypass -File ..\tools\build-winforms-setup.ps1
```

安装程序（`installer\AWCASMARK.Setup`）是 self-contained 单文件，没装 .NET 的机器也能打开并提示下载；
程序本体仍是 framework-dependent（约 3 MB），安装时：

- 复制程序本体到安装目录（默认 `%LOCALAPPDATA%\Programs\AWCSMARK`，无需管理员）
- 写入 DCS 脚本（`awacs_hook.lua` / `AWCSMARK.lua` / `MilSightExport.lua` / `Export.lua` 挂载行；已存在先备份 `.bak`）
- 可选安装 F-4E 杰哥 mod（顺便注释 `MissionScripting.lua` 的 `sanitizeModule('io')`，备份 `.awcsmk.bak`）
- 桌面快捷方式、开始菜单「卸载 AWCSMARK」

静默安装（自测，不动真实存档）：

```powershell
dist\AWCSMARK_Setup_v4.10.2.exe --silent --dir="%TEMP%\awc" --saved-games="%TEMP%\sg" --dcs="%TEMP%\dcs" --no-shortcut --no-jester
```

## CCIP / CCRP 实现要点

### 数据链路

- `MilSightExport.lua` 以 60 Hz 发 `MSA`（机型）/ `MSP`（挂载）/ `MST`（姿态）/ `ATM`（大气）/ `MSH`（HUD），
  并**串联**已有的 `LuaExportStart/AfterNextFrame/Stop`（Tacview、AWCSMARK 都在这个链上）；
- 解算前按帧龄外推（≤250 ms）：`pos += vel × AgeSeconds`，姿态/速度不变；
- 端到端延迟约 10–25 ms。

### 弹道

- 大气：`ρ = p·0.034/(9.8·T)`（QNH 来自游戏，缺失回退 ISA）；
- 阻力：`CdA = area · Cx(M)`；**火箭优先用 16 点 `Cx0`**，炸弹用 5 参数 `cx_coeff`；
- 火箭推力：`F = impulse · fuel_mass / work_time`；6DOF 风标姿态 + 发射管段；
- 集束弹：只算首颗子弹药（按质心，无散布），状态 `estimated`；
- 制导/滑翔弹（AFM）不建模，准星仅供参考；\n- **风**：对应 DCS 天气 4 层（地表/500/2000/8000 m），每层独立风向 + 风速，层间按风矢量 (u,v) 插值（4.10.2）。

### 精度（Tacview 实测）

| 案例 | 模型 | 实测 | 误差 |
|---|---|---|---|
| S-8KOM（Su-25，10.5 km） | 10369 m | 10500 m | −1.3% |
| SNEB Type 251（幻影 F1，11.2 km） | 10839 m | 11198 m | −3.2% |
| S-5M（Su-25，7.3 km） | 7205 m | 7268 m | −0.9% |

## 内存

- 运行中：开始后内存从 ~16 MB 涨到 **约 34 MB 专用内存 / 88 MB 工作集** 后稳定；
- 停止后：做一次压缩 GC，专用内存回落到 ~16 MB（4.3.10 起）；
- 体检日志：运行中每 5 分钟往 `logs\app.log` 写一行
  `[mem] priv=33.7MB ws=88.1MB heap=0.7MB dict=47/0 gdi=88 hnd=442 thr=7`。

## 已知限制

- 设置对话框「基本」页第一次需要点一次「确认」，之后才能开始任务（沿用 Python 版行为）。
- 控件外观是自绘近似：QSS 的圆角/渐变无法逐像素复刻。
- 雷达文字用 Consolas（中文回落 Microsoft YaHei），与 Qt 默认字族字宽略有差异。
- 命中阈值 14px 是渲染层常量，150% 缩放下等效约 9 逻辑像素。
- 独占全屏下准星叠加层不可见（置顶透明窗被游戏覆盖）。
- `.verify` 里 `DrawToBitmap` 不渲染重叠的杰哥浮层（测试工具限制，真实窗口正常）。

## 文档

- 操作手册：[../操作说明-v4.10.html](../操作说明-v4.10.html)
- 杰哥安装：[../tools/jester/INSTALL.md](../tools/jester/INSTALL.md)
- 总览：[../readme.md](../readme.md)
