# Language template

A language is a folder of data. Copy this directory out of `_templates`, give the folder and the
manifest a unique id, set `"enabled": true`, and start the game: Polish is on the language list in
Settings → Interface, with its flag, and the English menu says "Leave the game".

- `localization/polish/_language.json` says what the language is: its name in itself and in
  English, the flag (a country tag from `gfx/flags`), the culture for numbers and dates, the plural
  rule (`one-other`, `slavic` or `single`), the typefaces for its script and its direction (`ltr`
  or `rtl`).
- `localization/polish/*.json` hold the text. A line not written yet shows in English.
- `localization/english/zz_language_mod_wording.json` changes one line of a language the game
  already has. A `_language.json` in an existing language's folder changes only the fields it
  names, e.g. `{ "flag": "BEL" }`.

The full guide: `docs/MODDING_GUIDE.md`, "Languages".
