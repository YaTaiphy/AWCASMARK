# -*- coding: utf-8 -*-
"""雷达绘制控件 — 独立的 QWidget，仅在自己的区域内绘制雷达图。

将 paintEvent 从 QMainWindow 移到该控件，避免与按钮/滑块区域重叠。
新增：鼠标点击命中敌机标记（供“杰哥”指向使用）。
"""

import math

from PySide6.QtCore import Qt, Signal
from PySide6.QtWidgets import QWidget
from PySide6.QtGui import QPainter

from radar.renderer import RadarRenderer
from config import config

HIT_RADIUS_PX = 14


class RadarWidget(QWidget):
    """雷达绘制控件 — 拥有独立的 paintEvent，绘制范围限定于控件几何区域。"""

    contact_selected = Signal(object)   # message_dic 的 key；未命中为 None

    def __init__(self, parent=None):
        super().__init__(parent)
        self.renderer = RadarRenderer()

        # 由 MainWindow 在刷新时写入
        self.plane_data = {
            "heading": 270, "x": 0, "y": 2000, "z": 0, "height": 0,
            "pitch": 0, "alt_bar": 0, "alt_rad": 0,
            "true_air_speed": 0, "indicated_air_speed": 0,
        }
        self.message_dic = {}
        self.bullseye_dic = {}
        self.team_members = []
        self.display_mode = 0       # comboBox 索引
        self.scale_index = 0        # scaleComboBox 索引
        self.show_data_panel = False  # 飞行数据面板切换
        self.selected_key = None      # 当前选中的敌机（message_dic key）
        self._press_global = None     # 简要模式拖动窗口用
        self._drag_origin = None
        self._dragging = False
        self._resize_edge = None      # 简要模式边缘缩放
        self._resize_geom = None
        self._resize_start = None
        self.setMouseTracking(True)

        # 避免透明背景导致看不见
        self.setAutoFillBackground(True)
        from PySide6.QtGui import QPalette, QColor
        pal = self.palette()
        pal.setColor(QPalette.Window, QColor(0, 0, 0))
        self.setPalette(pal)

    def update_data(self, plane_data, message_dic, bullseye_dic, team_members,
                    display_mode, scale_index, show_data_panel=False,
                    selected_key=None):
        """由 MainWindow 调用，更新绘制数据并触发重绘。"""
        self.plane_data = plane_data
        self.message_dic = message_dic
        self.bullseye_dic = bullseye_dic
        self.team_members = team_members
        self.display_mode = display_mode
        self.scale_index = scale_index
        self.show_data_panel = show_data_panel
        self.selected_key = selected_key
        self.update()  # 触发 paintEvent

    # ---- 点击命中 --------------------------------------------------------

    def select_at(self, x: float, y: float):
        """返回点击位置最近的敌机 key（阈值内），否则 None。"""
        layout = self.renderer.make_layout(
            self.width(), self.height(), self.display_mode,
            config.show_metrics, self.scale_index,
            self.plane_data.get("heading", 0.0),
        )
        best_key = None
        best_dist = HIT_RADIUS_PX
        for key, msg in self.message_dic.items():
            try:
                pos = self.renderer.project(msg, self.plane_data, layout,
                                            config.show_metrics)
            except (KeyError, TypeError, ValueError):
                continue
            if pos is None:
                continue
            dist = math.hypot(pos[0] - x, pos[1] - y)
            if dist < best_dist:
                best_key, best_dist = key, dist
        return best_key

    # ---- 鼠标：点击选中 / 简要模式拖动与边缘缩放 --------------------------

    def _drag_enabled(self) -> bool:
        """简要模式（无边框）下拖雷达背景 = 拖窗口。"""
        return bool(getattr(self.window(), "_compact_mode", False))

    def mousePressEvent(self, event):
        if event.button() != Qt.MouseButton.LeftButton:
            super().mousePressEvent(event)
            return

        win = self.window()
        if self._drag_enabled():
            # 靠近窗口边缘 → 调尺寸，优先于拖动/点击
            edge = win._detect_resize_edge(event.position().toPoint())
            if edge:
                self._resize_edge = edge
                self._resize_geom = win.geometry()
                self._resize_start = event.globalPosition().toPoint()
                self._press_global = None
                self._dragging = False
                event.accept()
                return

        self._press_global = event.globalPosition().toPoint()
        self._drag_origin = win.pos()
        self._dragging = False
        event.accept()

    def mouseMoveEvent(self, event):
        win = self.window()

        # 正在调尺寸
        if self._resize_edge and (event.buttons() & Qt.MouseButton.LeftButton):
            delta = event.globalPosition().toPoint() - self._resize_start
            win.setGeometry(win._resize_geometry(
                self._resize_edge, delta, self._resize_geom))
            event.accept()
            return

        # 未按键：在边缘显示缩放光标
        if not (event.buttons() & Qt.MouseButton.LeftButton):
            if self._drag_enabled():
                edge = win._detect_resize_edge(event.position().toPoint())
                self.setCursor(win._resize_cursor(edge) if edge
                               else Qt.CursorShape.ArrowCursor)
            else:
                self.unsetCursor()
            super().mouseMoveEvent(event)
            return

        # 拖动窗口
        if self._press_global is not None:
            delta = event.globalPosition().toPoint() - self._press_global
            if not self._dragging and delta.manhattanLength() > 4:
                self._dragging = True
            if self._dragging and self._drag_enabled():
                win.move(self._drag_origin + delta)
            event.accept()
            return

        super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event):
        if event.button() != Qt.MouseButton.LeftButton:
            super().mouseReleaseEvent(event)
            return

        # 结束调尺寸
        if self._resize_edge is not None:
            self._resize_edge = None
            self._resize_geom = None
            self._resize_start = None
            event.accept()
            return

        if self._press_global is None:
            super().mouseReleaseEvent(event)
            return

        if not self._dragging and not self.show_data_panel:
            point = event.position()
            key = self.select_at(point.x(), point.y())
            self.selected_key = key
            self.update()
            self.contact_selected.emit(key)

        self._press_global = None
        self._dragging = False
        event.accept()

    # ---- 绘制 ------------------------------------------------------------

    def paintEvent(self, event):
        """仅在本控件区域内绘制雷达图或飞行数据面板。"""
        with QPainter(self) as painter:
            if self.show_data_panel:
                self.renderer.render_data_panel(
                    painter=painter,
                    plane_data=self.plane_data,
                    width=self.width(),
                    height=self.height(),
                    display_metric=config.show_metrics,
                )
            else:
                self.renderer.render(
                    painter=painter,
                    mode=self.display_mode,
                    plane_data=self.plane_data,
                    message_dic=self.message_dic,
                    bullseye_dic=self.bullseye_dic,
                    team_members=self.team_members,
                    width=self.width(),
                    height=self.height(),
                    scale_index=self.scale_index,
                    display_metric=config.show_metrics,
                    selected_key=self.selected_key,
                )
