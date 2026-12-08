# Deal or Force — PortAlpha 0.10.2.0

8 December 2026 · Windows x64, Linux x86_64 and Android · Godot 4.8 RC 2 (.NET 10)

**PortAlpha 0.10.2.0** (Android `versionCode` 29 → 30): peace can be signed as a written treaty; parties,
elections and coalitions in every country, the player's too; influence abroad that ends in ultimatums, satellites
and land; the 2024 conflicts of Gaza and Syria; the Draft A look of the interface; twelve languages at 100 per cent,
the launcher included; a test version of the 1986 scenario; and an engine measured with up to 1,759 countries.

---

## Peace as a written treaty

- **A separate peace is a treaty of clauses.** Ground goes to each holder, money changes hands, a country can be
  made a subject, regions can be released, a leader can leave with a successor named, and a side can change sides.
  You write the treaty in the peace window and see every clause before you sign it.
- **The computer writes the same treaties** with the same clauses and the same prices. Two rounds of review fixed
  the cases where a clause was priced differently for a human seat and for the computer.
- A cheque to a human seat is now priced like the computer's: a recognised border no longer costs one cent.

## The economy and production

- **The ministry keeps plants working for export** when the home market is covered. What stays unsold goes into a
  national stock instead of being thrown away. The same rule serves the player, the computer and the ministry.
- **The Production window no longer shades the map** behind it.
- The economy window shows the weekly balance that the top panel shows; the balance meter is a ratio with a marker.
- Subjects' tribute, levy and integration are settled weekly, not every day.

## 2024: Gaza, armed movements, Syria

- **The war in Gaza** is in the 2024 world, with **thirteen armed movements** that fight, receive support and
  can be talked to.
- **Idlib and the Turkish-held north of Syria** are under ceasefires: the north is an associated state, not a
  client at war.

## Parties, elections, coalitions

- **Every ideology has a popularity** that moves with the country's life. **A country has up to six parties**: they
  are founded, split, merge and dissolve, and each has a name, an ideology and a share of votes.
- **Elections are held from the parties**: votes, seats, coalitions, the course of the government taken from the
  coalition, the chamber from the seats, and partners' promises.
- **A player's country has the same politics** as the computer's. A setting switches it off if you prefer the old
  way. Every change of regime goes through one door, so a coup, an election and a revolution leave the same traces.

## Influence abroad

- **Sway stakes.** A country holds a stake of influence in another; it grows by aid, trade and culture, and shows in
  the dossier's new Influence block.
- **Programmes** you can start in another country: culture and media, investment, advisers. Each has a price, a
  place and a crowding limit, and the computer chooses them by its character.
- **Support of parties and covert funding** link influence to the new parties: pull of an ideology, exposure and
  backlash when the funding comes out.
- **Subjugation and land through influence.** Ultimatums the other side may refuse; the ladder sphere, protectorate,
  satellite, union; land by sale; a sponsored splinter or a plebiscite. The computer asks only solvent, steady
  countries, invites a counterweight only against a neighbour and waits a year after a refusal.

## The interface, languages and the launcher

- **Draft A style** for the interface: slate panels and brass accents, capitals in titles that follow the language,
  no letter spacing for Hindi and Chinese.
- **French is complete** (about 30,000 lines), the Russian text was overhauled in the informal register, and
  **twelve languages stand at 100 per cent** (Spanish, German, Italian, Portuguese, Turkish, Hindi, Simplified and
  Traditional Chinese, Cantonese among them), city and region names included.
- **The launcher speaks every language of the game** and has a language picker with flags; an unknown language is kept.
- Phone fixes in French: whole phrases, plurals, colons and currency, no-break spaces; diplomacy filters flow
  instead of clipping.

## Eras and scenarios

- **A scenario brings its own world** (history folder, roster, ownership, defines, overlays); 2024 is unchanged.
- **A test version of the 1986 scenario** is playable: its countries, borders and wars, names of the time.
  **Berlin is two provinces** along the sector line and West Berlin is an enclave of the Federal Republic; old saves
  are carried over.
- **Groundwork for eras** (not a new mode yet): the 2024 reference set, manifest v2, the scenario generator from rosters,
  and tables that say what is available in which era; research reads them.
- **1854 and 1619:** Antigravity's world data (maps, polities, factions, movements, thirteen era norms, name pools for
  429 cultures). These worlds are not playable yet.

## Speed

- **The engine was measured with 1,000 to 1,759 countries** (every region of the 2024 world a country). Loops that
  grew faster than the country count were indexed, shared caches are read without locks, and tags run past 99 per
  letter. Results are bit-identical to before.
- The history of the ledger takes less memory, and technologies are saved as rows of ids.

## Fixes

- Fronts follow the map at once; whole-border fronts take every reachable stretch; the planning bar names unheld
  contact; lines are drawn on allies' ground; a corner post between two enemies draws its edge to both.
- The diplomacy list sorts correctly on its first open; the console help is in Russian; Kosovo's politics row (`KOS`);
  a duplicate Houthi ruler; a refusal without a map says why; percent points keep one decimal.
- Landless nations no longer get stuck in restructuring.
- Linux x86_64 export and build path, XDG folders and font families are in.

## For modders and tools

- **Manifest v2:** `era_set`, `era`, a content list, `horizon_days`, norms and known flags; content folders are
  resolved and validated; defines come from add-ons in list order. Mods may add `common/foreign_sway`.
- **The fourteenth simulation pass** (foreign sway) joins the passes a code mod can replace or decorate.
- `Tools/SimBench` gained `--split-regions` and `--sway`; `FormableTests` gained suites for parties, influence, eras,
  Berlin and the scenario generator.
- Recorded values of the tests were read again on the merged world; with the new switches off the 2024 day-30 values
  equal those before.

## Known

- The 1986 scenario is a test version; 1854 and 1619 cannot be started yet.
- Mods that replace passes are still not certified for network games.
