import json
d=json.load(open(r"F:\AWCSMARK\AWCSMARK.WinForms\Ccip\weapons.json",encoding='utf-8'))['weapons']
for k,v in d.items():
    if 'S-8' in k or 'S-5' in k or 'S8' in k or 'S5' in k:
        print(f"{k:20s} kind={v.get('kind'):6s} mass={v.get('mass')} cx0={'yes' if v.get('cx0') else 'no '} rocket_impulse={v.get('rocket_impulse')} fuel={v.get('rocket_fuel_mass')} work={v.get('rocket_work_time')}")