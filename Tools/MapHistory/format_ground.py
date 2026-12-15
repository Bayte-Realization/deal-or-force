"""Reproduce the two coarse historical maps from the standard political raster.
Run from project root, Python 3, numpy and Pillow. Never writes to the source raster.
The output directory contains proposed CSV layers for review and a mismatch report.
"""
from pathlib import Path
import sys, csv, heapq, math
import numpy as np
from PIL import Image

OUT=Path(sys.argv[1])
OUT.mkdir(parents=True, exist_ok=True)
def read_map(base):
    rgb=np.asarray(Image.open(base/'provinces.png').convert('RGB')).astype(np.int32)
    lookup=np.zeros(1<<24,dtype=np.uint16)
    state=[0]
    for line in (base/'definition.csv').read_text('utf-8-sig').splitlines():
        if not line or not line[0].isdigit(): continue
        i,r,g,b,s=map(int,line.split(';')[:5])
        lookup[r*65536+g*256+b]=i
        state.extend([0]*(i+1-len(state)))
        state[i]=s
    return lookup[rgb[:,:,0]*65536+rgb[:,:,1]*256+rgb[:,:,2]], np.array(state)

def read_bookmark(year,grid):
    owners={}
    points=[]
    for line in Path('game/history/provinces',year,'ownership.csv').read_text('utf-8-sig').splitlines():
        if not line or line[0] not in '0123456789@': continue
        province,owner,*rest=line.split(';')
        claim=owner,rest[0] if rest and rest[0] else owner
        if province[0]=='@':
            x,y=map(np.float32,province[1:].split(','))
            col=int((x+np.float32(180))/np.float32(360)*np.float32(grid.shape[1]))
            row=int((np.float32(90)-y)/np.float32(180)*np.float32(grid.shape[0]))
            points.append((int(grid[row,col]),claim))
        else:
            owners[int(province)]=claim
    owners.update(points)
    tags=sorted(set(owners.values()))
    tag_id={key:i+1 for i,key in enumerate(tags)}
    which=np.zeros(int(grid.max())+1,dtype=np.uint16)
    for i,claim in owners.items():
        if i: which[i]=tag_id[claim]
    return which[grid],[('','')]+tags

def translate(year,fmt,source,tags,target,states):
    # Vote for a political identity across the entire province, not for
    # a single constituent source province. Controller travels with owner.
    h,w=source.shape
    valid=(source>0)&(target>0)&(states[target]>0)
    y,x=np.nonzero(valid)
    district=target[valid].astype(int)
    label=source[valid].astype(int)
    parts=len(tags)
    total=len(states)
    weights=np.bincount(district*parts+label,minlength=total*parts).reshape(total,parts)
    sizes=weights.sum(axis=1)
    sizes[0]=0
    owner=weights.argmax(axis=1)
    active=np.flatnonzero(sizes)
    seat=np.bincount(owner,minlength=parts)
    need=[i for i in range(1,parts) if tags[i][0] not in ('none','UNORG') and weights[:,i].sum()>0]
    count0=sum(seat[i]==0 for i in need)
    cx=np.bincount(district,weights=x,minlength=total)/np.maximum(sizes,1)
    cy=np.bincount(district,weights=y,minlength=total)/np.maximum(sizes,1)
    scale=40075/w
    def support(i):
        cells=np.flatnonzero(weights[:,i])
        # Every replacement starts at a real intersection. A near neighbour
        # can be used if the coarse map puts several small states in one cell.
        dist=np.full(total,np.inf)
        for p in cells:
            dx=np.abs(cx-cx[p])
            dx=np.minimum(dx,w-dx)
            dy=cy-cy[p]
            km=scale*np.hypot(dx*np.sin(math.pi*cy[p]/h),dy)
            np.minimum(dist,km,out=dist)
        return dist
    # Retain at least one piece per owner/controller combination. Search
    # alternating paths rather than letting a later pin erase an earlier one.
    distances={}
    def restore(missing):
        queue=[(0.,missing,())]
        visited=set()
        while queue:
            cost,i,trail=heapq.heappop(queue)
            if i==0:
                for p,who in reversed(trail):
                    seat[owner[p]]-=1
                    seat[who]+=1
                    owner[p]=who
                return
            if i in visited: continue
            visited.add(i)
            if i not in distances: distances[i]=support(i)
            dist=distances[i]
            nearby=active[dist[active]<=260]
            for p in nearby:
                old=owner[p]
                if old==i or old in visited or any(pp==p for pp,_ in trail): continue
                displacement=0. if weights[p,i] else 2000.+dist[p]*12
                penalty=max(0,weights[p,old]-weights[p,i]) + displacement
                nxt=0 if seat[old]>1 or old not in need else int(old)
                heapq.heappush(queue,(cost+1+penalty,nxt,trail+((int(p),i),)))
        raise RuntimeError(f"No nearby land for {tags[missing]}")
    for i in sorted(need,key=lambda i:(int(weights[:,i].sum()),tags[i])):
        if not seat[i]:restore(i)
    domain=OUT/year/fmt
    domain.mkdir(parents=True,exist_ok=True)
    lines=['# Generated from the standard historical map by Tools/MapHistory/format_ground.py.',
           '# Province IDs are local to '+fmt+'. Keep this file in its format directory.',
           'province;owner;controller']
    displaced=[]
    for p in active:
        i=owner[p]
        tag,ctrl=tags[i]
        lines.append(f'{p};{tag}'+(f';{ctrl}' if ctrl!=tag else ''))
        if not weights[p,i]:
            displaced.append((tag,int(p),round(float(distances[i][p]),1)))
    (domain/'10_historical.csv').write_text('\n'.join(lines)+'\n','utf8')
    match=weights[active,owner[active]].sum()/sizes.sum()
    print(year,fmt,len(active),'polities',len({tags[i][0] for i in need if seat[i]}),'missing before pins',count0,'match',round(float(match),5),'adjacent',len(displaced),displaced,flush=True)

standard,_=read_map(Path('game/map_data'))
for year in ('1619','1854'):
    source,tags=read_bookmark(year,standard)
    for fmt in ('world_compact','world_tactical'):
        target,states=read_map(Path('game/maps')/fmt)
        translate(year,fmt,source,tags,target,states)
