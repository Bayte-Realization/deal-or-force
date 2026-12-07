# Third-party media and data notices

This is a provenance register, not a new restriction on Deal or Force's original assets.
The author permits unrestricted reuse of the project's own artwork and audio as stated in
[README.md](../README.md#licence). Third-party works retain their own terms.

## Flags

[game/gfx/CREDITS.md](../game/gfx/CREDITS.md) identifies sources, authors and licences
for the credited Wikimedia drawings. Public-domain and CC0 drawings may be reused freely;
CC BY requires attribution; CC BY-SA also requires the applicable share-alike terms for
adaptations. Keep the original credits and licence links with redistributed files.

The existing register contains 632 credited variants. The earlier inventory recorded
263 national drawings not individually catalogued, 89 cultural copies of national flags,
and 21 variants with incomplete provenance. These historical inventory figures are not a
fresh legal clearance of every current file. Check a file's source before reusing an
unverified third-party drawing. Original flags generated for this project have separate
source notes under [art_sources](art_sources/).

## Map and population data

| Project data | Source and notices |
| --- | --- |
| `game/map_data/terrain.png`, `terrain_provinces.csv` | ESA GlobCover 2009, [PANGAEA dataset](https://doi.org/10.1594/PANGAEA.787668). © ESA 2010 and UCLouvain; retain credit. Classified by `Tools/TerrainCompiler`. |
| `heightmap.png`, `bathymetry.png`, `relief_color.png` | NASA Earth Observatory [Blue Marble topography and bathymetry](https://science.nasa.gov/earth/earth-observatory/blue-marble-next-generation/topography-bathymetry-maps/). Imagery by Jesse Allen using GEBCO data produced by the British Oceanographic Data Centre. Retain these source notices. |
| `map_data/ground/ground_color.jpg` | NASA Earth Observatory Blue Marble: Next Generation, July 2004, graded. Free to re-use with credit. |
| `map_data/ground/ground_light.jpg` | NOAA NCEI ETOPO 2022 (public domain), lit offline; fine contrast from Blue Marble. |
| `gfx/water/river_courses.bin.gz`, `gfx/water/lake_shores.png` | Natural Earth 1:10m rivers and lakes, public domain. |
| Rivers, lakes, hydrography, city catalogue and associated names | [Natural Earth](https://www.naturalearthdata.com/), public domain. |
| `game/history/states/2024/20_population.json` | Derived from Natural Earth's populated places by `Tools/RegionPopulation`. Public domain; figures are a game model, not census records. |

Current raster provenance and hashes are recorded in `game/map_data/terrain_provenance.json`.
The old WorldClim elevation input (non-commercial terms) was replaced; do not reintroduce
that input into redistributed builds without checking its terms.

## Era media (`game/scenarios/_eras/modern_history/content/`)

Added by the second studio in commit 9e9cb7eb (7 Dec 2026). Nothing in the game loads these files
yet. What is known about where each one came from, and what is still missing:

| File | Origin | Missing before use |
|---|---|---|
| `gfx/eras/*.jpg` (10 chapter plates, 1152x768) | Generated through Creative Claw (the commit says so); the model, prompts, job ids and credits were not recorded | Provenance record (model, date, prompt, job id); the de-slop pass the owner requires for generated raster art; borders trimmed to one style; period errors fixed (1930s desk lamp in `industrial`, medieval crenellations in `absolutism`, church interior in `revolutions`, fantasy panel in `cold_war`). Imported lossy at quality 0.8 without mipmaps (about 1.8 MB in the .pck instead of 9.3 MB). |
| `sound/audio/atlas/era_chapter_turn.wav` | Encoded with ffmpeg; origin not recorded | Provenance; it peaks at 0 dBFS with clipped samples: bring it to about -6 dBFS peak and -30 dBFS RMS and trim the tail. |
| `gfx/models/trade/*.json`, `gfx/models/cities/bastion_fortress.obj`, `gfx/models/source/era_trade_and_forts.blend` | Modelled in Blender by the second studio | Era-based selection of trade models (the train and the wagon have the "lorry" role). |

## Fonts, libraries, editor plugins

Preserve each bundled font/library's copyright and licence notices. Excluding `addons/`
from Git does not change the licences of locally installed plugins. Godot is MIT-licensed.
The optional native Luau adapter has its own notices in `game/extensions/luau/LICENSE.txt`;
release builds omit the experimental native adapter unless explicitly requested.

## Packaging

Ship this register, `game/gfx/CREDITS.md`, `LICENSE` and `LICENSE-EXCEPTIONS.md` with the
game. An absent asset source is a documentation gap, not permission to claim ownership.
