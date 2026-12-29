"""Draws the made-up desktop of the Microsoft Store screenshots, all original artwork: the wallpaper, a sample page in a
plain window, the picture that is pinned and the clip that plays. Windows with Edge, and Pillow and numpy.

    python scripts/draw-store-scene.py <folder>
    $env:STORE_SCREENSHOTS_DIR = "<folder>"
    dotnet test tests/GimmeCapture.Tests/GimmeCapture.Tests.csproj -c Release -f net10.0-windows10.0.19041.0 --filter "FullyQualifiedName~StoreScreenshotTests"
"""
import math, os, pathlib, random, re, subprocess, sys
import numpy as np
from PIL import Image
if len(sys.argv) != 2:
    sys.exit(__doc__)
out = pathlib.Path(sys.argv[1]).resolve()
out.mkdir(parents=True, exist_ok=True)
os.chdir(out)
random.seed(7)
W,H=1920,1080
def ridge(base,amp,seed,step=24,sharp=1.0):
    r=random.Random(seed); ph=[r.random()*6.28 for _ in range(5)]
    pts=[]
    for x in range(-step,W+step*2,step):
        y=sum(abs(math.sin(x*f+p))**sharp*a for f,p,a in zip((.0021,.0047,.0093,.021,.043),ph,(1,.55,.3,.14,.07)))
        pts.append((x,base-amp*y))
    return 'M-30,%d '%H+' '.join('L%d,%.1f'%p for p in pts)+' L%d,%d Z'%(W+60,H)
def trees(y0,n,seed,lo,hi,color):
    r=random.Random(seed); o=[]
    for _ in range(n):
        x=r.uniform(-20,W+20); h=r.uniform(lo,hi); w=h*.36; y=y0+r.uniform(-14,24)
        o.append('<path d="M%.0f,%.0f l%.0f,%.0f h%.0f Z M%.0f,%.0f l%.0f,%.0f h%.0f Z"/>'%(x,y-h,w*.7,h*.6,-w*1.4,x,y-h*.65,w,h*.65,-w*2))
    return '<g fill="%s">%s</g>'%(color,''.join(o))
def balloon(x,y,s,a,b):
    return f'''<g transform="translate({x},{y}) scale({s})"><path d="M-14,62 L-9,84 M14,62 L9,84" stroke="#5a3a2a" stroke-width="2"/><rect x="-10" y="84" width="20" height="14" rx="3" fill="#7a4a2c"/>
<path d="M0,-60 C48,-60 62,-22 50,8 C42,32 22,46 14,64 H-14 C-22,46 -42,32 -50,8 C-62,-22 -48,-60 0,-60Z" fill="{a}"/>
<path d="M0,-60 C22,-60 26,-20 22,8 C18,32 8,46 6,64 H-6 C-8,46 -18,32 -22,8 C-26,-20 -22,-60 0,-60Z" fill="{b}"/><path d="M0,-60 C48,-60 62,-22 50,8 C42,32 22,46 14,64 H4 C40,20 40,-40 0,-60Z" fill="#000" opacity=".12"/></g>'''
def wallpaper(balloons=True):
    stars=''.join('<circle cx="%d" cy="%d" r="%.1f" opacity="%.2f"/>'%(random.randrange(W),random.randrange(330),random.uniform(.6,1.7),random.uniform(.2,.8)) for _ in range(110))
    b=balloon(1560,250,1.25,'#e4572e','#f6c667')+balloon(1290,170,.62,'#2e86ab','#f1f1f1')+balloon(1765,430,.5,'#8f4c9e','#ffd1a8') if balloons else ''
    return f'''<svg xmlns="http://www.w3.org/2000/svg" width="{W}" height="{H}" viewBox="0 0 {W} {H}"><defs>
<linearGradient id="s" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#141b3d"/><stop offset=".32" stop-color="#4b3a75"/><stop offset=".52" stop-color="#c8607a"/><stop offset=".68" stop-color="#ffb27a"/></linearGradient>
<radialGradient id="g"><stop offset="0" stop-color="#fff1c9"/><stop offset=".12" stop-color="#ffe0a0" stop-opacity=".9"/><stop offset="1" stop-color="#ff9a6a" stop-opacity="0"/></radialGradient>
<linearGradient id="l" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#f0a07c"/><stop offset=".5" stop-color="#7f4f7d"/><stop offset="1" stop-color="#1a1d3a"/></linearGradient></defs>
<rect width="{W}" height="{H}" fill="url(#s)"/><g fill="#fff">{stars}</g><circle cx="1150" cy="610" r="420" fill="url(#g)"/>
<path d="{ridge(690,170,3)}" fill="#8d5a86"/><path d="{ridge(735,150,11)}" fill="#5f4377"/><path d="{ridge(780,115,23)}" fill="#3b3262"/>
<rect y="800" width="{W}" height="300" fill="url(#l)"/><g fill="#ffd9a6">{''.join('<rect x="%.0f" y="%d" width="%.0f" height="2.5" rx="1" opacity="%.2f"/>'%(1150-(w:=random.uniform(30,190))/2+random.uniform(-70,70),y,w,.75-(y-805)/420) for y in range(806,1070,11))}</g>
{trees(812,90,5,24,60,'#241f45')}<path d="M-30,1080 V960 C300,900 520,985 860,1010 S1500,1050 1950,950 V1080Z" fill="#12122b"/>{trees(1010,46,9,90,190,'#0c0d20')}{b}</svg>'''
def page(crop_svg):
    bars=[('Jan',38),('Feb',44),('Mar',61),('Apr',78),('May',92),('Jun',70),('Jul',55),('Aug',58),('Sep',83),('Oct',96),('Nov',64),('Dec',41)]
    b=''.join(f'<div class="c"><i style="height:{v*1.05}px"></i><span>{m}</span></div>' for m,v in bars)
    return f'''<div class="win"><div class="bar"><b></b><b></b><b></b><em>Lakeside Trip Planner</em></div><div class="body"><div class="hero">{crop_svg}<h1>Sunrise over Mirror Lake</h1></div>
<div class="row"><div class="card"><h2>Best months to visit</h2><div class="chart">{b}</div></div>
<div class="card t"><h2>Weekend plan</h2><p><u></u>05:40&ensp;Balloon launch at the north shore</p><p><u></u>09:00&ensp;Breakfast by the pier</p><p><u></u>11:30&ensp;Ridge trail, 6.2 km</p><p><u></u>17:15&ensp;Sunset boat ride</p></div></div></div></div>'''
CSS='''*{box-sizing:border-box;margin:0}body{width:1920px;height:1080px;overflow:hidden;font-family:"Segoe UI",sans-serif;position:relative}body>svg{position:absolute;left:0;top:0}
.win{position:absolute;left:210px;top:150px;width:1120px;height:780px;background:#f7f5f2;border-radius:14px;box-shadow:0 30px 80px #0009;overflow:hidden}
.bar{height:46px;background:#e7e2dc;display:flex;align-items:center;padding:0 18px;gap:9px}.bar b{width:13px;height:13px;border-radius:50%;background:#bdb4a9}.bar em{font-style:normal;margin:auto;color:#5b534b;font-size:17px;font-weight:600;position:relative;left:-30px}
.body{padding:24px}.hero{height:362px;border-radius:12px;overflow:hidden;position:relative}.hero svg{width:100%;height:auto;position:absolute;top:-130px;left:0}.hero h1{position:absolute;left:28px;bottom:22px;color:#fff;font-size:44px;text-shadow:0 2px 14px #000a}
.row{display:flex;gap:22px;margin-top:22px}.card{flex:1;background:#fff;border-radius:12px;padding:20px 24px;height:276px;box-shadow:0 2px 10px #0001}h2{font-size:22px;color:#33302c;margin-bottom:14px}
.chart{display:flex;gap:10px;align-items:flex-end;height:180px}.c{flex:1;text-align:center;font-size:14px;color:#7c746b;display:flex;flex-direction:column;justify-content:flex-end;height:100%}.c i{display:block;border-radius:5px 5px 0 0;background:linear-gradient(#e4572e,#f6b667);margin-bottom:6px}
.t p{font-size:19px;color:#4a453f;padding:9px 0;border-bottom:1px solid #eee}.t u{display:inline-block;width:15px;height:15px;border:2px solid #e4572e;border-radius:4px;margin-right:12px;vertical-align:-1px}'''
def html(b): return f'<!doctype html><meta charset="utf-8"><style>{CSS}</style><body>{b}</body>'
w=wallpaper(); w0=wallpaper(False)
inner=re.sub(r'id="(\w)"',r'id="h\1"',w).replace('url(#','url(#h')
open('desktop.html','w',encoding='utf-8').write(html(w+page(inner)))
open('wallpaper.html','w',encoding='utf-8').write(html(w))
open('empty.html','w',encoding='utf-8').write(html(w0))
open('balloon.html','w',encoding='utf-8').write(html('<svg xmlns="http://www.w3.org/2000/svg" width="1920" height="1080">'+balloon(960,520,5,'#e4572e','#f6c667')+'</svg>').replace('*{','html,body{background:transparent}*{'))
EDGE=r'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
for n in ('desktop','wallpaper','empty','balloon'):
    subprocess.run([EDGE,'--headless=new','--disable-gpu','--hide-scrollbars','--no-first-run',f'--user-data-dir={out/"edge"}',
        '--default-background-color=00000000','--window-size=1920,1080',f'--screenshot={out/(n+".png")}',(out/(n+'.html')).as_uri()],check=True,capture_output=True)
Image.open('desktop.png').crop((248,234,1292,568)).resize((780,250),Image.LANCZOS).save('pin.png')
# The clip: raw frames, which FFmpeg reads as they are.
W,H,N,F=1280,720,180,30
bg=Image.open('empty.png').convert('RGB').resize((W,H),Image.LANCZOS)
b=Image.open('balloon.png').convert('RGBA'); b=b.crop(b.getbbox())
sizes=[b.resize((int(b.width*h/b.height),h),Image.LANCZOS) for h in (230,120,80)]
with open('balloons.y4m','wb') as f:
    f.write(f'YUV4MPEG2 W{W} H{H} F{F}:1 Ip A1:1 C420jpeg\n'.encode())
    for i in range(N):
        t=i/N; im=bg.copy()
        for s,x,y in ((sizes[2],980-t*90,150-t*50),(sizes[1],250+t*120,210-t*70),(sizes[0],560+t*330,330-t*230+6*math.sin(t*9))):
            im.paste(s,(int(x),int(y)),s)
        y,cb,cr=[np.asarray(c) for c in im.convert('YCbCr').split()]
        ds=lambda c:c.reshape(H//2,2,W//2,2).mean((1,3)).round().astype('uint8').tobytes()
        f.write(b'FRAME\n'+y.tobytes()+ds(cb)+ds(cr))
