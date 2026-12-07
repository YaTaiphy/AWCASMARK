# AWCSMARK 文档中心

> 版本 **4.10.2** · 提交 `1ea7c19` · 2026-12-07
> 面向接手的新对话/新同事：先读本页，再按需跳转。

## 文档索引

| 文档 | 读者 | 内容 |
|---|---|---|
| [01-需求文档](01-需求文档.md) | 产品/需求 | 背景、角色、场景、功能需求 FR、非功能需求 NFR、验收标准、范围与不做的事 |
| [02-详细设计](02-详细设计.md) | 开发 | 架构、模块划分、协议、数据结构、算法（弹道/CCRP/风/集束）、线程与定时器、配置、扩展点 |
| [03-功能文档](03-功能文档.md) | 开发/测试/用户 | 每个功能的入口、操作、显示、边界与已知问题 |
| [04-技术归纳](04-技术归纳.md) | 开发 | **踩坑与决策记录**（DCS 沙箱、武器数据、WinForms 陷阱、编码/代理问题） |
| [05-交接与运维](05-交接与运维.md) | 接手者 | 构建/发布/回滚、回归矩阵、数据更新流程、故障排查树、新对话开场提示词 |
| [操作说明-v4.10.html](../操作说明-v4.10.html) | 最终用户 | 图文操作手册（安装、雷达、CCIP/CCRP、武器库、FAQ） |

## 5 分钟接手

```text
项目：F:\AWCSMARK                DCS 辅助工具（雷达 + 投弹）
主程序：AWCSMARK.WinForms\       C# / .NET 9 WinForms，版本 4.10.2
旧版：仓库根的 Python/PySide6 源码（≤4.1），已被取代，仅参考

构建：dotnet build AWCSMARK.WinForms\AWCSMARK.WinForms.csproj -c Release
打包：powershell -ExecutionPolicy Bypass -File tools\build-winforms-setup.ps1
产物：bin\Release\net9.0-windows\AWCSMARK.exe、dist\AWCSMARK_Setup_v4.10.2.exe

两条数据链：
  雷达   DCS Hook → %LOCALAPPDATA%\AWACSMARK\messages.log → DcsParser → Radar
  投弹   MilSightExport.lua → UDP 42700（MS/MSA/MST/ATM/MSP/MSH）→ CcipRuntime → 准星/CCRP
弹道数据：Ccip\weapons.json（240 种，来自 DCS 本体的 predefined_fm/engine/warhead）
```

## 关键约束（先记住这三条）

1. **DCS 必须窗口化 / 无边框窗口**：准星是置顶透明层，独占全屏看不到。
2. **武器质量按型号算**：`engine.total_mass + warhead.mass`，不能用 `predefined_fm` 的基础质量。
3. **修改任何 Lua 或 hook 后必须完全重启 DCS**（只在启动时加载）。

## 目录

```text
AWCSMARK.WinForms\      主程序
  Core\                 配置、常量、日志、几何、模型
  Dcs\                  钩子协议/读取/路由/四种通报解析/pipeline
  Radar\                雷达渲染（网格、标记、面板、命中）
  Ccip\                 CCIP/CCRP 求解、武器库、UDP 42700、叠加层、靶点
  Jester\               F-4E 指向与命令文件
  Net\                  UDP 12345 本机数据、/team 队友同步
  Ui\                   主窗口、雷达控件、投弹页、设置、主题
  .verify\              17 个验证工程（不参与产品编译）
tools\                  DCS 侧 Lua、安装脚本、武器库同步、CLSID 映射生成
installer\              安装程序（self-contained 单文件）
docs\                   本文档
dist\                   构建产物（.gitignore，不提交）
```
