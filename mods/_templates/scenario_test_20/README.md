# A test world of twenty countries

The world the generator builds from a roster and a `country_merges` table (eras step E9a): 2024's
map shared out among twenty countries, one per UN subregion. The eras' core steps and each new
scenario are first built and measured on a world of this size; nobody plays it.

- `scenarios/test_20_countries/scenario.json` - the manifest: `history`, `history_inherits`,
  `roster`, `country_merges`, `flags`, and `"listed": false` (tools find it by id).
- `history/countries/test_20_countries/00_roster.csv` - the twenty countries: nineteen of the map
  and one the world adds (`new`), the Western European Union.
- `history/countries/test_20_countries/01_country_merges.csv` - who takes the rest, in the format
  the second studio writes for 1986: `rule_type,match_key,owner,controller` and notes.
  `tag_merge` hands a country of the map whole to another (`none` for nobody, itself to keep it);
  `state_override` one region by id; `province_override` one province by number or by
  `"@longitude,latitude"` (quoted: it holds a comma). A controller other than the owner holds the
  ground under occupation. Generated from `game/map_data/source_tables.json`.
- `history/countries/test_20_countries/20_politics.json` - six governments; the rest keep the
  map's default.

The figures of a merged country are its members' summed (people, economy, treasury, reserves),
because a country's figures move with its regions; a world that writes a figure in
`history/countries/<folder>` opens on that figure instead.

Check it: `FormableTests --scenario-only test_20_countries`,
`SimBench 365 1 --scenario test_20_countries` and `SimBench 1825 1 --scenario test_20_countries --era-trace`.
