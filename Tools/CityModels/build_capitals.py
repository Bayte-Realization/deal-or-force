"""Build the three capital districts. Python 3.9+, no external assets or packages.

Run from anywhere: python -B Tools/CityModels/build_capitals.py
Right handed, Z up. South is the forecourt. Geometry is authored in local map
units. A ring advances counterclockwise as seen from above; wall strips advance
along that ring first, then up. Only visible undersides are closed.
"""
from pathlib import Path
from math import cos, sin, tau, pi, hypot
import json

DEST = Path(__file__).resolve().parents[2] / "game/gfx/models/districts"

# Limestone, plaster, weathered terracotta, verdigris, lead, warm and cool
# windows, metalwork, paving, foliage, glass curtain, service roofs.
PALETTE = """
#d8bb92 #ebd4ab #b49370 #94765c #ad5537 #c7734a #863e2c #427672
#69958b #305557 #394b52 #62747a #253035 #d4a04e #c6ad88 #796553
#998975 #728452 #486448 #234743 #507383 #8da7a6 #cad1be #505b60
#336978 #bb8b55 #aa8462 #657b7a
""".split()
(STONE, CHALK, SAND, PLINTH, CLAY, SUN, BRICK, COPPER, LIGHT, DEEP, LEAD, ZINC,
 DARK, BRASS, PAVE, SHADE, PATH, LEAF, PINE, MOSS, GLASS, SKY, SILVER, ROAD,
 WATER, OAK, DUST, STEEL) = range(len(PALETTE))

def ring(x, y, z, radius, sides=8):
    # Put the middle of a flat facet on each axis for the principal drums.
    return [(x+radius*cos((i-.5)*tau/sides), y+radius*sin((i-.5)*tau/sides), z)
            for i in range(sides)]

def rect(x, y, z, w, d):
    return [(x+a*w/2, y+b*d/2, z) for a,b in [(-1,-1),(1,-1),(1,1),(-1,1)]]

def normal(a,b,c):
    x,y,z = [i-j for i,j in zip(b,a)]
    u,v,w = [i-j for i,j in zip(c,a)]
    return y*w-z*v, z*u-x*w, x*v-y*u

class Model:
    def __init__(self, detail):
        self.detail = detail
        self.points, self.faces, self.ids, self.known = [], [], {}, set()

    def vertex(self, p):
        p = tuple(round(v,6) or 0 for v in p)
        if p not in self.ids:
            assert max(abs(p[0]), abs(p[1])) <= .46 and 0 <= p[2] <= .83, p
            self.ids[p] = len(self.points)
            self.points.append(p)
        return self.ids[p]

    def face(self, color, *points):
        # Convex polygons only. Reject reversed normals on the ground, duplicate
        # triangles and faces that degenerate after rounding to the file precision.
        a, b, *tail = map(self.vertex, points)
        for c in tail:
            key = tuple(sorted((a,b,c)))
            assert key not in self.known, (points, color)
            self.known.add(key)
            n = normal(self.points[a], self.points[b], self.points[c])
            assert hypot(*n) > 1e-8, points
            if all(p[2] == 0 for p in points):
                assert n[2] > 0
            self.faces.append((a,b,c,color))
            b = c

    def side(self, lo, hi, color):
        assert len(lo) == len(hi)
        for i in range(len(lo)):
            j=(i+1)%len(lo)
            a,b,c,d=lo[i],lo[j],hi[j],hi[i]
            mat=color[i%len(color)] if isinstance(color,tuple) else color
            self.face(mat,a,b,c,d)

    def peak(self, base, tip, color):
        for i,a in enumerate(base):
            mat=color[i%len(color)] if isinstance(color,tuple) else color
            self.face(mat,a,base[(i+1)%len(base)],tip)

    def box(self,x,y,w,d,z,top,color,lid=None):
        upper=rect(x,y,top,w,d)
        self.side(rect(x,y,z,w,d),upper,color)
        if lid is not None:
            self.face(lid,*upper)

    def ground(self,x,y,w,d,z,color):
        self.face(color,*rect(x,y,z,w,d))

    def foot(self,x,y,w,d,z=.0015):
        if self.detail:
            self.ground(x+.004,y+.006,w+.025,d+.032,z,SHADE)

    def drum(self,x,y,r,n,z,top,color,lid=None):
        upper=ring(x,y,top,r,n)
        self.side(ring(x,y,z,r,n),upper,color)
        if lid is not None:
            self.face(lid,*upper)

    def hip(self,x,y,w,d,z,top,color):
        """Four inclined roof planes and a straight ridge on the longer axis."""
        base=rect(x,y,z,w,d)
        if d>w:
            base=base[1:]+base[:1]
            ridge=[(x,y+s*(d-w*.72)*.5,top) for s in (-1,1)]
        else:
            ridge=[(x+s*(w-d*.72)*.5,y,top) for s in (-1,1)]
        a,b,c,d=base
        u,v=ridge
        c0,c1=(color if isinstance(color,tuple) else (color,color))
        self.face(c0,a,b,v,u)
        self.face(c1,b,c,v)
        self.face(c0,c,d,u,v)
        self.face(c1,d,a,u)

    def hall(self,x,y,w,d,h,roof,stone=STONE,metal=(CLAY,SUN)):
        # Palette changes at the eaves read at middle zoom even when no
        # facade ornament survives. Slabs project beyond the wall stock.
        self.foot(x,y,w,d)
        self.box(x,y,w,d,0,h,stone)
        if self.detail:
            self.box(x,y,w+.009,d+.009,.003,.026,PLINTH,SAND)
            self.box(x,y,w+.017,d+.017,h-.016,h-.008,PLINTH)
            self.box(x,y,w+.024,d+.024,h-.008,h,CHALK)
        self.hip(x,y,w+.024,d+.024,h,roof,metal)

    def facade(self,x,y,z,w,h,color=DARK,side=0,arch=False):
        """Flush inset, viewed from the exterior. S, E, N, W use CCW tangents."""
        u,v=((1,0),(0,1),(-1,0),(0,-1))[side]
        def p(a,b):
            return x+u*a+v*.001,y+v*a-u*.001,z+b
        r=w*.5
        if arch:
            self.face(color,p(-r,0),p(r,0),p(r,h-r),p(.69*r,h-.26*r),
                      p(0,h),p(-.69*r,h-.26*r),p(-r,h-r))
        else:
            self.face(color,p(-r,0),p(r,0),p(r,h),p(-r,h))

    def windows(self,x,y,w,d,z,h,n,side=0,color=DARK,arch=False):
        # x,y and w,d describe the building. Space openings clear of the quoins.
        for i in range(n):
            t=(i+.5)/n-.5
            px,py=((x+t*w,y-d*.5),(x+w*.5,y+t*d),(x+t*w,y+d*.5),(x-w*.5,y+t*d))[side]
            self.facade(px,py,z,min((d if side%2 else w)*.47/n,h*.57),h,color,side,arch)

    def vault(self,x,y,d,r,spring,cap,segments=6,back=True):
        """A true through arch between the piers. The soffit faces into the void."""
        def pt(i,b):
            a=pi*(1-i/segments)
            return x+r*cos(a), y+b*d/2, spring+r*sin(a)
        for i in range(segments):
            a,b,c,e=pt(i,-1),pt(i+1,-1),pt(i+1,1),pt(i,1)
            self.face(PLINTH,a,e,c,b)
            self.face(CHALK if i%2 else STONE,a,b,(b[0],b[1],cap),(a[0],a[1],cap))
            if back:
                self.face(STONE,c,e,(e[0],e[1],cap),(c[0],c[1],cap))

    def steps(self,x,y,w,n=3):
        for i in range(n):
            self.box(x,y+.012*i,w-.009*i,.012,0,.009*(i+1),PLINTH,CHALK)

    def tree(self,x,y,h,r):
        if self.detail:
            self.face(MOSS,*ring(x+.006,y+.006,.0095,r*1.16,5))
            self.side(ring(x,y,0,.009,3),ring(x,y,h*.42,.007,3),PLINTH)
            lo,hi=ring(x,y,h*.33,r,5),ring(x,y,h*.76,r*.78,5)
            self.peak(list(reversed(lo)),(x,y,h*.22),MOSS)
            self.side(lo,hi,(PINE,PINE,LEAF))
            self.peak(hi,(x,y,h),LEAF)
        else:
            self.peak(ring(x,y,.004,r,4),(x,y,h),PINE)

    def data(self):
        return dict(points=self.points,faces=self.faces)


def watchtower(m,x,y,h,r):
    n=8 if m.detail else 6
    m.drum(x,y,r,n,0,h,SAND)
    if m.detail:
        m.face(SHADE,*ring(x+.005,y+.006,.002,r+.017,n))
        m.drum(x,y,r+.008,n,0,.029,PLINTH,STONE)
        m.drum(x,y,r+.006,n,h-.04,h-.012,CHALK)
        m.drum(x,y,r+.012,n,h-.012,h,DEEP)
        for i in range(4):
            a=i*pi/2
            q=r*cos(pi/n)
            m.facade(x+q*sin(a),y-q*cos(a),h-.092,.011,.036,DARK,i)
            q=(r+.006)*cos(pi/n)
            m.facade(x+q*sin(a),y-q*cos(a),h-.035,.022,.018,PLINTH,i)
    m.peak(ring(x,y,h,r+.012,n),(x,y,h+.088),(COPPER,DEEP,COPPER,LIGHT))


def citadel(m):
    # Terracotta chambers enclose a gravel court. Two offset bronze-roofed
    # towers mark the public entrance; a taller municipal keep anchors the axis.
    m.ground(0,-.093,.361,.251,.0025,PAVE)
    m.ground(0,-.236,.091,.421,.0035,PATH)
    for s in (-1,1):
        m.hall(s*.236,-.040,.095,.23,.118,.165,SAND,(CLAY,BRICK))
        m.box(s*.314,.014,.046,.508,0,.102,STONE,SAND)
        m.box(s*.201,-.240,.226,.049,0,.099,STONE,SAND)
        watchtower(m,s*.314,-.240,.185,.066)
        watchtower(m,s*.314,.268,.209,.073)
    m.box(0,.274,.628,.043,0,.113,SAND,STONE)
    m.hall(0,.161,.46,.17,.217,.3,STONE,(CLAY,SUN))
    # Keep, projecting gallery, bell-less square roof and gilded weather cap.
    m.box(0,.042,.163,.162,0,.382,STONE)
    m.box(0,.042,.186,.185,.382,.43,CHALK)
    m.peak(rect(0,.042,.43,.211,.209),(0,.042,.603),(COPPER,LIGHT,DEEP,COPPER))
    if not m.detail:
        m.box(0,-.24,.19,.093,0,.152,CHALK)
        m.hip(0,-.24,.207,.109,.152,.206,CLAY)
        m.facade(0,-.2865,0,.078,.107,DARK)
        return

    # Main gate. Two wall piers leave a continuous clear path through the arch.
    for s in (-1,1):
        m.box(s*.068,-.24,.054,.093,0,.152,SAND)
        m.box(s*.068,-.24,.061,.101,0,.024,PLINTH,STONE)
        m.facade(s*.069,-.2865,.078,.013,.043,DARK)
        m.box(s*.068,-.24,.061,.103,.119,.132,CHALK)
    m.vault(0,-.24,.093,.041,.067,.152,8)
    m.box(0,-.24,.204,.107,.144,.158,CHALK)
    m.hip(0,-.24,.218,.122,.158,.209,(CLAY,SUN))
    m.box(0,-.24,.132,.011,.205,.215,BRICK,SUN)
    m.box(0,-.289,.022,.011,.11,.14,BRASS,BRASS)

    # Crenellated walkways, lime-stone corner trims and narrow vertical slits.
    for s in (-1,1):
        m.foot(s*.314,.014,.048,.432)
        m.foot(s*.186,-.24,.178,.05)
        for j in range(8):
            m.box(s*.327,-.167+j*.052,.023,.029,.102,.131,STONE,CHALK)
        for j in range(3):
            m.box(s*(.126+j*.051),-.253,.028,.023,.099,.128,STONE,CHALK)
        for j in range(4):
            m.box(s*(.032+j*.063),.286,.035,.023,.113,.141,STONE,CHALK)
        m.windows(s*.236,-.04,.095,.23,.039,.047,4,3 if s>0 else 1,arch=True)
        for j in range(3):
            x=s*(.11+j*.044)
            m.facade(x,.076,.124,.022,.059,DARK,arch=True)
            m.facade(x,.076,.055,.018,.036,PLINTH)
        m.box(s*.164,.161,.035,.043,.245,.324,BRICK,SUN)
        m.box(s*.164,.161,.043,.047,.318,.334,SAND,BRICK)
        m.facade(s*.0815,.051,.172,.022,.072,DARK,1 if s>0 else 3,arch=True)
        m.windows(0,.161,.46,.17,.13,.048,3,1 if s>0 else 3)
    m.windows(0,.161,.46,.17,.128,.057,10,2,arch=True)
    m.box(0,.161,.354,.012,.296,.307,BRICK,SUN)
    for height in (.042,.239,.36,.421):
        width=.176 if height<.36 else .202
        m.box(0,.042,width,width,height,height+.012,SAND,CHALK)
    for s in (-1,1):
        for t in (-1,1):
            m.box(.077*s,.042+.076*t,.016,.016,0,.365,SAND)
    for i in range(4):
        m.windows(0,.042,.186,.185,.387,.026,4,i)
        m.windows(0,.042,.163,.162,.277,.057,2,i,arch=True)
    m.facade(0,-.039,.02,.071,.104,DEEP,arch=True)
    m.facade(0,-.040,.021,.047,.085,OAK,arch=True)
    m.steps(0,-.07,.104)
    m.peak(rect(0,.042,.577,.034,.034),(0,.042,.621),BRASS)
    # A stone well with two timber uprights, and a shaded courtyard tree.
    m.drum(.122,-.126,.034,8,.003,.033,PLINTH,CHALK)
    m.face(WATER,*ring(.122,-.126,.034,.024,8))
    for s in (-1,1):
        m.box(.122+.026*s,-.126,.006,.008,.031,.072,OAK)
    m.hip(.122,-.126,.076,.039,.072,.089,(CLAY,BRICK))
    m.tree(-.124,-.123,.111,.044)
    for i in range(4):
        m.ground(0,-.315-i*.036,.079,.031,.005,PAVE)
    # A stone causeway narrows at the gate. Marker posts and their bronze
    # hoods flank the route without blocking the arched opening.
    for s in (-1,1):
        m.box(s*.053,-.36,.015,.122,0,.019,SAND,STONE)
        m.box(s*.053,-.411,.024,.024,0,.041,PLINTH,CHALK)
        m.peak(rect(s*.053,-.411,.041,.028,.028),(s*.053,-.411,.057),BRASS)
        for t in (-1,1):
            # Two-sided timber doors overlooking the court.
            x=s*.236
            m.facade(x,-.04+.115*t,.019,.042,.076,DARK,2 if t>0 else 0,True)
            m.facade(x,-.04+.117*t,.02,.031,.058,OAK,2 if t>0 else 0,True)
        m.box(s*.236,-.04,.011,.19,.162,.17,BRICK,SUN)
        # Buttresses support the longer defensive walls.
        for j in range(3):
            y=-.14+.15*j
            m.side(rect(.343*s,y,0,.042,.038),rect(.338*s,y,.077,.014,.028),SAND)
            m.ground(.338*s,y,.014,.028,.077,STONE)
        # Brackets below the projecting gallery of the central keep.
        for t in (-1,1):
            m.side(rect(.077*s,.042+.076*t,.349,.017,.017),
                   rect(.083*s,.042+.082*t,.382,.021,.021),CHALK)


def rotunda(m):
    """The public assembly hall replaces the keep on its original centreline."""
    x,y=0,.042
    m.foot(x,y,.344,.286,.003)
    m.box(x,y,.322,.265,0,.246,STONE,None if m.detail else CHALK)
    n=16 if m.detail else 8
    m.drum(x,y,.131,n,.246,.343,STONE)
    # Ribbed, gently flattened copper roof. Retain the contour, not a cone,
    # even at distant zooms where the colonnade is a single dark recess.
    if m.detail:
        rings=[(.148,.343),(.142,.376),(.119,.419),(.084,.451),(.044,.465)]
        for idx,((r,z),(r2,z2)) in enumerate(zip(rings,rings[1:])):
            m.side(ring(x,y,z,r,n),ring(x,y,z2,r2,n),
                   (COPPER,DEEP,COPPER,COPPER) if idx<2 else (LIGHT,COPPER,LIGHT,LIGHT))
        m.drum(x,y,.044,8,.456,.474,DEEP,BRASS)
        m.drum(x,y,.03,8,.474,.509,DEEP)
        m.peak(ring(x,y,.509,.039,8),(x,y,.537),COPPER)
        m.peak(rect(x,y,.531,.017,.017),(x,y,.55),BRASS)
        m.drum(x,y,.137,n,.252,.272,SAND,CHALK)
        m.drum(x,y,.142,n,.326,.343,CHALK)
        for i in range(n):
            a=i*tau/n
            u,v=cos(a),sin(a)
            def p(t,z):
                return x+u*.1296-v*t,y+v*.1296+u*t,z
            m.face(DARK,p(-.012,.278),p(.012,.278),p(.012,.306),p(0,.317),p(-.012,.306))
        m.box(x,y,.341,.282,.224,.239,PLINTH)
        m.box(x,y,.354,.294,.239,.253,CHALK,STONE)
        m.box(x,y,.338,.281,0,.042,SAND,STONE)
        for s in (-1,1):
            m.windows(x,y,.322,.265,.123,.067,5,1 if s>0 else 3,arch=True)
            m.windows(x,y,.322,.265,.056,.031,5,1 if s>0 else 3)
        m.windows(x,y,.322,.265,.121,.078,6,2,arch=True)
        m.windows(x,y,.322,.265,.057,.032,6,2)
    else:
        crown=ring(x,y,.425,.109,n)
        m.side(ring(x,y,.343,.148,n),crown,COPPER)
        m.peak(crown,(x,y,.485),LIGHT)
        m.peak(rect(x,y,.452,.076,.076),(x,y,.55),BRASS)

    # Pediment, entablature, four free-standing tapered piers and inset doors.
    m.facade(0,-.0905,.02,.192,.153,DEEP)
    if m.detail:
        m.steps(0,-.177,.235)
        m.box(0,-.117,.221,.062,.007,.033,PLINTH,CHALK)
        for xx in (-.092,-.032,.032,.092):
            m.box(xx,-.129,.032,.032,.033,.048,SAND,STONE)
            m.side(rect(xx,-.129,.048,.024,.024),rect(xx,-.129,.173,.018,.018),CHALK)
            m.box(xx,-.129,.03,.03,.164,.176,STONE,CHALK)
        for xx in (-.06,0,.06):
            m.facade(xx,-.092,.033,.038,.108,OAK,arch=True)
        for xx in (-.132,.132):
            m.facade(xx,-.0905,.047,.025,.094,DARK,arch=True)
        m.box(0,-.119,.235,.073,.176,.196,CHALK)
        m.face(STONE,(-.118,-.156,.196),(.118,-.156,.196),(0,-.156,.242))
        m.face(COPPER,(-.127,-.159,.194),(0,-.159,.245),(0,-.084,.245),(-.127,-.084,.194))
        m.face(LIGHT,(0,-.159,.245),(.127,-.159,.194),(.127,-.084,.194),(0,-.084,.245))
        m.face(BRASS,(0,-.157,.2),(.013,-.157,.213),(0,-.157,.226),(-.013,-.157,.213))
    else:
        for s in (-1,1):
            m.box(s*.094,-.126,.028,.028,0,.171,CHALK)
        m.box(0,-.122,.226,.069,.17,.19,CHALK)
        m.hip(0,-.122,.236,.075,.19,.238,COPPER)


def plaza(m,modern):
    # A chamfered approach, not a tile. The axis remains passable through the
    # entrance and splits around the circular public fountain.
    x,y=0,-.248
    m.face(PAVE,(-.172,-.307,.001),(.172,-.307,.001),(.202,-.267,.001),
           (.202,-.075,.001),(-.202,-.075,.001),(-.202,-.267,.001))
    m.ground(0,-.269,.094,.36,.002,PATH)
    if not m.detail:
        m.face(WATER,*ring(x,y,.006,.056,8))
    if m.detail:
        m.face(SHADE,*ring(x+.006,y+.005,.004,.079,12))
        m.drum(x,y,.071,12,.003,.017,PLINTH,CHALK)
        m.face(WATER,*ring(x,y,.019,.057,12))
        m.drum(x,y,.018,8,.018,.045,SAND,BRASS)
        m.peak(ring(x,y,.045,.023,8),(x,y,.066),CHALK)
        for s in (-1,1):
            m.ground(.132*s,-.22,.052,.134,.003,LEAF if modern else DUST)
            m.ground(.084*s,-.234,.008,.127,.003,CHALK)
            # Stone benches face the basin.
            m.box(.099*s,-.248,.013,.067,.002,.021,PLINTH,CHALK)
        for y0 in (.248,.279,.31):
            m.ground(0,y0,.098,.026,.003,PAVE)


def arcade(m,s):
    x,y=.241*s,.04
    m.hall(x,y,.175,.157,.181,.235,STONE,(COPPER,LIGHT))
    if not m.detail:
        return
    m.windows(x,y,.175,.157,.116,.045,4)
    m.windows(x,y,.175,.157,.084,.056,4,2)
    # Colonnaded shortcut shaded by a shallow zinc canopy.
    m.facade(x,-.0385,.007,.172,.095,DEEP)
    for i in range(4):
        xx=x+(i-1.5)*.053
        m.box(xx,-.055,.013,.024,0,.108,CHALK)
    for i in range(3):
        m.vault(x+(i-1)*.053,-.055,.024,.020,.071,.108,5,False)
    m.box(x,-.056,.18,.031,.104,.112,STONE,ZINC)


def civic(m,modern):
    plaza(m,modern)
    rotunda(m)
    for s in (-1,1):
        arcade(m,s)
    if modern:
        contemporary(m)
    else:
        steam(m)


def steam(m):
    # The civic wings occupy the former towers. A row of attached, warmer
    # red roofs behind the civic ensemble marks the 19th-century city.
    for s in (-1,1):
        x=.318*s
        m.hall(x,-.171,.127,.168,.137,.203,STONE,(LEAD,ZINC))
        m.hall(s*.239,.281,.245,.125,.146,.219,SAND,(CLAY,SUN))
        m.tree(s*.133,-.216,.124,.038)
        if not m.detail:
            continue
        m.tree(s*.133,-.139,.14,.035)
        m.windows(x,-.171,.127,.168,.04,.067,4,1 if s>0 else 3,arch=True)
        m.windows(x,-.171,.127,.168,.036,.067,4,3 if s>0 else 1,arch=True)
        m.windows(x,-.171,.127,.168,.042,.065,3,arch=True)
        m.windows(s*.239,.281,.245,.125,.042,.042,6,2)
        m.windows(s*.239,.281,.245,.125,.091,.037,6,2)
        m.windows(s*.239,.281,.245,.125,.078,.042,6)
        for a in (-1,1):
            m.box(s*.239+a*.067,.285,.027,.02,.187,.246,BRICK,PLINTH)
        m.box(s*.239,.281,.175,.011,.217,.227,BRICK,SUN)
        # A pair of bronze lanterns on the raised entrance steps.
        m.box(.111*s,-.172,.006,.006,.009,.071,LEAD)
        m.box(.111*s,-.172,.015,.015,.067,.083,BRASS,LEAD)
        m.ground(s*.246,.168,.298,.05,.002,PATH)
        m.ground(s*.304,-.032,.065,.127,.001,DUST)
        # Stepped porches and dormers distinguish the terminal pavilions
        # from the market lane behind the roof of the assembly hall.
        m.steps(x,-.290,.102)
        m.facade(x,-.256,.026,.043,.076,DEEP,0,True)
        m.facade(x,-.257,.027,.029,.059,OAK,0,True)
        m.box(x,-.171,.013,.105,.198,.208,LEAD,LIGHT)
        m.box(x,-.178,.047,.05,.173,.219,STONE)
        m.hip(x,-.178,.054,.056,.219,.24,(COPPER,LIGHT))
        m.facade(x,-.203,.201,.019,.015,DARK)


def office(m,s,x,y,w,d,h):
    # Setbacks preserve the stepped skyline at both distances. The roof
    # deck and its narrow garden remain visible in a vertical view.
    z1=h*.46
    z2=h*.79
    layers=[(x,y,w,d,.0,z1),(x+s*.013,y+.009,w*.75,d*.77,z1,z2),
            (x+s*.021,y+.019,w*.54,d*.59,z2,h)]
    for i,(cx,cy,a,b,z,top) in enumerate(layers):
        m.box(cx,cy,a,b,z,top,GLASS if i!=1 else STEEL,None if m.detail else SILVER)
        if not m.detail:
            continue
        # Narrow paired façade fins and full floor bands, all four exposures.
        for j in range((2,2,1)[i]):
            floor=z+(top-z)*(j+1)/((2,2,1)[i]+1)
            m.box(cx,cy,a+.003,b+.003,floor,floor+.008,SKY)
        for t in (-1,1):
            m.facade(cx+t*a*.4,cy-b*.5,z,.008,top-z-.01,SILVER)
            m.facade(cx+t*a*.4,cy+b*.5,z,.008,top-z-.01,SILVER,2)
        m.box(cx,cy,a+.01,b+.01,top-.013,top+.001,SILVER,SILVER)
        if i!=2:
            m.ground(cx,cy-b*.45,a*.89,b*.105,top+.002,PINE)
        else:
            m.ground(cx,cy,a*.84,b*.84,top+.002,LEAD)
            m.box(cx+s*.014,cy-.012,a*.37,b*.46,top+.002,top+.021,STEEL,SKY)
            for j in range(3):
                m.ground(cx-s*.021,cy-.029+.024*j,.024,.018,top+.003,GLASS)
    m.foot(x,y,w,d)


def contemporary(m):
    office(m,-1,-.256,.257,.185,.193,.461)
    office(m,1,.273,.246,.201,.165,.365)
    m.ground(0,-.352,.843,.059,.003,ROAD)
    for s in (-1,1):
        # The old courtyard survives as a park. A short pavilion and tree
        # canopy frame it rather than screening the historic drum.
        m.tree(s*.14,-.217,.141,.04)
        m.ground(s*.316,-.187,.158,.214,.002,LEAF)
        m.ground(s*.371,-.105,.038,.411,.003,PATH)
        if not m.detail:
            m.tree(s*.292,-.116,.119,.037)
            m.tree(s*.292,-.250,.119,.037)
            continue
        m.ground(s*.219,-.204,.022,.227,.003,PATH)
        for j in range(3):
            m.tree(s*.292,-.116-.067*j,.119+.012*(j%2),.037)

        m.tree(s*.388,.063,.151,.041)
        m.ground(s*.28,-.312,.255,.014,.004,PAVE)
        for j in range(5):
            m.ground(s*(.087+j*.07),-.352,.036,.0025,.0045,CHALK)
        for j in range(2):
            x=s*(.012+j*.019)
            m.ground(x,-.352,.011,.046,.0045,SILVER)
        m.box(.068*s,-.307,.006,.006,0,.078,LEAD)
        m.box(.068*s,-.312,.012,.02,.078,.085,SILVER,CHALK)
    if m.detail:
        # Scale cues: a bus shelter and two small saloons on opposite lanes.
        for x,y,paint in [(-.198,-.368,SILVER),(.316,-.337,BRICK)]:
            m.box(x,y,.048,.02,.005,.017,paint,paint)
            m.box(x-.002,y,.03,.017,.017,.023,LEAD,SKY)
        m.ground(.121,-.404,.141,.038,.002,PATH)
        for x in (.074,.168):
            m.box(x,-.411,.005,.005,.003,.063,LEAD)
        m.box(.121,-.403,.126,.041,.063,.071,DEEP,LIGHT)


def build(period,detail):
    model=Model(detail)
    if period == "sail":
        citadel(model)
    else:
        civic(model,period == "container")
    budget=1900 if detail else 220
    assert len(model.faces) <= budget, (period,detail,len(model.faces))
    assert min(p[2] for p in model.points)==0
    assert .5 <= max(p[2] for p in model.points) <= .63
    assert all(0 <= f[-1] < len(PALETTE) for f in model.faces)
    assert len(model.ids)==len(model.points)
    return model.data()


def projection(mesh,axis):
    """Sample silhouette occupancy in plan and elevation, not a rendered image."""
    samples=set()
    a,b=axis
    for i,j,k,_ in mesh["faces"]:
        (ax,ay),(bx,by),(cx,cy)=[(mesh["points"][v][a]*96,mesh["points"][v][b]*96)
                                for v in (i,j,k)]
        if (bx-ax)*(cy-ay)-(cx-ax)*(by-ay) <= 0:
            continue
        for y in range(int(min(ay,by,cy))-1,int(max(ay,by,cy))+1):
            t=y+.5
            for x in range(int(min(ax,bx,cx))-1,int(max(ax,bx,cx))+1):
                u=x+.5
                if ((bx-ax)*(t-ay)>=(by-ay)*(u-ax) and
                    (cx-bx)*(t-by)>=(cy-by)*(u-bx) and
                    (ax-cx)*(t-cy)>=(ay-cy)*(u-cx)):
                    samples.add((x,y))
    return samples


def main():
    DEST.mkdir(parents=True,exist_ok=True)
    for period in ("sail","steam","container"):
        data=dict(kind="capital",period=period,palette=PALETTE,
                  mesh=build(period,False),detail=build(period,True))
        overlaps=[]
        for axis in ((0,1),(0,2),(1,2),(2,0),(2,1)):
            a,b=[projection(data[key],axis) for key in ("mesh","detail")]
            overlaps.append(len(a&b)/len(a|b))
        assert overlaps[0]>.74 and min(overlaps[1:])>.65, (period,overlaps)
        # One shared palette so switching between distance tiers cannot tint a city.
        dest=DEST / f"capital_{period}.json"
        text=json.dumps(data,ensure_ascii=True,separators=(",",":"),allow_nan=False)
        dest.write_bytes((text+"\n").encode("ascii"))
        print(dest.name, "triangles",len(data["mesh"]["faces"]),len(data["detail"]["faces"]),
              "plan and profile overlaps",*(f"{v:.1%}" for v in overlaps))


if __name__ == "__main__":
    main()
