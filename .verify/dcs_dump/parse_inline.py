# -*- coding: utf-8 -*-
"""Offline extractor: pull inline `fm = {...}` / `engine = {...}` Lua tables out of DCS
weapon definition files (no game run needed).

Usage:
    python parse_inline.py [DCS_ROOT] [OUT_JSON]
Default DCS_ROOT = E:\\Eagle Dynamics\\DCS World
Default OUT_JSON = <this dir>\\inline_fm_engine.json
"""
import json
import os
import re
import sys

DEFAULT_ROOT = r"E:\Eagle Dynamics\DCS World"
HERE = os.path.dirname(os.path.abspath(__file__))


class LuaScanner:
    def __init__(self, text, pos=0):
        self.s = text
        self.i = pos

    def ws(self):
        s, n = self.s, len(self.s)
        while self.i < n:
            c = s[self.i]
            if c in " \t\r\n":
                self.i += 1
            elif s.startswith("--[[", self.i):
                j = s.find("]]", self.i)
                self.i = n if j < 0 else j + 2
            elif s.startswith("--", self.i):
                j = s.find("\n", self.i)
                self.i = n if j < 0 else j + 1
            else:
                return

    def value(self):
        self.ws()
        s, n = self.s, len(self.s)
        if self.i >= n:
            return None
        c = s[self.i]
        if c == "{":
            return self.table()
        if c in "\"'":
            q = c
            j = self.i + 1
            buf = []
            while j < n and s[j] != q:
                if s[j] == "\\" and j + 1 < n:
                    buf.append(s[j:j + 2])
                    j += 2
                else:
                    buf.append(s[j])
                    j += 1
            self.i = j + 1
            return "".join(buf)
        m = re.match(r"-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?", s[self.i:])
        if m and (c.isdigit() or c == "-" or c == "."):
            self.i += m.end()
            txt = m.group(0)
            return float(txt) if ("." in txt or "e" in txt or "E" in txt) else int(txt)
        if s.startswith("true", self.i):
            self.i += 4
            return True
        if s.startswith("false", self.i):
            self.i += 5
            return False
        if s.startswith("nil", self.i):
            self.i += 3
            return None
        # identifier / expression: capture raw until top-level , ; or }
        j = self.i
        depth = 0
        while j < n:
            ch = s[j]
            if ch in "([{":
                depth += 1
            elif ch in ")]}":
                if depth == 0:
                    break
                depth -= 1
            elif ch in ",;" and depth == 0:
                break
            j += 1
        expr = s[self.i:j].strip()
        self.i = j
        return {"$expr": expr}

    def table(self):
        s, n = self.s, len(self.s)
        assert s[self.i] == "{"
        self.i += 1
        arr, obj = [], {}
        while True:
            self.ws()
            if self.i >= n:
                break
            if s[self.i] == "}":
                self.i += 1
                break
            key = None
            save = self.i
            if s[self.i] == "[":
                j = s.find("]", self.i)
                if j < 0:
                    break
                raw = s[self.i + 1:j].strip()
                self.i = j + 1
                self.ws()
                if self.i < n and s[self.i] == "=":
                    self.i += 1
                    key = raw.strip("\"'")
                else:
                    self.i = save
            else:
                m = re.match(r"([A-Za-z_][\w]*)\s*=(?!=)", s[self.i:])
                if m:
                    key = m.group(1)
                    self.i += m.end()
            if key is None:
                self.i = save
                arr.append(self.value())
            else:
                obj[key] = self.value()
            self.ws()
            if self.i < n and s[self.i] in ",;":
                self.i += 1
        if arr and not obj:
            return arr
        if arr:
            for k, v in enumerate(arr):
                obj[str(k + 1)] = v
        return obj


CONST_RE = re.compile(r"(?:local\s+)?([A-Za-z_][\w]*)\s*=\s*(-?\d+(?:\.\d+)?)\b")


def collect_constants(text):
    out = {}
    for m in CONST_RE.finditer(text):
        try:
            out[m.group(1)] = float(m.group(2))
        except ValueError:
            pass
    return out


def resolve(obj, consts, depth=0):
    if depth > 8:
        return obj
    if isinstance(obj, dict):
        if "$expr" in obj:
            expr = obj["$expr"].strip()
            if expr in consts:
                return consts[expr]
            m = re.fullmatch(r"-?\d+(?:\.\d+)?", expr)
            if m:
                return float(expr)
            return {"$expr": expr}
        return {k: resolve(v, consts, depth + 1) for k, v in obj.items()}
    if isinstance(obj, list):
        return [resolve(v, consts, depth + 1) for v in obj]
    return obj


def label_for(text, pos):
    start = text.rfind("declare_weapon", 0, pos)
    seg_start = 0 if start < 0 else start
    seg = text[seg_start:pos]
    best = None
    for m in re.finditer(r'(?:name|display_name)\s*=\s*["\']([^"\']+)["\']', seg):
        best = m.group(1)
    clsid = None
    for m in re.finditer(r'CLSID\s*=\s*["\']([^"\']+)["\']', seg):
        clsid = m.group(1)
    if best is None:
        m = re.search(r'\[\s*["\']([^"\']{2,60})["\']\s*\]\s*=\s*\{\s*$', text[max(0, pos - 400):pos])
        if m:
            best = m.group(1)
    return best, clsid


def enclosing_function(text, pos):
    best = None
    for m in re.finditer(r'(?:local\s+)?function\s+([A-Za-z_][\w.]*)\s*\(', text[:pos]):
        best = m.group(1)
    return best


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else DEFAULT_ROOT
    out_path = sys.argv[2] if len(sys.argv) > 2 else os.path.join(HERE, "inline_fm_engine.json")
    # allow both `fm = {` and `t.fm = {` / `self.engine = {`
    pat = re.compile(r"(?<![\w])(?:[A-Za-z_][\w]*\.)?(fm|engine)\s*=\s*\{")
    entries = []
    files = 0
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames[:] = [d for d in dirnames if d not in ("_backup.000", "_backup.001", "_backup.002",
                                                         "_backup.003", "_backup.004", "_backup.005",
                                                         "_backup.006", "_downloads", "_downloads")]
        for fn in filenames:
            if not fn.lower().endswith(".lua"):
                continue
            p = os.path.join(dirpath, fn)
            try:
                if os.path.getsize(p) > 4_000_000:
                    continue
                text = open(p, encoding="utf-8", errors="replace").read()
            except OSError:
                continue
            if "fm" not in text and "engine" not in text:
                continue
            consts = None
            n_before = len(entries)
            for m in pat.finditer(text):
                brace = text.find("{", m.start())
                if brace < 0:
                    continue
                try:
                    sc = LuaScanner(text, brace)
                    tbl = sc.table()
                except Exception:
                    continue
                if consts is None:
                    consts = collect_constants(text)
                name, clsid = label_for(text, m.start())
                entries.append({
                    "file": os.path.relpath(p, root),
                    "kind": m.group(1),
                    "name": name,
                    "clsid": clsid,
                    "ctx": enclosing_function(text, m.start()),
                    "table": resolve(tbl, consts),
                })
            if len(entries) > n_before:
                files += 1
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(entries, f, ensure_ascii=False, indent=1)
    print(f"files with fm/engine: {files}   blocks: {len(entries)}")
    print("wrote", out_path)
    # quick summary of a few interesting names
    for want in ("S-8", "S-5", "SNEB", "S-13", "S-25", "Hydra", "FFAR", "FAB", "MK-82"):
        hit = [e for e in entries if e["name"] and want.lower() in e["name"].lower()]
        if hit:
            print(f"  {want:8s} {len(hit):3d} blocks, e.g. {hit[0]['name']} ({hit[0]['kind']})")


if __name__ == "__main__":
    main()
