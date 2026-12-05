import json
d=json.load(open(r"F:\BabyFoxSight-v0.14.60-win64\BabyFoxSight-v0.14.60\config\ballistics_db.default.json",encoding='utf-8'))
for x in d['bombs']:
    n=x.get('name','')
    if n in ('S-5KO','S-5M','S-5M1','S-5MO') or 'S-5' in n or 'S-5' in str(x.get('keywords')):
        print(f"{n:10s} mass={x.get('mass')} cx0={'yes' if x.get('cx0') else 'no'} datamine={x.get('datamine')} kw={x.get('keywords')[:2]}")