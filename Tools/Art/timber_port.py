"""Rebuild the original timber harbour for Deal or Force. Axes are shore, inland, up."""
import json
from pathlib import Path

palette = {
    'dock':[.27,.25,.21], 'edge':[.42,.39,.33], 'slate':[.091,.139,.161],
    'verdigris':[.098,.267,.233], 'frame':[.11,.055,.032], 'timber':[.258,.13,.062],
    'honey':[.425,.239,.11], 'tar':[.047,.042,.041], 'hay':[.76,.52,.225],
    'linen':[.77,.625,.405], 'lime':[.72,.655,.52], 'glass':[.039,.092,.11],
    'brick':[.455,.132,.059], 'clay':[.61,.192,.075], 'ridge':[.77,.31,.123],
    'rope':[.61,.45,.24], 'copper':[.89,.57,.181], 'flag':[.78,.036,.012],
    'shadow':[.108,.095,.071], 'barrel':[.41,.2,.08], 'brass':[.83,.56,.218]
}
parts=[]
def add(kind,paint,*coords):
    parts.append([kind,paint]+[round(value,5) for value in coords])

def box(p,*v): add("box",p,*v)
def roof(p,*v): add("roof",p,*v)
def beam(p,start,end,w): add("beam",p,*start,*end,0,w)
def post(p,x,y,z,w,h): box(p,x,y,z,w,w,h)

# Rough stone apron, strip of cobbles, wood coping and two independently piled jetties.
box("shadow",0,.05,.002,1.14,.636,.013)
box("dock",0,.04,.013,1.11,.61,.038)
for k in range(18):
    x=-.526 + k*.062
    box("edge" if k%4 else "dock",x,-.248,.014,.059,.055,.049)
for x,length in [(-.33,.54),(.315,.43)]:
    for side in (-1,1):
        xx=x+side*.05
        box("tar",xx,-.24-length*.5,.014,.023,length,.032)
        for t in (0,.5,1):
            post("frame",xx,-.24-t*length,0,.026,.097)
            post("honey",xx,-.24-t*length,.097,.023,.004)
    for k in range(15):
        box(["timber","honey","timber","honey","timber"][k%5],x,-.24-length*(k+.5)/15,.046,.128,length/16,.017)

def warehouse(x,y,w,d,h,levels,tiles):
    box("shadow",x+.016,y+.014,.051,w+.062,d+.056,.009)
    box("frame",x,y,.06,w+.009,d+.004,.041)
    box("lime",x,y,.1,w,d,h-.04)
    eaves=h+.06
    roof(tiles,x,y,eaves,w+.046,d+.054,.133)
    # A ridged roof, seams, dormers and one clay chimney.
    box("ridge",x,y,eaves+.128,w+.058,.023,.021)
    for side in (-1,1):
        yy=y+side*(d+.008)*.5
        box("frame",x,yy,eaves-.014,w+.023,.013,.024)
        for row in range(levels):
            z=.10+row*(h-.04)/levels
            box("timber",x,yy,z,w,.012,.014)
            for k in (-1,0,1):
                xx=x+k*w*.28
                box("frame",xx,yy,z+.022,.057,.013,.049)
                box("glass",xx,yy+side*.005,z+.026,.039,.014,.036)
            for i in range(4):
                xx=x+(i/3-.5)*w
                post("frame",xx,yy,z,.014,(h-.04)/levels)
        # Gable ends and halftimber framing on the two side walls.
        xx=x+side*(w+.006)*.5
        box("frame",xx,y,.099,.009,.061,h-.046)
        beam("honey",(xx,y-d*.5,.103),(xx,y-.023,eaves-.02),.013)
        beam("honey",(xx,y+d*.5,.103),(xx,y+.023,eaves-.02),.013)
        for k in (-1,1):
            roof("slate",x+k*w*.245,y+side*.08,eaves+.069,.058,.065,.037)
            box("timber",x+k*w*.245,y+side*.08,eaves+.038,.054,.052,.033)
    for i in range(1,6):
        xx=x+w*(i/6-.5)
        for side in (-1,1):
            beam("brick",(xx,y,eaves+.132),(xx,y+side*(d*.5+.026),eaves+.002),.006)
    post("brick",x+w*.31,y-.018,eaves+.07,.041,.127)
    post("edge",x+w*.31,y-.018,eaves+.196,.053,.013)

warehouse(-.323,.107,.345,.281,.249,2,"clay")
warehouse(.319,.132,.325,.247,.155,1,"brick")

# Timber lifting house and the covered hoist. Roof flanks use paired sloping boards.
box("shadow",0,-.045,.051,.286,.375,.009)
box("brick",0,-.04,.06,.221,.28,.19)
box("timber",0,-.038,.246,.235,.293,.212)
for side in [-1,1]:
    for k in range(6):
        post("frame",side*.117,-.177+k*.055,.23,.016,.234)
    for z in (.234,.339,.435):
        box("frame",side*.118,-.038,z,.016,.297,.018)
    for k in (-1,1):
        beam("honey",(side*.127,-.028,.24),(side*.127,-.028+k*.129,.338),.016)
        box("glass",side*.119,-.038+k*.071,.375,.014,.046,.037)
    for k in (-1,1):
        post("frame",k*.102,-.038+side*.144,.06,.022,.394)
roof("slate",0,-.04,.456,.291,.336,.19)
box("verdigris",0,-.04,.641,.312,.023,.019)
for i in range(5):
    for side in (-1,1):
        xx=-.123+.061*i
        beam("verdigris",(xx,-.04,.647),(xx,-.04+side*.164,.46),.008)
box("frame",0,-.284,.298,.148,.269,.121)
for side in (-1,1):
    beam("honey",(side*.066,-.166,.152),(side*.066,-.38,.301),.024)
    box("honey",side*.059,-.293,.335,.017,.293,.022)
roof("brick",0,-.284,.416,.182,.306,.088)
post("tar",0,-.397,.127,.013,.183)
box("rope",0,-.397,.12,.064,.03,.021)
post("timber",.072,-.04,.63,.009,.143)
box("flag",.135,-.04,.714,.121,.011,.054)
post("brass",.072,-.04,.771,.016,.018)

for k in range(9):
    x=-.493+k*.123
    post("tar",x,-.227,.061,.022,.029)
    post("honey",x,-.227,.09,.028,.007)
for k in range(9):
    x=-.475+k*.116
    for j in range(2):
        box("edge",x+j*.025,.305+j*.029,.051,.10,.024,.004)
for x,y in [(-.445,-.138),(.421,-.135),(.344,-.135),(-.39,-.138)]:
    post("barrel",x,y,.051,.051,.059)
    post("rope",x,y,.109,.052,.006)
for i in range(9):
    x= -.335 if i<5 else .315
    y= -.334-(i%5)*.084
    box(["rope","hay","barrel"][i%3],x,y,.064,.071,.071,.076,.01+i*.098)

tris=sum(6 if p[0]=="roof" else 12 for p in parts)
assert tris<=5000 and len(parts)<=410
target=Path(__file__).resolve().parents[2]/"game/gfx/models/harbor_detail/10_sail.json"
target.parent.mkdir(exist_ok=True)
target.write_bytes(('{'+'\n  "period": "sail",\n  "palette": '+json.dumps(palette)+',\n  "parts": [\n    '+',\n    '.join(map(json.dumps,parts))+'\n  ]\n}\n').encode())
print(target,len(parts),tris)
