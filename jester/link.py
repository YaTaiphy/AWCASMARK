# -*- coding: utf-8 -*-
"""把指令写进 Jester mod 读取的命令文件。

写入用“临时文件 + os.replace”原子替换，避免 mod 读到半行。
"""

import os
import time
from pathlib import Path
from typing import Tuple

from jester.cue import format_command
from jester.paths import default_cmd_path
from log import get_logger

logger = get_logger(__name__)


class CommandLink:
    """命令文件写端（单实例）。"""

    def __init__(self, path=None):
        self.path = Path(path) if path else default_cmd_path()
        self.seq = 0

    # ---- 查询 ------------------------------------------------------------

    @property
    def directory(self) -> Path:
        return self.path.parent

    def available(self) -> bool:
        """目录存在（mod 已安装）才认为通道可用。"""
        try:
            return self.directory.is_dir()
        except OSError:
            return False

    # ---- 发送 ------------------------------------------------------------

    def send(self, cmd: str, **params) -> Tuple[bool, str]:
        """写一条指令；返回 (是否成功, 原始行)。"""
        self.seq += 1
        line = format_command(self.seq, int(time.time() * 1000), cmd, params or None)
        try:
            self.directory.mkdir(parents=True, exist_ok=True)
            tmp = self.path.with_name(self.path.name + ".tmp")
            tmp.write_text(line + "\n", encoding="utf-8")
            os.replace(tmp, self.path)
            logger.info("Jester 指令 #%d: %s", self.seq, line)
            return True, line
        except OSError as exc:
            logger.warning("写入 Jester 指令失败（%s）: %s", self.path, exc)
            return False, line
