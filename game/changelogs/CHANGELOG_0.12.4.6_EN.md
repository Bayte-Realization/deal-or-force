# Deal or Force — PortAlpha 0.12.4.6

In development · 2 January 2027

## Touch controls

- Open diplomacy from a country’s panel or directly from the map. “Declare war” and “Issue ultimatum” now sit side by side. Longer labels wrap to the next line. Both buttons keep the same height.
- Select several divisions on the map to open the full Roster automatically. You can check who will receive your orders straight away, then collapse the list yourself to see more of the map.
- If another flag covers your divisions in the same province on the globe, tap or click it to select your units. This sends no orders.

## Map and clock

- Capital names stay closer to their stars when you zoom out. On crowded maps a name can sit just above or below the marker.
- In observer mode you can see how many game days pass per second.

## Diplomatic relations in long campaigns

- As your campaign progresses, the game keeps a record of past contacts between countries. It now allocates extra memory for details such as loans, alliance offers and crises only when a pair of countries needs it.
- Writing diplomatic records in large campaigns now needs fewer temporary objects. The save format stays the same.

## Compiled mods

- In `DiplomaticRelation`, 68 more fields have become properties. If your C# or F# mod uses any of them or the previously changed `OpinionDrivers`, rebuild it against this version’s `DealOrForce.dll`. An older DLL can throw `MissingFieldException` on first access.
- The modding guide lists the affected members. Ordinary reads and assignments keep the same names. For a value passed by reference, use a local variable and write the result back to the property.

## PortAlpha 0.12.4.4 archive

Order a single ship, see who leads a war at a glance and pick a share of land you can afford in a separate peace. The full entries for 0.12.2.1 follow the changes in this version.

## Shipyards in 1619 and 1854

- You can order a single ship, even if your country has no fleet. Pick a home port and an order size. The yard shows how many ships are in reserve, the first payment, the outstanding bill and when the next ship will be ready if the money holds out.
- Prices and build times change with the era. A standard order for five ships in Scotland at the start of 1619 costs $463,500, with $103,500 due now. In Prussia in 1854, the same order costs $1,854,000, with $414,000 due now. If the treasury runs dry, work pauses until payments resume.
- Ships ready to join the fleet immediately come from a national reserve. Changing ports, disbanding a squadron or reloading a save cannot refill it. Faster construction costs more. A rapid call-up reduces stability.
- If rounding takes a little more from the treasury than a day's work costs, the yard credits it towards future work. The estimate now shows small daily payments too.
- Losing a fleet preserves work already paid for. Merging fleets can no longer change the contract. We corrected launch dates and when the AI can rebuild a lost fleet.
- Automatic orders for existing fleets now draw the same materials from stock as manual orders. This applies to your ministry and to other countries.
- Aberdeen and Danzig have new port decisions. Look for distinct sailing ships and steamships on the map.

## Early campaigns

- In 1619, Bamberg and Hohenlohe now have their own provinces on the Tactical map. The Compact map restores land to 18 states and moves Geneva from the outskirts of Constance to Lake Geneva. These starts have 18,495 and 10,389 provinces respectively. Older saves keep their original grids.
- Clicking through to a capital from news, trade or the multiplayer lobby now takes you to the province with its marker.
- Countries start with different revenue rates. Moving the capital, appointing ministers and setting up spy networks now have lower minimum fees. The cost of caring for the sick depends on the size of the economy and the severity of the outbreak.
- The game now estimates initial demand once it knows which regions each country owns. We added sources of cotton, fish, metals and other goods, along with workshops and arsenals. Check the market to see who produces a good and where your imports come from.
- In new early campaigns, further deposits come into production as markets develop. Mods can set deposits and tax rates.
- Starting forces use the scenario's own figures. We revised seats of government, garrisons, ports and names of countries, regions and cities. We corrected ownership of Alaska in 1854 and Edinburgh on the compact map.
- The chronicle uses the date of the event. Dispatches on the outcome of world crises now read correctly in older saves too. The semiconductor race can no longer start in the seventeenth century.
- In 1619 and 1854, 49 councils and other governing bodies now appear under their own names, without a personal age or portrait. In 1619, Geneva is headed by its syndics.
- Sending troops into a foreign region without declaring war requires ready units, a route and grounds for intervention. A shared culture alone no longer lets a neighbour take a peaceful region. A claim to one part of a divided region does not extend to the next.
- The owner gets a warning about foreign troops and the time left before a possible vote. An alternative annexation order can no longer bypass an agreement. Local ties and chance affect the result announced after a vote under occupation.
- A region’s owner can refuse a troop entry request straight away. The garrison stays in place and the owner keeps control while a reply is pending. An unanswered request expires after seven game days and counts as a refusal.

## Peace and government

- A separate peace can transfer up to 100 points of land in each direction. Divide the area in square kilometres by 25,000, add the population in millions, then round the total up. The limit also applies under full occupation. Pick a smaller share and check the new border on the map before signing.
- Select the land in an accepted deal to find it on the map, even after a regional merger. New dispatches let you step through all the regions that changed hands. You can also limit map searches to regions.
- A region gradually loses its loyalty to a former ruler. If that country returns, some of the old rule acceptance may remain. The conqueror does not inherit it.
- The domestic crises panel explains imperial overstretch, how far the burden has to fall to reduce the penalty and what you can afford to do. An autonomy charter gives a year's relief.
- In the 1986 campaign, subjects weigh local conditions before rebelling. We adjusted how long outside support lasts and when overlords review each relationship. Simultaneous uprisings can no longer draw a subject into both sides through automatic calls to arms.
- A small landing no longer fuels unrest across a whole country every week. Pressure on the government depends on how long the invader holds ground and how many people live there.
- The production panel separates shared capacity from priority lines. Open the ministry's calculation to see why it did not open a line and which inputs are scarce. Goods drawn from stock no longer count as current output.
- A single priority line can use some capacity that would otherwise make goods with no buyers. It still needs workers and materials.
- You can protect any of six spending categories for 90 days and leave the rest of the budget to the ministry. Lift a restriction whenever you like. When choosing a building, the ministry takes available labour, power and work already under way into account.

## Map, armies and stability

- Fixed a crash where two simultaneous route searches could enter a loop and exhaust memory. If the Windows game exits unexpectedly, a recovery window can open your logs and saves or restart with safer map settings.
- Fixed missed diplomacy clicks while time was running. The game checks the recipient, terms and price again before sending an offer.
- The war entry in the briefing shows the score and which side leads. Allies see the score from their side.
- Preview an attack under Orders to see who can enter the first line, who stays in reserve and where terrain limits the attack. Previewing gives no marching orders.
- When two wars share a border, both show the front. The AI assigns troops to each shared stretch only once. We corrected the counts of soldiers, losses, prisoners and loaned formations during mobilisation and when splitting units.
- Military access now lets a fleet pick up troops from a friendly coast. Automatic embarkation checks your own ports first.
- Corrected province connections at the borders of Pakistan, Iran and Afghanistan, and of Togo, Burkina Faso and Ghana. Loading a save preserves the army's province number even when the outline has changed.
- On all four maps, two tiny pockets west of Sukhumi now form part of the neighbouring Abkhaz province in new 2024 campaigns. Existing campaigns keep their provincial layout and borders.
- Borders obscure less of small countries at regional zoom. On touchscreens, tapping water next to a tiny island offers a button to select it. Leaving a campaign frees more map textures.
- The map and region panel now use the same name for a country after a change of government. Events about reclaiming land show the rebel state’s name in place of its internal code.

## More changes in 0.12

- Leaving World mechanics returns to the workshop. The neutral 1986 start is below the historical one. Create a scenario in a mod, edit diplomatic relations and set a country’s starting revenue rates.
- The archive uses the date and country name in the save. Your own titles stay as you wrote them.
- In the campaign archive on the main menu, choose Export to save a copy of a campaign, including an earlier save. Choose Import to preview the country and date. Once you confirm, the campaign gets a new slot. Your original stays intact.
- On Android the game checks that the destination file is empty and verifies the copy after writing.
- Minimise an event and reopen it from the reminder. Minimising leaves the decision pending. The deadline still approaches if time is running. The illustration stays in the article. The separate full-screen viewer has been removed.
- The division list uses more of the phone screen. Selection by type opens separately. Fire support arrows track their positions as you move the camera.
- The editor can export scenarios with troops that have no assigned province. In 1854 this keeps all six Moldavian and Wallachian formations.
- The new Geographic map has 34,000 provinces, larger polar provinces and a more even density. Existing map options remain available.
- Arabia now uses different names after a change of government. We revised Syria's opening conflicts, passage through straits, capital moves, requests to the player and the rules for ending a lease early.

## PortAlpha 0.12.2.1 archive

The original entries for 26 and 27 December follow in full.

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
