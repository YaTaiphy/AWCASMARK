# -*- coding: utf-8 -*-
"""Parse the DCS WeapDump output (Lua-table-ish text) into JSON.

Input : %LOCALAPPDATA%\\AWACSMARK\\weapdump.txt  (written by weapdump_hook.lua)
Output: <this dir>\\weapdump_parsed.json  with { "fm": {...}, "engine": {...}, "warhead": {...} }
"""
import json
import os
import re
import sys

DEFAULT_IN = os.path.join(os.environ.get("LOCALAPPDATA", ""), "AWACSMARK", "weapdump.txt")
HERE = os.path.dirname(os.path.abspath(__file__))


class P:
    def __init__(self, s, i):
        self.s = s
        self.i = i
        self.n = len(s)

    def ws(self):
        while self.i < self.n and self.s[self.i] in " \t\r\n":
            self.i += 1

    def value(self):
        self.ws()
        if self.i >= self.n:
            return None
        c = self.s[self.i]
        if c == "{":
            return self.table()
        if c == '"':
            j = self.i + 1
            buf = []
            while j < self.n and self.s[j] != '"':
                if self.s[j] == "\\" and j + 1 < self.n:
                    nxt = self.s[j + 1]
                    buf.append({"n": "\n", "t": "\t", "\\": "\\", '"': '"'}.get(nxt, nxt))
                    j += 2
                else:
                    buf.append(self.s[j])
                    j += 1
            self.i = j + 1
            return "".join(buf)
        m = re.match(r"-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?", self.s[self.i:])
        if m:
            self.i += m.end()
            t = m.group(0)
            return float(t) if ("." in t or "e" in t or "E" in t) else int(t)
        for word, val in (("true", True), ("false", False), ("nil", None)):
            if self.s.startswith(word, self.i):
                self.i += len(word)
                return val
        raise ValueError("unexpected at %d: %r" % (self.i, self.s[self.i:self.i + 20]))

    def table(self):
        assert self.s[self.i] == "{"
        self.i += 1
        obj, arr = {}, []
        while True:
            self.ws()
            if self.i >= self.n:
                break
            if self.s[self.i] == "}":
                self.i += 1
                break
            key = None
            if self.s[self.i] == "[":
                j = self.s.find("]", self.i)
                raw = self.s[self.i + 1:j].strip()
                self.i = j + 1
                self.ws()
                if self.i < self.n and self.s[self.i] == "=":
                    self.i += 1
                    key = raw.strip('"')
            if key is None:
                arr.append(self.value())
            else:
                obj[key] = self.value()
            self.ws()
            if self.i < self.n and self.s[self.i] in ",;":
                self.i += 1
        if arr and not obj:
            return arr
        for k, v in enumerate(arr):
            obj[str(k + 1)] = v
        return obj


def main():
    path = sys.argv[1] if len(sys.argv) > 1 else DEFAULT_IN
    text = open(path, encoding="utf-8", errors="replace").read()
    result = {"fm": {}, "engine": {}, "warhead": {}}
    errors = []
    for kind, name, body in re.findall(
            r"==== predefined_(fm|engine|warhead)\(\"([^\"]+)\"\) ====\n(.+)", text):
        body = body.strip()
        if body.startswith("<error:"):
            errors.append((kind, name, body))
            continue
        try:
            result[kind][name] = P(body, 0).table()
        except Exception as exc:  # noqa: BLE001
            errors.append((kind, name, "%s: %s" % (type(exc).__name__, exc)))

    out = os.path.join(HERE, "weapdump_parsed.json")
    json.dump(result, open(out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print("parsed: fm=%d engine=%d warhead=%d errors=%d" % (
        len(result["fm"]), len(result["engine"]), len(result["warhead"]), len(errors)))
    print("wrote", out)
    for e in errors[:8]:
        print("  ERR", e)


if __name__ == "__main__":
    main()
