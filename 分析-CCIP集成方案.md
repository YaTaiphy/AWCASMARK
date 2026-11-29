# 分析：把 CCIP 辅助投弹集成进 AWCSMARK（.NET WinForms）

> 结论：**可以集成，而且适合按“旁挂一个 DCS 导出脚本 + C# 重写运行时 + 独立「投弹」页 + 屏幕叠加层”的方式做**。
> 不需要 vJoy、不需要改游戏文件、不需要逐机型标定；FOV 由用户填或从游戏读，炸弹类型由用户选。
> 预计 5~6 个工作日，其中一半是移植（有 Python 参考实现可对拍），一半是叠加层和实机验证。

---

## 0. 先说结论

| 问题 | 结论 |
|---|---|
| 能不能在 dotnet 版里集成？ | 能。核心就是「RK4 弹道积分 + 相机投影」，纯计算，无第三方库 |
| 要不要连 milsight 的 vJoy/密位路线一起搬？ | **不要**。那条路要逐机型标定密位量程，你已经明确要「FOV + 炸弹类型 + 叠加层」 |
| DCS 侧要不要改现有 `AWCSMARK.lua`？ | **不建议**。新加一个 `MilSightExport.lua`（30 Hz、UDP 42700），与预警链路完全隔离 |
| CCIP 什么时候跑？ | 打开程序后，进「投弹」页点「开始」才跑；点「停止」立即停（关 UDP、关叠加层） |
| 精度靠什么保证？ | 复用 milsight 已经验证过的物理模型与参数（SAMP-400 LD 24 条真实弹道、落点平均误差 8 m） |

---

## 1. milsight 是什么

`F:\milsight` 是一个 Python 工具：**把「按投弹表压光环」换成「实时解算落点」**。

```
DCS Export ──UDP 42700──▶ 状态帧 ──▶ RK4 弹道积分 ──▶ 落点
                                                   ├─▶ 下压角 θ(mrad) ──▶ vJoy 轴 / 按键（路线 B）
                                                   └─▶ 相机投影 ──▶ 屏幕像素 ──▶ 透明叠加层（路线 A）
```

- **路线 A（叠加层）**：在游戏画面上画一个准星，位置就是预计落点。不需要任何驱动、不受光环量程限制，只要有相机位姿和 FOV。
- **路线 B（拨光环）**：算「光环该下压多少密位」，通过 vJoy 虚拟轴/按键去拧座舱里的旋钮。这条要逐机型标定量程（`config/sights.json`），且每架飞机都要在 DCS 里绑一次轴。

**你要的是路线 A**：用户填 FOV、选炸弹类型、点开始，叠加层在游戏里出准星。

### 1.1 数学链（要移植的部分）

| 步骤 | 位置 | 内容 |
|---|---|---|
| 大气 | `milsight/atmos.py:12-45` | ISA：`T0=288.15`、`P0=101325`、`L=0.0065`、`R=287.05`、`γ=1.4`，11 km 对流层顶 |
| 阻力曲线 | `ballistics.py:28-46` | DCS `cx_coeff` 五参数跨音速曲线：`<0.6` 常数、`0.6~0.9` 幂次上升、`0.9~1.1` 峰值、`1.1~1.4` 下降、`>1.4` 常数 |
| 积分 | `ballistics.py:103-243` | RK4，`dt=0.01`，`a = g + drag + thrust`；开伞后按 `chute_drag_area`（CdA，m²）加阻力；落地线性插值细化 |
| 下压角 | `ballistics.py:251-262` | `θ = atan2(-Δ·up, Δ·fwd) * 1000`（mrad），天然含迎角 |
| 求解入口 | `solver.py:55-133` | 校验帧龄/速度/俯仰/离地高度 → 积分 → 下压角 → 警告 |
| 相机投影 | `camera.py:46-74` | `tan_az=right/fwd`、`tan_el=up/fwd`，按水平/垂直 FOV 换算像素 |
| 相机来源 | `camera.py:80-103` | 位姿必须来自游戏；FOV 可以是游戏值或手填，位姿不能编 |

### 1.2 数据协议（DCS → 程序）

`F:\milsight\dcs\MilSightExport.lua`（408 行）以 30 Hz 发文本行到 `127.0.0.1:42700`：

```
MSH,<脚本版本>,<DCS版本>,<可用API>                      一次
MSA,<机型名>                                            换机型/每 5 s
MS,<seq>,<t>,<x>,<y>,<z>,<vx>,<vy>,<vz>,
   <pitch>,<bank>,<heading>,<msl>,<agl>,<ground>,
   <fwd xyz>,<up xyz>,<right xyz>,                      ← 机体基（实测不可靠，默认不用）
   <cam px,py,pz>,<cam fx,fy,fz>,<cam ux,uy,uz>,<cam rx,ry,rz>,<fov>   ← 相机位姿 + FOV
MST,<seq>,<x1>,<z1>,<h1>,...                           4 Hz 地形条带
```

空字段 = 游戏这一帧没给，接收端保持 `None`，**绝不猜**（`state.py:4-15`）。

关键点：
- **相机位姿**（`LoGetCameraPosition`）是叠加层的前提，缺了就不画，并显示原因。
- **FOV** 从 `camera.fov` / `LoGetCameraFOV` / `LoGetFOV` / `LoGetViewAngle` 依次探测，弧度自动换算；仍然没有就用手填值。
- **地面高度** 优先用 `LoGetAltitude(x, z)` 条带，否则用本机脚下地面（`MS` 的 `ground` 字段），再否则拒绝出解。

### 1.3 已验证到什么程度

| 武器 | 参数 | 状态 |
|---|---|---|
| SAMP-400 LD | `drag_scale 0.9223` | **已验证**：24 条 DCS 真实弹道，落点平均误差 8 m（0.4% 射程），高度 RMSE 4 m |
| SAMP-400 HD | `CdA 5.0` | **已标定**（动态暂停、单点，2026-11-29） |
| Mk-82 Snakeye / AIR | `CdA 0.88`（等价平飞 factor 15） | 平飞已对，俯冲待复核 |
| SAMP-250 HD | `CdA 5.0` | 假设值（沿用 400 HD 伞） |
| Mk-82/83/84、SAMP-125/250 LD | `cx_coeff` 几何参数 | 未对照实测 |
| 机炮、火箭 | 估算 | 未标定 |

参数在 `F:\milsight\config\weapons.json`（19 种，含 `status: validated/calibrated/estimated/uncalibrated`）。

---

## 2. 和 AWCSMARK 的关系

### 2.1 能复用的

| AWCSMARK 已有 | 与 CCIP 的关系 |
|---|---|
| WinForms 主窗口 / 深色主题 / 页面切换（`Ui/MainForm.cs`、`RadarControl.ShowDataPanel`） | 「投弹」页照「数据」页做 |
| UDP 监听（`Net/UdpListener.cs`） | 加一个端口参数，再开一个 42700 实例 |
| 配置（`Core/AppConfig.cs`，共用 `AWACASConfig.json`） | 加 `ccip_*` 字段 |
| 安装器（`installer/AWCASMARK.Setup`） | 增加「写入 CCIP 导出脚本」勾选项 |
| 叠加层经验 | 杰哥面板已经做过置顶/穿透，可复用窗口样式套路 |

### 2.2 不能复用的

- **现有 `AWCSMARK.lua` 不够**：它 10 Hz 只发 17 个字段（位置/姿态/速度/高度），没有**相机位姿**、没有**相机 FOV**、没有 `LoGetAltitude` 地面高度。CCIP 叠加层三样都要。
- **口径也不同**：预警链路是「文字通报 → 雷达标记」，CCIP 是「弹道 → 屏幕坐标」，两者没有共享中间数据，硬塞进一个类只会互相拖累。

---

## 3. 推荐方案 A：旁挂导出 + C# 运行时 + 独立页面

### 3.1 数据通路

```
DCS ── MilSightExport.lua（30 Hz）──▶ UDP 127.0.0.1:42700
                                        │
                              CcipReceiver（只在点「开始」后启动）
                                        │
                              CcipState（协议解析，空字段=不可用）
                                        │
   AWCSMARK.lua 17 字段 ─▶ 12345 ─▶ 现有雷达（完全不受影响）
                                        │
                              CcipSolver（RK4 + 武器库 + 地形）
                                        │
                    ┌───────────────────┴────────────────────┐
              相机投影（camera）                        页面状态（mil/rng/tof）
                    │
              CcipOverlay（透明、置顶、点击穿透，盖在 DCS 客户区）
```

- 42700 只在「投弹」页点开始后才 `Start()`，停止即 `Stop()`，符合你「点开才运行」的要求。
- 两个 UDP 端口互不影响：预警页照旧 12345；CCIP 停止后 42700 关闭，DCS 继续发也不会报错（UDP 丢包）。

### 3.2 页面与交互（照「数据」页做）

雷达区上方工具栏不变，新增一个复选框：

```
[简要] [开始/停止] [信息查看] | 模式:[▾] 单位:[▾]

 ☑ 置顶   ☐ 数据   ☑ 杰哥   ☐ 投弹      ← 第四个复选框
```

勾选「投弹」后，雷达区换成 CCIP 页面（雷达不绘制，但仍在后台收报文，切回去立刻是最新状态）：

```
┌─ 投弹（CCIP）────────────────────────────────┐
│  武器  [ SAMP-400 LD            ▾ ]  已标定  │
│  FOV   [ 60    ] 度   ☐ 强制使用此 FOV       │
│  状态  等待 DCS 数据…                         │
│        mil 168.4 | 斜距 2650 m | 飞行 11.9 s  │
│  地形  平地（本机脚下 1283 m）                │
│                                              │
│            [ 开始 ]  ← 点击后变 [ 停止 ]      │
└──────────────────────────────────────────────┘
```

- **开始**：启动 42700 监听 + 叠加层 + 30 Hz 解算；按钮文字变「停止」。
- **停止**：关监听、关叠加层、清状态；按钮恢复「开始」。
- **FOV**：默认「自动」（游戏给什么用什么）；手填值作为兜底，勾「强制」则无视游戏值。默认 60°。
- **武器**：下拉列 `weapons.json` 全部条目，右侧显示状态徽标（已验证/已标定/估算/未标定），未标定的在状态栏给黄色提醒。
- **状态行**：mil、斜距、飞行时间、地形模式、相机来源；无解时显示原因（如「无相机位姿」「离地太低」「等 DCS 数据」）。

### 3.3 叠加层（关键实现）

milsight 用 Tk 的 `-transparentcolor` + `WS_EX_TRANSPARENT`（`overlay.py:1-190`）。WinForms 等价做法：

| 需求 | 做法 |
|---|---|
| 透明 | `Form.TransparencyKey = Color.Fuchsia; BackColor = Fuchsia` |
| 置顶 | `TopMost = true` |
| 点击穿透 | `CreateParams` 加 `WS_EX_TRANSPARENT \| WS_EX_LAYERED \| WS_EX_NOACTIVATE \| WS_EX_TOOLWINDOW`，并重写 `ShowWithoutActivation => true` |
| 贴住游戏 | 1 Hz 枚举窗口，标题含 `Digital Combat Simulator` 或进程名 `dcs.exe`（照 `window.py:41-68`），取 `GetClientRect + ClientToScreen` 设 `Bounds` |
| 绘制 | 透明全屏窗 + 只 `Invalidate(准星外接矩形)`，避免 4K 全窗重绘；准星 = 圆环 + 中心点 + 四向刻度 + 文本（mil/距离/飞行时间） |
| 无解时 | 叠加层隐藏，原因显示在页面上（不在屏幕中央弹字，避免挡视线） |

**必须写进说明的限制**：DCS 用「独占全屏」时叠加层不可见，必须用**窗口化/无边框全屏**；这是所有叠加类工具的共性问题。

### 3.4 代码结构（新增 `AWCSMARK.WinForms/Ccip/`）

| 文件 | 对应 Python | 行数（参考） | 难度 |
|---|---|---|---|
| `Ccip/Atmos.cs` | `atmos.py` | 45 | ★ |
| `Ccip/Ballistics.cs` | `ballistics.py` | 262 | ★★（核心里程碑） |
| `Ccip/WeaponDb.cs` | `weapons.py` + `weapons.json` | 60 + JSON | ★ |
| `Ccip/CcipState.cs` | `state.py` | 214 | ★★（协议容错） |
| `Ccip/CcipReceiver.cs` | `receiver.py` + UDP | 80 | ★（复用现有 UdpListener 思路） |
| `Ccip/CcipSolver.cs` | `solver.py` + `terrain.py` | 180 | ★★ |
| `Ccip/CcipCamera.cs` | `camera.py` | 110 | ★★（投影公式） |
| `Ccip/CcipOverlay.cs` | `overlay.py` + `window.py` | 220 | ★★★（Win32 样式/跟随/DPI） |
| `Ui/CcipPage.cs` | （新） | 260 | ★★（控件布局 + 开始/停止） |
| `Dcs/MilSightExport.lua`（打包用） | 原样复制 | — | — |

配套改动（小）：
- `Net/UdpListener.cs`：构造函数接受端口（现在写死 `Constants.UdpListenPort`，第 90-91 行）。
- `Core/AppConfig.cs`：加 `ccip_weapon`、`ccip_fov`、`ccip_force_fov` 三个字段（共用 JSON）。
- `Ui/MainForm.cs`：加「投弹」复选框、页面切换、CCIP 生命周期（开始/停止/关窗清理）。
- `tools/` + `installer/`：分发 `MilSightExport.lua`，安装器加勾选项与 `Export.lua` 挂载行。

### 3.5 线程与性能

- 解算：30 Hz，RK4 `dt=0.01`，单发炸弹约 1200 步；Python 实测 2.9 ms/帧，C# 预计 0.3~0.8 ms/帧，放 UI 线程可接受（30 Hz × 0.8 ms ≈ 2.4% CPU）。
- 若后续接机炮/火箭（步长更小、最多 18.7 ms），再改到后台线程 + 双缓冲发布；第一版不必提前复杂化。
- 叠加层重绘只画准星附近小矩形，避免 4K 全窗刷新。

### 3.6 武器库与配置

- `weapons.json` 作为**嵌入资源**打包，启动时读；同时支持程序目录下同名文件覆盖（方便你后续标定后直接改，不用重编译）。
- 页面只展示 `kind=bomb` 的默认清单，可加「显示机炮/火箭」开关（它们目前是未标定状态）。

---

## 4. 备选方案 B：合并进 `AWCSMARK.lua`

把相机、地面高度、30 Hz 都塞进现有脚本，只用一个 UDP 端口。

**不采用**，原因：

1. 现有脚本 10 Hz / 17 字段是雷达链路的一部分，改成 30 Hz + 37 字段会动到已验证的预警功能；
2. `AWCSMARK.lua` 已经被大量用户安装，升级要覆盖旧文件，回滚成本高；
3. 两个脚本各发各的，互不干扰，出问题好定位（42700 收不到 = 只影响投弹）。

代价是多一个 `Export.lua` 挂载行，安装器自动加。

---

## 5. 参数与状态（直接照搬 `weapons.json`）

| 武器 | 关键参数 | 状态 | 备注 |
|---|---|---|---|
| SAMP-400 LD | `drag_scale 0.9223` | validated | 24 条真实弹道，8 m 均值 |
| SAMP-400 HD | `CdA 5.0` | calibrated | 动态暂停单点 |
| Mk-82 Snakeye / AIR | `CdA 0.88` | estimated | 平飞已对，俯冲待复核 |
| SAMP-250 HD | `CdA 5.0` | estimated | 假设同 400 HD |
| Mk-82 / 83 / 84 | DCS `cx_coeff` | estimated | 未对照实测 |
| SAMP-125 / 250 LD | `drag_scale 0.9223` | estimated | 未对照实测 |
| M39A2 / M61A1 / DEFA 552 | 初速 + 估算阻力 | uncalibrated | 页面默认显示 |
| Hydra 70 / Mk 4 / SNEB / S-5KO | 推力估算 | uncalibrated | 页面默认显示 |

界面上**如实显示状态**，未标定的在状态栏提示，避免「假装准」。

---

## 6. 风险与限制

| 风险 | 影响 | 处理 |
|---|---|---|
| DCS 独占全屏 | 叠加层看不见 | 文档要求窗口化/无边框；页面提示 |
| 无相机位姿（部分机型/视角） | 不能投影 | 显示「无相机位姿」，回退到「只在页面显示 mil」 |
| FOV 口径不一（水平/垂直、度/弧度） | 准星偏移 | 沿用 milsight 的探测顺序 + 手填兜底；文档说明 FOV 指水平视角 |
| 平飞/俯冲姿态误差、倾斜未补偿 | 有风/大坡度时偏差 | 与 milsight 相同的已知限制，文档写明 |
| 地形假设为平地 | 山区落点偏差 | 先用 `LoGetAltitude` 条带；没有就平地并在页面标注 |
| 联机 IC / 服务器规则 | 可能被视为作弊 | 不改游戏文件；文档提示，联机自行判断 |
| 延迟 | 30 Hz + 解算 ≈ 30~60 ms，250 m/s 下约 8~15 m | 与 milsight 一致；不做预测补偿（第一版） |

---

## 7. 工作分解（预计 5~6 人日）

| 阶段 | 内容 | 产出 | 人日 |
|---|---|---|---|
| 1 | `Atmos` + `Ballistics` + `WeaponDb` + 离线对拍（对 Python 输出） | 可单测的弹道核心 | 1.5 |
| 2 | `CcipState` + `CcipReceiver` + `CcipSolver` + 地形 | 输入 JSON 帧 → 输出 mil/落点 | 1.0 |
| 3 | `CcipCamera` + `CcipOverlay` + DCS 窗口跟随/穿透 | 屏幕上出现准星 | 1.0 |
| 4 | `CcipPage` + 主窗口接线（开始/停止/关窗清理） | 界面可用 | 1.0 |
| 5 | 导出脚本打包 + 安装器 + 文档 | 可分发包 | 0.5 |
| 6 | 实机验证（平飞/俯冲/不同弹种）+ 调参 | 验收记录 | 1.5 |

**验收标准**（第一版）：
- 同一份 `MS` 帧输入，C# 与 Python 的落点误差 < 1 m、mil 误差 < 0.5 mrad；
- 实机平飞投 SAMP-400 LD：准星与飞机自带 CCIP 落点目视一致（±10 m 内）；
- 停止后 42700 端口关闭、叠加层消失、CPU 回到基线；
- 开程序但不点开始：无 42700 监听、无叠加层、内存不变。

---

## 8. 验证方案（不依赖真机也能先跑）

1. **离线对拍**：用 Python 跑一批固定输入（高度 200~3000 m、速度 150~300 m/s、俯仰 -30~10°、各弹种），存 JSON；C# 跑同一批，逐项比 `mil/落点/tof`。
2. **协议对拍**：把 milsight 的 `tests/test_protocol.py` 用例翻成 C#，含空字段、坏行、相机缺失。
3. **假数据源**：把 `F:\milsight\tools\fake_sender.py` 改成发 42700（或 C# 内置 `--sim` 模式），配一个标题为 `Digital Combat Simulator` 的假窗口，验证叠加层跟随、穿透、无解提示。
4. **实机**：起 DCS（窗口化），进 F-5E/F-4E，平飞投弹，录屏对比准星与真实落点；再测俯冲。

---

## 9. 需要你确认的 4 件事

1. **导出脚本**：同意「新加 `MilSightExport.lua`（42700，30 Hz）」，不动现有 `AWCSMARK.lua`？（推荐 ✅）
2. **FOV**：默认「游戏给的值优先，手填兜底」，并给一个「强制手填」复选框？（还是默认就用手填值？）
3. **页面形式**：照「数据」页做一个全屏替换的「投弹」页，雷达后台继续收报文？（推荐 ✅）
4. **武器范围**：第一版只做炸弹，机炮/火箭在列表里标「未标定」但可选用？（还是先隐藏？）

确认后我按上面第 7 节的分阶段开始写，先交「弹道核心 + 离线对拍」，再往叠加层和页面推进。

---

## 10. 实现状态（2026-11-29）

已按上面的方案 A 落地，分支 `feat/ccip`：

| 模块 | 文件 | 状态 |
|---|---|---|
| ISA 大气 | `Ccip/CcipAtmos.cs` | ✅ 与 Python 逐位一致 |
| 弹道积分 / 阻力曲线 | `Ccip/CcipBallistics.cs` | ✅ 1543 用例对拍，落点/mil/tof 误差 0 |
| 武器库 | `Ccip/Weapons.cs` + `Ccip/weapons.json`（嵌入资源） | ✅ 17 件武器，状态标签照搬 |
| 协议解析 / 姿态基 | `Ccip/CcipState.cs` | ✅ MS/MSH/MSA/MST，空字段不猜 |
| 地形 | `Ccip/CcipTerrain.cs` | ✅ 条带 / 平地 / 无 |
| 求解 | `Ccip/CcipSolver.cs` | ✅ 拒绝路径与告警一致 |
| 相机投影 | `Ccip/CcipCamera.cs` | ✅ 手填 FOV 优先（按你的决定） |
| 叠加层 | `Ccip/CcipOverlay.cs` | ✅ 透明置顶点击穿透，跟随 DCS 窗口 |
| 运行时 | `Ccip/CcipRuntime.cs` | ✅ 42700 监听 + 30 Hz 解算 + 状态事件 |
| 投弹页 | `Ui/CcipPage.cs` + `MainForm` | ✅ 整块替换雷达区，雷达后台继续收报文 |
| DCS 脚本 | `tools/dcs_hook/MilSightExport.lua` | ✅ 原样分发，安装器自动写 + 挂载 |
| 安装器 | `installer/AWCASMARK.Setup` | ✅ 钩子脚本选项一并写 MilSightExport.lua 与第二条 Export 行 |

验证：
- `dotnet build -c Release` 0 error；对拍 1543 用例 0 失败（`AWCSMARK.WinForms/.verify/CcipParity`）。
- 冒烟（`.verify/CcipSmoke`）：假 DCS 窗口 + 50 帧 MS 数据 → 叠加层贴住客户区、准星绘制、状态 `mil 464.3 | 斜距 3350 m | 飞行 18.9 s`，与 Python 参考值一致。
- 未做：实机（真 DCS）验证；机炮/火箭标定。

### 补充（4.3.4）：FOV 改为「导出优先」

- 相机 FOV 不再只用界面手填：优先用 `MilSightExport.lua` 发来的第 37 字段（`LoGetCameraPosition` 的 fov 字段，或 `LoGetCameraFOV` / `LoGetFOV` / `LoGetViewAngle`，Lua 侧已归一化成度），
  只有在缺失或超出 10°~170° 时才退回手填值。
- 投弹页在运行中实时显示「当前 75.0°（导出）」/「当前 60.0°（手填）」，旁边就是兜底输入框。
- 对拍已同步：`CcipParity` 的 72 条相机用例改为「导出优先」语义，1543 条全过。