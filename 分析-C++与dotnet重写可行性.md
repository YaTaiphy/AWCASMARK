# 分析：用 C++ / .NET 重写能不能降内存

> 结论先说：**能，但不是现在最该做的事。**
> 你看到的 ~190MB 里，约 150MB 是打包时加的 UPX 压缩壳；同一份源码去掉 UPX 重新打包，实测 **40MB**。
> 换语言的上限收益：.NET WinForms 约 **13MB**，C++ 约 **2.6MB**（都是我在这台机器上跑出来的原型实测值）。
> 两者都不需要装 Qt——WinForms 用系统 GDI+，C++ 用系统 GDI+/Direct2D/DirectWrite。

---

## 1. 实测数据（本机，2026-11-28）

测量方法：启动进程 → 静置 10~20 秒 → 读 `WorkingSet64`（工作集）与 `PrivateMemorySize64`（专用内存，任务管理器"内存"列就是它）。同一台机器、同一 4K 桌面、无 DCS 运行。

| # | 方案 | 工作集 | 专用内存 | 线程 | 30Hz CPU | 备注 |
|---|---|---|---|---|---|---|
| 1 | **发布版 `AWCASMARKER_v4.1_TEST.exe`** | 242 MB | **190 MB** | 13 | — | 父进程 83/76 + 子进程 159/113 |
| 2 | 同源码、onefile、**去 UPX**（我构建） | 242 MB | **40 MB** | 13 | — | 父 1.7 + 子 38.6 |
| 3 | 同源码、standalone 目录版（我构建） | 82.5 MB | **38.3 MB** | 13 | — | 不用解压 |
| 4 | 源码 + venv Python 直接运行 | 72 MB | 32.7 MB | 13 | — | 开发态 |
| 5 | PySide6 **空窗口** | 53.2 MB | 24.7 MB | 8 | — | Qt 底座 |
| 6 | PySide6 自绘 30Hz（雷达式绘画） | 61.3 MB | 26.1 MB | 8 | 5.6% | 只比空窗口多 1.4MB |
| 7 | **C++ Win32 + GDI+** 自绘 30Hz | 15.5 MB | **2.6 MB** | 5 | 6.3% | 140KB 单文件，/MT 无依赖 |
| 8 | **C# WinForms** 自绘+工具栏/复选/滑块/下拉 | 48.9 MB | **12.9 MB** | 12 | 5.2% | net9.0-windows |
| 9 | C# WPF 空闲 | 99.5 MB | 80.0 MB | 15 | — | |
| 10 | C# WPF 自绘 30Hz | 136~139 MB | 98~101 MB | 16 | 4.8% | |

> 测量时 DCS 未运行。战斗中数据量增长是有限的：消息字典按 TTL 清理（`dcs/pipeline.py:35` `purge_expired`、`ui/main_window.py:1267` `_tick_house`），不是无界累积。

原型代码在 `build-proto\{cpp,cs-winforms,cs-wpf}`，可直接跑。

### 从表里能读出三件事

1. **发布版 vs 同源码重打包：190MB → 40MB，差 150MB。**
   `dumpbin /headers AWCASMARKER_v4.1_TEST.exe` 显示段名是 `UPX0` / `UPX1`，`size of image` = 78MB —— UPX 把整个 78MB 镜像在加载时解压到私有内存，父进程和子进程各来一次。
   打包命令（`nuitka --standalone --onefile  --en.txt`）里正好有 `--enable-plugin=upx --upx-binary=...`。
2. **业务代码只值 4MB。** 同样打包方式下：空 Qt 窗口 34.3MB，整个程序 38.3MB。剩下 30MB 全是 Qt 底座。
3. **WPF 是负优化**：80~98MB，比现在的 PySide6 还高。想走 .NET 只有 WinForms。

---

## 2. 三条路的可行性

### 2.1 先修打包（当天可完成，-150MB）

```powershell
# 把 nuitka --standalone --onefile --en.txt 那行照抄，删掉 --enable-plugin=upx 与 --upx-binary=...
.\installpack\Scripts\python.exe -m nuitka --standalone --onefile --enable-plugin=pyside6 `
  --windows-console-mode=disable --lto=yes --output-filename="AWCASMARKER_v4.1_TEST.exe" main.py
```

- 代价：exe 21MB → 约 74MB（UPX 就是用体积换内存，反过来也一样）。
- 顺带好处：UPX 壳是杀软误报的高发区。
- 验证：任务管理器"内存"列应从 ~160MB 掉到 ~40MB。

### 2.2 .NET WinForms 重写（推荐，如果 40MB 还不够）

**优点**
- 控件与 Qt 几乎一一对应：`QToolBar→ToolStrip`、`QTabWidget→TabControl`、`QCheckBox→CheckBox`、`QSlider→TrackBar`、`QComboBox→ComboBox`、`QDialog→Form`。
- 自绘就是 `Graphics`（GDI+），`DrawEllipse/DrawLine/DrawString` 与 `QPainter` 同构，雷达渲染层基本是逐行翻译。
- .NET 9 SDK + WindowsDesktop 运行时本机已装（9.0.305 / 9.0.9），无需任何第三方组件。
- 实测 12.9MB（含真实控件），CPU 5.2%，与现在持平。

**代价**
- 分发给玩家需要 .NET 9 Desktop Runtime；不想让玩家装就自包含发布（磁盘 +80MB 左右）。
- 渐变要重做：`QRadialGradient` 有 `PathGradientBrush` 近似；`QConicalGradient`（扫描扇区）GDI+ 没有等价物，需要分段/位图近似。
- `window.py` / `arsInputDialog.py`（Qt Designer 生成的 317 行）+ `settings_dialog.py`（406 行，3 个标签页、20+ 控件）要重建，不能直接搬。

### 2.3 C++ Win32 重写（只在追求 <5MB / 单文件无依赖时）

**优点**：2.6MB，140KB 单文件，静态链接 /MT 后连 VC 运行库都不要；CPU 6.3%（做完双缓冲后）。
**代价**
- 所有控件要么用 Common Controls（外观难看、主题难统一），要么自绘。
- 需要自己写：无边框窗口拖动/八向缩放、`WS_EX_TRANSPARENT` 点击穿透、分层窗口半透明、Per-Monitor V2 DPI 缩放、字体缓存。
- 工作量约为 WinForms 的 2~2.5 倍。

### 2.4 不推荐：WPF、Avalonia、Electron/WebView
- WPF：实测 80~98MB，直接排除。
- Avalonia：要装/拉 NuGet 包，且渲染栈（Skia）内存不会比 Qt 低。
- WebView/Electron：150MB 起，方向相反。

---

## 3. 按模块看迁移难度

| 模块 | 行数 | 现在依赖 | → WinForms | → C++ | 说明 |
|---|---|---|---|---|---|
| `dcs/` 协议·解析·路由 | 1032 | 纯 Python | ★☆☆ 容易 | ★★☆ 较易 | 无 GUI，逻辑可逐函数翻译；C++ 别用 `std::regex`，手写扫描更快 |
| `radar/` 渲染 | 588 | QPainter | ★★☆ 中等 | ★★★ 中偏难 | 渐变、字体缓存、DPI |
| `ui/` 窗口与控件 | 1793 | Qt Widgets | ★★★ 最难 | ★★★★ 很难 | 布局/样式表/无边框窗口交互 |
| `jester/` 指令通道 | 172 | 文件+注册表 | ★☆☆ 容易 | ★☆☆ 容易 | 原子写 cmd.txt、注册表取存档路径 |
| `network/` `worker/` | 234 | socket/http+线程 | ★☆☆ 容易 | ★★☆ 较易 | .NET 有 TcpClient/HttpClient/Task |
| 根目录 `config/constants/log/utils` | 370 | 纯 Python | ★☆☆ 容易 | ★☆☆ 容易 | JSON 配置、日志 |

合计约 **4500 行**（不含 `tests/` 412 行）。现有分层（dcs / radar / ui）质量不错，是这个项目能重写的前提；`tests/` 里的解析用例可以平移到 xUnit/GoogleTest，是重写时的安全网。

### 工时估算（一个人）

| 方案 | 估计 | 说明 |
|---|---|---|
| 去 UPX 重新打包 | 1 小时 | 改命令行 + 实测 |
| WinForms 全量重写 | 12~18 个工作日 | 雷达自绘 3~4 天、主窗口 4~5 天、设置对话框 2~3 天、联调 3~5 天 |
| C++ 全量重写 | 25~35 个工作日 | 控件自绘和无边框交互是大头 |

### 共通风险（不管选哪条）
1. **4K / 200% DPI**：现在 Qt 帮你做逻辑坐标，换了框架要自己做缩放（这台机器就是 3840×2160）。
2. **无边框窗口交互**：拖动、边缘缩放、点击穿透在 Python 版已经踩过坑（`4d6bdcb`、`b430e95`、`cc62b7b`），换语言要重踩一遍。
3. **文字渲染差异**：Consolas + ClearType 在两个框架下字重/字宽会略有不同，雷达标签可能挤位。
4. **杰哥面板**：置顶 + 穿透 + 跟随机尾定位，逻辑可以照搬，但要重新对像素。

---

## 4. 建议的推进顺序

1. **今天**：去 UPX 重打包，实测。预期 190MB → 40MB，零代码改动、零风险。
2. **看 40MB 能不能接受**：DCS 玩家机器普遍 32GB，40MB 不算多；如果接受，就停在这里。
3. **还不满意再换语言**：先用 WinForms 做一个"雷达窗口最小版"（无边框、置顶、穿透、自绘雷达、拖动缩放、4K DPI），约 2~3 天。手感确认后再全量迁移，避免 3 周后才发现交互不对。
4. **C++ 留到最后**：除非你要的是"单文件、免运行库、<5MB"这个硬指标。

---

## 5. 复现方式

```powershell
# 环境
dotnet --list-sdks                  # 9.0.305
& "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath
# D:\Microsoft Visual Studio\2022\Community（MSVC 19.44 + Win SDK 10.0.26100）

# C++ 原型
cd build-proto\cpp
cmd /c '"D:\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1 && cl /nologo /O2 /MT /EHsc radar32.cpp /link /SUBSYSTEM:WINDOWS gdiplus.lib user32.lib gdi32.lib /OUT:radar32.exe'

# .NET 原型
dotnet build -c Release build-proto\cs-winforms\winforms.csproj
dotnet build -c Release build-proto\cs-wpf\wpf.csproj

# 测量
$p = Start-Process .\build-proto\cpp\radar32.exe -PassThru; Start-Sleep 10
$pr = Get-Process -Id $p.Id
"{0:N1}MB WS / {1:N1}MB private" -f ($pr.WorkingSet64/1MB), ($pr.PrivateMemorySize64/1MB)
```
