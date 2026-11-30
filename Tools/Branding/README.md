# Brand artwork exports

`node Tools/Branding/build-brand-pack.mjs [output-folder]` converts the selected
masters into studio/game PNG, outlined SVG, ICO, WebP, JPG, TIFF, raster PDF,
social-square and 1080p/4K splash variants. Uses existing Node and ImageMagick;
does not call an image service or install a package.

The private working masters live in ignored `art/branding/2026-10-27/`.
They can be restored from the delivered kit's `00_Sources/`; copy its root
`README_RU.md` there too. They are not a runtime dependency. The game consumes
only the selected PNGs under `game/gfx/interface/` and the root icon files.

Default output: `D:/Godot Projects/Bayte Realization Brand Kit/2026-11-30`; the kit of
27 October stays beside it. `--no-runtime` builds a kit for a look without replacing the
files the game ships. `00_Sources/PROVENANCE.json` retains the built-in imagegen prompts
for the new parchment plaque and DoF icon. SVGs contain paths, not embedded PNGs or
third-party font files. Textured parchment remains raster artwork; 4K exports upscale that
source, not its native detail.

**The studio mark (30 November 2026).** The approved picture is 1536x1024 and generated.
Tracing it on its own pixel grid gave stair-stepped edges once enlarged, and its traced
letters kept their uneven shapes; on a phone the startup logo read as mush. Now the beetle
is taken from the same picture on a grid eight times finer, along the picture's own soft
edges, and the words are set in Roboto Bold at the cap heights and positions the approved
picture has. The second line sits just low enough for the "y" above not to touch it. The
drawing and the colours are unchanged. The typeface file is not in the repository: put
`Roboto-Bold.ttf` (Apache-2.0) in the ignored `art/branding/fonts/`, or point
`DOF_BRAND_FONT` at another one to try a different face. The script stops if ImageMagick
cannot read it; ImageMagick drops the backslashes of a Windows font path and then quietly
uses its default face, which is how a first attempt came out in the wrong typeface.

`node Tools/Branding/verify-brand-pack.mjs [output-folder]` checks the manifest,
real SVG paths/alpha, all ICO sizes, runtime copies and the new EN/RU strings.
It does not replace visual review at small sizes or in the running game.

Both Windows export (`export_presets.cfg`) and WPF launcher consume `icon.ico`.
Godot's window icon consumes `icon_small.png`. These keep the three-letter **DoF**
monogram. Existing distributed EXEs are not rewritten by this conversion command;
they need a normal subsequent build.
