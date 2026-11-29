# AWCSMARK.WinForms

AWCSMARK 的 **C# / .NET 9 WinForms** 版本，与仓库根目录的 Python 版功能对齐：
读取 DCS 钩子日志里预警机通报 → 解析成敌机标记 → 画雷达 → 点击目标让 F-4E 的 Jester 把雷达指过去。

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
# → publish\AWCSMARK.exe（约 300 KB）

# 自包含发布（目标机不用装运行时，体积约 150 MB）
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish-self
```

环境：.NET 9 SDK（9.0.305）+ Windows 10/11。无任何 NuGet 依赖，只用系统自带的 WinForms / GDI+ / `System.Text.Json`。

## 目录

```
AWCSMARK.WinForms\
  Core\        配置（与 Python 共用 AWACASConfig.json）、常量、日志、几何、数据模型
  Dcs\         钩子行协议、四种通报解析、pipeline、router、日志增量读取
  Radar\       雷达渲染（网格 / 敌我标记 / 数据面板 / 点击命中）
  Jester\      指向参数换算、命令文本协议、cmd.txt 原子写入、Saved Games 路径
  Net\         UDP 本机数据、/team 队友同步、退避线程
  Ui\          主窗口、雷达控件、杰哥面板、设置对话框、深色主题
  .verify\     迁移期验证工程（不参与产品编译）：行为对拍、渲染冒烟、UI 冒烟
```

## 与 Python 版的关系

**共用**（可以同时装，切着用）：

- 配置：`%LOCALAPPDATA%\AWACASConfig.json`（字段名完全一致，含 `server_mode`→`message_format` 迁移）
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

## 已知差异 / 待办

- 设置对话框的「基本」页第一次需要点一次「确认」，之后才能开始任务（沿用 Python 版 `_args_ready` 的行为）。
- 控件外观是自绘近似：`QSS` 的圆角/渐变无法逐像素复刻，下拉箭头由系统绘制后重绘。
- 雷达文字用 Consolas（中文回落 Microsoft YaHei），与 Qt 默认字族的字宽略有差异。
- 命中阈值 14px 是渲染层常量，150% 缩放下等效约 9 逻辑像素。
- `.verify` 下的冒烟工程里 `DrawToBitmap` 不会渲染重叠的杰哥浮层（测试工具限制，真实窗口正常，见 `lead_smoke_jester_pw.png`）。

## 验证

```powershell
# 单元/对拍（迁移期）
dotnet build .verify\Dcs\Verify.csproj -c Release
dotnet build .verify\Radar\Verify.csproj -c Release
dotnet build .verify\Net\Verify.csproj -c Release

# 端到端冒烟：真实 MainForm + 真实钩子日志 + 真实 UDP，然后截图
dotnet build .verify\LeadSmoke\LeadSmoke.csproj -c Release
.\.verify\LeadSmoke\bin\Release\net9.0-windows\LeadSmoke.exe normal    # 也支持 jester / compact / data
```

`LeadSmoke` 会在自身目录留下 `lead_smoke_<模式>.png` 与 `diag_<模式>.txt`（消息条数、面板状态、DPI）。

## 界面细节（4.2 起）

- **图标**：`app.ico` 由仓库根目录的 `C.gif` 第一帧生成（16/24/32/48/64/100 多尺寸），已设为 exe 图标，窗口标题栏也跟着用。
- **高度数字**：雷达上的高度只显示整数（预警机也只报整数），不再带小数点。
- **雷达字号**：设置 → 基本 → 雷达字号，四档 `小 0.9x / 标准 1.0x / 大 1.2x / 特大 1.4x`，默认 1.2x（比旧版大一档）。
  配置键 `radar_font_scale`，写进共用的 `AWACASConfig.json`；改完立刻生效，不用重启。

## 打包成安装程序

```powershell
# 一次产出：dist\AWCSMARK_Setup_v4.3.10.exe + dist\安装说明\（lua + 使用说明）
powershell -ExecutionPolicy Bypass -File ..\tools\build-winforms-setup.ps1
```

安装程序（`installer\AWCASMARK.Setup`）是 self-contained 单文件，没装 .NET 的机器也能打开并提示下载；
程序本体仍是 framework-dependent（约 3 MB），安装时按需：

- 复制程序本体到安装目录（默认 `%LOCALAPPDATA%\Programs\AWCSMARK`，无需管理员）
- 写入 DCS 钩子脚本（`awacs_hook.lua` / `AWCSMARK.lua` / `Export.lua` 挂载行；已存在先备份 `.bak` 再覆盖）
- 可选安装 F-4E 杰哥 mod（顺便注释 `MissionScripting.lua` 的 `sanitizeModule('io')`，备份 `.awcsmk.bak`）
- 桌面快捷方式、开始菜单「卸载 AWCSMARK」

静默安装（自测，不动真实存档）：

```powershell
dist\AWCSMARK_Setup_v4.3.10.exe --silent --dir="%TEMP%\awc" --saved-games="%TEMP%\sg" --dcs="%TEMP%\dcs" --no-shortcut --jester
```

## CCIP 辅助投弹（4.3 新增）

左上角多一个「投弹」复选框，勾上后雷达区整块换成 CCIP 页（雷达仍在后台收报文）：

- 选炸弹（`Ccip/weapons.json`，带 validated/calibrated/estimated/uncalibrated 状态）、点 **开始**（FOV 优先用游戏导出值，页面填的是缺失时的兜底；运行中会实时显示「当前 xx°（导出/手填）」）。
- 运行时监听 `UDP 42700`（`MilSightExport.lua`），解算落点并在 DCS 画面上画准星（透明、置顶、点击穿透）；点 **停止** 立即关闭监听和叠加层。
- **DCS 必须窗口化 / 无边框全屏**，独占全屏看不到叠加层。
- 弹道模型与参数来自 MilSight（SAMP-400 LD 经 24 条真实弹道验证，落点平均误差 8 m）；机炮/火箭保留在列表里但标「未标定」。

DCS 侧脚本：`tools\dcs_hook\MilSightExport.lua` → `<保存的游戏>\DCS\Scripts\`，并在 `Export.lua` 加：

```lua
local selfMILSIGHTlfs=require('lfs');pcall(function() dofile(selfMILSIGHTlfs.writedir()..'Scripts/MilSightExport.lua') end)
```

移植的数值一致性用 `.verify/CcipParity` 对拍（1543 个用例，落点/mil/tof 误差 0）。

## 内存（4.3.10）

- 运行中：开始后内存会从 ~16 MB 涨到 **约 34 MB 专用内存 / 88 MB 工作集** 后稳定（雷达 + 数百目标 + 10 Hz 刷新）。
- 停止后：会做一次压缩 GC，专用内存回落到 ~16 MB（4.3.10 起）。
- 体检日志：运行中每 5 分钟往 `logs\app.log` 写一行
  `[mem] priv=33.7MB ws=88.1MB heap=0.7MB dict=47/0 gdi=88 hnd=442 thr=7`，
  长时间挂机后看这几项就能区分托管堆 / 原生 / 字典 / 句柄哪一类在涨。
- 已修：雷达每条文字都 `new StringFormat(StringFormat.GenericTypographic)` 导致每帧漏一个 GDI+ 原生对象。
### CCIP 导出脚本与 Tacview/预警共存

`MilSightExport.lua` 在 4.3.10 起会**串联**已有的 `LuaExportStart/AfterNextFrame/Stop`（Tacview、AWCSMARK 都在这个链上），
并且带重复加载守卫；安装器还会把 `Export.lua` 里重复的挂载行去重。所以：
- 不再需要关心它放在 `Export.lua` 的哪一行；
- 手工装脚本时也**必须**做同样的串联，否则放最后的脚本会顶掉前面所有导出。
### 叠加层性能（4.3.10）

- 准星叠加层从「整块 DCS 客户区的色键窗口」改成 **340×110 的小窗口 + UpdateLayeredWindow 逐像素 alpha**；
- 只在准星移动 / 文字变化时更新，单次约 1 ms；
- `开始` 时会把前台焦点还给 DCS（DCS 在后台会把帧率压到 30 fps）；
- 建议 DCS 用「无边框窗口」，不要独占全屏；不要勾主窗口的「置顶」。
### 延迟补偿（4.3.10）

- 导出状态帧 **30 Hz → 60 Hz**（`MilSightExport.lua` 的 `STATE_HZ = 60`，跟 DCS 帧率上限）；
- 解算定时器 **33 ms → 16 ms**；
- 解算前按帧龄外推：`pos += vel × AgeSeconds`、机载相机同样平移，姿态/速度不变，最多外推 250 ms。
- 端到端延迟从 35~70 ms 降到约 10~25 ms；**注意**这只消除「滞后」，不消除风/阻力带来的与飞行时间相关的固定偏差。
### 弹道模型（4.3.10，DCS 同款）

- **大气**：导出脚本每秒发一帧 `ATM`（QNH 来自 `LoGetBasicAtmospherePressure`，温度优先 `Weather.getTemperatureAndPressureAtPoint`，缺失时用 Mach/TAS 反推）；
  解算用 DCS 公式 `ρ = p·0.034/(9.8·T)`，拿不到任务数据时回退 ISA。
- **阻力**：`CdA = area · Cx(M)`，`Cx` 用 DCS 的 cx5 Hermite 曲线（`cx_interp`）；
  `area` 取 DCS 数据库的参考面积（火箭为 0，因此没有阻力项）。
- **重力/积分**：DCS 积分器同款固定 `g = 9.8`、半隐式欧拉、`dt = 0.01`。
- **弹药参数**：取自 DCS 弹道数据库（mass/caliber/cd/area/cx），覆盖低阻炸弹、高阻炸弹（开伞延迟/增阻）、火箭（燃料/冲量/燃烧时间）和集束弹。
- **集束弹**：子弹药按**质心**近似（无散布），状态标为 `estimated`。
- **验证**：`.verify/Physics` 用 BabyFoxSight 的 DCS 积分器做参考，12 个用例（炸弹/高阻/火箭）通过；
  允许误差 1.5%（实际差值会打印出来）。
### 幻影 F1 弹药与发射架（4.3.10）

- 新增弹种：**BLG-66 AC/EG**（集束）、**BAT-120**（伞降高阻）、**BAP-100**（伞 + 助推）、
  **SNEB-68 Type 251/253/256**（MATRA F1 火箭）。
- 发射架：移植 BabyFoxSight 的 `nurs_profiles` 全表（60 条 airframe×launcher + 12 个具名吊舱 + 6 个 F-18 吊舱），
  火箭投放按 `管口位置 + 俯仰 + 出管时间` 计算。
- 集束：BLG-66 按 DCS 时序（1.16 s 起抛、19 批 ×8、子弹药 0.4 m 伞、永不切伞）建模，
  按你的要求只算**首颗子弹药**的落点（不做 151 颗散布）。
- 引信：只使用 DCS 给定的预设（BLG-66 固定时序、BAT-120/BAP-100 固定开伞），**不提供自由输入**。
- 注意：`weapon_installations` 的火箭吊舱几何已导出（406 个站位，3.8 MB），但尚未接入计算；
  当前用 `nurs_profiles` 的俯仰/管口/出管时间，MATRA F1 俯仰为 0°。
### 武器库与引信（4.3.10）

- 武器库扩充到 **188 种**：DCS 弹道库里的全部炸弹/火箭弹（含集束、高阻、火箭），每项带
  `display`（游戏显示名）、`short`（下拉短名）、`category`（炸弹/集束/火箭/机炮）。
- 武器下拉框**可输入搜索**（AutoComplete），显示为「短名（类别·状态）」。
- 集束弹引信：
  - **BLG-66 AC/EG**：DCS 写死时序（1.16 s 起抛），只读提示，不允许改；
  - 其它集束弹：可在相机分组里选 **时间（秒）** 或 **高度（米）** 开舱，默认取 DCS 的布撒延时。
- 集束仍按你的要求只算**首颗子弹药**；状态统一标 `estimated`。