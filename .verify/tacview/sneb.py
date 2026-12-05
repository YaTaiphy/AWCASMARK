import zipfile, re, collections, io, os
p=r"F:\AWCSMARK\.verify\tacview\sneb.zip.acmi"
print("size", os.path.getsize(p), "magic", open(p,'rb').read(4))
try:
    z=zipfile.ZipFile(p); print("entries", z.namelist()[:4])
    names_in=z.namelist()
except Exception as e:
    print("not zip:", e); names_in=[]
raw=open(p,'rb').read(200)
print("head:", raw[:120])
# maybe it's plain text acmi
txt = open(p, encoding="utf-8", errors="replace")
names={}; counts=collections.Counter()
for line in txt:
    line=line.strip()
    if not line or line[0]=='#': continue
    m=re.match(r"^([0-9a-fA-F]+),T=", line)
    if not m: continue
    oid=m.group(1)
    if oid not in names:
        nm=re.search(r"Name=([^,]+)", line); names[oid]=nm.group(1) if nm else ""
        if nm: counts[nm.group(1)]+=1
print("types")
for n,c in counts.most_common(25): print("  %4d  %s" % (c,n))