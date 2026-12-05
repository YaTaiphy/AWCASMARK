import json
d=json.load(open(r"F:\AWCSMARK\AWCSMARK.WinForms\Ccip\weapons.json",encoding='utf-8'))['weapons']
for k,v in d.items():
    if v.get('kind')=='rocket' and v.get('cx0'):
        print(f"  cx0: {k:10s} cal={v.get('caliber')} mass={v.get('mass')}")
print("S-5KO:", json.dumps(d.get('S-5KO'), ensure_ascii=False)[:200])