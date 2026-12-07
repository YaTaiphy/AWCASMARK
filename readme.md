# AWCSMARK — DCS World 预警机标记 + 投弹辅助

面向 **DCS World** 的辅助工具，两件事：

1. **雷达**：读取游戏内预警机通报（DCS 用户钩子，非截图 OCR），把敌机方位/距离/高度/航向画在雷达上，并可点选目标让 F-4E 的 Jester 把雷达指过去。
2. **投弹**：读取游戏导出的姿态/挂载/大气，用 **DCS 游戏本体的弹道数据**解算落点，提供 CCIP 俯冲准星与 CCRP 上抛投弹提示。

> 当前版本 **4.10.2**，主程序是 **C# / .NET 9 WinForms**（`AWCSMARK.WinForms/`）。
> 仓库根目录的 Python / PySide6 源码是 4.1 之前的旧实现，已被取代，仅留作参考。

---

## 文档

| 文档 | 内容 |
|---|---|
| [docs/](docs/README.md) | **项目文档**：需求 / 详细设计 / 功能 / 技术归纳（踩坑）/ 交接运维 |
| [操作说明-v4.10.html](操作说明-v4.10.html) | **完整操作手册**：安装、配置、雷达、CCIP / CCRP、武器库、常见问题 |
| [AWCSMARK.WinForms/README.md](AWCSMARK.WinForms/README.md) | 工程说明、构建、目录结构、验证工程 |
| [tools/jester/INSTALL.md](tools/jester/INSTALL.md) | F-4E 杰哥 mod 安装 |

---

## 核心功能

### 雷达

| 功能 | 说明 |
|---|---|
| 敌机标记 | 钩子日志 → 文本解析 → 雷达标绘（位置 / 高度 / 航向箭头） |
| 通道路由 | 自动识别 SPS 面板 / 传统 BRA / 牛眼 / 英文格式 |
| 接敌状态 | HOT（迎头）/ COLD（追击）/ FLANK（侧对） |
| 时间衰减 | 标记随残留时间淡出，重复播报自动续命 |
| 友机显示 | 队友位置同步（HTTP `/team`） |
| 三种显示模式 | 中心绝对方位 / 直对（机头向上）/ 中心直对 |
| 简要模式 | 无边框全屏雷达，可拖动缩放，适合叠在游戏上 |
| 杰哥联动（F-4E） | 点选敌机 → 指向 / 锁定，自动调档，A/A+ 兼容 |

### 投弹

| 功能 | 说明 |
|---|---|
| CCIP 准星 | 60 Hz 导出 + 帧龄外推，准星叠加在 DCS 画面上（点击穿透） |
| CCRP 抛投 | 1D 反解最优俯仰角、释放倒计时、FPV 提示、偏航角 |
| 地图取点 | F10 里拖目标到屏幕中心 → 取样为靶点 |
| 武器库 | **240 种**武器，全部带中文名与战斗部类别（破甲/高爆/破片/发烟/照明） |
| 选弹搜索 | 任意位置子串匹配：`ofp2`、`发烟`、`破甲`、`Su-25`；挂载弹 ★ 优先 |
| 引信 | 炸弹可按时间（秒）或高度（米）空爆；集束弹按 DCS 时序或自定开舱 |

---

## 数据来源：全用游戏本体

弹道参数不再依赖第三方拟合库，直接取自 DCS 安装目录与运行时导出：

```text
CoreMods\aircraft\AircraftWeaponPack\*.lua   declare_weapon / 各弹种声明
predefined_fm(...)        阻力表（含 16 点 Cx0）、质量、口径、Ma/Mw/L/I
predefined_engine(...)    燃料、冲量、工作时间、总质量
predefined_warhead(...)   战斗部质量/长度/口径
```

关键公式（与游戏的 `BatchDeclareRockets` / `BatchDeclareBombs` 一致）：

```text
fm.mass = engine.total_mass + warhead.mass     # 逐型号，不能共用基础表
fm.L    = engine.length     + warhead.length
fm.I    = 1/12 · mass · L²
caliber = warhead.caliber
F_thrust = impulse · fuel_mass / work_time
```

因此同一族不同战斗部的射程本来就不同（例如 SNEB 251/253/256 的质量分别是
4.31 / 5.05 / 6.26 kg），程序按各自质量分别解算。

### 精度（Tacview 实测）

| 案例 | 模型 | 实测 | 误差 |
|---|---|---|---|
| S-8KOM（Su-25，10.5 km） | 10369 m | 10500 m | −1.3% |
| SNEB Type 251（幻影 F1，11.2 km） | 10839 m | 11198 m | −3.2% |
| S-5M（Su-25，7.3 km） | 7205 m | 7268 m | −0.9% |

> 制导/滑翔炸弹（GBU、JDAM、JSOW、KAB）在游戏里走 AFM 气动模型，本程序的点质量模型
> 不能复现其升力/舵面行为，这类弹的准星仅供参考。

---

## 快速开始

1. 运行 `dist\AWCSMARK_Setup_v4.10.2.exe`（默认装到 `%LOCALAPPDATA%\Programs\AWCSMARK`，无需管理员）；
2. 安装程序会自动写入并挂载：
   - `Scripts\Hooks\awacs_hook.lua`（雷达消息）
   - `Scripts\AWCSMARK.lua`（UDP 12345 本机数据）
   - `Scripts\MilSightExport.lua`（UDP 42700 投弹数据）
3. **重启 DCS**（钩子/Export 只在启动时加载）；
4. 打开 AWCSMARK，点「信息查看」确认呼号 / 靶眼 / 单位；
5. 点「开始」→ 雷达工作；勾「投弹」→ CCIP / 抛投页。

> DCS 请用**窗口化**或**无边框窗口**：准星是置顶透明层，独占全屏看不到。

---

## 项目结构

```text
AWCSMARK.WinForms/          主程序（C# / .NET 9 WinForms）
  Core/                     配置、常量、日志、几何、数据模型
  Dcs/                      钩子协议、四种通报解析、pipeline、router
  Radar/                    雷达渲染（网格 / 敌我标记 / 数据面板 / 点击命中）
  Ccip/                     CCIP/CCRP 求解器、武器库、叠加层、UDP 42700
  Jester/                   F-4E 指向参数与命令文件
  Net/                      UDP 本机数据、队友同步
  Ui/                       主窗口、雷达控件、投弹页、设置、主题
  .verify/                  验证工程（不参与产品编译）
tools/                      DCS 侧 Lua（钩子 / 导出）、安装脚本、武器库同步
installer/                  安装程序（self-contained 单文件）
dist/                       构建产物（不提交，见 .gitignore）
```

构建与验证命令见 [AWCSMARK.WinForms/README.md](AWCSMARK.WinForms/README.md)。

---

## 变更摘要

| 版本 | 内容 |
|---|---|
| **4.10.2** | 风剖面改为**每层独立风向**（地表/500/2000/8000 m），层间按风矢量插值 |\n| **4.10.1** | 武器下拉输入不再被覆盖；子串搜索；挂载弹 ★ 优先 |
| **4.10.0** | 补齐 S-8TsM 七色发烟弹 / S-8OFP2 破片弹；240 种武器加中文名与战斗部类别 |
| **4.9.x** | 火箭/炸弹参数改为游戏原始数据（Cx0、engine+warhead 质量）；修正 FAB-250 / RBK-250 / RBK-500 / BLG-66 |
| **4.8.x** | CCRP 抛投；偏航角修复；停止后可地图取点 |
| **4.7** | CCIP 页 + 准星叠加层 + UDP 42700 导出 |
| **4.2 – 4.6** | C# / .NET 9 WinForms 重写、安装程序、杰哥联动 |

---

## License

内部项目，仅供 DCS World 模拟飞行使用。
