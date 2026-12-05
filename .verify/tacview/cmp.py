import math
def cxinterp(m, c):
    c0,c1,c2,c3,c4 = c
    if m <= c2: return c3
    if m > c4:
        d=m*m-1.0
        return c1/math.sqrt(d) if d>1e-12 else c1
    f0=c3; f1=c1/math.sqrt(max(1e-12,c4*c4-1.0))
    d0=0.0; d1=-c0*c1*c4/math.pow(max(1e-12,c4*c4-1.0),1.5); h=c4-c2
    t=(m-c2)/h
    h00=2*t**3-3*t**2+1; h10=t**3-2*t**2+t; h01=-2*t**3+3*t**2; h11=t**3-t**2
    return h00*f0 + h10*h*d0 + h01*f1 + h11*h*d1
def atmos(h):
    T=max(216.65, 288.15-0.0065*h)
    p=101325.0*math.pow(T/288.15, 9.80665/(287.0*0.0065))
    return p/(287.0*T), math.sqrt(1.4*287.0*T)
def sim(pos, vel, mass0, fuel, work, isp, area, cx, k=9.81, dt=0.01, ground=21.0):
    thrust = isp*fuel/work*k
    x,y,z=pos; vx,vy,vz=vel; t=0.0; apex=y; vmax=0.0
    d=math.sqrt(vx*vx+vy*vy+vz*vz); dx,dy,dz=vx/d,vy/d,vz/d
    while t<120:
        m=mass0-fuel*min(max(t/work,0),1.0)
        sp=math.sqrt(vx*vx+vy*vy+vz*vz)
        rho,a=atmos(y); cda=area*cxinterp(sp/a,cx)
        kk=0.5*rho*sp*cda/m
        ax=-kk*vx; ay=-9.81-kk*vy; az=-kk*vz
        if t<work:
            ax+=dx*thrust/m; ay+=dy*thrust/m; az+=dz*thrust/m
        vx+=ax*dt; vy+=ay*dt; vz+=az*dt
        x+=vx*dt; y+=vy*dt; z+=vz*dt; t+=dt
        apex=max(apex,y); vmax=max(vmax,sp)
        if y<=ground: break
    return math.hypot(x-pos[0], z-pos[2]), t, apex, vmax

cases = [
 ("SNEB251 model", (-207078.5,1403.7,521899.7), (186.3,62.9,-97.7), 4.31, 1.485, 0.8, 230.0, math.pi/4*0.068**2, [0.4,0.89,0.78,0.22,1.83]),
 ("S-8KOM model",  (-209877.3,2621.4,523345.8), (172.3,55.9,-90.4), 10.75, 3.6, 1.55, 180.0, math.pi/4*0.08**2, [1,0.930921,0.67,0.332267,2.08]),
]
for name,pos,vel,m0,fuel,work,isp,area,cx in cases:
    for k,label in ((9.81,"g=9.81"),(7.5,"k=7.5")):
        r,tof,apex,vmax = sim(pos,vel,m0,fuel,work,isp,area,cx,k)
        print(f"{name:14s} {label:7s} range={r:7.0f} tof={tof:5.1f} apex={apex:6.0f} vmax={vmax:5.0f}")
print()
print("actual: SNEB 11198 m / 41.1 s / apex 2861 / (vmax?)")
print("actual: S-8KOM ~10500 m (est) / ~42 s / apex 3655 / vmax 701")