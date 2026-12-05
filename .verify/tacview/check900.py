import math
CX0=[0.49,0.49,0.49,0.49,0.52,0.85,0.94,0.89,0.83,0.765,0.72,0.685,0.66,0.63,0.6,0.58]
def cxt(m,t):
    if m<=0: return t[0]
    if m>=3.0: return t[-1]
    i=int(m/0.2); f=(m-i*0.2)/0.2
    return t[i]*(1-f)+t[i+1]*f
def cx5(m,c):
    c0,c1,c2,c3,c4=c
    if m<=c2: return c3
    if m>c4:
        d=m*m-1.0
        return c1/math.sqrt(d) if d>1e-12 else c1
    f0=c3; f1=c1/math.sqrt(max(1e-12,c4*c4-1.0))
    d1=-c0*c1*c4/math.pow(max(1e-12,c4*c4-1.0),1.5); h=c4-c2
    t=(m-c2)/h
    h00=2*t**3-3*t**2+1; h10=t**3-2*t**2+t; h01=-2*t**3+3*t**2; h11=t**3-t**2
    return h00*f0+h01*f1+h11*h*d1
def atmos(h):
    T=max(216.65,288.15-0.0065*h)
    p=101325.0*math.pow(T/288.15, 9.80665/(287.0*0.0065))
    return p/(287.0*T), math.sqrt(1.4*287.0*T)
def fire(alt, spd, m0, fuel, work, isp, area, cxf, k=9.81, dt=0.01, ground=0.0):
    thrust=isp*fuel/work*k
    x,y=0.0,alt; vx,vy=spd,0.0; t=0.0
    d=(1.0,0.0,0.0)
    while t<150:
        m=m0-fuel*min(max(t/work,0),1.0)
        sp=math.hypot(vx,vy)
        rho,a=atmos(y); cda=area*cxf(sp/a)
        kk=0.5*rho*sp*cda/m
        ax=-kk*vx; ay=-9.81-kk*vy
        if t<work: ax+=d[0]*thrust/m; ay+=d[1]*thrust/m
        vx+=ax*dt; vy+=ay*dt
        x+=vx*dt; y+=vy*dt; t+=dt
        if y<=ground: break
    return x
for label,cxf in (("cx5", lambda m: cx5(m,[1,0.930921,0.67,0.332267,2.08])), ("cx0", lambda m: cxt(m,CX0))):
    r=fire(900.0,250.0,10.75,3.6,1.55,180.0, math.pi/4*0.08**2, cxf)
    print(f"S-8KOM 900m/250m/s  {label}: {r:7.0f} m   (wfmnurs ref 6091)")
print()
for label,cxf in (("cx5", lambda m: cx5(m,[0.4,0.89,0.78,0.22,1.83])),):
    r=fire(900.0,250.0,4.31,1.485,0.8,230.0, math.pi/4*0.068**2, cxf)
    print(f"SNEB-68 900m/250m/s {label}: {r:7.0f} m   (wfmnurs ref 6477)")