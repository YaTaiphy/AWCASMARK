import sys
p=r"F:\C???\document\Tacview\Tacview-20261205-145444-DCS-tempMission.zip.acmi"
d=open(p,'rb').read(8)
print("magic", d)
print("size", __import__('os').path.getsize(p))
