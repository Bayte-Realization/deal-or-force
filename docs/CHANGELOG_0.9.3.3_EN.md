# Deal or Force — PortAlpha 0.9.3.3

1 December 2026 · Windows x64 and Android · Godot 4.8 RC 1 (.NET 10)

**PortAlpha 0.9.3.3** (Android `versionCode` 23) gathers the work of 28 November – 1 December: the move to **Godot 4.8 RC 1**, fixes to peace in civil wars and to the nuclear rules, chapters of the chronicle, the real ground on phones and the first measured steps against stutter on Android.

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
- **A sphere handed over is really run.** The staff lead the part of the state you gave them with the same commands the computer uses for its own country: production methods, great projects, shipyards and contractors, repair of war damage, ambitions, policies, crises, autonomies, disasters, debt, intelligence and covert work, movements, invitations and votes in organisations, foreign aid, generals, movement and strikes of long-range forces. "Industry" and "Intelligence" are spheres of their own now. The treasury keeps taxes and spending so that the country does not eat its reserve.
- **What is never handed over:** declaring war, peace, elections, changes of government, nuclear posture, leaving or founding organisations.
- **A save is read on its own map**, whatever map it names; an observed world can be saved.

## Map and look

- **The ground.** Baked light, satellite colour and fine rivers on PC; on phones the same ground from one packed file, with the grain of a tile close in.
- **The phone map at half the price:** sharp at rest, lighter in motion, alive at speeds 7–8.
- **Observer.** A saved world opened through "Continue" shows the world in the corner and opens over land.
- **The observer's corner** says "World" and not "OBS".
- **Region names.** 37 regions named by a bare direction say what they are: "Eastern Province", "Northern District".
- **The studio mark** redrawn with clean edges and real lettering; the startup logos use mipmaps.
- Attack arrows point at the division; the moving map keeps thin borders.
- **City lights.** On the night side cities glow softly and warmly by their size. The lamp button on the map bar and F12 turn them on and off at once; the settings "Night lights" and "Night lights brightness", console command `night`.
- **The map with city lights is off until asked for.** The switch "Off / Night side / Whole map" stands in the map panel on PC and on phones, beside the look and the fill.
- **The scenario window.** The scenario's world fills the right half, with its name, day, countries and wars on it and one large button to begin. The list is cards with their worlds; the workshop's tools stand apart.
- **Ships sail instead of leaping.** Fleets, long-range formations and trade move every frame: at speed 8 the world is read a few times a second, and the ships used to move as often.
- **Trade is seen from the usual distance.** Ships and lorries are back on the map in the regional view: the further out, the fewer of them and the larger each; over a whole continent there are none.
- **Three matters.** The column under the date shows the three matters that will cost most if left alone, with one line on why: the war's score and losses, how many weeks the money lasts, how many days to decide. The rest is folded under "More". An observer sees the world's: nuclear alert, capitals in danger, new wars, collapses and unions. Weights in `game/common/attention`.
- **The director's camera.** An observer turns it on from the map bar: the camera flies by itself to a war, a fallen capital, a nuclear strike, a country founded or gone, names the event, and does not move while you touch the map.
- **The film of the map.** The whole recorded history in one film: a frame a year, with the chronicle's chapters and the largest events as captions. A GIF and separate PNGs, 720 or 1080 lines, with no other programs. Opened from "Chapters", the chronicle and the command `mapfilm`.
- **"While you were not watching".** After a year at high speed with no window opened a card sums up: who gained and lost most, who is gone and new, the costliest wars and what became of your country. Turned off in the interface settings.
- **A movement's card is about that movement.** The list of all the world's movements is a page of its own, opened from the "active landless movements" line, the navigator, Shift+O and the card's "All movements" button.
- **A lighter night.** The night side no longer sinks into blue murk: countries read there, and the lights are half as loud.
- **A rich map.** The country leads its ground instead of showing faintly through it: colours are fuller at every distance. Snow lies by the ground itself: fields and steppe whiten, the forest stays dark and keeps the country's colour, the slopes turn the snow to the light — the one white veil over all of Europe is gone.
- **Flags of the Union State.** Thirteen flags by government and ideology; those who rise against the Union State raise one of them and not Russia's old flag.
- **Countries open a campaign under their own names.** Britain, Brazil, Mali and Myanmar were called by their ideology on the very first day ("British Federal Republic", "Civic Republic of Brazil"). An ideology's own name is now only for a country that has come to it.
- **The scenario's picture.** The scenario window shows that scenario's world on PC and on phones.
- **Seasons on the ground.** Snow, mud, floods and ice by the calendar; the setting "Seasons on the ground", command `season`.
- **Relief that reads.** The light of the relief lies over the countries' paint; the setting "Relief strength", command `relief`. On the S22 its price in frames is not visible.
- **The menu globe and the loading screen** are baked from the campaign's own ground and light and wear the same lights.

## Speed and Android

**Against 0.8.8.6, measured on 1 December.** Galaxy S22: the first year of a campaign at speed 8 in 43 s instead of 170 (4 times as fast), 2,013 days in five minutes instead of 592, loading 11 s instead of 30, 0.7 frames over 100 ms a minute instead of 33. A PC with an RTX 3060: the first year 24 s instead of 34, the worst frame in five seconds 41 ms instead of 78, video memory 1.9 GB instead of 4.4. Charts and conditions are in the [devlog](DEVLOG_0.9.3.3_EN.md).

- **Hot code is compiled at once:** the first 90 days of a campaign went from 21.1 s to 12.6 s.
- **Android runs on CoreCLR.** The game starts on CoreCLR through a shim in place of `libmonosgen`: on a Galaxy S22 days are twice as fast as on Mono (1,189 against 590 in five minutes) and loading takes 6.5 s instead of 16.5. It is the last step of the ordinary build; Mono stays behind `-Mono`.
- **Workers on the big cores.** Android kept them on the small cores 0–3, so a split pass waited for the slowest; a worker now asks for the fast cores once. Phones with fewer than three fast cores are left as they were.
- **The simulation does not wait for the picture.** At speed 8 the world's thread waited up to 24 ms after every day for a counter that is always one snapshot behind.
- **Speed 8 on a computer is 1.7 times as fast.** The world stood still for half of every second, waiting for a frame to come for its data. Now it is the other way round: the frame waits for the world, 4 ms at most, and the world counts on. Two minutes of a new campaign on an i7-14700KF and an RTX 3060: 1,154 days in 0.8.8.6, 1,912 in 0.9.3.3 (three runs each).
- **A cooler phone.** Two seconds after a touch the game draws 30 frames a second: the untouched map changes no faster. The setting "Frame rate when nobody touches the screen". A hot S22 holds its fast cores at 960 MHz of 2,800, so heat is speed.
- **Graphics presets.** Twenty ready sets for devices (12 for PC, 8 for phones, from "processor instead of a graphics card" to "maximum") and thirteen looks of the map. A set locks nothing: change any setting and the choice reads "your own set". A phone takes the set for its memory on its first start. Mods add sets in `game/common/graphics_presets`.
- **Tooltips on phones.** A finger held on a button or a figure shows what the mouse shows on a PC. Android's Back works as Esc, and the interface can be hidden from the pause menu.
- **The world is stopped for the map less often.** At speeds 7–8 the map takes the world once in 0.75 s; the cities' lamps are worked out on a thread of their own, and city names are set out once in two seconds.
- **A frame no longer pays for the whole world.** One capital's move made the marks of all 250 anew, one fleet's departure those of every fleet, one division's step laid out fifteen hundred counters and worked out every country's flag again. Only what changed is updated now. S22, neighbouring stretches of one save: 7.5 long frames a minute became 0.4, the frame's garbage 2.7 MB/s became 0.8; days run as fast as before. PC, the first 950 days at speed 8: the worst frame in five seconds (median) 391 ms became 42, garbage 36 MB/s became 2.4, collector pauses 104 ms in five seconds became 7 — together with the move to Vulkan and one world in memory.
- **New army counters do not stop the frame.** A thread of its own paints a counter's picture, and the flag for it is read from its file. The game used to ask the graphics card for it, and the Galaxy S22 waited for the card up to 187 ms when new countries came onto the map; that place now takes up to 10 ms. While a picture is being painted the counter wears another of its country's, or a plain plate in its colour.
- **The graphics card draws the map almost twice as fast at middle distance.** The borders of countries, regions and provinces were rebuilt from 48 reads a pixel even where a cell of the map is smaller than a pixel of the screen. A simple rule is used there now, and inside a province nothing is read: RTX 3060, 1080p, the view of Europe — 19.5 → 11.3 ms a frame with no difference to be seen. The budget of 60 frames is 16.7 ms, which is why the rate wandered.
- **The log names what held a frame.** `FRAME_STALL` takes the gap between two frames apart: the map, the other nodes, the drawing, the wait (`seams`), the map's steps by name (`steps`), pipelines compiled (`pipelines`).
- **One world in memory.** After loading a save the previous world no longer stays in memory.
- **A 32 MB young generation for CoreCLR.** On the S22 collector pauses are 40% lower and long frames about a third fewer (two runs per setting).
- **The performance log.** `FRAME_STALL` names the collections and their pause inside a long frame and the share of drawing; `FRAME_WINDOW` gives the cores kept busy, the share of time the frame thread was on a core, and garbage by part of the frame.
- **Leaving the game on OpenGL while OBS captures it** no longer crashes.
- **A memory census** (console command `memory log`) and the `Tools/HeapStat` tool.
- **Half the video memory on Windows.** The game draws through Vulkan, with Direct3D 12 kept as the fallback: the same build and world take 1.96 GB of video memory instead of 3.89 and 4.6 GB of memory instead of 6.9.
- **Army counters are painted only when they can be seen.** The condition bars under them were repainted for every counter in the world, about 160 pictures a second on the S22, even with the map too far out to show one.
- **Memory in a long campaign:** 16 MB less by its eighth year (the pocket cache).
- **Less garbage when the map is updated.** The names and flags of counters are not built again every frame, and a player's build writes no test notes on them; `lf_by_part` in the log says which part of the map allocates how much, `sim_…_ms` where the simulation's thread spends its time, `clock_allowance` how much of their clock the phone leaves its fast cores.
- **The Android app is called "Deal or Force".**
- **A bundle for Google Play** builds (`Tools/build-apk.ps1 -Release` in the Android project): target API 36, CoreCLR, a base module of 79 MB, the rest in an install-time asset pack. It passes `bundletool` validation.
- Compiled mods load on Android.

## Known and not verified

- One long-standing red test: `FrontierField warfront diff uses incremental dirty-rect path (Rust SIMD)`.
- The chronicle's chapters and a strike on a risen puppet have not been tried in the running game.
- Handing over was measured on five countries for two years with one seed: Germany, Indonesia and Brazil kept their budgets better than before. Ukraine at war was measured on five seeds: GDP averages 168 under the staff and 170 under the computer, with a wider spread under the staff (86–275 against 142–197).
- Vulkan was checked on one graphics card (RTX 3060): AMD, Intel and a long session were not.
- The Google Play bundle was signed with a debug key and has not been uploaded anywhere.
- Stutter on the phone is nearly gone, not to nought: 0.7 frames over 100 ms a minute on the S22 (three runs of five minutes); 0.8.8.6 had 33.
- Close in, the map costs the graphics card more: 8.0 → 8.7 ms a frame on an RTX 3060. The S22 needs 8% more memory: 1,626 MB against 1,502.
- The measured worlds differ, for every campaign has a history of its own: the first year, while the worlds are still alike, is the surest thing to compare.
