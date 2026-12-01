# Deal or Force — PortAlpha 0.9.3.3

30 November 2026 · Windows x64 and Android · Godot 4.8 RC 1 (.NET 10)

**PortAlpha 0.9.3.3** (Android `versionCode` 23) gathers the work of 28–30 November: the move to **Godot 4.8 RC 1**, fixes to peace in civil wars and to the nuclear rules, chapters of the chronicle, the real ground on phones and the first measured steps against stutter on Android.

---

## Engine and tools

- **Godot 4.8 RC 1.** `Godot.NET.Sdk/4.8.0-rc.1`; tool paths and documents moved from Beta 5.
- **The editor opens the project faster.** Map data tables are no longer imported as translations on every start: 259–352 s became 37–49 s (measured without addons).
- **The same world on .NET 10 and .NET 11.** Our own rounding, `StableMath.Round`, and the capacity coefficient converted to `decimal` by seven significant digits; 366 daily fingerprints of the world matched on both runtimes.

## Simulation and rules

- **A civil war won at full score ends.** The winner no longer waits out the whole negotiation lock (540 days) with a treaty the other side would sign: a war at full score counts as decided when its front has stopped or 240 days have passed.
- **Nuclear forces against a subject that rose in arms.** A puppet's rebellion is fought as a civil conflict, but it is now open to nuclear weapons on the same terms as a war between states. One rule for the player and the AI; wars already running do not get it.
- **Chapters of the chronicle.** Every 25 years (`ChapterYears`) the chronicle sums up: who gained and lost the most ground, who is gone and who is new, the costliest wars. It does not change the world.
- **A yearly record of the political map** (`MapTimelineYears`): the basis for a future film of the map over the centuries.
- **A save is read on its own map**, whatever map it names; an observed world can be saved.

## Map and look

- **The ground.** Baked light, satellite colour and fine rivers on PC; on phones the same ground from one packed file, with the grain of a tile close in.
- **The phone map at half the price:** sharp at rest, lighter in motion, alive at speeds 7–8.
- **Observer.** A saved world opened through "Continue" shows the world in the corner and opens over land.
- **Region names.** 37 regions named by a bare direction say what they are: "Eastern Province", "Northern District".
- **The studio mark** redrawn with clean edges and real lettering; the startup logos use mipmaps.
- Attack arrows point at the division; the moving map keeps thin borders.
- **City lights.** On the night side cities glow softly and warmly by their size; the setting "Night lights", console command `night`.
- **Seasons on the ground.** Snow, mud, floods and ice by the calendar; the setting "Seasons on the ground", command `season`.
- **Relief that reads.** The light of the relief lies over the countries' paint; the setting "Relief strength", command `relief`. On the S22 its price in frames is not visible.
- **The menu globe and the loading screen** are baked from the campaign's own ground and light and wear the same lights.

## Speed and Android

- **Hot code is compiled at once:** the first 90 days of a campaign went from 21.1 s to 12.6 s.
- **CoreCLR on Android** through a shim in place of `libmonosgen`: days about twice as fast, loading 2.5 times faster, about 150–180 MB more memory. These are test apps for now; the main APK stays on Mono.
- **A 32 MB young generation for CoreCLR.** On the S22 collector pauses are 40% lower and long frames about a third fewer (two runs per setting).
- **The performance log.** `FRAME_STALL` names the collections and their pause inside a long frame and the share of drawing; `FRAME_WINDOW` gives the cores kept busy, the share of time the frame thread was on a core, and garbage by part of the frame.
- **Leaving the game on OpenGL while OBS captures it** no longer crashes.
- **A memory census** (console command `memory log`) and the `Tools/HeapStat` tool.
- Compiled mods load on Android.

## Known and not verified

- One long-standing red test: `FrontierField warfront diff uses incremental dirty-rect path (Rust SIMD)`.
- The chronicle's chapters and a strike on a risen puppet have not been tried in the running game.
- Stutter on phones is not solved: the collector turned out to be in only one long frame out of six.
