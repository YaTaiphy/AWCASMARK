# -*- coding: utf-8 -*-
"""路径探测：找到 DCS 的“保存的游戏”，再定位 Jester 的 mod 目录。

“保存的游戏”可能被 Windows 重定向（本机就在 F:\\C盘转移），
所以优先读注册表里的已知文件夹，而不是拼 %USERPROFILE%。
"""

import os
from pathlib import Path

# Windows 已知文件夹 “Saved Games” 的 GUID
_SAVED_GAMES_GUID = "{4C5C32FF-BB9D-43b0-B5B4-2D72E54EAAA4}"


def saved_games_dir() -> Path:
    """返回“保存的游戏”目录。"""
    try:
        import winreg

        with winreg.OpenKey(
            winreg.HKEY_CURRENT_USER,
            r"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
        ) as key:
            value, _ = winreg.QueryValueEx(key, _SAVED_GAMES_GUID)
        if value:
            expanded = os.path.expandvars(value)
            if expanded:
                return Path(expanded)
    except OSError:
        pass

    return Path(os.environ.get("USERPROFILE", "~")) / "Saved Games"


def jester_mod_dir() -> Path:
    """Jester 用户 mod 目录（F-4E 专用）。"""
    return saved_games_dir() / "DCS_F4E" / "jester" / "mods" / "awacsmart"


def default_cmd_path() -> Path:
    """默认命令文件路径。"""
    return jester_mod_dir() / "cmd.txt"
