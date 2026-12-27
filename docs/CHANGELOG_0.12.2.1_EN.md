# Deal or Force — PortAlpha 0.12.2.1

## 27 December 2026 · in development

### Scenarios and editors

- Try the neutral 1986 start for the armies and borders of the period without active wars, blocs or subject ties. The historical start is a separate choice.
- Close World mechanics with Done, the close button or Back to return to the workshop.
- In Country and history, open a built-in scenario and save a mod copy. New copies use the regular scenario files and `history` directories. Existing projects keep their format. A snapshot of a running campaign still uses `world.json`.
- Open a country's list of ties to edit or remove existing treaties, trade terms, truces, guarantees, alliances and other relations. The map editor also exposes the detailed fields for a pair of countries in a snapshot.
- Reopening a scenario now restores inherited history. The border editor writes province owners and controllers to the correct map.

### Map and army

- More country names stay visible when you zoom out. Fog edges are smoother. The rules for spotting enemy forces have stayed the same.
- If counters in one province overlap, the long-range unit moves to a free spot on the map. A line points to its actual base.
- The army panel has one roster and details for the selected division. Open Plan on the bottom order bar for Eraser and Clear plans.
- On phones, recruitment, construction and division lists have more room. Long country names wrap in diplomacy. Hover over a flag or an organization symbol, or touch and hold it for a short profile.

### Diplomacy and influence

- The panel on the right tracks current relations, mission duration and expected progress. The forecast reflects a funding shortfall or a mission that will end before it reaches its limit.
- Open Influence in your own country's diplomacy screen. Restrict another power's programmes or spend political points over time to reduce its influence. The movements view shows local support and the price and effects of your response.
- Diplomatic offers and world news have separate tabs. Hide folds the dispatch away. You can still read older messages.

### Economy

- Buildings need fewer workers. The base requirement per level of an electronics plant fell from 600,000 to 30,000. The final number depends on the region, technology and production method. Check how much of the output has buyers before you build.
- Open the named loans panel in public finance. Compare national and movement lenders, delayed payments, customs revenue payments and an education discount. Check the cost and first due date before signing.
- Members can put a loan from their organization's common fund to a vote. Debts and the next payments appear on the right. Select a lender to make an early payment.
- When a country loses its last territory and becomes a movement, its former state debt is written off. Temporary occupation does not trigger a write-off. Older campaigns with a landless movement carrying state debt are repaired on load.

### Multiplayer

- In the room code mode, the host creates a room and shares an invitation. Everyone connects to the same server. Playing over the internet requires a running WSS relay. This build ships without a public server.

## 26 December 2026

### Map and orders

- Closing the long-range forces panel clears the selection and its range. Clearing the selection works even while the next turn is being calculated.
- Choose All ranges to inspect reach and routes without selecting a target. Drag a box to select divisions and artillery together.
- Set military counter size independently of map detail. Touch screens default to 20% larger counters. The tap target follows the visible counter.
- You can preserve map detail while panning and zooming. This can lower the frame rate on slower devices.

### Playing on a phone

- The compact top bar shows the treasury, stability, reserves and political weight. Tap Economy for GDP, population, debt and inflation. During a war, its indicator remains on both pages.
- Tap Briefing to expand your priorities. Mail and News sit alongside it. Calm sends unrelated events to the journal. Nuclear strikes and urgent offers to you still carry warnings.
- The clock shows whether time is running and which speed is set. Touch controls have new symbols and shorter hints. Paging buttons help you move between settings categories.

### Scenarios and mods

- The neutral 2024 start keeps the map, countries and forces. Diplomatic ties develop during play. The historical 2024 scenario remains available.
- The map editor lets you start neutral and add your own treaties and wars. New projects keep those rules in separate files under `history/diplomacy` and `history/conflicts`.
- The workshop checks for outside changes before saving. Content and translations are saved together.
