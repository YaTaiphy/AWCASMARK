# tools �?随程序发布的脚本

所有需要复制进 DCS 的文件都在这个目录，按目标位置分两类�?
```
tools\
  dcs_hook\
    awacs_hook.lua        �? <保存的游�?\DCS\Scripts\Hooks\
    awacs_probe.lua       �? <保存的游�?\DCS\Scripts\Hooks\   （调试用，可选）
    AWCSMARK.lua          �? <保存的游�?\DCS\Scripts\
    MilSightExport.lua     →  <保存的游戏>\DCS\Scripts\    （CCIP 投弹页用：30 Hz / UDP 42700）
  jester\
    awacsmart\            �? <保存的游�?\DCS_F4E\jester\mods\awacsmart\
    init\awacsmart\       �? <保存的游�?\DCS_F4E\jester\mods\init\awacsmart\
    INSTALL.md            �? Jester mod 的安�?更新说明
  install-jester.ps1      �? 一键把 tools\jester 下的 mod 复制到保存的游戏
```

## 安装

### 1. 基础功能（必需�?
�?`dcs_hook\awacs_hook.lua` 复制到：

```
<保存的游�?\DCS\Scripts\Hooks\
```

�?`dcs_hook\AWCSMARK.lua` 复制到：

```
<保存的游�?\DCS\Scripts\
```

然后�?`<保存的游�?\DCS\Scripts\Export.lua` 末尾加一行：

```lua
local selfAWCSMARKlfs=require('lfs');dofile(selfAWCSMARKlfs.writedir()..'Scripts/AWCSMARK.lua')
```

### 2. F-4E 杰哥联动（可选）

**一键：** 关闭 DCS 后运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\install-jester.ps1
```

脚本会自动找到“保存的游戏”，�?`jester\awacsmart` �?`jester\init\awacsmart` 复制过去�?并把 `Config.lua` 里的 `SAVED_GAMES` 改成你的实际路径�?
**手动�?* �?`jester\INSTALL.md` 的三步做（复制、填路径、注�?`sanitizeModule('io')`）�?
## 注意

- `jester` 部分还需要修�?`<DCS 安装目录>\Scripts\MissionScripting.lua`�?  注释 `sanitizeModule('io')`；这是游戏文件，DCS 更新会还原�?- 改完脚本必须**完全重启 DCS**（不是只重开任务）�?- `awacs_probe.lua` 只用于排查钩子问题，正常使用不需要装�?
## .NET WinForms ����

`tools\build-winforms-setup.ps1` һ��������װ����

  - ���������壨framework-dependent ���ļ����� .NET 9 ��������ʱ��
  - �ռ� Lua �ű��밲װ˵����ѹ����װ����
  - ���� self-contained ��װ����Ŀ���ûװ .NET Ҳ�ܵ��������棩
  - ���� `dist\AWCSMARK_Setup_v4.2.0.exe` �� `dist\��װ˵��\`���� lua + ʹ��˵����

�÷���

    powershell -ExecutionPolicy Bypass -File .\tools\build-winforms-setup.ps1

��װ����֧�־�Ĭ��װ���Բ��ã����ᶯ��ʵ�浵����

    AWCSMARK_Setup_v4.2.0.exe --silent --dir="%TEMP%\awc" --saved-games="%TEMP%\sg" --no-shortcut --no-jester