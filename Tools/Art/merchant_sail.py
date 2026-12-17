"""Original Deal or Force merchantman. Run with Python 3.10+ to rebuild the close mesh.
Metres, +X bow, +Y up, Z across the beam. The bottom cap lies at the waterline.
"""
import json
from math import cos, sin, pi, tau, hypot
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "game/gfx/models/trade_detail/10_merchant_sail.json"
faces = []
up = (0,1,0)
oak, tar, trim, teak = '804221','301f19','d19a48','ba7844'
black, blue, glass, red = '251c1b','1a3741','446777','a23824'
rope, yarn = '493525','82613a'


def add(a,b):
    return tuple(x+y for x,y in zip(a,b))


def sub(a,b):
    return tuple(x-y for x,y in zip(a,b))


def scale(a,k):
    return tuple(x*k for x in a)


def lerp(a,b,t):
    return add(a,scale(sub(b,a),t))


def dot(a,b):
    return sum(x*y for x,y in zip(a,b))


def cross(a,b):
    x,y,z=a
    i,j,k=b
    return y*k-z*j,z*i-x*k,x*j-y*i


def unit(a):
    return scale(a,1/hypot(*a))


def tint(hex_rgb,light=1):
    return tuple(round(min(1,int(hex_rgb[i:i+2],16)/255*light),4) for i in (0,2,4))


def patch(points,col,normal=None,both=False,light=1):
    a=points[0]
    for b,c in zip(points[1:],points[2:]):
        if normal and dot(cross(sub(b,a),sub(c,a)),normal)<0:
            b,c=c,b
        faces.append((a,b,c,tint(col,light)))
        if both:
            faces.append((a,c,b,tint(col,light*.95)))


def tube(a,b,r,col,n=3,end=None,caps=False):
    axis=unit(sub(b,a))
    u=unit(cross(axis,up if abs(axis[1])<.9 else (0,0,1)))
    v=cross(axis,u)
    def ring(p,w):
        return [add(p,add(scale(u,w*cos(tau*i/n)),scale(v,w*sin(tau*i/n)))) for i in range(n)]
    start,finish=ring(a,r),ring(b,r if end is None else end)
    for i in range(n):
        patch([start[i-1],start[i],finish[i],finish[i-1]],col)
    if caps:
        patch(start,col,scale(axis,-1))
        patch(finish,col,axis)


def box(x,y,z,w,h,d,col,top=None):
    levels=[[(x+a*w/2,y+t*h/2,z+b*d/2) for a,b in [(-1,-1),(-1,1),(1,1),(1,-1)]] for t in (-1,1)]
    a,b=levels
    for i in range(4):
        patch([a[i-1],a[i],b[i],b[i-1]],col)
    patch(a,col,(0,-1,0))
    patch(b,top or col,up)


# Stations carry distinct sheer, flare and breadth. Narrow the counter below the stern gallery.
stations=[(-23,3.10,6.12),(-22,3.62,5.90),(-20,4.22,5.55),(-18,4.64,5.22),
          (-15,5.03,4.91),(-12,5.26,4.65),(-9,5.40,4.51),(-6,5.47,4.42),
          (-2,5.51,4.38),(2,5.45,4.40),(5,5.28,4.52),(8,4.90,4.66),
          (10,4.38,4.82),(12,3.55,5.06),(14,2.38,5.38),(15.5,1.21,5.77),(16.7,.09,6.25)]
strakes=[(0,.84,.83,'88442a'),(.16,.91,.94,'562516'),(.22,.94,.96,'61301a'),
         (.38,.982,.988,'794021'),(.53,1,1,'522919'),(.61,1,1,'241c17'),
         (.65,.995,1,'874826'),(.79,.987,1,'331f19'),(.82,.98,1,'cc9549'),
         (.856,.975,1,'19343f'),(.981,.96,1,'deb063'),(1,.96,1,None)]


def hull():
    def point(i,j,s):
        x,w,h=stations[i]
        t,k,length,_=strakes[j]
        return x*length,t*h,w*k*s
    for s in (-1,1):
        for i in range(1,len(stations)):
            for j,(_,_,_,col) in enumerate(strakes[:-1]):
                patch([point(i-1,j,s),point(i,j,s),point(i,j+1,s),point(i-1,j+1,s)],col,(0,0,s))
        for i,direction in [(0,-1),(-1,1)]:
            for j,(_,_,_,col) in enumerate(strakes[:-1]):
                if s==1:
                    patch([point(i,j,-1),point(i,j,1),point(i,j+1,1),point(i,j+1,-1)],col,(direction,0,0))
    for i in range(1,len(stations)):
        p,q=point(i-1,-1,1),point(i,-1,1)
        for k in range(12):
            def plank(v,n):
                return v[0],v[1],v[2]*(n/6-1)
            patch([plank(p,k),plank(p,k+1),plank(q,k+1),plank(q,k)],['b88450','c28e57','b7824e','c9945d'][k%4],up)
        patch([point(i-1,0,-1),point(i,0,-1),point(i,0,1),point(i-1,0,1)],tar,(0,-1,0))

    # Quarterdeck, curved handrails and gilded gallery.
    for s in (-1,1):
        for i in range(1,6):
            a,b=point(i-1,-1,s),point(i,-1,s)
            c,d=(a[0],7.04,a[2]),(b[0],7.04,b[2])
            patch([a,b,d,c],blue,(0,0,s))
            if s==1:
                patch([c,d,(d[0],7.04,-d[2]),(c[0],7.04,-c[2])],teak,up)
            tube(c,d,.125,trim,5)
            if i>=2:
                for t in (.23,.70):
                    u=lerp(c,d,t)
                    mid=add(u,(0,-.86,s*.05))
                    box(*mid,.86,.84,.25,trim)
                    box(*add(mid,(0,0,s*.138)),.66,.66,.05,glass)
        for i in range(1,len(stations)):
            a,b=point(i-1,-1,s),point(i,-1,s)
            if i<=5:
                a=(a[0],7.04,a[2])
                b=(b[0],7.04,b[2])
            for t in (0,.5):
                p=lerp(a,b,t)
                tube(p,add(p,(0,.65,0)),.068,oak,4)
            tube(add(a,(0,.65,0)),add(b,(0,.65,0)),.079,teak,4)
        for i in [6,7,8,9,10,11,12]:
            p=lerp(point(i-1,8,s),point(i,8,s),.55)
            tube(add(p,(0,.32,0)),add(p,(0,.32,s*.11)),.205,tar,7,caps=True)
    box(-12,5.8,0,.18,2.45,10,oak,trim)
    box(-11.86,5.6,0,.16,2.1,1.18,tar)
    box(-23,6.73,0,.4,1.35,6.1,blue,trim)
    for z in range(-2,3):
        box(-23.23,6.64,z,.14,.95,.88,trim)
        box(-23.31,6.65,z,.05,.73,.60,glass)
        box(-23.35,6.64,z,.03,.08,.61,trim)
    for y in [5.98,7.35]:
        box(-23.34,y,0,.48,.18,6.52,trim)
    for s in (-1,1):
        tube((-23,7.3,s*2.85),(-23,8.52,s*2.85),.084,black,4)
        tube((-23,8.02,s*2.85),(-23,8.60,s*2.85),.245,'efb658',6,caps=True)
        tube((-23,8.60,s*2.85),(-23,8.90,s*2.85),.29,blue,6,.026)
        tube((12,4.95,s*3.47),(17,6.4,s*.18),.16,trim,4)
    # Cargo hatches, rounded casks and an open clinker-built tender lashed amidships.
    for x,z in [(-9,0),(1.6,2.92),(1.6,-2.92)]:
        box(x,4.81,z,3.15,.62,1.94,tar,oak)
        for j in range(7):
            box(x-1.34+.44*j,5.16,z,.26,.12,1.84,teak)
    for x in [-19.45,-18.45]:
        for z in (-2.41,2.41):
            tube((x,7.04,z),(x,8.22,z),.446,'945125',7,caps=True)
            for y in (7.21,7.96):
                tube((x,y,z),(x,y+.10,z),.47,black,7)
    for s in (-1,1):
        boat=[(x,5.5+.05*abs(x-1),s*z) for x,z in [(-2,.18),(-1.35,.8),(.2,1.06),(2.1,1.05),(3.1,.75),(4.1,.05)]]
        for a,b in zip(boat,boat[1:]):
            patch([a,b,(b[0],4.49,0),(a[0],4.49,0)],oak,both=True)
            tube(a,b,.079,'e2ad65',4)
    for x in (-1,.4,1.8,3):
        box(x,5.37,0,.3,.11,1.47,teak)

def square(x,bottom,top,width,head_width,slope,columns,rows):
    # Wind catches the foot ahead of the mast. A slight camber between seams catches the light.
    def point(f,v):
        z=f*(width*(1-v)+head_width*v)
        y=bottom+(top-bottom)*v+.49*f*f*(1-v)
        belly=(1-.81*f*f)*sin(pi*v)*width*.255
        return x-y*.028+.35+(1-v)*(width*.207)+belly+slope*z,y,z
    head=[point(s,1) for s in (-1.09,1.09)]
    tube(*head,.148,tar,6,.138,True)
    grid=[[point(i*2/columns-1,j/rows) for i in range(columns+1)] for j in range(rows+1)]
    for j in range(rows):
        for i in range(columns):
            light=(.87+.108*sin(pi*(j+.55)/rows))*(1-.025*(i%2))*(1-.05*(abs(2*(i+.5)/columns-1))**2)
            cell=[grid[j][i],grid[j+1][i],grid[j+1][i+1],grid[j][i+1]]
            patch(cell,'fff0cd',both=True,light=light)
    for i in range(columns):
        tube(grid[0][i],grid[0][i+1],.047,'ac8755')
    for s,k in [(-1,0),(1,-1)]:
        for j in range(rows):
            tube(grid[j][k],grid[j+1][k],.044,'c9a675')
        # Braces and sheets run to the deck and bear the lower corners of the courses.
        tube(head[k],(x-4.1,5.08,s*4.77),.036,rope)
        tube(grid[0][k],(x-1.6,4.87,s*4.88),.045,rope)
    return head


def jib(a,b,c,fullness,n=6):
    def point(i,j):
        u,v=i/n,j/n
        p=add(a,add(scale(sub(b,a),u),scale(sub(c,a),v)))
        return add(p,(0,.07,fullness*(1.9*(u+v)*(1-u-v)+2.4*u*v)))
    for i in range(n):
        for j in range(n-i):
            p,q,r=point(i,j),point(i+1,j),point(i,j+1)
            light=.91+.079*sin(pi*(i+.5)/n)-.027*(j%2)
            patch([p,q,r],'f8dfaf',both=True,light=light)
            if i+j<n-1:
                patch([r,q,point(i+1,j+1)],'f8dfaf',both=True,light=light)
        tube(point(i,0),point(i+1,0),.052,yarn)


def pennant(x,y,length):
    def p(i,v):
        t=i/6
        return x-length*t,y-.35*sin(4*t)-v*(1.32-.97*t),.41*sin(7*t)
    for i in range(6):
        patch([p(i,0),p(i+1,0),p(i+1,1),p(i,1)],'b73421' if i!=1 else 'e6ad41',both=True)


def mast(x,h,crow,y0):
    def p(y):
        return x-y*.028,y,0
    tube(p(y0),p(crow),.39,oak,8,.27)
    tube(p(crow),p(h),.222,'a56836',7,.108,True)
    for y in (y0+.38,crow-.65,crow+.30,h-1.42):
        r=.41 if y<crow else .235
        tube(p(y),p(y+.21),r,tar,7)
    tube(p(crow-.53),p(crow),.52,tar,10,1.18,True)
    tube(p(crow),p(crow+.155),1.2,trim,10,caps=True)
    for s in (-1,1):
        # The outboard chainwales carry the shrouds. Ratlines narrow toward the tops.
        z=s*(4.05 if y0>6 else 5.13)
        a,b=(x-3.63,y0+.20,z),(x+.34,y0+.20,z)
        top=add(p(crow),(0,0,s*.86))
        tube(a,b,.136,tar,5)
        for k in range(4):
            q=lerp(a,b,k/3)
            tube(q,top,.061,rope)
            tube(q,add(q,(0,.31,0)),.119,black,4)
        for k in range(1,12):
            t=.066*k
            tube(lerp(a,top,t),lerp(b,top,t),.033,yarn)
        tube(top,p(h-1.8),.048,rope)
        tube(a,p(h-2.8),.042,tar)
    pennant(*p(h)[:2],3.7 if x>0 else 5.2)


def rig():
    tube((11.3,5.37,0),(24.4,10.12,0),.40,oak,8,.132,True)
    tube((16.43,3.54,0),(23.95,9.94,0),.078,tar)
    for s in (-1,1):
        tube((12.12,5.17,s*3.48),(24.2,10.01,0),.053,rope)
    for x,h,crow,y0,w,slope in [(-5.3,30,18.6,4.42,9.52,.34),(7.7,26.35,16.9,4.7,8.05,.315)]:
        mast(x,h,crow,y0)
        fore=x>0
        h1,h2,h3=(16.26,21.32,24.52) if fore else (17.95,24.73,28.22)
        for bottom,top,foot,head,cols,rows in [
                (8.4,h1,w,w*.84,12,6),(h1+1.02,h2,w*.765,w*.58,10,5),
                (h2+.74,h3,w*.52,w*.36,8,3)]:
            square(x,bottom,top,foot,head,slope,cols,rows)
    mast(-16.8,20.22,14.4,7.04)
    # Aft lateen sail and a small crossjack.
    a,b,c=(-22.36,17.42,-.33),(-21.61,8.72,.38),(-13.08,9.41,.84)
    tube(a,c,.146,teak,6,.086,True)
    tube(b,c,.109,tar,5)
    tube(a,(-17.35,19.65,0),.053,rope)
    jib(a,b,c,2.38)
    square(-16.8,15.02,18.6,4.66,3.6,.33,6,3)
    # Standing rigging and twin headsails.
    for a,b in [((-17.35,19.6,0),(-5.79,18.46,0)),((-6.1,29,0),(7.12,24.86,0)),
                ((-5.8,18.43,0),(7.49,6.14,0)),((7.03,25.9,0),(24.27,10.13,0)),
                ((7.24,21,0),(19.99,8.61,0)),((-17.25,18.73,0),(-22.8,7.45,0))]:
        tube(a,b,.054,rope)
    jib((8.4,23.91,0),(14.6,10.67,1.22),(23.65,10.39,0),2.52,7)
    jib((8.65,19.42,-.15),(11.3,7.42,.25),(18.85,8.73,-.08),2.27,6)


def build():
    faces.clear()
    hull()
    rig()
    # Match the simulation model's bounding box exactly so changing detail never moves the ship.
    bounds=[(min(a),max(a)) for a in zip(*(p for f in faces for p in f[:3]))]
    def normalize(v):
        return tuple(round(lo+(hi-lo)*(p-a)/(b-a),4)
                     for p,(a,b),(lo,hi) in zip(v,bounds,[(-24,24),(0,29.9714),(-10.3587,10.3587)]))
    vertices={}
    indices=[]
    for a,b,c,color in faces:
        a,b,c=map(normalize,(a,b,c))
        normal=unit(cross(sub(b,a),sub(c,a)))
        normal=tuple(round(k,5) for k in normal)
        for pos in (a,b,c):
            key=pos,normal,color
            indices.append(vertices.setdefault(key,len(vertices)))
    xyz,normals,colors=([x for k in vertices for x in k[i]] for i in range(3))
    model=dict(name="Square-rigged merchantman",role="ship",period="sail",weight=1,
               length_m=48,triangles=len(faces),positions=xyz,normals=normals,colors=colors,indices=indices)
    text=json.dumps(model,allow_nan=False,separators=(',',':'))+'\n'
    print(f"{len(faces)} triangles, {len(vertices)} vertices, {len(text)} bytes")
    if len(faces)>9000 or len(text)>1_800_000:
        raise ValueError("Close mesh exceeds budget")
    OUT.parent.mkdir(exist_ok=True)
    OUT.write_bytes(text.encode('ascii'))


if __name__=="__main__":
    build()
