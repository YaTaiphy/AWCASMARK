import json, math, sys
sys.path.insert(0, r"F:\BabyFoxSight-v0.14.60-win64\BabyFoxSight-v0.14.60\receiver")
import ballistics_dcs as bd
db=json.load(open(r"F:\BabyFoxSight-v0.14.60-win64\BabyFoxSight-v0.14.60\config\ballistics_db.default.json",encoding="utf-8"))
e=[x for x in db["bombs"] if x.get("name")=="S-8KOM"][0]
ammo=bd.DcsAmmo.from_source(e)
print("ammo:", getattr(ammo,"mass",None), getattr(ammo,"fuel_mass",None), getattr(ammo,"impulse",None), getattr(ammo,"work_time",None), getattr(ammo,"is_rocket",None), getattr(ammo,"area",None))

pos=(-209877.3, 2621.4, 523345.8)
vel=(172.3, 55.9, -90.4)
d=math.sqrt(sum(c*c for c in vel)); nd=tuple(c/d for c in vel)
for name,fn in (("gw2_v2",bd.simulate_gw2_v2),("dcs",bd.simulate_dcs)):
    try:
        r=fn(pos, vel, (0.0,0.0,0.0), ammo, 2600.4, dt=0.01, max_time=120.0, thrust_dir=nd)
        print(name, "hit", getattr(r,"hit_ground",None), "tof", round(getattr(r,"t",0),2),
              "range", round(math.hypot(r.impact_pos[0]-pos[0], r.impact_pos[2]-pos[2]),0),
              "alt", round(r.impact_pos[1],1))
    except Exception as ex:
        print(name, "ERR", ex)