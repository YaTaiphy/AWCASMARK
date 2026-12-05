import json
p=r"F:\AWCSMARK\AWCSMARK.WinForms\Ccip\weapons.json"
d=json.load(open(p,encoding='utf-8'))
w=d["weapons"]
for k in ("S-5M - unguided rocket 57mm","S-5M1 HE-FRAG FFAR","S-5MO HE-FRAG FFAR","S-5KO"):
    if k in w and "cx0" in w[k]:
        del w[k]["cx0"]; print("removed cx0 from", k)
open(p,"w",encoding="utf-8").write(json.dumps(d,ensure_ascii=False,indent=1)+"\n")
print("remaining cx0:", [k for k,v in w.items() if isinstance(v,dict) and v.get("cx0")])