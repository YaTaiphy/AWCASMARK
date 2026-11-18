# -*- coding: utf-8 -*-
"""「杰哥」浮层 — 显示选中的目标，并把 AA 指令发给 Jester。

做成小浮层：不挡雷达；空白区域「点透」——点在上面仍能选中下方的雷达标记。
"""

from PySide6.QtCore import Qt, Signal
from PySide6.QtWidgets import (
    QWidget, QVBoxLayout, QHBoxLayout, QLabel, QPushButton,
)

_PANEL_STYLE = """
QWidget#JesterPanel {
    background: rgba(12, 18, 12, 210);
    border: 1px solid #2f6b45;
    border-radius: 6px;
}
QLabel { color: #cfe8d6; background: transparent; }
QLabel#title { color: #7ef0b0; font-size: 11px; font-weight: bold; }
QLabel#target { color: #e6f5ea; font-size: 9px; }
QLabel#status { color: #9fb8a8; font-size: 9px; }
QPushButton {
    background: rgba(35, 60, 45, 200);
    color: #d8f0e0;
    border: 1px solid #3f7a55;
    border-radius: 3px;
    padding: 2px 4px;
    font-size: 10px;
}
QPushButton:hover { background: rgba(55, 95, 70, 230); }
QPushButton:disabled { color: #5c6e63; border-color: #33443a; }
"""


class JesterPanel(QWidget):
    """Jester 控制浮层（紧凑版）。"""

    cue_requested = Signal()
    lock_requested = Signal()
    clear_requested = Signal()

    WIDTH = 200
    HEIGHT = 128

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setObjectName("JesterPanel")
        self.setStyleSheet(_PANEL_STYLE)
        self.setFixedSize(self.WIDTH, self.HEIGHT)

        layout = QVBoxLayout(self)
        layout.setContentsMargins(8, 5, 8, 5)
        layout.setSpacing(3)

        self._title = QLabel("杰哥", self)
        self._title.setObjectName("title")
        layout.addWidget(self._title)

        self._target = QLabel("选中：—", self)
        self._target.setObjectName("target")
        self._target.setWordWrap(True)
        self._target.setMinimumHeight(22)
        layout.addWidget(self._target)

        row = QHBoxLayout()
        row.setSpacing(4)
        self._btn_cue = QPushButton("指向", self)
        self._btn_lock = QPushButton("锁定", self)
        self._btn_clear = QPushButton("归中", self)
        self._btn_cue.setToolTip("让 Jester 把雷达指向选中的目标")
        self._btn_lock.setToolTip("锁定当前指向的目标")
        self._btn_clear.setToolTip("游标/天线归中，取消跟踪")
        self._btn_cue.clicked.connect(self.cue_requested)
        self._btn_lock.clicked.connect(self.lock_requested)
        self._btn_clear.clicked.connect(self.clear_requested)
        for btn in (self._btn_cue, self._btn_lock, self._btn_clear):
            btn.setMinimumHeight(20)
            row.addWidget(btn)
        layout.addLayout(row)

        self._status = QLabel("未连接", self)
        self._status.setObjectName("status")
        self._status.setWordWrap(True)
        layout.addWidget(self._status)

        layout.addStretch()
        self._set_has_target(False)

    # ---- 外部接口 --------------------------------------------------------

    def set_target(self, text: str):
        self._target.setText(text)

    def set_status(self, text: str):
        self._status.setText(text)

    def _set_has_target(self, has_target: bool):
        self._btn_cue.setEnabled(has_target)
        self._btn_lock.setEnabled(has_target)

    def set_has_target(self, has_target: bool):
        self._set_has_target(has_target)

    # ---- 点透：空白区域的点击转给下层雷达 --------------------------------

    def _forward_click(self, event):
        radar = getattr(self.window(), "radar_widget", None)
        if radar is None or not event:
            return
        local = radar.mapFromGlobal(event.globalPosition().toPoint())
        if not radar.rect().contains(local):
            return
        key = radar.select_at(local.x(), local.y())
        if key is None:
            return
        radar.selected_key = key
        radar.update()
        radar.contact_selected.emit(key)

    def mousePressEvent(self, event):
        # 吃掉按下事件：避免冒泡到主窗口触发拖动窗口
        if event.button() == Qt.MouseButton.LeftButton:
            event.accept()
            return
        super().mousePressEvent(event)

    def mouseReleaseEvent(self, event):
        if event.button() == Qt.MouseButton.LeftButton:
            self._forward_click(event)
        event.accept()
