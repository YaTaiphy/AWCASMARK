import json
p=r"F:\BabyFoxSight-v0.14.60-win64\BabyFoxSight-v0.14.60\config\ballistics_db.default.json"
d=json.load(open(p,encoding='utf-8'))
print("top keys:", list(d.keys())[:12])
for k,v in d.items():
    if isinstance(v, list):
        names=[x.get('name') for x in v if isinstance(x,dict)]
        hit=[n for n in names if n and 'S-8' in n]
        if hit: print(k, "list", len(names), hit[:5])
    elif isinstance(v, dict):
        hit=[n for n in v if 'S-8' in n]
        if hit: print(k, "dict", len(v), hit[:5])