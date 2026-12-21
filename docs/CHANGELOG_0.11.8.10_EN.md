# Deal or Force — PortAlpha 0.11.8.10-test

## 21 December 2026 · Pilot QA

- A nationalist Poland now appears as the Polish Commonwealth. A proclaimed Polish-Lithuanian Commonwealth keeps its own name and red, white and red banner.
- Open the era journal in Research to see why the world moved on, which conditions have been recorded and how historical deadlines differ from free progression. Follow a link to inspect a technology before deciding whether to start research.
- When the world is busy, a frame marks the province you clicked. Cancel a pending selection with the cross or Escape. If control changes, the map explains why you need to pick again.
- Army counters can prepare more flag designs in the background. Fixes cover changes made during painting and mixed-case names in mods.
- Loading a late campaign now logs a summary of war records. New desktop diagnostics cover the first 30 seconds after you return to the window.
- Developer tools include a weekly nuclear fuel report and an interactive chart generator. Supply rules are unchanged.

## 21 December 2026 · Return QA

- On desktop a minimized map skips presentation work. After a long absence the first frame keeps the previous surface and the next frame resumes map updates. A paused campaign stays paused. A running campaign continues to advance.
- Province selection retries without waiting on the simulation inside a frame. A new gesture supersedes a pending selection. Wheel zoom respects fractional input.
- Hidden tooltips skip map picking as the pointer moves. Scrolling dismisses the current tooltip until the list settles.
- Army counters share a flag request for each country. A previous plate or plain backing can appear while artwork is pending. A new campaign clears that queue.
- The performance log records the first frames after a return. Long stalls under memory pressure still need testing.

## 21 December 2026 · Supply QA

- Ten stories now have a third chapter. When a new business phone tariff leads a hairdresser to charge for bookings, will you open a shared booking office or include local calls in the line rental? There are now 222 event cards and 457 choices. The new chapters have English and Russian text. Other languages fall back to English for now.
- Handing a country to the AI with an era event open now passes on the decision rules for that card. An immediate follow-up in a mod no longer accepts a repeated command meant for the previous chapter.
- A corridor or base agreement can open a route immediately. Armies can reconsider a blocked route when control of a province changes. Route checks also account for changes of overlord and which war the army is fighting.
- Power station methods now scale actual coal and gas orders and the corresponding input costs. Campaigns may develop differently after a technology change. Nuclear fuel shortages still occur.
- Campaigns sharing a simulation thread keep their depot consumption separate between stages of a day. Windows x64 can use Rust for large equipment queues and supply in large worlds. Reviewing dormant diplomatic relations uses less temporary memory.
- Phones can prepare the pause menu in small steps while the campaign is paused and the map is idle. Opening it immediately still works. The first keyboard shortcut label is cheaper to process.

## 21 December 2026 · Compass QA

- Army counters follow the surface again after a move, a projection switch or a handover between simulation snapshots and live data. A reused counter no longer keeps its old slant. Its symbols, numbers, selection glow and hit area share the same orientation.
- The diplomacy tab lists every crisis involving the selected country. Page through groups of ten and compare tension beside each flag. Familiar organizations use localized short names such as SCO, CIS and EAEU. The tooltip keeps the full name.
- Army, air and naval experience now show the total and the gain on separate lines. Alerts have room for longer titles. The phone dossier adapts to larger text, and the pause menu reuses more of its controls.
- Added 30 events and 60 decisions across ten eras. The catalogue now includes 152 standalone stories and 60 follow-ups. The new text is available in English and Russian. Other languages currently fall back to English for these entries.
- Trade access can no longer create exports beyond the available surplus or bypass import limits. Closing trade now also works on empty markets. This changes the opening economy and the future of continued campaigns. Prolonged shortages are still possible after year three, particularly for nuclear fuel.
- Windows x64 can use new Rust routines for population counts, diplomatic relations, peace settlements and military access. Other configurations retain the C# paths. Land agreements and AI diplomacy need fewer repeated checks.

## 20 December 2026 · Foundries

- In new campaigns, chemical plants produce industrial gases and synthetic rubber. Factories can recover some of the materials they use. These processes require inputs and open when the relevant markets are available. The construction panel includes small purchases in its total even when the short list omits them.
- Fewer goods ran short in two eight-year trials. Uranium and nuclear fuel supplies remain uneven. Mods can mark secondary recipes and by-products separately. A building no longer wears out on the strength of a recipe unavailable in the current campaign.
- On Android, opening a compatible Compact save from the menu builds the map once. Other map packs, older formats and campaigns with mods retain the previous loading sequence.
- Follow-up previews in all twelve languages explain the earliest review date, the required era and whether the opportunity has passed. A decision still on screen can delay the next review.
- On Windows x64, Rust handles batches of diplomatic purchase candidates, movement supporters and large opinion reviews. A full frontier refresh on large maps can use Rayon with 12–16 workers. Military staff allocate less memory when planning withdrawals. The Rust cohort transfer path is available for comparative tests.

## 20 December 2026 · Industry

- Each of the ten eras gains four standalone stories and two follow-ups. The decks now contain 182 cards and 377 decisions. Time spent in the current era affects eligibility for 29 cards. Two responses to the same dilemma can lead to different follow-ups.
- Trade and administration effects on 74 choices now last 120 to 375 game days. The next market update could previously erase them. Buttons show the duration, and detailed previews retain monetary estimates.
- In new campaigns, exporters can commission a mine to serve existing customers. The AI checks remaining import capacity, sale prices, costs, war and embargoes. Existing campaigns retain their construction rules. Chip suppliers can still run short of materials in later years.
- Capturing or liberating a port updates diplomatic neighbours immediately. Loading a save no longer changes which pairs are reviewed because of a stale port list. Attacks check the right depot even when country IDs have gaps.
- On phones, large text wraps inside event choices and buttons grow to fit. Applying fonts in one theme update reduces the pause when the map appears. Total Android loading time still varies.
- Windows x64 now uses Rust to locate harbours during map setup, group ports for military supplies and calculate regional responses to the state's declared culture and faith. Older native libraries and the C# fallback remain supported.
- Mods can use `min_days_in_era`, `max_days_in_era` and `AiBuildExportMines`. The [factory input cost example](../mods/_templates/factory_input_costs/README.md) is disabled by default.

## 20 December 2026 · Decisions that come back to you

- Added 102 stories to the original 20 across ten eras. There are now 253 choices, including nine three-way decisions and 20 follow-up events. When the paymaster sends banknotes in two halves along separate roads, what should the treasury accept in taxes? Several months later a moneylender may have an answer of his own.
- Each country waits at least 540 game days between independent stories within an era. Follow-ups have their own deadlines. They survive a save, wait for an open decision to clear and check the current era and other conditions again. Mods can set the interval, count coastal regions and define priority rules for AI decisions.
- Choice previews show when a follow-up could appear. Small productivity losses now show their actual size. Idle laboratories no longer promise research points. Army and navy experience have readable labels.
- Factories now use less scarce raw material in exchange for machinery and energy. The first two years of the tested 2024 campaigns saw fewer shortages. Silica can still fall sharply short by year four, and access to advanced chips worsened in some runs.
- Eight 2024 island records now live in the relevant country files with population preserved. Reloading no longer resets the start date of an unchanged permanent opinion modifier.
- Windows and Android use Rust to build sea routes when a compatible library is present. Small mod maps now connect across the date line without bridging strips of land. Encircled units spend less time checking access rights on the way home.
- Android releases more of the previous campaign after returning to the menu. In five diagnostic reloads on a Galaxy S22, median menu PSS fell by 227 MiB. Scene changes still have stalls, and repeat loads took longer in the second run.
- The new stories are available in English and Russian. The ten other language packs show 98% coverage and use English for missing entries.

[Measurements and remaining issues, in Russian](DEVELOPMENT_PASS_2026_12_20_ERAS_RU.md)

## 20 December 2026 · Era events

- Historical campaigns now have 20 new events, with two situations and four options per era. Eligibility follows the actual stage of the campaign and conditions in each country.
- Added era limits to 77 existing events and corrected historical recipients and six timed effects.
- Open event cards update when the language changes. Previews refresh as the campaign changes, and political credit has a readable label.

## 20 December 2026 · Touch settings and islands

- On Android, start a swipe directly on a section button to scroll the settings sidebar in the main menu. A tap selects a section. A sideways swipe no longer opens a page.
- All three maps now include eight island regions, among them the Canary, Balearic and Galápagos islands. Malpelo, Conakry, Melilla and San Lorenzo use coastal regions. The 1619 and 1854 starts have revised ownership and population figures for these areas.
- Large saves reuse identical country keys across reputation records when loaded. The save format stays the same.
- Building upkeep and movement sponsorship payments now add up in a consistent order. Reloading also preserves the order in which a parallel administration collects regional levies when the treasury cannot cover them all.
- When a province changes region, its cities now count toward basing capacity in their new region. Reloading a save no longer changes support recovery because of a stale city list.
- The new map assignments apply at campaign start. We updated the 2024 reference series after repeated runs.

## 20 December 2026 · Continued testing

- Diplomats now reassess a region’s provinces after a split or reunion. Previously, reloading the same position could change whether a government raised a border dispute.
- Starvation losses for encircled militia now use each formation’s own establishment and available personnel. If two people remain, at most two casualties can be recorded. This affects future ticks and may change the outcome of a war. Combat formulas and regular division rules are unchanged.
- Twelve civic movements in the 2024 scenario now have separate names for the organisation and its future state in all 12 languages. An independent Alberta can change its constitution without reverting to the name of the movement.
- Added seven translated chronicle entries, including changes to production methods and transfers of occupation. Filled gaps in button labels, amount formats and the English index used by translators.
- When picking a country in 1619, 1854 or 1986, expand the world format panel and choose how eras change. Historical mode keeps the latest transition year. Free mode requires signs of development in society, technology or trade. Both modes retain the earliest start of each era. Countries still research their own technologies.
- Your choice stays with the campaign when you save and reload. Earlier saves keep their original rules. The 2024 scenario has no era switch. Both options and their explanations are available in all 12 interface languages.
- In peace conferences on touchscreens, you can now pan with two fingers while using either the brush or the selection box. Putting a second finger down before you start a stroke no longer claims the first province. A single tap takes effect when you lift your finger.
- Long-range strikes now use the current borders of a region after a split or reunion. Previously, a strike could damage a different region depending on whether you had reloaded the campaign. Damage already recorded in older saves is unchanged.
- City, peace treaty and route caches release references to the previous map on leaving a campaign. Tests also cover keeping a second map’s sea routes available.
- Fixed misleading warnings about province files in valid Compact and Tactical scenario folders. Misspelled map names and unexpected nesting still produce warnings.
- The mod validator warns when a declared sequence of built-in eras differs from the simulation. It identifies the first difference. This warning alone does not reject a mod under normal validation.

## 19 December 2026 · Windows & Android test build

## A country's history in a single campaign

- Start in 1619 and take France into the industrial era with its monarchy intact. The kingdom keeps its fleurs-de-lis. If it becomes a republic in the same campaign, the tricolour appears on the map. A separate 1854 campaign still opens with the Second French Empire.
- Each country now has its own flag history. A new era makes different designs available to new governments and newly founded countries. Existing governments retain their standards. A republic established during industrialisation can keep its flag into the age of world wars.
- Restoring the original government brings back its historical colours. A union or breakaway state draws on its own origins. Reusing an available country code does not give a new state another country's arms.
- Your chosen name, flag and hand-drawn design still take precedence. Clear a personal choice to return to the country's own history.

## Governments, titles and independence

- Players and the AI follow the same rules. Government, political direction, independence, institutional development and international standing can all affect a name. A country can change its name and keep its flag, or change its flag alone.
- An independent monarchy can earn an imperial title. It must remain a great power with at least 50 prestige and 60% stability and meet the requirements for two years. The territorial route requires six regions and a gain of at least three. The second route requires at least three regions, three subject countries and an increase in territory or subjects.
- Falling short before accession interrupts the waiting period. Once the title is earned, a temporary drop in prestige or stability is allowed for up to 90 days. A change of government can end eligibility immediately.
- From the industrial era onwards, constitutional monarchies, republics and federations may adopt a short national name. New research, literacy, stability and independence all matter.
- The country overview and state identity panel explain the current title. When a new title is pending, the panel shows the prospective name and the remaining time. Observer and intelligence rules still determine what you can see about another country.

## Map, flags and translations

- Fixed missing ownership in 1619 and 1854 on all three map sizes. In 1619 the shogunate holds Matsuyama and Tsushima, Joseon holds Jeju, and the Ming control the coast around Lianyungang and the mouth of the Yangtze.
- In 1619 Venice holds Crete, Corfu and the Dalmatian ports. The Ottomans control Lesbos and Chios. Trieste and Rijeka belong to the Habsburgs. We also corrected islands around Britain, along the Norwegian coast and in the Baltic.
- Alba Iulia is now the capital of Transylvania in 1619. Adjusted the frontier around Debrecen and Arad. Some towns still share a province on smaller maps. The borders apply to new campaigns. Existing saves keep their own territorial history.
- The Crimean Khanate now bears the Giray dynasty’s tarak tamga. The gold emblem on blue is a reconstruction for the game.

- Fixed titles that were being stacked after a reform. The Grand Duchy of Oldenburg can become the Republic of Oldenburg. The new name uses the short form for the chosen scenario and the appropriate title for the language.
- Fixed 52 country names that appeared in English in the Russian 1854 campaign. Added historical names, forms of government and explanations of title changes in 12 languages. Countries that share a tag in different scenarios can have different names.
- Updated labels for Calabar, the Lebanese Salvation Front, Kartli, Kakheti, Kabarda and other countries and movements. Personal names persist when you switch language.
- Republican Spain can use a separate industrial-era flag. Fixed a royal coat of arms appearing in a later presidential republic. The kingdom retains its own standard at the 1854 start.
- The flag in the screen corner, army counters and country panels now reflect changes in the country itself. Regional standards remember the period in which they first appeared.

## Production and armies

- In the 1619 and 1854 campaigns, eight production methods now depend on the era and researched technologies. They cover mechanised and automated factories, gas turbines and clean power, mechanised and precision agriculture, deep drilling and autonomous extraction.
- Players and the AI face the same restrictions. The panel explains why a method is unavailable. A method already in use in an older save stays active.
- Fixed the result of a repeated order to return an army to its plan. If the army has changed hands, a previous successful order no longer makes a rejected retry appear successful.

## Launcher and mods

- The What's New tab lets you select releases from 0.10.2.0 onwards and read the complete notes in English and Russian. Changes within each release are grouped together.
- State evolution rules live in `common/state_evolution`. Set conditions, priority, waiting time, title, flag and the source of historical artwork. A mod can override one field, turn off a rule or add a new one.
- The Batavian Republic template demonstrates a Dutch name and flag change after a reform and a separate adjustment to the imperial waiting period.
- Production methods now have a `production_methods` category in `common/availability`.

## Saves and limitations

- Saves retain progress towards a title and the era in which a flag was adopted. Older campaigns may lack part of that history. The game uses the available record and does not award credit for unknown years.
- Some alternate governments still lack dedicated artwork. A country may then retain an existing banner or use a regional design.
- This is a test release. Long campaigns still need balance checks, especially the survival of smaller states in 1986. Use the same build and mods for a shared campaign.

## Source changes after the Atlas build

- Returning to the main menu could leave the previous campaign in memory. We fixed two causes, including a window resize handler left behind by the diplomacy screen.
- In new 1986 campaigns, an existing treaty no longer grants ten years of progress towards annexation. This could make Bhutan disappear on the first day. Existing saves keep their original dates.
- Army counters can now read flags without fetching pixels from the graphics card. When a file contains several sizes, the game selects one suited to the thumbnail. If it cannot decode a mod texture and the original is unavailable, the counter uses the country colour.
- Mods can now replace harbour models, harbour details and city districts. Disabling a package restores the models from the remaining packages or the base game.
- Country card labels use the spacing set by the theme. Restoring a valid government and ideology on load triggers neither a reform nor an election.
- In 1619, the Abbey of Fulda shows Fulda as its seat on Standard and Tactical maps, and its Compact territory has been moved from Plzeň back into Hesse.
- The credits now include a Special Thanks section for members of Bayte Realization, followed by privacy information and a support address. Both sections are available from the main menu and during a campaign.
- Credits now refresh immediately when the interface language changes without restarting, and long library lists wrap cleanly beside licence badges on narrow screens.
- Added 1619 unification routes for Germany (eligible for Saxony, Brandenburg-Prussia, Bavaria, the Palatinate and other German states), Italy, Arabia, the British Isles and the Kalmar Union, and adjusted the minimum proclamation cost floor for early-modern economies.
- Repaired 1619 and 1854 borders across all three map formats: Electoral Palatinate holds Heidelberg with no stray enclave in Western Plzeň, Saxony holds Dresden on Compact, Württemberg and Fulda return from Lorraine and Plzeň, displaced HRE polities are cleared from France, Bohemia, the Netherlands, Spanish Netherlands and Lorraine, Royal and Ducal Prussia split Gdańsk, Elbląg, Warmia and Klaipėda properly, Genoa holds Corsica, Guarani Missions include San Ignacio with a new mission banner, and misplaced holdings of Bamberg in Mali, Bornu on Bioko and Basutoland in Nigeria are corrected. Removed the stray trailing hyphen in the Plzeň region name.
- Neutral-ground repatriation now targets land connected to the capital instead of isolated exclaves and triggers immediately upon peace treaties or revoked military access, clearing stale manual marches and obsolete sea lifts/invasions toward former enemies. Added a Return home order in both the army panel and the mobile/bottom order strip for divisions abroad or stranded on isolated enclaves in peacetime (blocked when encircled by a wartime enemy), a clickable peacetime stranded-divisions alert that focuses the unit, and automatic peacetime return for starving stranded AI formations.
- Fixed coalition peace-conference fairness: totally occupying a small war leader no longer lets a victor annex undefeated allies' territory for free — allied provinces always spend full war score (with an untouched-ally surcharge when unheld), multi-enemy region rows identify each owner, and fully annexing an overlord now cleanly releases its subjects, clears dangling diplomacy/fronts, and closes orphaned parallel wars.
- Laws in early scenarios (1619 and 1854) are now gated by historical era (`Availability.Laws`): 20th/21st-century anachronisms (digital e-governance, carbon pricing, nuclear power, renewables, funded pensions, space programme) are hidden until their era, while six early-modern laws — including Mercenary & Landsknecht charters and Estate levy & land militia — plus faster early-era reserve mustering give small realms real armies to fight with.
- Replaced 37 primitive triangle/diamond flags across 1619 Germany, Italy and Europe (plus 1854 Hamburg) with crisp vector heraldry using six new heraldic stamps (Württemberg stag antlers, 6-spoke Mainz/Osnabrück wheel, crossed Keys of St. Peter, crowned Mecklenburg bull, bishop's crozier, winged griffin) alongside clean heraldic eagles, lions, fleurs-de-lis and fortress gates.
- Cleaned up untranslated 1619 council names ("Frankfurt Rat" → "Frankfurt Council", "Strasbourg Magistrat" → "Strasbourg Council"), replaced the "Generated character" placeholder on the country-selection card with "Appointed at start" across all 12 locales, and improved narrow side-panel tab sizing and ellipsis handling.
- Open campaign events no longer block `Esc`: pressing `Esc` closes every other open panel/modal and opens the pause menu above the event while keeping the unresolved event intact (and unresolved events persist across save/load and reopen immediately on load).
- In offline Android builds, the main-menu multiplayer item is clearly marked as PC-only.
- Fixed Production workspace scaling (`ProductionScreenUI`, `ShellEconomyProductionMethods`): long text inside empty factory pool cards now wraps instead of inflating minimum width and forcing `WindowFit` to shrink the whole window to 70% scale, and replaced the missing `text.primary` colour token (magenta outlet lines) with `text.body`.
- Raised early-era base conscription caps (`95_era_norms.json`, `EraNormsFoundation.cs`): 1619 raised 5× from `1.2%` to `6.0%` (a 70k realm now starts at ~4,205 eligible, ~11,566 under Estate levy) and 1854 raised 2.57× from `3.5%` to `9.0%` (milder than the 1914 total-war peak of `12.0%`). 1914–2024 norms and 2024 golden fingerprints remain unchanged.
- Mobile peace conference (`GlobeBattlePlanInput`, `GlobePlatformHooks`, `PeaceConferenceUI`): fixed Box/Frame marquee selection (`PaintBoxMode` / `TouchTapMode.BoxSelect`) which was previously swallowed by brush painting in `PaintMode`, added a `Map` button beside `Brush`/`Frame` on touch for smooth 1-finger inertial panning (with `TouchTapMode` sync and restore on close), and enabled parallel 2-finger dragging to pan the map seamlessly even while `Brush` or `Frame` stays active (preserving pinch-to-zoom).
- Fleet panel (`FleetPanelUI`, `10_campaign_shell.json`): added vertical scrolling beneath the pinned header/close button, removed hard-coded `148/96px` button widths (moving `Decommission` onto its own full-width row), enabled `ExpandFill` with ellipsis trimming, and switched `hud.fleet_panel` to full-height vertical anchors so fleet controls never clip on phones or narrow screens.
- Android army command panel (`ArmyPanelUI`): selecting your divisions on the map now opens the left army control menu immediately (matching desktop); the manual Roster collapse toggle on the bottom orders strip continues to work.
- Android diplomacy navigation (`DiplomacyScreenUI` and country-targeted entry points): opening Diplomacy from a specific country (country card, map/region owner, situation desk, conflicts, movements, or deal proposal) now opens directly onto that country's dossier instead of resetting to the full country list, while the general Diplomacy button still opens the country list and opening Diplomacy for your own country keeps it selected.
- 1619 `Compact` (10.4k) map (`game/history/provinces/1619/world_compact/10_historical.csv`): moved the Free City of Nuremberg (`NUR`) out of České Budějovice in South Bohemia (`#4162`) back to its real Franconian province (`#4024`, previously `ANS`) and returned `#4162` to the Kingdom of Bohemia (`BOH`).
