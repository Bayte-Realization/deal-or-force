# Deal or Force — PortAlpha 0.10.2.0

8 December 2026 · Windows x64 and Android · Godot 4.8 RC 2 (.NET 10)

You can now negotiate a separate peace, build a governing coalition and support a political party abroad. The new 1986 scenario lets you try a Cold War campaign. The 2024 start adds the war in Gaza and thirteen armed movements.

---

## Separate peace and the cost of a new border

- **Write a treaty clause by clause.** The peace window shows who keeps the land they hold, who pays whom and which regions gain independence. You can make a country a subject, arrange for a leader to step down and name a successor, or have a participant switch sides. You can review every term before signing.
- The AI drafts treaties using the same clauses and prices. Your war score, the enemy’s war weariness and the length of the war determine how much you can demand. Provinces you hold cost less. The capital and land you have yet to occupy cost more.
- **Debt follows the land.** If the settlement gives you a quarter of your neighbour’s population, you assume a quarter of its public debt and arrears. Losing territory lowers the former owner’s opinion of the recipient by 45 points for 20 years.
- After five years, a war ends in a settlement along the front line. Participants receive a warning in the chronicle six months in advance. This applies to wars involving players too.
- After holding at least half the provinces of a region for 180 days, you can call a referendum. Only the provinces you control vote and change hands. The rest of the region stays with its previous owner. The same waiting period applies to the AI.

## Deals, ultimatums and peaceful unions

- Deals can include a guarantee of independence, recognition of a border, the transfer or release of a subject, or an offer to become a subject. A counterproposal retains the terms of the original offer that are still available.
- You can demand that another government hand over a subject or renounce its claims on your territory. The AI can make these demands too. It can even demand your entire country. You decide questions of sovereignty yourself in the diplomatic inbox.
- Fixed the way the AI values cash offers to players. It no longer offers one cent in exchange for giving up territorial claims.
- **Peaceful unions** are available to neighbours that share a primary culture and to small states that emerged from a split. You can ask to join another country or seek its protection.
- When countries unite by consent, the treasury, debts, armies, fleets, construction projects, technologies and subjects transfer to the union. A player whose country joins another continues the campaign in the united state. Other players keep their seats.

## Parties, elections and coalitions

- The popularity of each ideology changes with conditions in the country. Up to six political parties can operate at once, each with a name, an ideology and a share of the vote. Parties can form, split, merge and dissolve.
- Elections give parties seats in the chamber. Coalition partners make commitments to each other, and the balance of parties in the coalition shapes government policy.
- Your country follows the same political rules as AI countries. A setting lets you return to the previous system. The game uses a common set of rules to record changes of government after elections, coups and revolutions.

## Influence abroad

- The Influence section of a country’s dossier shows how much sway each foreign power holds. Aid, trade and cultural ties can increase your share.
- You can launch a culture and media programme, invest or send advisers. Each programme costs money and takes up a slot. Several powers competing in the same country have limited room to expand. AI governments choose programmes according to their personalities.
- Supporting a local party strengthens its ideology. Its party card shows the share of support it receives from abroad. Covert funding can be exposed and provoke a backlash.
- You can bring a country into your sphere of influence, offer it a protectorate or satellite status, or ask it to join a union. Debt and military assistance affect its willingness to accept. The recipient can refuse and can see the consequences in advance. You can also negotiate a land sale, back a breakaway region or seek a plebiscite.
- When deciding whom to pressure, the AI skips stable countries that are free of heavy debt dependence and civil war. If a land neighbour threatens it, the AI can invite a rival power to counterbalance that neighbour. It waits a year after a rejected invitation.

## Two starting dates

- **1 January 1986.** The test scenario has 205 countries with their own borders, leaders, blocs, satellites, wars and period names. The Soviet Union, Czechoslovakia, Yugoslavia, both Germanies and both Yemens are on the map. Standard splits Berlin along the sector boundary, with West Berlin an enclave of the Federal Republic. The game updates older saves to account for the new boundary.
- Events unfold in Aden and Kampala in January. Civil war breaks out in South Yemen on 13 January. In Uganda, the National Resistance Army takes Kampala on 26 January. Warring factions have territory, allies and forces of their own.
- **2024.** The base scenario opens with Serbia selected. The war in Gaza is underway. Thirteen armed movements can fight, receive support and negotiate. Ceasefires cover Idlib and Turkish-held northern Syria. The north has associated state status.

## Economy and production

- Once domestic demand is met, the ministry keeps factories running for export. Unsold goods enter the national stockpile. The rule applies equally to you, AI countries and factories managed by the ministry.
- Opening Production keeps the map at full brightness. Economy and the top bar now agree on the weekly balance. A marker on the balance gauge shows the ratio. Fixed the inflation and debt-to-GDP displays and rounding to one decimal place for percentage points.
- The game settles tribute, levies and subject integration once a week.

## Fronts and controls

- Fronts update as soon as borders change. A whole-border order covers every reachable stretch. Military access through a neutral country no longer extends your front onto its territory.
- The planning bar identifies gaps in the line. Fronts appear on allied territory, and a corner post between two enemies shows both points of contact.
- Settings now has twelve sections, a contents list and search. You can adjust AI aggression and willingness to negotiate from 25% to 400%.
- The console gains 26 commands for inspecting and testing a campaign. Tab completes country and region names. Console help is available in Russian. Multiplayer blocks cheat commands.

## Interface, languages and launcher

- The Draft A design pairs slate panels with brass details. Headings follow the capitalisation rules of the selected language. Hindi and Chinese text uses natural letter spacing.
- This release has full string coverage in twelve languages, including city and region names. The languages are English, Russian, French, Spanish, German, Italian, Portuguese, Turkish, Hindi, Simplified Chinese, Traditional Chinese and Cantonese. The French translation covers about 30,000 lines. The Russian text now uses an informal form of address.
- The launcher supports the same languages. Its language picker shows flags and preserves a saved language choice even when the launcher cannot identify it.
- On phones, French text now handles whole phrases, plurals, currency, colons and non-breaking spaces. Diplomacy filters wrap onto the next line.
- The main menu shows the save date once in your language. Fixed the plural of “week” in Research, the wording of territorial claims in Diplomacy and the sort order the first time you open the country list.

## Fixes and large campaigns

- Corrected Kosovo’s political data and a duplicate entry for the Houthi leader. The game explains why a union cannot proceed when the map is unavailable. Landless countries no longer get stuck in restructuring.
- Performance tests used worlds with 1,000 to 1,759 countries. In the largest test, each region of the 2024 world became a country. Faster lookups and lock-free reads of shared tables reduced the work involved. Country codes can run past 99 per letter. The control calculations matched bit for bit before and after the optimisations.
- Ledger history takes less memory. Saves store technologies in rows of IDs.

## For scenario authors and modders

- Scenarios can supply their own history, country roster, ownership tables, simulation settings and overlays. A generator builds scenarios from rosters. Research uses tables that specify what is available in each era.
- Manifest v2 supports `era_set`, `era`, a content list, `horizon_days`, norms and known flags. The game checks content folders and reads simulation parameters from add-ons in list order. Mods can add languages, settings sections and data in `common/foreign_sway`.
- Foreign influence is the fourteenth simulation stage that a code mod can replace or extend.
- `Tools/SimBench` gains `--split-regions` and `--sway`. `FormableTests` adds checks for parties, influence, eras, Berlin and the scenario generator. Reference results were updated after integration. With the new mechanics switched off, the 2024 check on day 30 matched the previous results.
- The project now supports Linux x86_64 export and builds, XDG folders and Linux font families. This release ships builds for Windows and Android.

## Limitations in this version

- The 1986 scenario is available for testing. The Antigravity team prepared maps, countries, factions, movements, thirteen era norms and name pools for 429 cultures for 1854 and 1619. Those two starts are still unavailable.
- Multiplayer compatibility remains unverified for mods that replace simulation stages.
