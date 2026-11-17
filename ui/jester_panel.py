# -*- coding: utf-8 -*-
"""「杰哥」浮层 — 显示选中的目标，并把 AA / AG 指令发给 Jester。

做成浮层而不是整页：雷达仍在背后可见，可以边点标记边看结果。
"""

from PySide6.QtCore import Qt, Signal
from PySide6.QtWidgets import (
    QWidget, QVBoxLayout, QHBoxLayout, QLabel, QPushButton, QGridLayout,
)

_PANEL_STYLE = """
QWidget#JesterPanel {
    background: rgba(12, 18, 12, 225);
    border: 1px solid #2f6b45;
    border-radius: 8px;
}
QLabel { color: #cfe8d6; background: transparent; }
QLabel#title { color: #7ef0b0; font-size: 13px; font-weight: bold; }
QLabel#target { color: #e6f5ea; font-size: 11px; }
QLabel#section { color: #78b894; font-size: 10px; font-weight: bold; }
QLabel#status { color: #9fb8a8; font-size: 10px; }
QPushButton {
    background: rgba(35, 60, 45, 200);
    color: #d8f0e0;
    border: 1px solid #3f7a55;
    border-radius: 4px;
    padding: 4px 8px;
    font-size: 11px;
}
QPushButton:hover { background: rgba(55, 95, 70, 230); }
QPushButton:disabled { color: #5c6e63; border-color: #33443a; }
"""


class JesterPanel(QWidget):
    """Jester 控制浮层。"""

    cue_requested = Signal()
    lock_requested = Signal()
    clear_requested = Signal()
    pod_ready_requested = Signal()
    pod_lock_requested = Signal()

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setObjectName("JesterPanel")
        self.setStyleSheet(_PANEL_STYLE)
        self.setFixedSize(288, 236)

        layout = QVBoxLayout(self)
        layout.setContentsMargins(12, 10, 12, 10)
        layout.setSpacing(6)

        self._title = QLabel("杰哥", self)
        self._title.setObjectName("title")
        layout.addWidget(self._title)

        self._target = QLabel("选中：—", self)
        self._target.setObjectName("target")
        self._target.setWordWrap(True)
        layout.addWidget(self._target)

        # ---- AA ----
        aa_label = QLabel("AA 雷达", self)
        aa_label.setObjectName("section")
        layout.addWidget(aa_label)

        aa_row = QHBoxLayout()
        self._btn_cue = QPushButton("雷达指向", self)
        self._btn_lock = QPushButton("锁定", self)
        self._btn_clear = QPushButton("归中", self)
        self._btn_cue.clicked.connect(self.cue_requested)
        self._btn_lock.clicked.connect(self.lock_requested)
        self._btn_clear.clicked.connect(self.clear_requested)
        for btn in (self._btn_cue, self._btn_lock, self._btn_clear):
            aa_row.addWidget(btn)
        layout.addLayout(aa_row)

        # ---- AG ----
        ag_label = QLabel("AG 吊舱（小牛/电视制导：Jester 锁定，你按投放）", self)
        ag_label.setObjectName("section")
        ag_label.setWordWrap(True)
        layout.addWidget(ag_label)

        ag_row = QHBoxLayout()
        self._btn_pod_ready = QPushButton("吊舱就绪", self)
        self._btn_pod_lock = QPushButton("锁定照射", self)
        self._btn_pod_ready.clicked.connect(self.pod_ready_requested)
        self._btn_pod_lock.clicked.connect(self.pod_lock_requested)
        ag_row.addWidget(self._btn_pod_ready)
        ag_row.addWidget(self._btn_pod_lock)
        layout.addLayout(ag_row)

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
