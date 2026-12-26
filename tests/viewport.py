"""From source root: python tests/viewport.py ffmpeg.exe. Requires Pillow and built player DLLs."""
import os
import re
import shutil
import struct
import subprocess
import sys
import time
from pathlib import Path
from PIL import Image

out=Path("build/view-check")
out.mkdir(parents=True,exist_ok=True)
for dll in Path("dist/MashiroCast/engine").glob("*.dll"):
    shutil.copyfile(dll,out/dll.name)
code=Path("windows/Viewer.cs").read_text("utf-8-sig").replace("class Viewer {","partial class Viewer {")
code=code.replace("        if(fresh&&frameTime>0){","        CheckView(dest,w,h);\n        if(fresh&&frameTime>0){")
(out/"Timed.cs").write_text(code,encoding="utf-8-sig")
subprocess.run([os.environ["WINDIR"]+r"\Microsoft.NET\Framework64\v4.0.30319\csc.exe","/nologo","/target:winexe","/platform:x64","/optimize+",
                "/out:"+str(out/"view-test.exe"),str(out/"Timed.cs"),str(Path("windows/AudioSync.cs")),str(Path("tests/ViewportCheck.cs"))],check=True)

def packet(kind,data):
    return struct.pack(">BI",kind,len(data))+data

def fixture(dim,effect=""):
    graph="color=c=0x329298:s="+dim+":r=30,drawgrid=w=72:h=72:t=3:c=0x6fc3ce,drawbox=x=iw/3:y=ih/3:w=iw/3:h=ih/3:c=0x1c5878:t=fill"+effect
    return subprocess.check_output([sys.argv[1] if len(sys.argv)>1 else "ffmpeg.exe","-loglevel","error","-f","lavfi","-i",graph,
                                    "-frames:v","1","-c:v","libx264","-preset","ultrafast","-tune","zerolatency","-f","h264","-"])
portrait=fixture("720x1600")
padded=fixture("2560x1152",",pad=2560:1440:0:144:black")
half=fixture("800x720")
quarter=fixture("800x360")
def stream(mode):
    p=subprocess.Popen(["view-test.exe",str(mode),"0","silent"],executable=(out/"view-test.exe").resolve(),cwd=out,
                       stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.STDOUT)
    try:
        for layout,sw,sh,frame in [(0,1440,3200,portrait),(0,3200,1440,padded),(2,3200,1440,half),(3,3200,1440,quarter)]:
            count=4 if layout==3 else 2 if layout==2 else 1
            p.stdin.write(packet(1,struct.pack(">BBBBHH",1,1,30,layout,sw,sh)))
            unit=packet(3,struct.pack(">I",len(frame))*(count-1)+frame*count)
            for i in range(20):
                p.stdin.write(unit)
                p.stdin.flush()
                time.sleep(.22 if i==0 else .036)
    finally:
        p.stdin.close()
        p.wait(timeout=10)
        log=p.stdout.read().decode("utf-8",errors="replace")
        (out/("mode-%d.log"%mode)).write_text(log)
    assert p.returncode==0,log
    samples={}
    for line in log.splitlines():
        if not line.startswith("VIEW "):continue
        _,name,*rect=line.split()
        seq,n=map(int,name.split("-")[1:])
        w,h,x,y,a,b=map(int,rect)
        samples[seq,n]=w,h,x,y,a,b
        if seq>1 and n in (5,17):
            assert x<=1 and y<=1 and x+a>=w-1 and y+b>=h-1,(line,log)
            with Image.open(out/(name+".bmp")) as image:
                assert image.size==(w,h)
                for u in (3,w//2-1,w//2,w-4):
                    for v in (3,h//2-1,h//2,h-4):
                        assert max(image.getpixel((u,v))[:3])>40,(line,u,v)
    assert len(samples)==20,log
    for seq in range(1,5):
        initial=samples[seq,5]
        assert initial==samples[seq,17],log
        assert samples[seq,8][4]>samples[seq,11][4]>initial[4],log
        w,h,x,y,a,b=samples[seq,14]
        assert abs(a/b-(.45 if seq==1 else 3200/1440))<.006 and min(x,y)>=-1 and a<=w+1 and b<=h+1,log
    print("PASS mode",mode,"portrait",samples[1,5],"landscape",samples[2,5],"zoom",samples[2,8],"fit",samples[2,14],"1/2/4 decoders")
for mode in (0,1,2):
    stream(mode)
