"""Create the portable font specimen. Does not rebuild the game or the fonts."""

import argparse
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile


def package(out):
    here = Path(__file__).resolve().parent
    fonts = here.parents[1] / "game" / "fonts"
    out.mkdir(parents=True, exist_ok=True)
    html = (here / "specimen.html").read_text(encoding="utf-8").replace("../../game/fonts/", "")
    with ZipFile(out / "BayteSaybo.zip", "w", ZIP_DEFLATED) as z:
        for name in (
            "BayteSaybo-Regular.ttf",
            "BayteSaybo-SemiBold.ttf",
            "BayteSaybo-Bold.ttf",
            "NOTICE.txt",
            "OFL.txt",
        ):
            z.write(fonts / name, name)
        z.writestr("BayteSaybo.html", html)
    print(out / "BayteSaybo.zip")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("out", type=Path)
    package(parser.parse_args().out)
