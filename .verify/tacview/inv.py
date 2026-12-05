import json
p=r"F:\BabyFoxSight-v0.14.60-win64\BabyFoxSight-v0.14.60\config\ballistics_db.default.json"
d=json.load(open(p,encoding='utf-8'))
rockets=[x for x in d['bombs'] if x.get('is_rocket') or x.get('has_booster')]
print("rocket-ish entries:", len(rockets))
with_f=[x for x in rockets if float(x.get('impulse_factor',1.0) or 1.0)>1.0]
print("impulse_factor>1:", len(with_f))
for x in with_f:
    print(f"  {x['name']:12s} imp={x.get('impulse')} fuel={x.get('fuel_mass')} work={x.get('work_time')} factor={x.get('impulse_factor')} mass={x.get('mass')} cx0={'yes' if x.get('cx0') else 'no'}")
print()
with_cx0=[x for x in rockets if x.get('cx0')]
print("has cx0:", len(with_cx0))
for x in with_cx0:
    print(f"  {x['name']:12s} factor={x.get('impulse_factor')} cx0[0..2]={x['cx0'][:3]}")