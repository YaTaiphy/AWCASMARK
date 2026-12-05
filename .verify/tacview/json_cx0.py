import json, collections
p=r"F:\AWCSMARK\AWCSMARK.WinForms\Ccip\weapons.json"
d=json.load(open(p,encoding='utf-8'))
w=d.get('weapons', d)
print("top keys:", list(d.keys())[:8], "count", len(w))
for k,v in w.items():
    if isinstance(v,dict) and v.get('cx0'):
        print(f"  cx0: {k:14s} kind={v.get('kind')} mass={v.get('mass')} cx0[0]={v['cx0'][0]}")
print()
rk=[(k,v) for k,v in w.items() if isinstance(v,dict) and v.get('kind')=='rocket']
print("rockets:", len(rk))
print("rockets WITHOUT cx0:", [k for k,v in rk if not v.get('cx0')][:40])