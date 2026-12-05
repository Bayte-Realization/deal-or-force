# Deal or Force — PortAlpha 0.9.4.1

5 December 2026 · Windows x64 and Android · Godot 4.8 RC 1 (.NET 10)

**PortAlpha 0.9.4.1** (Android `versionCode` 26 → 27): every window in the game shares one style, production methods are where you look for them, megaprojects explain themselves, and mods and the phone get their fixes.

---

## One style for every window

- **The old workspaces look like the new shell.** Diplomacy, state affairs, production, long-range forces, trade, research, wars and about thirty other windows sit on the same brass plate as Economy and the region panel, with the same buttons, tabs and sections.
- **A window's head is one row.** The title, the sentence saying what the window is for (in full, never cut short), the buttons on the right, then one thin rule. The frieze, filigree, corner ticks and engraved band are gone: on a phone the old head took a sixth of the screen.
- **Titles without capitals.** "Diplomacy", not "DIPLOMACY"; "State affairs · Vietnam", not "STATE AFFAIRS · VIETNAM". Country names are no longer set in capitals.
- **Sections** are one line: the caption, a rule, the figure on the right. The old medallion on a line of its own is gone.
- **Tabs** are folder tabs, as in the shell: the open one is joined to its page.
- **Buttons** are the shell's plates: dark for an ordinary button, brass for the primary one. Hovering lights them, pressing darkens them, and a disabled button fades.
- **One heading face:** the bundled Source Serif 4 instead of a system Georgia, so two windows side by side no longer use two different serifs.

## Production methods

- **The methods are on the Production screen too,** not only at the bottom of the Budget tab, where nobody found them.
- For each kind of works you see:
  - how many buildings the country has and which method runs now;
  - what each method uses and makes per building on top of the baseline;
  - what a locked method needs and how much of it the country has: "Requires literacy of at least 80%; the country has 74%". This was only in a tooltip before, and a phone has no tooltips.
- The explanation says it plainly: a method applies to every building of the kind; switching is free and instant; the price is the extra goods and power, and when they run short the gain shrinks. A method needs the country's literacy and productivity, not research, as the old "Industry technology" caption suggested.
- "Jobs −34%" is now "Labour need −34%": a method lowers how many workers it needs, which helps when hands are short, but it frees nobody.
- Rows for works the country does not own are gone.
- Another country's methods are read-only: a press used to switch the player's own.
- A method the player chooses now holds for as long as the industry ministry holds its own choices (180 days). A delegated ministry used to undo it the following month.

## Megaprojects

- **One name:** Megaprojects. The window, its card in Economy, the mechanic switch and the industry ministry called them four different things (Strategic Megaprojects, GRAND PROJECTS, Grand projects, national projects).
- **An alert when a stage waits to be paid.** A megaproject stops after each stage until it is paid, and it used to hold the only slot without a word. Now the alerts show "A megaproject waits for stage N" with the price, and the alert opens the megaprojects.
- **The whole bill on the card:** the three stages and their days added up, and the total with a partner from stage 2. The card used to show the first stage alone.
- **A cancel refunds each side its own money.** The host used to get part of the partner's payment back as well.

## Convenience

- **A swipe over a slider on a phone no longer changes your taxes.** Touching a slider's track jumped it to the finger, so swiping down the budget quietly set the line the swipe began on. A slider now moves by its grabber, and a swipe scrolls the page. This covers every slider, including future ones and those in mods.
- **The Production window scrolls on every screen,** not only on a phone: with the production methods it is taller than a monitor.

## Performance

- **Fewer map stalls on a phone.** These changes are to the display only and do not change simulation results:
  - trade routes are planned within 2 ms a frame, and one a frame on a phone: a single frame used to spend up to 82 ms on them;
  - event pulses run on the shader's clock, and shader parameters set on every frame no longer make garbage;
  - looking flags up again for army counters stops after 1 ms a pass instead of eight lookups;
  - at speed 4 and above the alert column rebuilds at most once a second when only the armies on the map have changed. A new day, a war, an event, a player's action or a pause still rebuilds it at once;
  - the diplomatic inbox count walks the relations once instead of four times.

  The gains are estimated from PC measurements and earlier S22 logs; this build was not measured on the phone.
- The frame log marks windows the game held to a low rate itself because the window had no focus (`background_paced`). Such windows used to read as stalls.

## Modding

- **Six data folders load from mods again:** `mechanics`, `mechanic_presets`, `diseases`, `disasters`, `situations`, `ambitions`. The game read them from the base game only, although the guide and the mod studio said otherwise, and diseases and disasters the studio wrote into a mod were gone after a restart. Replace and exclude paths now work for them too, and a disabled mod leaves nothing behind for the rest of the session.
- **A budget line merges field by field.** A mod that changed only `yield` on `income_tax` used to reset the whole line: the tax became a flat 20% with no slider, no neutral rate and no growth effect. Now only the named fields change; a `scale` or `effects` block is replaced whole.
- **Errors name the mod and the file** (`mod/common/folder/file.json: …`). A quoted number is now an error in one field and the rest of the file loads; the file used to stop there with a .NET message. The mod manager shows the error count.
- The modding guide (EN and RU) has a "Budget lines" section covering:
  - which ids are stored on the country itself;
  - that `debt_interest` is the key rate;
  - which lines the finance ministry manages, and its `Staff*` defines.

  The claim that every define lives in `Defines.cs` is corrected.

## Known

- The shell's own screens still set their fonts and colours by hand; moving them onto the shared style helpers is the next step.
- On a phone the diplomacy, economy and army workspaces are still laid out for a computer.
- After a change of language in the middle of a campaign, some captions of the Economy screen (its head, tabs and section titles) stay in the old language until a restart.
- The new finance and industry ministries work for the player's country. Computer governments still run their budgets and production the old way.
