# A scenario with a world of its own (1986 skeleton)

The skeleton of a scenario that brings its own world: its own history folder, country list and
borders, built by the same generator as the 2024 world. It exists to prove the scenario pipeline
end to end; it is not the 1986 scenario.

- `scenarios/test_1986_skeleton/scenario.json` - the manifest: `history`, `history_inherits`,
  `roster`, `ownership`, `flags`, `defines`, `exclude_paths`, and `"listed": false`, which keeps it
  out of the scenario list (tools still find it by id).
- `history/countries/test_1986_skeleton/00_roster.csv` - every country of the world. `new` adds a
  country (the Soviet Union merges the fifteen republics; the German Democratic Republic takes the
  five eastern Lander); a country of the map that is not listed does not exist.
- `history/<category>/test_1986_skeleton/` - the countries' figures, politics and rulers, the
  blocs, the opening war, the armies and fleets, and the nuclear club (`history/deterrence`).
- `history/provinces/test_1986_skeleton/ownership.csv` - province rows over the map: West Berlin.

Check it: `SimBench 365 1 --scenario test_1986_skeleton` and
`FormableTests --scenario-only test_1986_skeleton`.
