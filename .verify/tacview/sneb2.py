import zipfile, re, collections, io
p=r"F:\AWCSMARK\.verify\tacview\sneb.zip.acmi"
z=zipfile.ZipFile(p)
name=[n for n in z.namelist() if n.endswith('.acmi')][0]
data=z.read(name).decode("utf-8", errors="replace")
names={}; counts=collections.Counter(); t=0.0
for line in data.splitlines():
    line=line.strip()
    if not line: continue
    if line[0]=='#':
        try: t=float(line[1:])
        except: pass
        continue
    m=re.match(r"^([0-9a-fA-F]+),T=", line)
    if not m: continue
    oid=m.group(1)
    if oid not in names:
        nm=re.search(r"Name=([^,]+)", line)
        names[oid]=nm.group(1) if nm else ""
        if nm: counts[nm.group(1)]+=1
print("types")
for n,c in counts.most_common(30): print("  %4d  %s" % (c,n))
print("lines", len(data.splitlines()))