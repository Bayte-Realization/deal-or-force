[English](GETTING_STARTED.md) · [Русский](GETTING_STARTED_RU.md)

# Running and building Deal or Force

Everything needed to get from a fresh clone to a running game, and from a running game to an
executable somebody else can double-click. Nothing here assumes you have worked on this
project before.

If something in here turns out to be wrong, it is a bug in this file — say so.

---

## 1. What you need

| | version | why |
|---|---|---|
| **Godot** | **4.8 stable · .NET / Mono build** | The game uses C#. |
| **.NET SDK** | **10.0** | Check for a `10.0.x` entry with `dotnet --list-sdks`. |
| **Git** | any | to clone it. |

Download the [.NET build of Godot 4.8 stable](https://godotengine.org/download) and the
[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
`DealOrForce.csproj` uses `Godot.NET.Sdk/4.8.0` and targets `net10.0`.

The Windows examples below use PowerShell 7. Adjust the Godot path to your installation.

---

## 2. Clone and compile

```bash
git clone --branch PortAlpha https://github.com/Bayte-Realization/deal-or-force.git
cd deal-or-force
dotnet build DealOrForce.csproj
```

That last line should end with `Build succeeded` and no warnings you did not put there.
It compiles the game to `.godot/mono/temp/bin/Debug/` — Godot loads it from there.

**If `dotnet` is not found**, check the SDK installation and your `PATH`. On Windows the
usual location is `C:\Program Files\dotnet\dotnet.exe`.

---

## 3. Run it

Import `project.godot` in Godot and press **F5**. After the first import you can also start the game from PowerShell.

```powershell
& "C:\GodotEngineNet 4.8-stable\Godot_v4.8-stable_mono_win64.exe" --path .
```

The game opens on `Scenes/MainMenu.tscn` and builds the world when you start or load a campaign.

### Missing plugins after cloning

If Godot reports missing autoload scripts, open **Project → Project Settings → Autoload**.
In your local clone, remove only entries pointing to missing plugins under `res://addons/`.
Keep `BootGuard` enabled.

---

## 4. Check it still works

The simulation compiles and runs **without the engine**, which is what makes it testable.
`Tools/SimBench` plays a campaign headless and checks it against about a hundred invariants:
that the economy adds up, that two identical worlds stay identical, that a front has not
quietly stopped being contested, that every string the interface shows is in the
localisation table.

```bash
dotnet run -c Release --project Tools/SimBench/SimBench.csproj -- 730
```

The argument is how many steps to run. It prints a line per check and a count of failures at
the end; a run of 730 takes a few minutes. **Run it before trusting a change** — it is the
only thing that catches "the front stopped moving" three months into a campaign.

Three smaller harnesses check narrower things and run in seconds:

```bash
dotnet run -c Release --project Tools/FormableTests          # scenarios, flags, the editor's writes
dotnet run -c Release --project Tools/ArmyInteractionTests   # orders, fronts, offensive plans
dotnet run -c Release --project Tools/TerrainTests           # the terrain catalogue and its rasters
```

> **Release, not Debug.** The tools are built in Release and the editor runs Debug. They are
> separate binaries in separate folders; building one does not rebuild the other, and a tool
> that seems not to have picked up your change has usually just not been rebuilt.

---

## 5. Build something other people can run

Godot can run this project all day without any preparation, but turning it into a standalone
`.exe` needs **export templates** — a separate download of about a gigabyte, and they are not
installed by default.

In the editor, choose **Editor → Manage Export Templates… → Download and Install**.
Use `4.8.stable.mono`. The repository includes the `Windows Desktop` preset in `export_presets.cfg`.

Run the following command from the repository root.

```powershell
pwsh -File Tools\build.ps1 -Godot "C:\GodotEngineNet 4.8-stable\Godot_v4.8-stable_mono_win64.exe"
```

The script verifies the export in `build\<timestamp>\Deal or Force\` and creates
`build\Deal or Force <timestamp>.zip`. Use `-Debug` for a debug build or `-NoZip` to skip the archive.
If `dof_kernels.dll` is missing or outdated, the script needs Rust (`cargo` and `rustup`)
and the Visual Studio C++ Build Tools to build it.
Use `-ShipWithoutNativeKernels` to allow a C# fallback if the library cannot be built.

`build/` is gitignored on purpose. Builds do not belong in the repository.

See [BUILDING.md](BUILDING.md) for all export options and [LINUX.md](LINUX.md) for Linux builds.

---

## 6. Where things are

```
Scripts/Simulation/   the game. No `using Godot` anywhere in here - that is enforced by
                      Tools/SimBench, which compiles this folder on its own.
Scripts/ui/           the interface, built in code, one screen per file.
Scripts/              the map, the globe, the shell that holds the screens together.
game/                 everything a mod can change: common/, events/, localization/,
                      interface/ (the palette), gui/ (where things sit), gfx/, map_data/.
Scenes/               MainMenu.tscn, Main.tscn and ScenarioMapEditor.tscn.
Tools/                the headless harnesses and the build script.
mods/_templates/      a starting point per kind of mod. Copy one out of _templates.
dlc/                  content packs, including the test pack.
docs/                 this.
```

The rule the project is built on: **anything a designer would want to change is data.**
Colours, layouts, goods, buildings, budget lines, trade rules, the monetary model, the length
of a simulation step, every string in the game. If you find yourself editing C# to change a
number, that is usually a bug in the architecture rather than in your approach.

---

## 7. When something is wrong

| what you see | what it is |
|---|---|
| Godot cannot run C# scripts | Check that you installed Godot 4.8 stable .NET. |
| `Godot.NET.Sdk/4.8.0` not found | Check the .NET 10 SDK, `PATH` and NuGet restore output. |
| the map is missing, or every province is black | the editor is running Debug and the tools built Release, or the other way round — rebuild the one you are using |
| missing autoload under `res://addons/` | See §3. Keep `BootGuard` enabled. |
| an export fails on templates | see §5; the version has to match exactly, `mono` included |
| a change to `game/**.json` does nothing | the file is read in name order and a later file wins — check nothing after it declares the same key |

On Windows, game logs are in `Documents\Bayte Realization\Deal or Force\logs\`.
Choose what to record in **Settings → Diagnostics**.
[DIAGNOSTICS_RU.md](DIAGNOSTICS_RU.md) says what each channel records.
