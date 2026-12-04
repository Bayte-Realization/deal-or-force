# Deal or Force — PortAlpha 0.9.3.7

4 December 2026 · Windows x64 and Android · Godot 4.8 RC 1 (.NET 10)

**PortAlpha 0.9.3.7** (Android `versionCode` 24 → 25) fixes the phone interface that 0.9.3.6 broke. On Windows it is the same game as 0.9.3.6 under a new number.

---

## The phone interface

- **Text on a phone is as on a PC again by default.** In 0.9.3.6 all small text on a phone grew by default (16 canvas pixels instead of its former sizes). Windows laid out for a monitor could not hold it: the Scenarios & workshop window ran past the bottom of the screen and cut off the whole workshop, the country picker's dossier and lists were clipped, and the workspaces overflowed. The default is now "as on a PC", and larger text stays a choice: Settings → Picture → "Text size on a phone". Larger sizes will be comfortable once each window has a layout of its own for phones.
- **The Scenarios & workshop window scrolls on a phone** instead of being cut off at the bottom.
- **The larger buttons of 0.9.3.6 stay:** menus, the country picker, World mechanics, pause, settings, window crosses, the speed bar.
- A player who chose larger text in 0.9.3.6 keeps that choice; everyone else gets the old size back by itself.

## Other

- **The Android repository's licence** is now the same GNU GPL v3 (or later) as the game's.

## Known and not verified

- On phones the diplomacy, economy and army workspaces are still laid out for a computer, and the captions on the campaign's top bar are cut short with an ellipsis.
- With larger text ("Larger", "Large", "Largest") windows laid out for a monitor can still overflow.
- Windows and Android builds of 0.9.3.7 were made on 4 December but are not published yet: they are not on itch.io or in any store.
