"""Makes the baked ground a phone can hold. Offline only; the game never runs this.

  game/map_data/ground/ground_phone.bin   ground_color and ground_light, smaller and in the packed
                                          formats every phone's card reads: ETC2 for the colour,
                                          ASTC 8x8 for the one grey channel of light, mipmaps kept

A phone cannot decode a 131-megapixel picture or hold it: the desktop packs the pair as it loads,
a phone reads this file and hands it to the card as it is. The file lies beside the pair it was
made from and carries their sizes, so the game uses it only with that pair. A mod with a ground of
its own runs this on its own folder (--ground), or leaves the file out and is drawn the old way on
a phone.

Needs Pillow and the editor build of Godot (its encoders do the packing):
  python Tools/TerrainCompiler/bake_ground_phone.py --godot "C:\\...\\Godot_v4.8-rc2_mono_win64_console.exe"
"""
import argparse
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from PIL import Image

Image.MAX_IMAGE_PIXELS = None
ROOT = Path(__file__).resolve().parents[2]
PACKER = Path(__file__).resolve().parent / "pack_ground_phone.gd"


def source(folder, name):
    for extension in (".png", ".webp", ".jpg"):
        path = folder / (name + extension)
        if path.exists():
            return path
    sys.exit(f"{name} is not in {folder}")


def shrink(path, width, mode, out):
    """Lanczos over the whole footprint: the engine's own resize aliases when it shrinks by half or more."""
    image = Image.open(path).convert(mode)
    width = min(width, image.width) & ~7
    height = (width // 2) & ~7
    image.resize((width, height), Image.LANCZOS).save(out)
    return width, height


def far_chain(far, width, height, light_size, out):
    """The light's whole chain for the packer, every level cut from the far light (bake_ground.py,
    bake_far): raw grey bytes, largest level first, down to one texel as the engine counts them.

    A phone's largest level is about as wide as the far light's first, so the phone holds no
    averaged level at all: each is the relief lit at its own scale. False when the far light was
    made for another light, and the packer then averages as it used to."""
    import bake_ground
    boxes, sheet_size = bake_ground.far_layout(light_size[0] & ~3, light_size[1] & ~3)
    sheet = Image.open(far).convert("L")
    if sheet.size != sheet_size:
        return False
    with open(out, "wb") as chain:
        level = 0
        while True:
            x, y, w, h = boxes[min(level, len(boxes) - 1)]
            chain.write(sheet.crop((x, y, x + w, y + h)).resize((width, height), Image.LANCZOS).tobytes())
            if width == 1 and height == 1:
                return True
            width, height, level = max(1, width >> 1), max(1, height >> 1), level + 1


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--godot", required=True, help="the editor build of Godot (console executable)")
    parser.add_argument("--ground", default=str(ROOT / "game/map_data/ground"), help="folder holding the pair")
    parser.add_argument("--light-width", type=int, default=8192)
    parser.add_argument("--colour-width", type=int, default=4096)
    parser.add_argument("--light-format", choices=("astc", "etc2"), default="astc")
    parser.add_argument("--out", default="", help="where to write (default: ground_phone.bin beside the pair)")
    args = parser.parse_args()

    folder = Path(args.ground)
    light, colour = source(folder, "ground_light"), source(folder, "ground_color")
    out = Path(args.out) if args.out else folder / "ground_phone.bin"
    with tempfile.TemporaryDirectory(prefix="dof_ground_phone_") as scratch:
        scratch = Path(scratch)
        (scratch / "project.godot").write_text('config_version=5\n[application]\nconfig/name="pack_ground_phone"\n', encoding="utf8")
        shutil.copy(PACKER, scratch / PACKER.name)
        light_size = shrink(light, args.light_width, "L", scratch / "light.png")
        print("light ", light_size)
        far = next((folder / ("ground_light_far" + e) for e in (".png", ".webp", ".jpg") if (folder / ("ground_light_far" + e)).exists()), None)
        chain = far is not None and far_chain(far, *light_size, Image.open(light).size, scratch / "light_chain.bin")
        print("far   ", "every level lit at its own scale" if chain else "none: the levels are averages")
        print("colour", shrink(colour, args.colour_width, "RGB", scratch / "colour.png"))
        done = subprocess.run([
            args.godot, "--headless", "--path", str(scratch), "--script", PACKER.name, "--",
            str(scratch / "light.png"), str(scratch / "colour.png"), str(scratch / "ground_phone.bin"),
            str(light.stat().st_size), str(colour.stat().st_size), args.light_format,
            str(scratch / "light_chain.bin") if chain else ""])
        if done.returncode != 0 or not (scratch / "ground_phone.bin").exists():
            sys.exit("the packer failed")
        shutil.copy(scratch / "ground_phone.bin", out)
    print(f"{out} {out.stat().st_size / 1048576:.2f} MiB")


if __name__ == "__main__":
    main()
