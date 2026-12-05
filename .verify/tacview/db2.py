import json
p=r"F:\BabyFoxSight-v0.14.60-win64\BabyFoxSight-v0.14.60\config\ballistics_db.default.json"
d=json.load(open(p,encoding='utf-8'))
for x in d['bombs']:
    if x.get('name')=='S-8KOM':
        print(json.dumps(x,ensure_ascii=False,indent=1))
        break