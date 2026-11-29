# -*- coding: utf-8 -*-
"""Temporary reference harness for HookLogReader semantics (Python vs C#)."""
import os
import sys
import tempfile
import types

sys.path.insert(0, r"F:\AWCSMARK")

# --- stub PySide6 (QtCore for hook_source, QtGui for constants) ---------------
ps = types.ModuleType("PySide6")
qtgui = types.ModuleType("PySide6.QtGui")
qtcore = types.ModuleType("PySide6.QtCore")


class QColor:
    def __init__(self, *a, **k):
        pass


class QObject:
    def __init__(self, *a, **k):
        pass


class _Signal:
    def __init__(self, *a, **k):
        pass

    def connect(self, *a, **k):
        pass

    def emit(self, *a, **k):
        pass


class QTimer:
    timeout = _Signal()

    def __init__(self, *a, **k):
        pass

    def setInterval(self, *a, **k):
        pass

    def start(self, *a, **k):
        pass

    def stop(self, *a, **k):
        pass


qtgui.QColor = QColor
qtcore.QObject = QObject
qtcore.QTimer = QTimer
qtcore.Signal = _Signal
ps.QtGui = qtgui
ps.QtCore = qtcore
sys.modules["PySide6"] = ps
sys.modules["PySide6.QtGui"] = qtgui
sys.modules["PySide6.QtCore"] = qtcore

from dcs.hook_source import HookLogReader, default_log_path  # noqa: E402

OUT = []


def p(*args):
    OUT.append(" ".join(str(a) for a in args))


def esc(t):
    return t.replace("\\", "\\\\").replace("\n", "\\n").replace("\t", "\\t")


class Clock:
    def __init__(self, t):
        self.t = t

    def __call__(self):
        return self.t


path = os.path.join(tempfile.gettempdir(), "awcs_hook_test.log")
clock = Clock(1700000000.0)


def reset_file():
    if os.path.exists(path):
        os.remove(path)


def append(text):
    with open(path, "a", encoding="utf-8", newline="") as fp:
        fp.write(text)


def write(text):
    with open(path, "w", encoding="utf-8", newline="") as fp:
        fp.write(text)


def poll(label, reader):
    msgs = reader.poll()
    p(label, len(msgs), reader.offset, f"{reader.last_heartbeat:.1f}", reader.is_alive())
    for m in msgs:
        p("  msg", m.kind, esc(m.text))


p("default-path", os.path.basename(default_log_path()), os.path.basename(os.path.dirname(default_log_path())))

reset_file()
append("M\t1700000000\tradio\thello\nH\t1700000000\t1\n")
r = HookLogReader(path, ttl=120, backfill_bytes=0, clock=clock)
poll("p1", r)

append("M\t1700000000\tradio\thello\n")
poll("p2", r)

append("M\t1700000000\tradio\thello\n")
poll("p3", r)

clock.t += 3
append("M\t1700000000\tradio\thello\n")
poll("p4", r)

append("M\t1699999000\tradio\texpired\n")
poll("p5", r)

append("H\t1700000005\t0.5\n")
poll("p6", r)

append("R\n")
poll("p7", r)

append("M\t1700000003\tradio\thello\n")
poll("p8", r)

write("H\t1700000010\t1\nM\t1700000009\tradio\tafter\n")
poll("p9", r)
poll("p10", r)

# ---- backfill / half-line safety ----
reset_file()
write("M\t1700000000\tradio\tAAAAAAAAAA\nM\t1700000000\tradio\tBBBBBBBBBB\n")
r2 = HookLogReader(path, ttl=120, backfill_bytes=15, clock=clock)
poll("b1", r2)
append("M\t1700000000\tradio\tCCCCCCCCCC\n")
poll("b2", r2)

# ---- reset ----
r2.reset()
p("reset", r2.offset, f"{r2.last_heartbeat:.1f}")
poll("b3", r2)

with open(r"F:\AWCSMARK\AWCSMARK.WinForms\.verify\DcsBehavior\Hook\out_py.txt", "w",
          encoding="utf-8", newline="\n") as fp:
    fp.write("\n".join(OUT) + "\n")
print("wrote", len(OUT), "lines")
reset_file()
