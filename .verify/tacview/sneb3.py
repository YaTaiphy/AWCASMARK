import zipfile, re, math
p=r"F:\AWCSMARK\.verify\tacview\sneb.zip.acmi"
z=zipfile.ZipFile(p); name=[n for n in z.namelist() if n.endswith('.acmi')][0]
data=z.read(name).decode("utf-8", errors="replace")
names={}; s={}; t=0.0
for line in data.splitlines():
    line=line.strip()
    if not line: continue
    if line[0]=='#':
        try: t=float(line[1:])
        except: pass
        continue
    m=re.match(r"^([0-9a-fA-F]+),T=(.*)$", line)
    if not m: continue
    oid, rest = m.group(1), m.group(2)
    f=rest.split(",")[0].split("|")
    if oid not in names:
        nm=re.search(r"Name=([^,]+)", line); names[oid]=nm.group(1) if nm else ""
    if len(f)>=8:
        try: s.setdefault(oid,[]).append((t,float(f[7]),float(f[6]),float(f[2])))
        except: pass
sn=[i for i in s if "SNEB" in names.get(i,"")]
print("sneb ids", len(sn))
# pick the longest track
tr = max((sorted(s[i]) for i in sn), key=len)
print("samples", len(tr), "t0..t1", tr[0][0], tr[-1][0])
for i in range(0, len(tr), max(1,len(tr)//10)):
    t_,x,y,z = tr[i] if False else (tr[i][0], tr[i][1], tr[i][2], tr[i][3])
    print("  t=%.2f x=%.1f z=%.1f alt=%.1f" % (tr[i][0], tr[i][1], tr[i][2], tr[i][3]))
print("last", tr[-1])
x0,z0,y0 = tr[0][1], tr[0][2], tr[0][3]; x1,z1,y1 = tr[-1][1], tr[-1][2], tr[-1][3]
print("range", round(math.hypot(x1-x0,z1-z0),1), "tof", round(tr[-1][0]-tr[0][0],2))
# launcher velocity near t0
mi=[i for i in s if "Mirage" in names.get(i,"")]
print("mirage ids", mi)
if mi:
    mt=sorted(s[mi[0]]); t0=tr[0][0]
    a=[p for p in mt if p[0]<=t0][-2:]; b=[p for p in mt if p[0]>t0][:2]
    for row in a+b: print("  M t=%.2f x=%.1f z=%.1f alt=%.1f" % row)
    pa,pb=a[-1],b[0]; dt=pb[0]-pa[0]
    vx=(pb[1]-pa[1])/dt; vz=(pb[2]-pa[2])/dt; vy=(pb[3]-pa[3])/dt
    print("  v=(%.1f,%.1f,%.1f) |v|=%.1f climb=%.1f" % (vx,vy,vz, math.sqrt(vx*vx+vy*vy+vz*vz), math.degrees(math.atan2(vy,math.hypot(vx,vz)))))