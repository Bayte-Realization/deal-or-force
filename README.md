[English](README.md) · [Русский](README.ru.md)

# Deal or Force

**Deal or Force** is a grand strategy game by Bayte Realization. Lead a country, join a political movement or watch the world in observer mode. A campaign can continue across eras.

Version **PortAlpha 0.12.4.6** is in development. The public download on itch.io may still be an earlier version.

[Play on itch.io](https://bayte-realization.itch.io/deal-or-force) · [What's new](docs/CHANGELOG_0.12.4.6_EN.md) · [First campaign](docs/TUTORIAL.md) · [Build from source](#building-and-running) · [Make a mod](#modding) · [Report a bug](#found-a-bug)

![Europe on 1 January 1854 with the Kingdom of Prussia selected](docs/screenshots/0.12.4.4/campaign-en.jpg)

## Choose a starting year

- **1619 · Scotland.** In Aberdeen, compare the cost of one ship with the deposit for a squadron. If the treasury runs dry, work at the yard stops.
- **1854 · Prussia.** Inspect the Baltic ports. Choose where your next ship will join the fleet and how much you can afford to spend.
- **1986 · The balance of power.** Play as a satellite state. Renegotiate your ties to the bloc or decide whether to risk a revolt.
- **2024 · Trade.** Choose a country that imports food. Follow a shortage from the market to the budget, then try negotiating a supply agreement.

Both 1986 and 2024 have neutral starts as well. Choose map detail separately. In the base game, **both 2024 starts** have 10,368 provinces on Compact, 18,491 on Tactical, 33,998 on Geographic and 34,138 on Standard. Other years can have different counts.

## Play the game

- **Windows x64** · Extract the whole ZIP and start `Deal or Force Launcher.exe`. The launcher shows the changelog and helps you find the logs after a crash.
- **Linux x86_64** · Extract the archive and run `./"Deal or Force.x86_64"` from the game folder. See the [Linux guide](docs/LINUX.md) for executable permissions and troubleshooting.
- **Android ARM64** · The itch.io and Google Play editions store saves separately. Check which edition you have before updating.

**Moving a campaign between editions.** In the original app, open **Load campaign → Current saves**. Choose **Export** and save a new `.dofsave` file. In the new app, open **Load campaign → Import save**, select the file and check the country, date and map. Load the imported campaign to check it. Each file holds one campaign. Keep the original app and its data. If **Export** is missing, see the [transfer guide](docs/CAMPAIGN_TRANSFER_0.12.4.4_EN.md).

[Player guide](docs/PLAYER_GUIDE.md) · [Network play](docs/NETWORK_MULTIPLAYER.md) · [Android source for 0.12.4.4](https://github.com/Bayte-Realization/deal-or-force-android/tree/bd13575c147238a0864c84941bf4550dbe11b132)

## What's new in 0.12.4.6

- **Touch diplomacy.** **Declare war** and **Issue ultimatum** sit side by side in the country panel and the map menu. Long labels wrap so you can read both options.
- **Selecting divisions.** On a touch screen, select several divisions on the map to open the full **Roster**. You can collapse it once you have checked the list.
- **Long campaigns.** The game now allocates memory for details such as loans and crises only when a pair of countries needs them.

If your C# or F# mod uses the [affected members of `DiplomaticRelation`](docs/MODDING_GUIDE.md#preparing-compiled-mods-for-qa82), rebuild it against the new `DealOrForce.dll`.

[0.12.4.6 changelog](docs/CHANGELOG_0.12.4.6_EN.md)

## Highlights from 0.12.4.4

| The cost of a new squadron | Choosing land in a separate peace |
| --- | --- |
| ![The shipyard breaks down payments and dates for a five-ship order](docs/screenshots/0.12.4.4/yard-en.jpg) | ![The terms panel and map show the proposed border before signing](docs/screenshots/0.12.4.4/peace-en.jpg) |

- **Shipyards.** Order a single ship even if you have no fleet. The yard shows the deposit, remaining payments and the next launch date. Prices and construction times vary by era.
- **Troops in peacetime.** Choose **Request entry** to ask a government for permission to send troops into a region. Consent transfers military control, while the legal owner stays the same. A refusal or an unanswered request means no entry and no war.
- **Finding land you bought.** Open the accepted deal in your inbox and select **Map** to highlight the transferred provinces. In **Where to → Regions only**, search for part of the name or the English name in the deal. Older saves may lack the exact location.
- **Events.** Minimise an event to inspect the map, then reopen it from the reminder. If the clock is running, the deadline still counts down.
- **War and peace.** Check the news for the leading side and war score. In a separate peace, each side can transfer up to 100 points of land, even after full occupation. Preview the border before signing.

[0.12.4.4 changelog](docs/CHANGELOG_0.12.4.4_EN.md) · [0.12.2.1 notes](docs/CHANGELOG_0.12.2.1_EN.md) · [Player and AI rules (Russian)](docs/PLAYER_AI_PARITY_2026_11_18_RU.md)

## How the campaign works

Factories compete for labour, energy and materials. A ministry can manage production or investment for you. Before dedicating factories to one product, check what they already make for the rest of the economy.

A region can stay loyal to a former government, negotiate autonomy or break away. Watch local support and the finances of the central government. On the front, terrain and supply limit how many divisions can fight at once.

Deal or Force is a solo project developed with AI assistance.

[YouTube](https://www.youtube.com/@BayteRealization) · [X](https://x.com/Bayte_R) · [TikTok](https://www.tiktok.com/@bayte_realization) · [Telegram](https://t.me/+39SNXyA92aBmYzhi) · [devlog](https://bayte-realization.itch.io/deal-or-force/devlog)

<details>
<summary>Earlier releases and screenshots</summary>

[0.11.8.4](docs/CHANGELOG_0.11.8.4_EN.md) · [0.11.0.0](docs/CHANGELOG_0.11.0.0_EN.md) · [0.10.2.2](docs/CHANGELOG_0.10.2.2_EN.md) · [0.10.2.1](docs/CHANGELOG_0.10.2.1_EN.md) · [0.10.2.0](docs/CHANGELOG_0.10.2.0_EN.md) · [0.9.4.3](docs/CHANGELOG_0.9.4.3_EN.md) · [0.9.4.2](docs/CHANGELOG_0.9.4.2_EN.md) · [0.9.4.1](docs/CHANGELOG_0.9.4.1_EN.md) · [0.9.3.8](docs/CHANGELOG_0.9.3.8_EN.md) · [0.9.3.7](docs/CHANGELOG_0.9.3.7_EN.md) · [0.9.3.6](docs/CHANGELOG_0.9.3.6_EN.md) · [0.9.3.3](docs/CHANGELOG_0.9.3.3_EN.md) · [0.9.3.3 · devlog](docs/DEVLOG_0.9.3.3_EN.md) · [0.8.8.6](docs/CHANGELOG_0.8.8.6_EN.md) · [0.8.8.2](docs/CHANGELOG_0.8.8.2_EN.md) · [0.8.7.3](docs/CHANGELOG_0.8.7.3_EN.md) · [0.8.5.3](docs/CHANGELOG_0.8.5.3_EN.md) · [0.8.3.5](docs/CHANGELOG_0.8.3.5_EN.md) · [0.7.2.3](docs/CHANGELOG_0.7.2.3_EN.md)

[Version 0.9.4.3 gallery](docs/screenshots/0.9.4.3)

</details>

## Modding

Start with the [modding quickstart](docs/MODDING_QUICKSTART.md) or try [Dover Dockyard](mods/_templates/dockyard_lesson/README.md). That sample changes the English fleet, the cost of a hull and the start date in a separate scenario. Disable it after the lesson and re-enable it before loading a lesson save.

The main menu's **Scenarios & workshop** opens the map, country, flag and event editors, Mod Content Studio and World mechanics. The **Mods** page controls which packs are active and their load order.

- [game/common](game/common) · goods, buildings, governments, decisions, rules and balance
- [game/history](game/history) · starting borders, forces, people and economic policy
- [game/localization](game/localization) · text for twelve languages
- [mods/_templates](mods/_templates) · examples for data packs, GDScript and C#

The [general amnesty decision](game/common/decisions/00_decisions.json) calls a shared effect and adjusts stability and regional unrest. Here is its effects block.

```json
{
  "effects": {
    "use": ["civil_calm"],
    "stability": 0.015,
    "state.radicalism": -0.012
  }
}
```

See the [modding guide](docs/MODDING_GUIDE.md) for scopes and how effects combine.

## Programming languages

The campaign runs in C# with a separate [F# rules project](Scripts/Rules/DealOrForce.Rules.fsproj). Rust handles selected calculations in [dof_kernels](native/dof_kernels). The [language kit](LanguageKit/README.md) contains build recipes and examples for Luau, F#, Nim, Odin, Rust and Kotlin. Check [platform support (Russian)](docs/LANGUAGE_BACKENDS_RU.md) before choosing a language.

## Building and running

Install Git, **Godot 4.8 stable .NET** and the **.NET 10 SDK**. The [game project](DealOrForce.csproj) targets `net10.0` and uses `Godot.NET.Sdk/4.8.0`.

```bash
git clone --branch PortAlpha https://github.com/Bayte-Realization/deal-or-force.git
cd deal-or-force
dotnet build DealOrForce.csproj
```

Import `project.godot` in the .NET editor. On a fresh clone, you may see missing editor helpers. In the local project settings, disable only autoloads pointing to missing scripts under `res://addons/`. Keep `BootGuard` enabled. Let the import finish and press **F5**. See the [setup guide](docs/GETTING_STARTED.md) for details.

To simulate 730 days without the editor, run this command from the repository root.

```bash
dotnet run -c Release --project Tools/SimBench/SimBench.csproj -- 730
```

### Desktop exports from Windows

Install PowerShell 7 and the `4.8.stable.mono` export templates. Set `GODOT_EXECUTABLE` to the full path of the .NET editor. Run the command for your target from the repository root.

- **Windows x64** · `pwsh -File Tools/build.ps1` exports, verifies and packages the game. The native library needs Rust and the Visual Studio C++ build tools. If it cannot be built, `-ShipWithoutNativeKernels` allows the C# fallback.
- **Linux x86_64** · `pwsh -File Tools/build.ps1 -Platform linux` creates a `.tar.gz` archive. Run the game verification on Linux. For native calculations, build `libdof_kernels.so` on Linux with `Tools/build-native-kernels.sh`.

[Build instructions](docs/BUILDING.md) · [Linux verification](docs/LINUX.md)

### Android

The [Android project used for 0.12.4.4](https://github.com/Bayte-Realization/deal-or-force-android/tree/bd13575c147238a0864c84941bf4550dbe11b132) requires JDK 17, the Android SDK and the matching Godot `android_source.zip`. Check `version/code` in the [current Android preset](export_presets.cfg). Run one of these commands from the Android project in PowerShell. The examples assume the game sources are in a sibling folder named `deal-or-force`. Adjust `-CoreDir` if needed.

- **itch.io** · `pwsh -File Tools/build-apk.ps1 -Itch -CoreDir ../deal-or-force` creates an unsigned APK. Sign it separately.
- **Google Play** · `pwsh -File Tools/build-play.ps1 -CoreDir ../deal-or-force` creates an AAB and requires an upload key.

## If it will not start

On Windows, keep `data_DealOrForce_windows_x86_64` beside the executable. If the main menu stays black, [BootGuard](Scripts/Boot/boot_guard.gd) can retry with a different renderer. The Windows order is Vulkan, Direct3D 12, OpenGL, then OpenGL via ANGLE.

- To try OpenGL directly, run `& ".\Deal or Force.exe" --rendering-method gl_compatibility` from the game folder in PowerShell.
- Change the renderer under **Settings → Display → Graphics renderer**. To restore automatic selection, close the game and remove only `graphics_override.cfg` from `%APPDATA%\Godot\app_userdata\Deal or Force`. The engine log is in `logs\godot.log` there.
- Look for `boot_trace.txt` and `last_crash.txt` in `Documents\Bayte Realization\Deal or Force\logs` on Windows or in the Android edition's `files/logs/` folder.

## Documentation

[All guides](docs/README.md) · [0.12.4.6 release notes](docs/CHANGELOG_0.12.4.6_EN.md)

- **Playing** · [First campaign](docs/TUTORIAL.md) · [Player guide](docs/PLAYER_GUIDE.md) · [Network play](docs/NETWORK_MULTIPLAYER.md) · [Conflicts and factions](docs/CONFLICTS_AND_FACTIONS.md)
- **Modding** · [First mod](docs/MODDING_QUICKSTART.md) · [Modding guide](docs/MODDING_GUIDE.md)
- **Development** · [Setup](docs/GETTING_STARTED.md) · [Architecture](docs/ARCHITECTURE.md) · [Learn C# with game code](docs/CSHARP_GUIDE.md)

**Additional reading in Russian**

- **Simulation** · [Households](docs/HOUSEHOLD_ECONOMY_RU.md) · [Public finances](docs/SOVEREIGN_FINANCE_RU.md) · [International organisations](docs/INTERNATIONAL_ORGANIZATIONS_RU.md) · [Territory and independence](docs/TERRITORY_AND_RELEASE_RU.md)
- **Project notes** · [Development plan](docs/MASTER_DEVELOPMENT_PLAN_RU.md) · [Campaign integrity](docs/CAMPAIGN_INTEGRITY_RU.md) · [Overhaul programme](docs/OVERHAUL_PROGRAMME_2026_11_14_RU.md) · [Deal rework](docs/DEALS_REWORK_2026_11_14_RU.md)
- **October 2026** · [Changes on 8 October](docs/RELEASE_2026_10_08_RU.md) · [Roadmap](docs/DEVELOPMENT_ROADMAP_2026_10_08_RU.md)

## Found a bug?

Choose **Settings → Report a problem** or type `report` in the console. The archive can contain logs, settings and a saved campaign. Review it before sharing. A useful [bug report](https://github.com/Bayte-Realization/deal-or-force/issues/new?template=bug_report.yml) starts with the game version, device, scenario, campaign date and steps to reproduce the problem. Ideas and questions are welcome in [Discussions](https://github.com/Bayte-Realization/deal-or-force/discussions).

## What we are still checking

- Late-game performance and memory after repeated returns to the menu, especially on phones.
- Historical balance, regional crises and AI decisions in long campaigns.
- Long translations and dense lists on smaller screens.
- Multiplayer requires the original host to stay connected. If the host leaves, the session ends.

## Acknowledgements

Thank you to the people who made the libraries, tools, maps, typefaces and flags used in Deal or Force. See [third-party notices](game/THIRD_PARTY_NOTICES.md) and the in-game Credits for licence details.

<details>
<summary>Contributors, components and licences</summary>

### Engine and languages

- **Godot Engine 4.8** (`4.8.0-stable` .NET) — Juan Linietsky, Ariel Manzur & Godot Engine contributors.<br>
  Rendering, 3D globe, shaders, scene tree, cross-platform PC & Android runtime · MIT
- **Jolt Physics / Godot Jolt** — Jorrit Rouwe, Mikael Hermansson (`mihe`) & contributors.<br>
  3D physics engine configured for desktop builds (`project.godot`) · MIT
- **.NET 10**, **WPF**, **`System.IO.Hashing`**, **`System.Numerics.Tensors`**, **`RecyclableMemoryStream`** — Microsoft Corporation & .NET Foundation contributors.<br>
  Managed simulation runtime, Launcher UI, `XxHash3` hashing, SIMD tensor math, pooled save/cache streams · MIT
- **F# & `FSharp.Core`** (10.1.402) — Don Syme, Microsoft & F# Software Foundation.<br>
  Pure functional rules assembly (`DealOrForce.Rules`) · MIT

### Libraries and profiling

- **`ZLinq`** (1.6.1) & **`SimdLinq`** (1.3.2) — Yoshifumi Kawai (`neuecc`) / Cysharp, Inc.<br>
  Zero-allocation value enumerables and SIMD-accelerated reductions · MIT
- **`CommunityToolkit.HighPerformance`** (8.4.2) — Sergio Pedri, Microsoft & .NET Foundation.<br>
  High-throughput spans, pools, and contiguous matrix buffers · MIT
- **`DotNext`** (6.13.0) — Roman Sakno (`sakno`), .NET Foundation & Contributors.<br>
  Low-allocation primitives and lock/threading utilities · MIT
- **`BitFaster.Caching`** (2.6.1) — Alex Peck.<br>
  Concurrent LRU caches in map boot and simulation lookups · MIT
- **`ZeroAlloc.Collections`** (2.0.1) — Marcel Roozekrans.<br>
  Pooled & stack-friendly collections on hot campaign paths · MIT
- **`Equativ.RoaringBitmaps`** (0.1.6) — Equativ.RoaringBitmaps Contributors (Roaring Bitmap format by Daniel Lemire et al.).<br>
  Compressed integer bitsets in simulation indexes and caches · Apache-2.0
- **`RBush`** (4.0.0) — Daniel Newman / Turning Code (`viceroypenguin`) & Vladimir Agafonkin (JS RBush).<br>
  R-tree spatial culling for 7,000+ cities, rivers, capitals, and labels · MIT
- **`K4os.Compression.LZ4`** & **`.Streams`** (1.3.8) — Milosz Krajewski & Yann Collet (LZ4).<br>
  Fast LZ4 save & boot raster compression · MIT / BSD-2-Clause
- **`YamlDotNet`** (18.1.0) — Antoine Aubry & contributors.<br>
  Modding YAML parsing and data workbench · MIT
- **`Ben.Demystifier`** (0.4.1) — Ben Adams & contributors.<br>
  Readable source-like crash traces in `last_crash.txt` · Apache-2.0
- **`Tracy Profiler`** & **`Tracy-CSharp`** (0.13.1) — Bartosz Taudul (`wolfpld`) & `clibequilibrium`.<br>
  Optional opt-in frame & simulation zone profiling (`-p:DofTracy=true`) · BSD-3-Clause / MIT

### Development tools

- **Roslyn (`Microsoft.CodeAnalysis`)** & `Tools/*Bench` Packages — Microsoft (`Microsoft.CodeAnalysis`, `Microsoft.Extensions.ObjectPool`, `System.Runtime.CompilerServices.Unsafe`), `genaray` (`Arch`, `Arch.LowLevel`, `ZeroAllocJobScheduler`), Joel Mueller (`Collections.Pooled`), Ullrich Praetz (`Friflo.Engine.ECS`), `neuecc`/`aarnott` (`MessagePack`/`MemoryPack`), Oleg Stepanischev (`ZstdSharp.Port`).<br>
  Dev-only static auditing (`Tools/CodeAudit`) and `Tools/KernelBench` / `Tools/SaveFormatBench` harnesses (not shipped) · MIT / Apache-2.0 / LGPL-3.0-only (dev-only)
- **`LanguageKit/` Integrations** — **`godot-rust/gdext`** (Rust), **`Fumohouse/godot-luau-script`** (`voided_etc`, Luau), **`godot-nim/gdext-nim`** (Nim), **`dresswithpockets/odin-godot`** (Odin), **`utopia-rise/godot-jvm`** (Kotlin), **`gilzoide/lua-gdextension`** (Lua), **`libriscv/godot-sandbox`** (Sandbox), **`gdzig/gdzig`** (Zig), **`quaadgras/graphics.gd`** (Go), **`niklas2902/py4godot`** (Python).<br>
  Optional polyglot GDExtension & scripting workbench recipes (`LanguageKit/README.md`) · MIT / Apache-2.0 / MPL-2.0 / BSD-3-Clause
- **Godot Editor Plugins (`addons/`)** — **Fennara**, **LimboAI** (Serhii Snitsaruk), **GodotSteam** (GP Garcia & Chris Ridenour), **Dialogue Manager** (Nathan Hoad), **Ezcha Network** (Ezcha LLC), **Lit** (Shawn Deprey), **Scalable Vector Shapes 2D**, **Script-IDE** (Marius Hanl), **Godot AI**, **GDQuest**, **Ziva Agent**.<br>
  Local editor tooling excluded from Git and release builds (`addons/`) · MIT (and respective terms)

### Typeface, maps and flags

- **`Source Serif 4`** — Frank Grießhammer / Adobe Systems Incorporated.<br>
  Display and document serif typography (`game/fonts/NOTICE.txt`) · SIL OFL-1.1
- **ESA GlobCover 2009** — European Space Agency (ESA) & Université catholique de Louvain (UCLouvain).<br>
  Global land-cover classification for map terrain · Attribution required
- **NASA Blue Marble & GEBCO** — Jesse Allen / NASA Earth Observatory & British Oceanographic Data Centre (BODC).<br>
  Topographic relief and ocean bathymetry · Attribution required
- **Natural Earth** — Natural Earth contributors.<br>
  Public-domain rivers, lakes, hydrography, cities, and base population inputs · Public Domain
- **Wikimedia Commons Flags** — Wikimedia Commons illustrators (`game/gfx/CREDITS.md`).<br>
  Historical, national, regional, and movement flag artwork · PD / CC0 / CC BY / CC BY-SA

Local workspace editor plugins under `addons/` (such as `Fennara`, `LimboAI`, `GodotSteam`, `Dialogue Manager`, `Script-IDE`, and `Scalable Vector Shapes 2D`) remain excluded from Git and keep their own respective licences.

</details>

## Licence

**GNU General Public License v3.0 or later** — full text in [`LICENSE`](LICENSE).

Copyright (C) 2026 Bayte Realization

If you distribute a modified version, share its source under the same licence. Godot uses the MIT licence. Plugins under `addons/` stay outside the repository and retain their own licences.

**Flags.** The [flag credits](game/gfx/CREDITS.md) record sources, authors and licences for 632 variants. An earlier inventory included 263 national flag drawings without individual entries and 21 variants with incomplete provenance. A specific illustration can have different terms from the symbol it depicts. See the [third-party media notices](docs/THIRD_PARTY_MEDIA.md).

**Map data.** Land cover comes from ESA GlobCover, topography and ocean depth from NASA Earth Observatory and GEBCO, and rivers, lakes and cities from Natural Earth. See the [terms for each source](game/THIRD_PARTY_NOTICES.md).

**Original artwork and audio are freely reusable.** Bayte Realization grants everyone
permission to use, copy, modify, distribute and sell the project's original artwork and
audio, including outside this game, without asking permission or paying royalties.
Attribution is appreciated, not required. This permission includes original interface
icons, textures, generated music/sounds and original flag illustrations. There is no
separate restrictive asset licence. The code's GPL terms are unchanged.

This grant covers only rights held by Bayte Realization. Third-party flags, fonts and map
inputs retain their own notices and licence conditions. Sources and unresolved provenance
are documented in [third-party media notices](docs/THIRD_PARTY_MEDIA.md) and
[flag credits](game/gfx/CREDITS.md). Reusing a logo does not imply endorsement by its author.

**Steam.** The [GPL §7 exception](LICENSE-EXCEPTIONS.md) grants additional permission to link with the Steamworks SDK. The game has no dependency on the SDK. The `godotsteam` plugin is local only.
