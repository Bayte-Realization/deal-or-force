"""Report duplicate, template-sized, transparent, very sparse and flat flag sources.
Run from the repository root. This is a review list, not a judgement of authenticity.
Real plain colours, tricolours and shared flags are intentionally counted too.
"""
from pathlib import Path
import csv
from collections import Counter
import hashlib
from PIL import Image

def scan(path):
    with Image.open(path) as source:
        rgba = source.convert("RGBA")
        digest = hashlib.sha256(rgba.tobytes()).hexdigest()
        w,h = rgba.size
        rgba.thumbnail((54,36))
        pixels = list(rgba.get_flattened_data() if hasattr(rgba, 'get_flattened_data') else rgba.getdata())
        opaque = [p for p in pixels if p[3] >= 128]
        common = Counter(opaque).most_common(1)
        dominant = common[0][1]/len(opaque) if common else 0
        reasons = []
        if (w,h) == (192,120): reasons.append("template-size")
        if len(opaque) < .90*len(pixels): reasons.append("alpha")
        if dominant >= .94: reasons.append("sparse")
        if opaque and max(max(p[i] for p in opaque)-min(p[i] for p in opaque) for i in range(3)) < 42:
            reasons.append("flat")
        return [path.stem,w,h,digest,round(dominant,3),reasons]

if __name__ == "__main__":
    rows = [scan(p) for p in sorted(Path("game/gfx/flags").glob("*.png"))]
    counts = Counter(r[3] for r in rows)
    out = Path("tmp_logs/flags/asset-review.csv")
    out.parent.mkdir(exist_ok=True,parents=True)
    total = Counter()
    with out.open("w",encoding="utf-8",newline="") as stream:
        table = csv.writer(stream)
        table.writerow(["asset","width","height","sha256_rgba","dominant","instances","review"])
        for *fields,notes in rows:
            count = counts[fields[3]]
            if count > 1: notes.append("shared")
            total.update(notes)
            table.writerow([*fields,count," ".join(notes)])
    print(len(rows), "sources,",len(counts),"distinct pixel buffers,",dict(total))
