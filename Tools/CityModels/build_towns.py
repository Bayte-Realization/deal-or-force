#!/usr/bin/env python3
"""Build Deal or Force's three ordinary town miniatures. No art files or dependencies.

The same curving market street and two gable ends survive all three periods.
Coordinates below are thousandths of a local map unit. Faces in the files use
a right-handed Z-up space and CCW winding. Ground contact is open underneath.
Run this script from any directory. --check compares without replacing files.
"""
from pathlib import Path
import argparse
import json
import math

DEST = Path(__file__).resolve().parents[2] / "game/gfx/models/districts"
COLOURS = {
    "lime": "#d8bb92", "chalk": "#ebd4ab", "oat": "#c4a27c",
    "sand": "#b79776", "clay": "#ad5537", "tile": "#c7734a",
    "kiln": "#8f4331", "brick": "#a65a42", "mortar": "#ce966b",
    "slate": "#394b52", "lead": "#52636a", "tin": "#829193",
    "copper": "#427672", "verdigris": "#69958b", "brass": "#d4a04e",
    "oak": "#795039", "timber": "#4c3529", "recess": "#282d30",
    "glass": "#507383", "sky": "#87a2a7", "night": "#304d59",
    "paving": "#b4a590", "curb": "#d3c4a9", "yard": "#8c806c",
    "shade": "#514c40", "cedar": "#39523b", "leaf": "#678154",
    "moss": "#83935b", "lawn": "#71845c", "linen": "#e6c691",
}
UP = (0, 0, 1)
SOUTH = (0, -1, 0)
WEST = (-1, 0, 0)
EAST = (1, 0, 0)
NORTH = (0, 1, 0)


def normal(a, b, c):
    u = [j - i for i, j in zip(a, b)]
    v = [j - i for i, j in zip(a, c)]
    return (u[1]*v[2] - u[2]*v[1], u[2]*v[0] - u[0]*v[2], u[0]*v[1] - u[1]*v[0])


def dot(a, b):
    return sum(i*j for i, j in zip(a, b))


class Mesh:
    def __init__(self, detailed, palette):
        self.detail = detailed
        self.palette = palette
        self.points = {}
        self.faces = []
        self.seen = set()

    def triangle(self, a, b, c, material, outward):
        if dot(normal(a, b, c), outward) < 0:
            b, c = c, b
        n = normal(a, b, c)
        assert dot(n, outward) > 1e-10 and dot(n, n) >= 1e-18, (a, b, c, material)
        indices = tuple(self.points.setdefault(p, len(self.points)) for p in (a, b, c))
        key = tuple(sorted(indices))
        assert key not in self.seen, (key, material)
        self.seen.add(key)
        pigment = self.palette.setdefault(COLOURS[material], len(self.palette))
        self.faces.append((*indices, pigment))

    def export(self):
        points = list(self.points)
        assert all(abs(x) <= .46 and abs(y) <= .46 and 0 <= z <= .64 for x, y, z in points)
        assert min(z for x, y, z in points) == 0
        assert 0 < len(self.faces) <= (1100 if self.detail else 145), len(self.faces)
        return {"points": points, "faces": self.faces}


class Frame:
    def __init__(self, mesh, x=0, y=0, angle=0):
        self.mesh = mesh
        self.x, self.y = x, y
        self.c, self.s = math.cos(math.radians(angle)), math.sin(math.radians(angle))

    def rotate(self, x, y, z):
        return self.c*x - self.s*y, self.s*x + self.c*y, z

    def point(self, p):
        x, y, z = self.rotate(*p)
        return round((x+self.x)/1000, 6), round((y+self.y)/1000, 6), round(z/1000, 6)

    def face(self, colour, outward, *points):
        for i in range(1, len(points)-1):
            self.mesh.triangle(self.point(points[0]), self.point(points[i]), self.point(points[i+1]),
                               colour, self.rotate(*outward))

    def join(self, lower, upper, colour):
        for i, a in enumerate(lower):
            j = (i+1) % len(lower)
            b = lower[j]
            tint = colour if isinstance(colour, str) else colour[i % len(colour)]
            self.face(tint, (b[1]-a[1], a[0]-b[0], 0), a, b, upper[j], upper[i])

    def box(self, x, y, z, w, d, h, sides, cap=None, flare=0):
        bottom = rect(x, y, w, d, z)
        top = rect(x, y, w+2*flare, d+2*flare, z+h)
        self.join(bottom, top, sides)
        if cap:
            self.face(cap, UP, *top)

    def paving(self, x, y, w, d, z, tone):
        self.face(tone, UP, *rect(x, y, w, d, z))

    def inset(self, side, offset, u, z, w, h, colour, arch=False):
        # A facade strip or opening on any of the four elevations.
        def wall(s, height):
            return side[0]*offset-side[1]*s, side[1]*offset+side[0]*s, height
        a, b = u-w/2, u+w/2
        if arch:
            self.face(colour, side, wall(a, z), wall(b, z), wall(b, z+h-w*.32),
                      wall(u, z+h), wall(a, z+h-w*.32))
        else:
            self.face(colour, side, wall(a, z), wall(b, z), wall(b, z+h), wall(a, z+h))

    def roof(self, x, y, z, w, d, rise, pigment, end, hip=0):
        a, b, c, e = rect(x, y, w, d, z)
        l = (x-w/2+hip, y, z+rise)
        r = (x+w/2-hip, y, z+rise)
        self.face(pigment, UP, a, b, r, l)
        self.face(pigment, UP, c, e, l, r)
        self.face(end, EAST, b, c, r)
        self.face(end, WEST, e, a, l)

    def pyramid(self, ring, peak, colour):
        for i, a in enumerate(ring):
            tint = colour if isinstance(colour, str) else colour[i % len(colour)]
            self.face(tint, UP, a, ring[(i+1) % len(ring)], peak)


def rect(x, y, w, d, z):
    return [(x+sx*w/2, y+sy*d/2, z) for sx, sy in [(-1,-1), (1,-1), (1,1), (-1,1)]]


def ring(x, y, z, radius, sides=8):
    return [(x+radius*math.cos(2*math.pi*i/sides), y+radius*math.sin(2*math.pi*i/sides), z)
            for i in range(sides)]


def streets(m):
    frame = Frame(m)
    # A worn S and its narrower branch. No shared base tile.
    path = [(-43,-447), (-15,-237), (42,-62), (29,42), (-27,199), (-13,311), (24,445)]
    for (x,y), (u,v) in zip(path, path[1:]):
        def strip(a, b, col):
            frame.face(col, UP, (x+a,y,2), (x+b,y,2), (u+b,v,2), (u+a,v,2))
        strip(-36,36,"paving")
        if m.detail:
            strip(-47,-36,"curb")
            strip(36,47,"curb")
    if m.detail:
        for x, y, u, v in [(-437,-26,-4,4), (74,4,436,-9)]:
            frame.face("yard", UP, (x,y-24,1.5), (u,v-24,1.5), (u,v+24,1.5), (x,y+24,1.5))
        for x, y in [(-205,5), (246,-2)]:
            frame.paving(x, y, 190, 5, 1.8, "sand")


def tree(m, x, y, r, height):
    f = Frame(m, x, y, 17)
    if not m.detail:
        f.pyramid(ring(0,0,9,r,4), (0,0,height), ("leaf","cedar"))
        return
    f.paving(5, -4, r*1.35, r*1.5, 1.3, "shade")
    f.box(0, 0, 0, 11, 11, height*.48, "oak")
    belt = ring(0,0,height*.55,r,5)
    shoulder = ring(-3,1,height*.80,r*.73,5)
    f.join(belt, shoulder, ("leaf","cedar","leaf","leaf","cedar"))
    f.pyramid(shoulder, (-5,2,height), ("moss","leaf","moss"))
    for i, p in enumerate(belt):
        f.face("cedar", (0,0,-1), p, belt[(i+1)%5], (0,0,height*.27))


def house(m, x, y, w, d, eaves, rise, wall, roof, angle=0, style="market", chimney_stack=True):
    f = Frame(m, x, y, angle)
    row = style == "stone"
    f.box(0,0,0,w,d,eaves,wall)
    hip = d*.29 if row else 0
    f.roof(0,0,eaves,w,d,rise,roof,roof if hip else wall,hip)
    if not m.detail:
        return
    f.paving(5,-6,w+24,d+22,1,"shade")
    f.box(0,0,eaves-8,w+7,d+7,9,"timber" if not row else "lime","slate")
    f.box(0,0,eaves+rise-4,w-2*hip+4,10,8,"slate" if row else "kiln",roof)
    # Chimney starts inside the roof. Stack is placed away from the raised ridge.
    if chimney_stack:
        f.box(.25*w, .15*d, eaves+.44*rise, 22,19, .56*rise+21,"brick","recess")
    if not row:
        # Gable lintel, loft vent and a narrow timber post down the centre.
        for side in [WEST,EAST]:
            f.inset(side, w/2+1, 0, eaves+7, 9, rise*.65, "oak")
            f.inset(side, w/2+2, 0, eaves+13, 23, 18, "timber")
    for side in [SOUTH,NORTH]:
        f.inset(side, d/2+1, 0, 4, w, 14, "sand" if row else "timber")
        f.inset(side, d/2+1, 0, eaves*.52, w, 7, "chalk" if row else "oak")
        for i in range(4):
            u = (i-1.5)*w/4
            f.inset(side, d/2+2, u, 12, 21 if row else 30, eaves*.36, "recess", not row)
            f.inset(side, d/2+2, u, eaves*.65, 18, eaves*.21, "night" if i!=1 else "oak")
    for side in [WEST,EAST]:
        for i in (-1,1):
            f.inset(side,w/2+1,i*d*.22, eaves*.62,18,24,"recess")
        f.inset(side,w/2+1,0,4,30,eaves*.40,"timber",True)
    if row:
        for u in (-w*.19,w*.19):
            a = (u-20,-d*.39,eaves+rise*.22)
            b = (u+20,a[1],a[2])
            c = (u, a[1], eaves+rise*.77)
            p = (u,-d*.07,eaves+rise*.77)
            f.face("chalk",SOUTH,a,b,c)
            f.face("slate",UP,a,c,p)
            f.face("slate",UP,b,c,p)
    elif style == "stall":
        # Lean-to over the stall. The alternating cut panels are separate material faces.
        for i in range(4):
            a = -d*.40+i*d*.2
            b = a+d*.2
            f.face("linen" if i%2 else "clay", UP,
                   (-w/2-29,a,47), (-w/2,a,68), (-w/2,b,68), (-w/2-29,b,47))
        for sign in (-1,1):
            f.box(-w/2-27, sign*d*.36, 0, 6, 6, 48, "oak")


def old_shops(m):
    house(m,253,-116,244,115,116,76,"lime","clay",-4,"stall",False)
    house(m,221,-270,264,124,101,83,"chalk","tile",-4,"stall")


def watchtower(m):
    # The upper storey projects beyond the four braced posts.
    f = Frame(m,-154,126,-6)
    f.box(0,0,0,100,100,238,"oak")
    f.box(0,0,238,128,128,66,"timber")
    f.pyramid(rect(0,0,152,152,304),(0,0,424),("copper","slate","copper","lead"))
    if not m.detail:
        return
    f.paving(5,-6,139,139,1,"shade")
    f.box(0,0,0,116,116,55,"sand","lime")
    f.box(0,0,200,101,101,38,"timber",flare=15)
    f.box(0,0,232,140,140,11,"oak","tile")
    f.box(0,0,296,151,151,10,"timber","oak")
    for side in [SOUTH,EAST,NORTH,WEST]:
        f.inset(side,65,0,251,103,34,"recess")
        for u in (-21,21):
            f.inset(side,66,u,251,7,34,"oak")
        f.inset(side,53,0,146,101,8,"timber")
        f.inset(side,51,0,158,17,28,"recess")
        for u in (-42,42):
            f.inset(side,51,u,55,9,147,"timber")
        # A diagonal brace rises from the sill to the rail on each frontage.
        def brace(u, z):
            return side[0]*52-side[1]*u, side[1]*52+side[0]*u, z
        f.face("timber",side,brace(-42,60),brace(-30,60),brace(42,148),brace(30,148))
    f.box(0,0,411,11,11,24,"brass","brass")


def sail(m):
    old_shops(m)
    house(m,-243,322,257,107,117,78,"oat","tile",7,chimney_stack=False)
    house(m,-335,126,133,109,91,78,"chalk","slate",95,chimney_stack=False)
    house(m,-223,-146,281,115,126,82,"chalk","clay",5)
    house(m,-253,-319,216,125,94,83,"oat","lead",-9)
    house(m,187,239,293,142,143,98,"lime","slate",-81)
    watchtower(m)
    tree(m,355,253,59,153)
    tree(m,334,106,47,114)
    tree(m,-122,242,31,106)


def sawmill(m, small=False):
    # Brick bays with north-facing roof lights. Each roof tooth is a solid
    # triangular prism formed against the top of the continuous workshop wall.
    f = Frame(m,-231,322,7) if small else Frame(m,-245,213,5)
    w, d, h, rise, count = (293,125,77,34,2) if small else (312,279,122,60,3)
    f.box(0,0,0,w,d,h,"brick")
    for i in range(count):
        y = -d/2+i*d/count
        y1 = y+d/count
        peak = y+(y1-y)*.77
        a, b = (-w/2,y,h), (w/2,y,h)
        c, e = (w/2,y1,h), (-w/2,y1,h)
        l, r = (-w/2,peak,h+rise), (w/2,peak,h+rise)
        f.face("lead",UP,a,b,r,l)
        f.face("sky",UP,c,e,l,r)
        f.face("kiln",WEST,a,e,l)
        f.face("brick",EAST,b,c,r)
        if m.detail:
            for x in (-117,-61,0,61,117):
                f.face("slate",UP,(x-3,peak,h+rise+1),(x+3,peak,h+rise+1),
                       (x+3,y1,h+1),(x-3,y1,h+1))
            f.box(0,peak,h+rise-4,w+4,7,7,"night","tin")
    if not m.detail:
        return
    f.paving(6,-6,w+23,d+23,1,"shade")
    for side in (SOUTH,NORTH):
        for i in range(7):
            x=(i-3)*w/7
            f.inset(side,d/2+1,x,18,27,h-31,"night",True)
            f.inset(side,d/2+2,x,h*.53,27,5,"mortar")
        f.inset(side,d/2+1,0,h-10,w,6,"mortar")
    for side in (EAST,WEST):
        for i in range(count):
            y=(i-(count-1)*.5)*d/count
            f.inset(side,w/2+1,y,8,47,h-32,"recess",True)
            f.inset(side,w/2+2,y,16,6,h-46,"oak")


def chimney(m):
    f = Frame(m,-153,150,9)
    n = 8 if m.detail else 5
    rim = ring(0,0,430,23,n)
    f.join(ring(0,0,100,37,n),rim,"brick")
    if not m.detail:
        f.face("recess",UP,*rim)
        return
    f.join(ring(0,0,225,34),ring(0,0,239,34),"mortar")
    f.join(ring(0,0,389,27),ring(0,0,403,28),"kiln")
    edge = ring(0,0,438,31)
    f.join(ring(0,0,418,28),edge,"kiln")
    inner = ring(0,0,438,17)
    for i in range(n):
        j = (i+1) % n
        f.face("mortar",UP,edge[i],edge[j],inner[j],inner[i])
    f.face("recess",UP,*inner)


def steam(m):
    old_shops(m)
    sawmill(m)
    chimney(m)
    house(m,-228,-148,292,130,165,55,"lime","slate",5,"stone")
    house(m,-253,-318,241,111,118,61,"oat","tile",5,"stone")
    house(m,199,319,277,125,152,58,"chalk","lead",-5,"stone")
    house(m,253,134,259,122,130,65,"oat","copper",-5,"stone")
    tree(m,391,260,32,118)
    tree(m,-111,401,30,85)


def housing(m, x, y, angle, w, d, height, wall, roof, floors, corner=False):
    f = Frame(m, x, y, angle)
    # A recessed roof and inset loggias. Broad glazed ribbons
    # remain readable as the camera moves from roof plan towards the horizon.
    trim = 24 if corner else 0
    if corner:
        ring0 = [(-w/2,-d/2,0),(w/2-trim,-d/2,0),(w/2,-d/2+trim,0),
                 (w/2,d/2,0),(-w/2+trim,d/2,0),(-w/2,d/2-trim,0)]
        top = [(a,b,height) for a,b,_ in ring0]
        f.join(ring0,top,[wall,"sky",wall,"glass","sky","glass"])
        f.face(roof,UP,*top)
    else:
        f.box(0,0,0,w,d,height,[wall,"sand",wall,"lime"],roof)
    if not m.detail:
        return
    f.paving(6,-6,w+20,d+22,1,"shade")
    for side in [SOUTH,NORTH]:
        for floor in range(floors):
            pitch = (height-11)/floors
            f.inset(side,d/2+1,-trim/2,7+floor*pitch,w-trim-18,pitch*.68,
                    "night" if floor==0 or floor%3==1 else "glass")
        for u in (-.26,.18):
            f.inset(side,d/2+2,u*w,1,7,height-4,"lime" if corner else "chalk")
    for side in [EAST,WEST]:
        f.inset(side,w/2+1,trim*.5,12,16,height-37,"night")
    # Light parapets, inset roof membrane, plant room and rooftop daylight strips.
    f.paving(0,0,w-2*trim-21,d-21,height+1,"lead")
    f.box(-w*.18,5,height,52,48,22,"sand","chalk")
    f.paving(-w*.18,5,28,21,height+23,"tin")
    for i in range(3):
        v = (i-1)*20
        f.face("night", UP, (4,v-8,height+2), (w*.31,v-8,height+2),
               (w*.31,v+8,height+9), (4,v+8,height+9))
        if corner:
            f.face("slate",NORTH,(4,v+8,height),(w*.31,v+8,height),
                   (w*.31,v+8,height+9),(4,v+8,height+9))
    if corner:
        f.box(0,0,height-20,w-2*trim,d+7,10,"copper","verdigris")
        f.box(-w*.18,5,height+22,22,17,10,"lead","tin")


def container(m):
    old_shops(m)
    sawmill(m, small=True)
    housing(m,-226,137,6,226,141,416,"chalk","tin",9,True)
    housing(m,-188,-144,7,217,96,189,"lime","tin",4)
    housing(m,-365,-212,93,290,82,261,"chalk","lead",6)
    housing(m,-190,-359,4,195,91,130,"oat","lime",3)
    housing(m,193,334,-5,264,111,308,"lime","tin",7,True)
    housing(m,331,135,81,170,115,212,"chalk","verdigris",5)
    tree(m,136,137,46,124)
    tree(m,-205,-246,40,107)
    if m.detail:
        Frame(m,-206,-249,6).paving(0,0,168,75,.7,"lawn")
        Frame(m,161,146,-4).paving(0,0,167,136,.7,"lawn")
        tree(m,211,182,32,97)
        tree(m,182,74,26,81)
        tree(m,364,333,32,127)


def model(period, build):
    palette = {}
    out = {"kind": "town", "period": period, "palette": []}
    for key in ("mesh","detail"):
        m = Mesh(key == "detail", palette)
        streets(m)
        build(m)
        out[key] = m.export()
    out["palette"] = list(palette)
    return out


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--check", action="store_true", help="validate and check existing assets without writing")
    check = cli.parse_args().check
    models = [model(name, build) for name,build in [("sail",sail), ("steam",steam), ("container",container)]]
    if not check:
        DEST.mkdir(parents=True,exist_ok=True)
    for data in models:
        loc = DEST / ("town_" + data["period"] + ".json")
        payload = (json.dumps(data, separators=(",",":"), allow_nan=False) + "\n").encode()
        if check:
            if loc.read_bytes() != payload:
                raise SystemExit(f"Out of date {loc}")
        else:
            loc.write_bytes(payload)
        print(loc.name, len(data["palette"]), "colours",
              [(key,len(data[key]["faces"]),max(z for _,_,z in data[key]["points"])) for key in ("mesh","detail")])
