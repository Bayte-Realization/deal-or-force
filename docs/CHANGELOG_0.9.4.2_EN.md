# Deal or Force — PortAlpha 0.9.4.2

5 December 2026 · Windows x64 and Android · Godot 4.8 RC 1 (.NET 10)

**PortAlpha 0.9.4.2** (Android `versionCode` 27 → 28): windows fit the screen at any interface size, the interface size changes when you let go of its slider, the windows give their pages more of a phone's height, and a proclaimed Indochinese Federation flies its own flag.

---

## Windows fit the screen

- **The interface size can no longer squeeze a window.** The interface size makes everything the interface draws larger, and the room a window has smaller by the same factor. A phone has 720 canvas pixels of height at 100%, so at 175% it had 411. The settings window then had room for its head, its tabs and its buttons, and its list of settings was a strip 15 pixels tall.
  - No interface size leaves less than 600 canvas pixels of height or 1080 of width now. A monitor keeps 75–175%; the S22 stops at 120%, a 16:9 phone at about 118%.
  - The slider shows the range this screen has and says why it stops there. A size saved on a larger screen is kept and used up to that limit.
- **The interface size changes when you let go of the slider.** At every step of a drag the whole screen was redrawn at another size, and the slider ran away from the finger that was moving it. The number follows your finger; the screen changes once you let go. Keys still change it at once.
- **The main menu draws at the chosen size from the start.** It stayed at 100% after every start until a campaign applied the size.
- **The last guard.** A window whose content cannot shrink to its room is drawn smaller as a whole (down to 70%) instead of running past the screen. The game log names it (`WINDOW_FIT`).

## More room for the page

These apply on a short canvas: a phone at any interface size, a monitor from about 135%. A monitor at the ordinary size is unchanged.

- **A window's tabs stand in its head.** When they fit beside the title and the buttons, the tabs or shortcuts move into the head's own line, in two rows where two are no taller than the head's buttons. If they do not fit, they stay in their own row under the head, and the window's purpose sentence stands beside the title on one line (the whole of it is in its tooltip).
- **Workspaces reach the bottom of the screen.** An open workspace covers the map, so it now covers the map modes and the army strip too: 64 more of a phone's 720 pixels for the page. They are back when the workspace closes.
- **Tighter frames.** Windows have two thirds of their margins and at most 7 pixels between rows. The explanations under section headings keep to one line.
- **Diplomacy.** On a phone the page of the country you look at had 109 pixels for what it showed; it has 277 now, enough for most of a page without scrolling. The country list shows half as many rows again.
  - The shortcuts stand in the head's line.
  - The count of countries and the era stand over the list.
  - The country's figures stand beside its flag.
  - The side columns are measured against the room the window was given. They used to be measured against its current width, which they themselves made wider: they grew to their limits and pushed the window and its close button past the right edge of the screen.
- **Trade** no longer runs past the right edge of a 16:9 phone: its instructions column takes a share of the width instead of a fixed 560 pixels. On a short canvas the partners are listed under the goods in one scroll, and the three strategic goods head the instructions column. Two lists sharing a phone's height had been 119 and 58 pixels tall.
- **The Ledger** scrolls its charts instead of running past the bottom of the screen.
- **The Situation room** puts its soundtrack and its button on one line and its filters in the head.
- **The Book of War** scrolls the experience figures with the books on a short canvas.
- **The main menu** fits a short screen: at 120% on a phone its lower buttons (settings, language, credits, exit) stood under the bottom edge; the logo gives up height first now. Its settings window was a fixed 940 by 660 pixels and fits as well.

## Indochina's flag

- **A proclaimed country's flag shows in the top corner at once.** The corner redrew its flag only when the country's tag changed, and a proclamation keeps the tag. Vietnam that had formed the Indochinese Federation still flew Vietnam's flag in the corner, while its army counters flew the federation's. The corner now redraws when anything its flag depends on changes: a proclamation, a new government or ideology, a drawn flag, becoming somebody's subject.
- **The Indochinese Federation has a flag of its own.** The old picture used the red-blue-red bands of Laos's flag with a small star on a half disc, so on an army counter it looked like Laos. The new one has Vietnam's red, the blue of Laos and Cambodia at the hoist, and three yellow stars, one for each member. A federation formed by the computer flies it too.

## Checks

- **The fit pass** (`DOF_TOUR_FIT=1` in the screens tour) measures every workspace, every settings page and the pause menu at the interface sizes asked for. For each window it records how tall the scrolling body is, which bodies are squeezed under 120 pixels, and what stands outside the screen. `DOF_EMULATE_PHONE=1` lays a PC run out as the S22 lays the game out: a 1560 by 720 canvas and the touch profile.
- **The release check measures the same.** At 175% on a monitor (a canvas 617 pixels high) Diplomacy, Trade, the Ledger, the Situation room, Research, Conflicts, Laws and every settings page must have no squeezed body and nothing off the screen.
- Closing the Production screen before it had ever been opened no longer throws an error.

## Known

- At 120% on a phone some workspaces still give their page only a third of the window (Research, Laws, Long-range forces). The shell's top bar keeps 118 pixels at any size.
- On a phone the diplomacy, economy and army workspaces are still laid out for a computer, only tighter.
- The two settings windows (the main menu's and the campaign's) are still built separately.
