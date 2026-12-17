"""Original brick wharf and hydraulic dock crane for the 1854 close view.
Run with Python 3.10+. X follows the quay, -Y faces the water, Z points up.
"""
from pathlib import Path
import json

TARGET = Path(__file__).resolve().parents[2] / "game/gfx/models/harbor_detail/20_steam.json"
palette = {
    'paving':'756958', 'cobble':'90806a', 'coping':'b29874', 'granite':'514d42',
    'shade':'372e26', 'shadow':'211d19', 'oak':'764020', 'tar':'371e13',
    'larch':'aa6830', 'dry':'c88747', 'brick':'9e391c', 'arch':'d56632',
    'oxide':'76240f', 'lime':'f3cf83', 'mortar':'d79454', 'soot':'130f0a',
    'slate':'233747', 'lead':'3b5365', 'zinc':'769098', 'glass':'122630',
    'reflect':'44849a', 'iron':'121d22', 'rail':'696c67', 'brass':'db861e',
    'ochre':'bd5313', 'lit':'ffb635', 'green':'17413a', 'canvas':'d2ac61'
}
parts = []


def part(form, paint, *values):
    parts.append([form,paint,*[round(x,5) for x in values]])


def box(paint,x,y,z,w,d,h,load=0):
    part("box",paint,x,y,z,w,d,h,load)


def beam(paint,a,b,width,load=0):
    part("beam",paint,*a,*b,load,width)


def cylinder(paint,x,y,z,r,h):
    part("cylinder",paint,x,y,z,r*2,r*2,h,0)


def quay():
    box('granite',0,-.061,.001,1.17,.642,.061)
    box('paving',0,-.06,.062,1.16,.63,.008)
    for i in range(13):
        x=-.54+.09*i
        box('coping' if i%3 else 'cobble',x,-.367,.059,.088,.038,.019)
        if i%2==0:
            box('tar',x,-.387,.01,.024,.021,.082)
            box('iron',x,-.387,.092,.032,.026,.008)
    # Mooring bollards and recessed footing shadows.
    for x in (-.545,-.222,-.025,.39,.53):
        box('shade',x+.01,-.323,.070,.055,.029,.003)
        box('iron',x,-.329,.072,.022,.021,.031)
        box('rail',x,-.329,.103,.041,.025,.009)
    # Rails on timber sleepers. Both tracks run clear of the crane.
    for j in range(18):
        box('tar',-.551+.065*j,-.092,.070,.017,.106,.007)
    for y in (-.124,-.060):
        box('rail',0,y,.077,1.16,.009,.009)
    # Timber jetty on two rows of piles, a seaward ladder, cap rails and planking.
    box('tar',-.385,-.555,.034,.195,.402,.022)
    for i in range(17):
        box(['dry','larch','oak','larch'][i%4],-.385,-.403-.021*i,.056,.203,.0199,.016)
    for x in (-.47,-.30):
        box('oak',x,-.563,.072,.014,.355,.009)
        for y in (-.408,-.565,-.738):
            box('tar',x,y,.004,.027,.028,.093)
            box('coping',x,y,.097,.022,.024,.004)
    for y in (-.575,-.628):
        box('iron',-.497,y,.008,.009,.009,.097)
    for i in range(4):
        box('rail',-.497,-.601,.031+.021*i,.009,.06,.006)


def warehouse(x,y,w,d,h,brick):
    base=.07
    eave=base+h
    front=y-d/2
    west=x-w/2
    pitch=.105 if brick else .079
    body='brick' if brick else 'mortar'
    cap='lead' if brick else 'slate'
    stone='mortar' if brick else 'lime'
    box('shade',x+.011,y+.002,.070,w+.069,d+.037,.003)
    box(body,x,y,base,w,d,h)
    box('oxide' if brick else 'oak',x,y,base,w+.008,d+.009,.019)
    box(stone,x,y,eave-.012,w+.016,d+.014,.013)
    box('tar',x,y,eave,w+.038,d+.035,.009)
    part('roof',cap,x,y,eave+.009,w+.038,d+.035,pitch,0)
    # Masonry gable, lintel and shuttered loading door on the short west face.
    part('roof',body,x,y,eave+.009,w+.04,d+.009,pitch-.011,0)
    box('shadow',west-.005,y,base+.006,.018,.112,.129)
    for sign in (-1,1):
        box('oak',west-.017,y+.0245*sign,.081,.013,.046,.112)
        beam('dry',(west-.025,y,.09),(west-.025,y+.043*sign,.185),.007)
        box(stone,west-.008,y+.061*sign,.076,.022,.014,.132)
        beam('zinc',(west-.021,y,eave+pitch+.012),(west-.021,y+sign*(d/2+.018),eave+.008),.009)
        box('arch' if brick else 'brick',west-.007,y+sign*(d/2-.012),base,.015,.022,h-.013)
    box(stone,west-.014,y,.204,.026,.134,.016)
    box('glass',west-.022,y,eave+.019,.006,.056,.031)
    for sign in (-1,1):
        box('reflect',west-.026,y+.014*sign,eave+.033,.004,.021,.011)
    # Slates, raised seams and glazed continuous roof lantern.
    for i in range(8):
        px=west+.015+i*(w-.03)/7
        for sign in (-1,1):
            beam('slate' if brick else 'lead',(px,y,eave+pitch+.009),(px,y+sign*(d/2+.017),eave+.009),.0044)
    box('zinc',x,y,eave+pitch+.007,w+.045,.012,.008)
    length=.145 if brick else .271
    cx=x+.084 if brick else x
    box('glass',cx,y,eave+pitch-.019,length,.076,.053)
    for i in range(5):
        box('zinc',cx+length*(i/4-.5),y,eave+pitch-.018,.008,.079,.053)
    part('roof','slate',cx,y,eave+pitch+.034,length+.031,.098,.027,0)

    span=w/5
    for i in range(6):
        px=west+i*span
        box('arch' if brick else 'brick',px,front,.089,.015,.033,h-.034)
    for k in range(5):
        px=west+(k+.5)*span
        if k==2:
            box('tar',px,front-.009,.076,.07,.017,.101)
            box('oak',px,front-.018,.077,.055,.006,.094)
            beam('dry',(px-.025,front-.024,.083),(px+.025,front-.024,.163),.006)
        for row in range(2 if brick else 1):
            if k==2 and row==0:
                continue
            z=(.109+row*.085) if brick else .131
            box('glass',px,front-.005,z,.052,.016,.055)
            box('reflect',px,front-.014,z+.028,.043,.004,.023)
            box('iron',px,front-.018,z,.005,.004,.055)
            box(stone,px,front-.009,z-.007,.061,.023,.007)
            box(stone,px,front-.008,z+.055,.057,.020,.008)
    if brick:
        box('oxide',x,front-.005,.181,w,.026,.008)


def chimney():
    x,y=-.349,.135
    for z,r,h,col in [(.305,.050,.105,'oxide'),(.409,.045,.121,'brick'),
                      (.53,.041,.145,'brick'),(.669,.045,.016,'oxide'),
                      (.685,.051,.023,'arch'),(.708,.038,.002,'soot')]:
        cylinder(col,x,y,z,r,h)
    for z in (.455,.531,.632):
        cylinder('iron',x,y,z,.046 if z<.53 else .042,.008)


def crane():
    x=.217
    y=-.232
    box('shade',x+.026,y+.017,.07,.232,.188,.003)
    box('granite',x,y,.072,.174,.149,.034)
    box('iron',x,y,.106,.16,.132,.025)
    cylinder('green',x,y,.131,.062,.157)
    cylinder('brass',x,y,.271,.075,.025)
    # Four raking gussets on a cast pedestal.
    for s in (-1,1):
        for t in (-1,1):
            beam('iron',(x+.071*s,y+.06*t,.117),(x+.037*s,y+.032*t,.247),.013)
    box('iron',x,-.189,.296,.171,.226,.025)
    box('green',x,-.128,.321,.150,.104,.09)
    box('brass',x,-.128,.404,.164,.112,.012)
    box('iron',x,-.122,.416,.139,.086,.036)
    for i in range(4):
        box('rail',x,-.151+.019*i,.451,.114,.008,.005)
    # Two tapered lattice cheeks, their stays and an overhead sheave.
    def chord(t,s,top):
        return x+s*(.061-.038*t), -.236-.354*t, .322+.244*t+(.073-.046*t)*top
    for s in (-1,1):
        for edge in (0,1):
            beam('brass' if edge else 'ochre',chord(0,s,edge),chord(1,s,edge),.016)
        for i in range(8):
            beam('iron',chord(i/8,s,i%2),chord((i+1)/8,s,1-i%2),.009)
        post=(x+s*.049,-.179,.588)
        beam('green',chord(0,s,0),post,.019)
        beam('green',(x+s*.05,-.095,.395),post,.015)
        beam('iron',post,chord(.93,s,1),.006)
        beam('rail',post,(x+s*.046,-.104,.44),.005)
        box('brass',x+.077*s,-.136,.349,.009,.066,.013)
    for i in range(5):
        beam('iron',chord(i/4,-1,0),chord(i/4,1,0),.009)
    box('brass',x,-.179,.58,.128,.03,.021)
    box('iron',x,-.584,.559,.067,.039,.037)
    # Chain block and crook are visible even when the berth has no cargo.
    for s in (-1,1):
        beam('tar',(x+s*.012,-.586,.564),(x+s*.012,-.586,.307),.005)
    box('brass',x,-.586,.282,.041,.03,.037)
    for a,b in [((0,.286),(0,.255)),((0,.255),(.014,.238)),((.014,.238),(-.012,.233)),((-.012,.233),(-.022,.249))]:
        beam('iron',(x,-.586+a[0],a[1]),(x,-.586+b[0],b[1]),.009)


def cargo():
    for i,(x,y,z,load) in enumerate([(-.18,-.204,.07,.015),(-.363,-.195,.07,.25),
                                     (-.385,-.456,.072,.47),(-.385,-.66,.072,.74),
                                     (.438,-.215,.07,.56),(.048,-.24,.07,.85)]):
        col=['larch','oak','canvas'][i%3]
        box('shadow',x+.009,y+.009,z,.137,.105,.005,load)
        box(col,x,y,z+.004,.115,.096,.073,load)
        for s in (-1,1):
            box('tar',x+.036*s,y,z+.005,.008,.099,.075,load)
        beam('dry',(x-.055,y-.049,z+.014),(x+.055,y-.049,z+.070),.008,load)


def build():
    parts.clear()
    quay()
    warehouse(-.26,.114,.44,.227,.21,True)
    warehouse(.255,.115,.46,.216,.18,False)
    chimney()
    crane()
    cargo()
    colors={k:[round(int(h[i:i+2],16)/255,4) for i in [0,2,4]] for k,h in palette.items()}
    text=['{','  "period": "steam",','  "palette": {']
    text.append(',\n'.join('    '+json.dumps(k)+': '+json.dumps(v) for k,v in colors.items() if any(p[1]==k for p in parts)))
    text+=['  },','  "parts": [',',\n'.join('    '+json.dumps(p) for p in parts),'  ]','}']
    triangles=sum({'cylinder':48,'box':12,'roof':6,'beam':12}[p[0]] for p in parts)
    print(f"{len(parts)} parts, {triangles} triangles")
    if len(parts)>410 or triangles>5000:
        raise ValueError("Exceeded harbor detail budget")
    TARGET.parent.mkdir(exist_ok=True)
    TARGET.write_bytes(('\n'.join(text)+'\n').encode('ascii'))


if __name__=="__main__":
    build()
