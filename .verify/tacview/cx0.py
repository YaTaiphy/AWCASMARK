import math
CX0=[0.49,0.49,0.49,0.49,0.52,0.85,0.94,0.89,0.83,0.765,0.72,0.685,0.66,0.63,0.6,0.58]  # Mach 0..3 step .2
def cx0(m):
    if m <= 0: return CX0[0]
    if m >= 3.0: return CX0[-1]
    i=int(m/0.2); f=(m-i*0.2)/0.2
    return CX0[i]*(1-f)+CX0[i+1]*f
def cxinterp(m, c):
    c0,c1,c2,c3,c4 = c
    if m <= c2: return c3
    if m > c4:
        d=m*m-1.0
        return c1/math.sqrt(d) if d>1e-12 else c1
    f0=c3; f1=c1/math.sqrt(max(1e-12,c4*c4-1.0))
    d1=-c0*c1*c4/math.pow(max(1e-12,c4*c4-1.0),1.5); h=c4-c2
    t=(m-c2)/h
    h00=2*t**3-3*t**2+1; h10=t**3-2*t**2+t; h01=-2*t**3+3*t**2; h11=t**3-t**2
    return h00*f0 + h10*h*0.0 + h01*f1 + h11*h*d1
def atmos(h):
    T=max(216.65, 288.15-0.0065*h)
    p=101325.0*math.pow(T/288.15, 9.80665/(287.0*0.0065))
    return p/(287.0*T), math.sqrt(1.4*287.0*T)
def sim(pos, vel, m0, fuel, work, isp, area, cxf, k=9.81, dt=0.01, ground=21.0, trace=False):
    thrust=isp*fuel/work*k
    x,y,z=pos; vx,vy,vz=vel; t=0.0; apex=y; vmax=0.0; out=[]
    d=math.sqrt(vx*vx+vy*vy+vz*vz); dx,dy,dz=vx/d,vy/d,vz/d
    while t<120:
        m=m0-fuel*min(max(t/work,0),1.0)
        sp=math.sqrt(vx*vx+vy*vy+vz*vz)
        rho,a=atmos(y); cda=area*cxf(sp/a)
        kk=0.5*rho*sp*cda/m
        ax=-kk*vx; ay=-9.81-kk*vy; az=-kk*vz
        if t<work: ax+=dx*thrust/m; ay+=dy*thrust/m; az+=dz*thrust/m
        vx+=ax*dt; vy+=ay*dt; vz+=az*dt
        x+=vx*dt; y+=vy*dt; z+=vz*dt; t+=dt
        apex=max(apex,y); vmax=max(vmax,sp)
        if trace and abs(t-round(t))<dt/2 and round(t)%2==0: out.append((round(t),round(sp)))
        if y<=ground: break
    return math.hypot(x-pos[0], z-pos[2]), t, apex, vmax, out
pos=(-209877.3,2621.4,523345.8); vel=(172.3,55.9,-90.4)
area=math.pi/4*0.08**2
for label,cxf,k in (("cx5 fit, 9.81", lambda m: cxinterp(m,[1,0.930921,0.67,0.332267,2.08]), 9.81),
                    ("cx5 fit, 7.5",  lambda m: cxinterp(m,[1,0.930921,0.67,0.332267,2.08]), 7.5),
                    ("cx0 tbl, 7.5",  cx0, 7.5),
                    ("cx0 tbl, 9.81", cx0, 9.81)):
    r,tof,apex,vmax,tr = sim(pos,vel,10.75,3.6,1.55,180.0,area,cxf,k,trace=True)
    print(f"{label:14s} range={r:7.0f} tof={tof:5.1f} apex={apex:6.0f} vmax={vmax:5.0f}  speed@2s..={tr[:8]}")
print("actual: range~10500, apex 3655, vmax 701, speed@10.3s 273")