# Deal or Force on Linux

How the Linux build is made, how to try it on this Windows machine through WSL, and what a WSL
test can and cannot tell. Russian version: `docs/LINUX_RU.md`.

## What the Linux build is

- Export preset **"Linux"** in `export_presets.cfg`: x86_64, .NET, the Windows preset's exclude
  filters plus `*.dll, *.exe`; the pack beside the binary, not embedded (as on Windows).
- `Tools\build.ps1 -Platform linux` exports it on Windows and writes
  `build\linux\<date_time>\Deal or Force\` and `build\linux\Deal or Force <date_time> linux-x86_64.tar.gz`.
  The folder holds `Deal or Force.x86_64` (the game), `Deal or Force.pck`,
  `data_DealOrForce_linuxbsd_x86_64\` (the game assemblies and the .NET runtime for linux-x64),
  `game\`, `mods\`, `BUILD_INFO.json`, the notices, `README-LINUX.md` / `README-LINUX.ru.md`
  and `Deal or Force.png` (the icon, for a desktop entry). The archive keeps the executable bit.
- No launcher: the launcher is WPF, which exists only on Windows. The game is started directly.
- No in-game probe at build time: a Linux binary does not start on Windows. Run it on Linux (below).

Use the .NET 10 SDK, Godot 4.8 stable .NET and `4.8.stable.mono` export templates (see [BUILDING.md](BUILDING.md)).
Run this from the repository root in PowerShell 7, adjusting the Godot path as needed.

```powershell
pwsh -File Tools\build.ps1 -Platform linux -Godot "C:\GodotEngineNet 4.8-stable\Godot_v4.8-stable_mono_win64.exe"
```

**The first Linux build downloads the .NET runtime for Linux.** Godot runs
`dotnet publish -r linux-x64 --self-contained`, and NuGet fetches from nuget.org the packages this
machine does not have yet (checked 7 December 2026 with an offline restore):

| Package | Version |
|---|---|
| Microsoft.NETCore.App.Runtime.linux-x64 | 10.0.15 and 8.0.34 |
| Microsoft.NETCore.App.Host.linux-x64 | 10.0.15 and 8.0.34 |
| Microsoft.AspNetCore.App.Runtime.linux-x64 | 10.0.15 and 8.0.34 |

10.0.15 is for the game (net10.0), 8.0.34 for `DealOrForce.Rules` (F#, net8.0). Only the
runtime pack ends up in the package; the SDK asks for the other two during restore. After the
first time they sit in `%USERPROFILE%\.nuget\packages` and no further download happens.
`-OfflineRestore` forbids the download: the build then names the missing packages and the
export ends with "Build has no C#".

### Native kernels

`libdof_kernels.so` (the Linux build of `native\dof_kernels`) is optional. Windows has no Linux
linker, so the Windows build never makes it: without it the Linux build ships with every kernel
in C#, prints a warning, writes `"native_kernels": "none: every kernel runs as C#"` into
`BUILD_INFO.json`, and the game logs `[dof-kernels] available=False`. With it (built inside Linux,
see below) the build copies it into `data_DealOrForce_linuxbsd_x86_64\`, after checking that it
is an x86-64 ELF shared object exporting the loader's entry points and newer than the Rust sources.
The game looks for it in its data folder and beside `Deal or Force.x86_64`, and in
`DOF_KERNELS_PATH` / `DOF_KERNELS_DIR` first.

## Trying it in WSL (Ubuntu on this Windows machine)

### 1. Install Ubuntu

In an **administrator** PowerShell:

```powershell
wsl --install -d Ubuntu-24.04
```

Restart Windows if it asks. The first start of Ubuntu asks for a Linux user name and password:
choose them yourself (they are not your Windows ones). Then, in the same PowerShell:

```powershell
wsl --update
wsl --version
```

`wsl --version` must list a `WSLg version`: that is what shows Linux windows on the Windows
desktop (Windows 11 has it).

### 2. Libraries the game needs

In Ubuntu (Start menu: "Ubuntu 24.04"):

```sh
sudo apt update
sudo apt install -y libx11-6 libxcursor1 libxinerama1 libxrandr2 libxi6 libxext6 libxrender1 \
  libxkbcommon0 libwayland-client0 libwayland-cursor0 libwayland-egl1 libgl1 libegl1 libgl1-mesa-dri \
  libvulkan1 mesa-vulkan-drivers libfontconfig1 libasound2t64 libpulse0 libicu74 \
  fonts-noto-core fonts-noto-cjk mesa-utils
```

Most are already installed; apt skips those. `libicu74` is for .NET, the fonts are for Chinese
and Hindi text, `mesa-utils` gives `glxinfo` for the check below.

Check that the GPU is used:

```sh
glxinfo -B | grep "OpenGL renderer"
```

It should name `D3D12 (<your GPU>)`. `llvmpipe` means software drawing: it works for a smoke
test, slowly. Update the Windows GPU driver if you see it.

### 3. Copy the build into the Linux file system

Not `/mnt/d`: Linux reads the Windows disk through a slow bridge, and the game reads thousands of
files at start. Unpack the archive into your Linux home:

```sh
mkdir -p ~/games
tar -xzf "/mnt/d/Godot Projects/dof-linux/build/linux/Deal or Force <date_time> linux-x86_64.tar.gz" -C ~/games
```

(Use the worktree and file name the build printed.) tar keeps the executable bit. If you copied
the folder some other way (Explorer to `\\wsl.localhost\Ubuntu-24.04\home\<user>\games`), make the
binary executable:

```sh
chmod +x ~/games/"Deal or Force"/"Deal or Force.x86_64"
```

### 4. Run it

```sh
cd ~/games/"Deal or Force"
./"Deal or Force.x86_64" 2>&1 | tee ~/dof-run.log
```

The window opens on the Windows desktop through WSLg.

**Graphics in WSL.** `project.godot` sets no renderer, so the game starts on Forward+ over
Vulkan. In WSL, Vulkan is Mesa's `dzn` (Vulkan over Direct3D 12), which is incomplete: Godot may
warn, draw black or fail. The game's start-up guard (`Scripts/Boot/boot_guard.gd`, chain for
Linux: `vulkan` then `opengl3`) notices a start that never reaches the menu or a black menu and
restarts itself on OpenGL. To skip that and start on OpenGL directly:

```sh
./"Deal or Force.x86_64" --rendering-method gl_compatibility --rendering-driver opengl3
```

OpenGL works only with the Compatibility renderer, and the project's own setting is Forward+, so
both are named. The game supports Compatibility: it is its phone and fallback path, and the
guard writes the same pair when it steps down. In WSL, OpenGL runs through Mesa's `d3d12` driver on the real GPU and is the reliable choice.
The choice made in Settings ("Graphics renderer") or by the guard is kept in
`~/.local/share/godot/app_userdata/Deal or Force/graphics_override.cfg`; delete that file to
start over.

### 5. Where logs and saves go

| What | Where |
|---|---|
| Saves, settings, game logs, screenshots, reports, mods | `~/Documents/Bayte Realization/Deal or Force/` when the desktop has a Documents folder; in WSL's Ubuntu (no desktop, no `~/Documents`) `~/.local/share/Bayte Realization/Deal or Force/` |
| Engine files: renderer choice, `logs/godot.log` | `~/.local/share/godot/app_userdata/Deal or Force/` |
| What the terminal printed | `~/dof-run.log` (the `tee` above) |

The rule (`GameFolders.LinuxDocuments`): `XDG_DOCUMENTS_DIR`, else the Documents folder written in
`~/.config/user-dirs.dirs`, else an existing `~/Documents`, else `$XDG_DATA_HOME` (default
`~/.local/share`). Never the folder the game was started from. From Windows these folders are
under `\\wsl.localhost\Ubuntu-24.04\home\<user>\`.

### 6. The in-game probe

The same release probe the Windows build runs, on Linux (it makes its own throwaway profile):

```sh
cd ~/games/"Deal or Force"
DOF_VERIFICATION_DOCUMENTS=/tmp/dof-verify ./"Deal or Force.x86_64" --headless -- --verify-build > ~/dof-verify.log 2>&1
tail -3 ~/dof-verify.log
```

A good run ends with `EXPORT_VERIFY failures=0`. It has never run on Linux yet; any failure is
new information worth a report.

## Building libdof_kernels.so in Ubuntu

Once, in Ubuntu:

```sh
sudo apt install -y build-essential curl
curl --proto '=https' --tlsv1.2 -sSf https://sh.rustup.rs | sh -s -- -y
source ~/.cargo/env
```

(This downloads Rust from rustup.rs.) The crate has no dependencies, so the build itself
downloads nothing. Then, each time the Rust sources change:

```sh
cd "/mnt/d/Godot Projects/dof-linux"
CARGO_TARGET_DIR=~/.cache/dof-kernels-target bash Tools/build-native-kernels.sh
```

The script runs the Rust tests, builds `x86_64-unknown-linux-gnu` in release, strips it, checks
the three entry points, prints the newest glibc the library needs, and leaves it in
`tmp_logs/native_kernels/linux-x64/libdof_kernels.so`, where the next
`Tools\build.ps1 -Platform linux` on Windows picks it up. `CARGO_TARGET_DIR` keeps the compiler's
work on the Linux disk, which is much faster than `/mnt/d`. To put it straight into an unpacked
build: `bash Tools/build-native-kernels.sh --skip-test --install ~/games/"Deal or Force"`.
Inside Linux, `pwsh Tools/build-native-kernels.ps1 -Targets linux` does the same if PowerShell is
installed; on Windows that target stops with an explanation.

A library built on Ubuntu 24.04 needs that glibc generation or newer. On an older system the
loader cannot open it and the game uses the C# kernels; nothing breaks.

## Limits

- WSL is for smoke tests: the game starts, the menu draws, a campaign loads, text in every
  language, saves and folders, the native kernels load (`[dof-kernels] available=True` in the log).
- Its speed says nothing about Linux: drawing goes through a Direct3D 12 translation layer, and
  Vulkan there is incomplete. Real performance needs a real Linux machine or a Steam Deck
  (Desktop Mode: unpack into the home folder and run it, or add it to Steam as a non-Steam game).
- Simulation results may differ from Windows in the last bits where C library maths is used
  (glibc's `libm` instead of Windows'); the map loader already allows for it
  (`MapRasterCatalog.ReconcileCrossArchitectureRegions`). A Linux save and a Windows save of the
  same campaign are not expected to stay bit-identical.
- Not verified on this machine (it has no Linux): that the binary starts, that the .NET runtime
  loads, Vulkan and OpenGL drawing, sound, fonts, file dialogs (`xdg-desktop-portal`), opening
  folders (`xdg-open`), the clipboard, the probe above.
